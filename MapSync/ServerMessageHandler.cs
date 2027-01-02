using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

using MapPiecesChannel = MapSync.Tools.ServerChunkedChannel<MapSync.Data.MapPiecesMessage>;
using PieceSelectionChannel = MapSync.Tools.ServerChunkedChannel<MapSync.Data.PieceSelectionMessage>;

namespace MapSync;

public class ServerMessageHandler : IAsyncServerSystem
{
    public static readonly string Name = $"{Constants.Prefix}_{nameof(ServerMessageHandler)}";

    public record struct PlayerStats(
        IServerPlayerData Player,
        long SentPieces,
        long ReceivedPieces
    );

    public IEnumerable<PlayerStats> Stats => this._stats.Select(s => new PlayerStats(
        this._api.PlayerData.GetPlayerDataByUid(s.Key),
        s.Value.SentPieces,
        s.Value.ReceivedPieces
    ));

    private const int IntervalMs = 50;

    private readonly CompositeDisposable _disposables = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly ICoreServerAPI _api;
    private readonly MapPiecesChannel _mapPiecesChannel;
    private readonly PieceSelectionChannel _pieceSelectionChannel;
    private readonly ServerMapDb _mapDb;
    private readonly ILogger _logger;
    private readonly Dictionary<string, PlayerStatsTracker> _stats = [];

    private readonly ConcurrentQueue<DeferredSend> _sendQueue = new();
    private readonly ChannelWriter<UploadedPieces> _uploadedPiecesChannel;
    private readonly ChannelWriter<RequestedSelection> _requestedSelectionChannel;
    private readonly ChannelWriter<PieceSelection> _selectedPiecesChannel;

    public ServerMessageHandler(
        ICoreServerAPI api,
        MapPiecesChannel mapPiecesChannel,
        PieceSelectionChannel pieceSelectionChannel,
        ServerMapDb mapDb,
        ILogger logger
)
    {
        this._api = api;
        this._mapPiecesChannel = mapPiecesChannel;
        this._pieceSelectionChannel = pieceSelectionChannel;
        this._mapDb = mapDb;
        this._disposables.Add(this._mapDb);
        this._logger = logger;

        var uploadedPiecesChannel = Channel.CreateUnbounded<UploadedPieces>();
        this._uploadedPiecesChannel = uploadedPiecesChannel.Writer;
        this._disposables.Add(() => this._uploadedPiecesChannel.Complete());
        Task.Run(() => this.processUploadedPiecesLoop(uploadedPiecesChannel.Reader));

        var requestedSelectionChannel = Channel.CreateUnbounded<RequestedSelection>();
        this._requestedSelectionChannel = requestedSelectionChannel.Writer;
        this._disposables.Add(() => this._requestedSelectionChannel.Complete());
        Task.Run(() => this.processRequestSelectionLoop(requestedSelectionChannel.Reader));

        var selectedPiecesChannel = Channel.CreateUnbounded<PieceSelection>();
        this._selectedPiecesChannel = selectedPiecesChannel.Writer;
        this._disposables.Add(() => this._selectedPiecesChannel.Complete());
        Task.Run(() => this.processPieceSelectionLoop(selectedPiecesChannel.Reader));

        this._disposables.Add(this._cts);

    }

    public void OnMapPiecesMessage(IServerPlayer fromPlayer, MapPiecesMessage mapPiecesMsg)
        => this._uploadedPiecesChannel.TryWrite(new(fromPlayer, mapPiecesMsg.Pieces));

    public void OnRequestSelectionMessage(IServerPlayer fromPlayer, RequestSelectionMessage requestNewMsg)
        => this._requestedSelectionChannel.TryWrite(new(fromPlayer, requestNewMsg.UpdatedAfter));

    public void OnPieceSelectionMessage(IServerPlayer fromPlayer, PieceSelectionMessage requestSelectedMsg)
        => this._selectedPiecesChannel.TryWrite(new(fromPlayer, requestSelectedMsg.Positions, requestSelectedMsg.RefreshPositions));

