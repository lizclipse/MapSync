using System.Collections.Concurrent;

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
    private const int MaxPiecesPerRead = 300;
    private const int MaxPiecesPerWrite = 100;

    private readonly CompositeDisposable _disposables = [];
    private readonly ICoreServerAPI _api;
    private readonly MapPiecesChannel _mapPiecesChannel;
    private readonly PieceSelectionChannel _pieceSelectionChannel;
    private readonly ServerMapDb _mapDb;
    private readonly ILogger _logger;
    private readonly ConcurrentQueue<object> _work = new();
    private readonly Dictionary<string, PlayerStatsTracker> _stats = [];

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
    }

    public void OnMapPiecesMessage(IServerPlayer fromPlayer, MapPiecesMessage mapPiecesMsg)
    {
        this._work.Enqueue(new RawUploadedPieces(fromPlayer, mapPiecesMsg.Pieces));
    }

    public void OnRequestSelectionMessage(IServerPlayer fromPlayer, RequestSelectionMessage requestNewMsg)
    {
        this._work.Enqueue(new RequestedSelection(fromPlayer, requestNewMsg.UpdatedAfter));
    }

    public void OnPieceSelectionMessage(IServerPlayer fromPlayer, PieceSelectionMessage requestSelectedMsg)
    {
        if (requestSelectedMsg.Positions is not null)
        {
            foreach (var chunk in requestSelectedMsg.Positions.Chunk(MaxPiecesPerRead))
            {
                this._work.Enqueue(new PieceSelection(fromPlayer, new(chunk)));
            }
        }

        if (requestSelectedMsg.RefreshPositions is not null)
        {
            foreach (var chunk in requestSelectedMsg.RefreshPositions.Chunk(MaxPiecesPerRead))
            {
                this._work.Enqueue(new PieceRefreshSelection(fromPlayer, new(chunk)));
            }
        }
    }

    public void OnPlayerDisconnect(IServerPlayer player)
    {
        var cancelledMapPackets = this._mapPiecesChannel.CancelFor(player.PlayerUID);
        var cancelledSelectionPackets = this._pieceSelectionChannel.CancelFor(player.PlayerUID);
        this._logger.Debug($"Dropped {cancelledMapPackets + cancelledSelectionPackets:N0} queued packet(s)");
    }

    public int OffThreadInterval() => IntervalMs;

    public void OnSeparateThreadTick()
    {
        if (!this._work.TryDequeue(out var item))
        {
            ChunkedChannel.TickOnce(
                this._mapPiecesChannel.Tick,
                this._pieceSelectionChannel.Tick
            );
            return;
        }

        try
        {
            switch (item)
            {
                case RawUploadedPieces(var player, var pieces):
                    this.tickRawUploadedPieces(player, pieces);
                    break;
                case UploadedPieces(var player, var pieces):
                    this.tickUploadedPieces(player, pieces);
                    break;
                case RequestedSelection(var player, var updatedAfter):
                    this.tickRequestSelection(player, updatedAfter);
                    break;
                case PieceSelection(var player, var positions):
                    this.tickPieceSelection(player, positions);
                    break;
                case PieceRefreshSelection(var player, var refreshPositions):
                    this.tickPieceRefreshSelection(player, refreshPositions);
                    break;
                case DeferredSend(var pieces, var playerUid):
                    this.tickDeferredSend(pieces, playerUid);
                    break;
            }
        }
        catch (OperationCanceledException) { }
    }

    private const int MapTileSize = GlobalConstants.ChunkSize * GlobalConstants.ChunkSize;
    private readonly record struct ValidationResult
    {
        public KeyValuePair<ulong, byte[]>? Valid { get; init; }
        public ulong? Empty { get; init; }
        public ulong? PixelsMissing { get; init; }
        public ulong? Malformed { get; init; }
        public ulong? Corrupted { get; init; }
    };
    private void tickRawUploadedPieces(IServerPlayer player, CompressedMapPieces pieces)
    {
        var validPieces = new ConcurrentBag<KeyValuePair<ulong, byte[]>>();
        var emptyPieces = new ConcurrentBag<ulong>();
        var pixelsMissingPieces = new ConcurrentBag<ulong>();
        var malformedPieces = new ConcurrentBag<ulong>();
        var corruptedPieces = new ConcurrentBag<ulong>();

        using var cts = new CancellationTokenSource();
        var dcts = this._disposables.Add(cts);
        pieces.AsParallel()
            .WithCancellation(cts.Token)
            .Select(static ValidationResult (kv) =>
            {
                try
                {
                    // Empty byte-arrays are technically valid for deserialising but not for us.
                    if (kv.Value.Length == 0)
                        return new() { Empty = kv.Key };

                    // Attempt to do the full decompress -> deserialise and check that the pixels
                    // are valid.
                    var piece = Extensions.DecompressDeserialize<MapPieceDB>(kv.Value);
                    if (piece.Pixels == null)
                        return new() { PixelsMissing = kv.Key };
                    else if (piece.Pixels.Length != MapTileSize)
                        return new() { Malformed = kv.Key };

                    return new() { Valid = kv };
                }
                catch { return new() { Corrupted = kv.Key }; }
            })
            .ForAll(res =>
            {
                switch (res)
                {
                    case { Valid: KeyValuePair<ulong, byte[]> kv }: validPieces.Add(kv); break;
                    case { Empty: ulong pos }: emptyPieces.Add(pos); break;
                    case { PixelsMissing: ulong pos }: pixelsMissingPieces.Add(pos); break;
                    case { Malformed: ulong pos }: malformedPieces.Add(pos); break;
                    case { Corrupted: ulong pos }: corruptedPieces.Add(pos); break;
                }
            });
        this._disposables.Remove(dcts);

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

        foreach (var chunk in validPieces.Chunk(MaxPiecesPerWrite))
        {
            this._work.Enqueue(new UploadedPieces(player, chunk.ToDictionary()));
        }
    }

    private void tickUploadedPieces(IServerPlayer player, CompressedMapPieces pieces)
    {
        var updatedPos = this._mapDb.SetMapPieces(pieces, player.PlayerUID);
        this.stats(player.PlayerUID).ReceivedPieces += pieces.Count;

        var changed = pieces.IntersectBy(updatedPos, kv => kv.Key).ToDictionary();
        if (changed.Count == 0) return;

        foreach (var target in this._api.Server.Players.Where(p =>
            p.ConnectionState == EnumClientState.Playing &&
            p.PlayerUID != player.PlayerUID))
        {
            this.deferSend(changed, target.PlayerUID);
        }
    }

    private void tickRequestSelection(IServerPlayer player, long? updatedAfter)
    {
        var positions = this._mapDb.ListMapPiecePositions(updatedAfter);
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
        this._logger.VerboseDebug(
            $"{LogPrefix} Sending {player.PlayerName} a selection of {positions.Count:N0} positions"
        );
    }

    private void tickPieceSelection(IServerPlayer player, HashSet<ulong> positions)
    {
        var pieces = this._mapDb.GetMapPieces(positions);
        this.deferSend(pieces, player.PlayerUID);
    }

    private void tickPieceRefreshSelection(IServerPlayer player, Dictionary<ulong, Hash> refreshPositions)
    {
        var pieces = this._mapDb.GetMapPieces(refreshPositions);
        this.deferSend(pieces, player.PlayerUID);
    }

    private void tickDeferredSend(CompressedMapPieces pieces, string playerUid)
    {
        var player = this._api.Server.Players
            .FirstOrDefault(p => p.PlayerUID == playerUid && p.ConnectionState == EnumClientState.Playing);
        if (player is null) return;

        this._mapPiecesChannel.Send(new() { Pieces = pieces }, player);
        this.stats(playerUid).SentPieces += pieces.Count;
    }

    private void deferSend(CompressedMapPieces pieces, string playerUid)
    {
        this._work.Enqueue(new DeferredSend(pieces, playerUid));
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

    private record struct RawUploadedPieces(IServerPlayer Player, CompressedMapPieces Pieces);
    private record struct UploadedPieces(IServerPlayer Player, CompressedMapPieces Pieces);
    private record struct RequestedSelection(IServerPlayer Player, long? UpdatedAfter);
    private record struct PieceSelection(IServerPlayer Player, HashSet<ulong> Positions);
    private record struct PieceRefreshSelection(IServerPlayer Player, Dictionary<ulong, Hash> Positions);
    private record struct DeferredSend(CompressedMapPieces Pieces, string PlayerUid);

    private class PlayerStatsTracker()
    {
        public long SentPieces { get; set; } = 0;
        public long ReceivedPieces { get; set; } = 0;
    }
}

