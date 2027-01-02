using MapPiecesChannel = MapSync.Tools.ClientChunkedChannel<MapSync.Data.MapPiecesMessage>;
using PieceSelectionChannel = MapSync.Tools.ClientChunkedChannel<MapSync.Data.PieceSelectionMessage>;

namespace MapSync;

public class MapSyncClientModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
    public override double ExecuteOrder() => 1;

    private static readonly int ReconciliationIntervalMs = 600_000;
    private static readonly int ChannelTickMs = 50;

    private string ModId => this.Mod.Info.ModID;
    private ILogger Logger => this.Mod.Logger;

    private readonly CompositeDisposable _disposables = [];
    private ICoreClientAPI _api = null!;
    private IClientNetworkChannel _channel = null!;
    private MapPiecesChannel _mapPiecesChannel = null!;
    private PieceSelectionChannel _pieceSelectionChannel = null!;
    private ClientCommands? _commands;
    private GameTimer? _channelTickTimer;
    private ClientMapDb? _mapDb;
    private GameTimer? _reconciliationTimer;
    private DateTimeOffset _lastReconciliation;
    private Integrations.FastMap? _intgFastMap;
    private StatusHudElement? _statusHud;
    private ValueLastSeen<FastVec2i>? _receivedPieces;

    public override void StartClientSide(ICoreClientAPI api)
    {
        this._api = api;
        this._channel = api.Network.GetChannel(Constants.Channel);

        // Map piece compression is mostly handled client-side at the per-piece level, so
        // doing compression here would be more overhead than saving
        this._mapPiecesChannel = new(api, this.Logger, this._channel);
        this._mapPiecesChannel.Message += this.onMapPiecesMsg;

        this._mapPiecesChannel.SendBytesLeftChanged +=
            (sender, args) => this._statusHud?.SendBytesLeft = args.BytesLeft;
        this._mapPiecesChannel.SendRateChanged
            += (sender, args) => this._statusHud?.SendRate = args.Rate;

        this._mapPiecesChannel.ReceiveBytesLeftChanged += (sender, args) =>
            {
                if (this._statusHud is null) return;
                this._statusHud.ReceiveUncompressedBytesLeft = args.UncompressedBytesLeft;
                this._statusHud.ReceiveCompressedBytesLeft = args.CompressedBytesLeft;
            };
        this._mapPiecesChannel.ReceiveRateChanged
            += (sender, args) => this._statusHud?.ReceiveRate = args.Rate;

        this._disposables.Add(this._mapPiecesChannel);

        this._pieceSelectionChannel = new(api, this.Logger, this._channel) { Compression = true };
        this._pieceSelectionChannel.Message += this.onPieceSelectionMsg;
        this._pieceSelectionChannel.ReceivedData += (sender, args) => this._statusHud?.OnActivity();
        this._disposables.Add(this._pieceSelectionChannel);

        this._channelTickTimer = new(api) { Interval = ChannelTickMs, Repeat = true };
        this._channelTickTimer.Elapsed += this.onChannelTick;
        this._disposables.Add(this._channelTickTimer, () => this._channelTickTimer = null);

        this._reconciliationTimer = new(api) { Interval = ReconciliationIntervalMs, Repeat = true };
        this._reconciliationTimer.Elapsed += this.onReconcile;
        this._disposables.Add(this._reconciliationTimer, () => this._reconciliationTimer = null);

        this._receivedPieces = new(api, 10_000);
        this._disposables.Add(this._receivedPieces, () => this._receivedPieces = null);

        MapDbSetMapPiecesPatch.MethodCalled += this.onPiecesSaved;
        this._disposables.Add(() => MapDbSetMapPiecesPatch.MethodCalled -= this.onPiecesSaved);

        if (Integrations.FastMap.TryGetSystem(api, out this._intgFastMap))
        {
            this._disposables.Add(() => this._intgFastMap = null);
            this.Logger.Notification("FastMap integration active");
        }

        // Defer extracting the underlying map DB and initial reconciliation until the game has
        // fully started and loaded everything.
        api.Event.RegisterCallback(this.onFirstTick, 1);

        this._commands = new(api, new(this.ModId), new CommandExecutor(
            api, this.Logger, this._mapPiecesChannel
        ));
        this._commands.Register();

        this.Logger.Notification("Started");
    }

    public void SendPieces(MapPieces pieces)
        => this.SendPieces(pieces.Compress());

    public void SendPieces(CompressedMapPieces pieces)
    {
        if (pieces.Count == 0) return;
        this._mapPiecesChannel.Send(new() { Pieces = pieces });
    }

    public void RequestSelection(long? updatedAfter = null)
    {
        this._channel.SendPacket(new RequestSelectionMessage { UpdatedAfter = updatedAfter });
        this._statusHud?.OnActivity();
    }

    public void RequestPieces(
        IEnumerable<ulong>? positions = null,
        IEnumerable<KeyValuePair<ulong, Hash>>? refreshPositions = null
    )
    {
        this._pieceSelectionChannel.Send(new()
        {
            Positions = positions is HashSet<ulong> pos
                    ? pos
                    : positions is not null
                        ? new(positions)
                        : null,
            RefreshPositions = refreshPositions is Dictionary<ulong, Hash> refPos
                    ? refPos
                    : refreshPositions is not null
                        ? new(refreshPositions)
                        : null,
        });
    }

    private void onFirstTick(float dt)
    {
        if (Integrations.FastMap.TryGetMapDb(this._api, out var mapDb))
            this.Logger.Notification("Loaded map DB from Fast Map terrain layer");
        else if (ClientMapDb.TryGetMapDb(this._api, out mapDb))
            this.Logger.Notification("Loaded map DB from vanilla terrain layer");
        else
            this.Logger.Error("Unable to find map terrain layer");

        if (mapDb is not null)
        {
            try
            {
                this._mapDb = new ClientMapDb(mapDb);
                this._disposables.Add(this._mapDb, () => this._mapDb = null);
            }
            catch (MissingFieldException ex)
            {
                this.Logger.Error($"MapDB internals have changed: {ex}");
            }
        }

        this.RequestSelection();
        this._lastReconciliation = DateTimeOffset.Now;
        this._reconciliationTimer?.Start();
        this._channelTickTimer?.Start();
        this.Logger.Notification("Requested full map DB update");

        try
        {
            this._statusHud = new(this._api, this.Logger, new(this.ModId));
            this._disposables.Add(this._statusHud, () => this._statusHud = null);
        }
        catch (Exception ex)
        {
            this.Logger.Error($"Failed to create status HUD: {ex}");
        }
    }

    private void onChannelTick(GameTimer sender, GameTimer.ElapsedEventArgs args)
    {
        ChunkedChannel.TickOnce(
            this._mapPiecesChannel.Tick,
            this._pieceSelectionChannel.Tick
        );
    }

    private void onReconcile(GameTimer sender, GameTimer.ElapsedEventArgs args)
    {
        this.RequestSelection(this._lastReconciliation.ToUnixTimeSeconds());
        this.Logger.Debug($"Requested new map pieces since {this._lastReconciliation.TimeOfDay}");
        this._lastReconciliation = DateTimeOffset.Now;
    }

    private void onPiecesSaved(MapDB sender, MapDbSetMapPiecesPatch.MethodCalledEventArgs args)
    {
        if (this._mapDb is null)
        {
            this.Logger.Warning("Skipped uploading new pices due to missing map DB");
            return;
        }
        // Other mods may decide to fuck around and reuse this class so we very much need to
        // make sure we're picking up events from the one we're expecting.
        if (sender != this._mapDb.Underlying) return;

        // Throw onto background thread to avoid interfering with the game window.
        Task.Run(() => this.processSavedPieces(args.Pieces, args.Updated));
    }

    private void processSavedPieces(MapPieces pieces, HashSet<ulong>? updated)
    {
        var unchangedCoords = pieces.Keys
            .Where((key) =>
                this._receivedPieces!.Remove(key)
                || (updated is not null && !updated.Contains(key.ToChunkIndex()))
            );
        var unseenPieces = pieces
            .ExceptBy(unchangedCoords, (kv) => kv.Key)
            .ToDictionary();
        if (unseenPieces.Count == 0)
        {
            this.Logger.VerboseDebug("Skipped forwarding received pieces back to server");
            return;
        }

        this.Logger.Debug($"Detected {unseenPieces.Count:N0} new piece(s) being saved, forwarding to server");
        this.SendPieces(unseenPieces);
    }

    private void onMapPiecesMsg(MapPiecesChannel sender, MapPiecesChannel.MessageEventArgs args)
    {
        var pieces = args.Message.Pieces;
        if (pieces.Count == 0) return;
        if (this._mapDb is null)
        {
            this.Logger.Warning("Skipped saving new pieces due to missing map DB");
            return;
        }

        // We listen to when new pieces are saved so we can forward them to the server automatically,
        // however we dont want that to happen here since these pieces came from there.
        this._receivedPieces!.AddAll(pieces.Keys.Select(k => k.ToFastVec2i()));

        // Attempt to push thru Fast Map first if it's installed
        if (this._intgFastMap is not null)
        {
            // Do this in chunks in order to not overwhelm fast map and memory usage
            foreach (var chunk in pieces.Chunk(300))
            {
                this._intgFastMap.ImportMapPieces(chunk.Decompress());
            }
        }
        else
        {
            this._mapDb.SetCompressedMapPieces(pieces);
        }
    }

    // Throw the actual processing onto a background thread to avoid interfering with the game window.
    private void onPieceSelectionMsg(PieceSelectionChannel sender, PieceSelectionChannel.MessageEventArgs args)
        => Task.Run(() => this.processPieceSelection(args.Message.Positions ?? [], args.Message.Complete));

    private void processPieceSelection(HashSet<ulong> remotePoss, bool complete)
    {
        if (this._mapDb is null)
        {
            this.Logger.Warning("Skipped handling piece selection due to missing map DB");
            return;
        }

        // When the client receives a set of positions, it means that server expects the client to
        // send its own set that consists of the positions it does not have.
        // If the `Complete` property is true, then it means that the set we got contained every
        // single position the server has stored, which means we can assume any positions
        // missing in the set that we _do_ have need to be uploaded.
        var localPoss = this._mapDb.ListMapPiecePositions();

        // new remote pieces = remote - local
        var newPieces = new HashSet<ulong>(remotePoss);
        newPieces.ExceptWith(localPoss);

        // updated pieces = local && remote
        var existingPieces = new HashSet<ulong>(localPoss);
        existingPieces.IntersectWith(remotePoss);
        var existingHashes = this._mapDb.GetMapPieceHashes(existingPieces);

        if (newPieces.Count > 0 || existingHashes.Count > 0)
        {
            this.Logger.Debug(
                $"Requesting {newPieces.Count:N0} new piece(s) and {existingHashes.Count:N0} (possibly) updated piece(s)"
            );
            this.RequestPieces(positions: newPieces, refreshPositions: existingHashes);
        }
        else
        {
            this.Logger.Debug("No pieces to request from server");
        }

        if (complete)
        {
            // new local pieces = local - remote
            var newLocalPieces = new HashSet<ulong>(localPoss);
            newLocalPieces.ExceptWith(remotePoss);

            var mapPieces = newLocalPieces
                .Select(p => p.ToFastVec2i())
                .Select(p => KeyValuePair.Create(p, this._mapDb.Underlying.GetMapPiece(p)))
                .Where(kv => kv.Value is not null)
                // Since enumerators are lazy this chain will only collect items right at the end,
                // compressing here lets the GC collect the full-sized pieces before they build
                // up too much.
                .Select(kv => KeyValuePair.Create(kv.Key.ToChunkIndex(), Extensions.SerializeCompress(kv.Value)))
                .ToDictionary();
            if (mapPieces.Count > 0)
            {
                this.Logger.Debug($"Sending {mapPieces.Count:N0} local-only piece(s) to the server");
                this.SendPieces(mapPieces);
            }
            else
            {
                this.Logger.Debug("All local pieces are present on the server");
            }
        }
    }

    public override void Dispose()
    {
        this._disposables.Dispose();
        this.Logger.Notification("Destroyed");
    }

    private sealed class CommandExecutor(
        ICoreClientAPI api,
        ILogger logger,
        MapPiecesChannel mapPiecesChannel
    ) : ClientCommands.IExecutor
    {
        public long TotalBytesSent => mapPiecesChannel.SentBytesTotal;
        public long TotalBytesReceived => mapPiecesChannel.ReceivedBytesTotal;
        public long BacklogBytes => mapPiecesChannel.SendBytesLeft;

        public long? DbSize
        {
            get
            {
                try
                {
                    return new FileInfo(api
                        .GetOrCreateDataPath("Maps")
                        .AppendPath(api.World.SavegameIdentifier + ".db")
                    ).Length;
                }
                catch (Exception ex)
                {
                    logger.Warning($"Unable to get db info: {ex}");
                    return null;
                }
            }
        }
    }
}