    public void OnPlayerDisconnect(IServerPlayer player)
    {
        var cancelledMapPackets = this._mapPiecesChannel.CancelFor(player.PlayerUID);
        var cancelledSelectionPackets = this._pieceSelectionChannel.CancelFor(player.PlayerUID);
        this._logger.Debug($"Dropped {cancelledMapPackets + cancelledSelectionPackets:N0} queued packet(s)");
    }

    public int OffThreadInterval() => IntervalMs;

    public void OnSeparateThreadTick()
    {
        if (!this._sendQueue.TryDequeue(out var item))
        {
            ChunkedChannel.TickOnce(
                this._mapPiecesChannel.Tick,
                this._pieceSelectionChannel.Tick
            );
            return;
        }

        var (pieces, playerUid) = item;
        this.tickDeferredSend(pieces, playerUid);
    }

    private void deferSend(CompressedMapPieces pieces, string playerUid)
        => this._sendQueue.Enqueue(new DeferredSend(pieces, playerUid));

    private void tickDeferredSend(CompressedMapPieces pieces, string playerUid)
    {
        var player = this._api.Server.Players
            .FirstOrDefault(p => p.PlayerUID == playerUid && p.ConnectionState == EnumClientState.Playing);
        if (player is null) return;

        this._mapPiecesChannel.Send(new() { Pieces = pieces }, player);
        this.stats(playerUid).SentPieces += pieces.Count;
    }

    private async Task processUploadedPiecesLoop(ChannelReader<UploadedPieces> reader)
    {
        try
        {
            await foreach (var (player, pieces) in reader.ReadAllAsync(this._cts.Token))
            {
                await this.processUploadedPiecesAsync(player, pieces);
            }
        }
        catch (OperationCanceledException) { }
    }

    private const int MapTileSize = GlobalConstants.ChunkSize * GlobalConstants.ChunkSize;
    private async Task processUploadedPiecesAsync(IServerPlayer player, CompressedMapPieces pieces)
    {
        this._logger.VerboseDebug($"Processing {pieces.Count:N0} piece(s) from {player.PlayerName}");
        var watch = Stopwatch.StartNew();
        var validPieces = new ConcurrentBag<KeyValuePair<ulong, byte[]>>();
        var emptyPieces = new ConcurrentBag<ulong>();
        var pixelsMissingPieces = new ConcurrentBag<ulong>();
        var malformedPieces = new ConcurrentBag<ulong>();
        var corruptedPieces = new ConcurrentBag<ulong>();

        var watchValidate = Stopwatch.StartNew();
        await Parallel.ForEachAsync(pieces, this._cts.Token, async (kv, ctoken) =>
        {
            try
            {
                // Empty byte-arrays are technically valid for deserialising but not for us.
                if (kv.Value.Length == 0)
                {
                    emptyPieces.Add(kv.Key);
                    return;
                }

                // Attempt to do the full decompress -> deserialise and check that the pixels
                // are valid.
                var piece = Extensions.DecompressDeserialize<MapPieceDB>(kv.Value);
                if (piece.Pixels == null)
                {
                    pixelsMissingPieces.Add(kv.Key);
                    return;
                }
                else if (piece.Pixels.Length != MapTileSize)
                {
                    malformedPieces.Add(kv.Key);
                    return;
                }

                validPieces.Add(kv);
            }
            catch { corruptedPieces.Add(kv.Key); }
        });
        watchValidate.Stop();

        if (validPieces.Count < pieces.Count)
        {
            var total = pieces.Count - validPieces.Count;
            var empty = emptyPieces.Count;
            var pixelsMissing = pixelsMissingPieces.Count;
            var malformed = malformedPieces.Count;
            var corrupted = corruptedPieces.Count;
            this._logger.Warning(
                $"Dropped {total} invalid map pieces from {player.PlayerName} ({empty} empty, {pixelsMissing} missing pixels, {malformed} malformed, {corrupted} corrupted)"
            );
        }

        if (validPieces.IsEmpty) return;

        var watchWrite = Stopwatch.StartNew();
        var updatedPos = await this._mapDb.SetMapPiecesAsync(validPieces.ToDictionary(), player.PlayerUID);
        watchWrite.Stop();
        this.stats(player.PlayerUID).ReceivedPieces += pieces.Count;

        var changed = pieces.IntersectBy(updatedPos, kv => kv.Key).ToDictionary();
        if (changed.Count == 0) return;

        foreach (var target in this._api.Server.Players.Where(p =>
            p.ConnectionState == EnumClientState.Playing &&
            p.PlayerUID != player.PlayerUID))
        {
            this.deferSend(changed, target.PlayerUID);
        }

        watch.Stop();
        this._logger.Debug(
            $"Processed {pieces.Count:N0} piece(s) from {player.PlayerName} in {watch.Elapsed.TotalMilliseconds}ms (validate: {watchValidate.Elapsed.TotalMilliseconds}ms, write: {watchWrite.Elapsed.TotalMilliseconds}ms)"
        );
    }

    private async Task processRequestSelectionLoop(ChannelReader<RequestedSelection> reader)
    {
        try
        {
            await foreach (var (player, updatedAfter) in reader.ReadAllAsync(this._cts.Token))
            {
                await this.processRequestSelectionAsync(player, updatedAfter);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task processRequestSelectionAsync(IServerPlayer player, long? updatedAfter)
    {
        var watch = Stopwatch.StartNew();
        var positions = await this._mapDb.ListMapPiecePositionsAsync(updatedAfter);
        if (positions.Count == 0 && updatedAfter is not null)
        {
            this._logger.VerboseDebug(
                $"{LogPrefix} Requested selection from {player.PlayerName} was empty, skipping"
            );
            return;
        }

        this._pieceSelectionChannel.Send(new()
        {
            Positions = positions,
            Complete = updatedAfter is null
        }, player);
        watch.Stop();
        this._logger.Debug(
            $"{LogPrefix} Sending {player.PlayerName} a selection of {positions.Count:N0} positions (collected in {watch.Elapsed.TotalMilliseconds}ms)"
        );
    }

    private async Task processPieceSelectionLoop(ChannelReader<PieceSelection> reader)
    {
        try
        {
            await foreach (var (player, positions, refreshPositions) in reader.ReadAllAsync(this._cts.Token))
            {
                await this.processPieceSelectionAsync(player, positions, refreshPositions);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task processPieceSelectionAsync(
        IServerPlayer player,
        HashSet<ulong>? positions,
        Dictionary<ulong, Hash>? refreshPositions
    )
    {
        if (
            (positions is null || positions.Count == 0)
            && (refreshPositions is null || refreshPositions.Count == 0)
        ) return;
        var watch = Stopwatch.StartNew();
        var pieces = await this._mapDb.GetMapPiecesAsync(positions ?? [], refreshPositions ?? []);
        watch.Stop();
        this._logger.Debug($"{LogPrefix} Read {pieces.Count:N0} piece(s) for {player.PlayerName} in {watch.Elapsed.TotalMilliseconds}ms");
        this.deferSend(pieces, player.PlayerUID);
    }

    private PlayerStatsTracker stats(string playerUid)
    {
        if (this._stats.TryGetValue(playerUid, out var stats)) return stats;

        this._stats.Add(playerUid, stats = new());
        return stats;
    }

    public void ThreadDispose()
    {
        this._disposables.Dispose();
        this._logger.Debug(
            $"{LogPrefix} Sent {this._stats.Sum(s => s.Value.SentPieces):N0} and received {this._stats.Sum(s => s.Value.ReceivedPieces):N0} piece(s) from {this._stats.Count:N0} player(s)"
        );
    }

    private static readonly string LogPrefix = $"[{nameof(ServerMessageHandler)}]";

    private record struct UploadedPieces(IServerPlayer Player, CompressedMapPieces Pieces);
    private record struct RequestedSelection(IServerPlayer Player, long? UpdatedAfter);
    private record struct PieceSelection(IServerPlayer Player, HashSet<ulong>? Positions, Dictionary<ulong, Hash>? RefreshPositions);
    private record struct DeferredSend(CompressedMapPieces Pieces, string PlayerUid);

    private class PlayerStatsTracker()
    {
        public long SentPieces { get; set; } = 0;
        public long ReceivedPieces { get; set; } = 0;
    }
}

