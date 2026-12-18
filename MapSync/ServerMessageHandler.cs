using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace MapSync;

public class ServerMessageHandler(
    ICoreServerAPI api,
    IServerNetworkChannel channel,
    ServerMapDb mapDb,
    ILogger logger
) : IAsyncServerSystem
{
    public static readonly string Name = $"MapSync_{nameof(ServerMessageHandler)}";

    private const int IntervalMs = 100;
    private const int MaxPiecesPerSend = 20;
    private const int MaxPiecesPerSave = 100;
    private const int MinDistanceForUpdate = 50;
    private const int StatsIntervalMs = 600_000;

    private readonly ICoreServerAPI _api = api;
    private readonly IServerNetworkChannel _channel = channel;
    private readonly ServerMapDb _mapDb = mapDb;
    private readonly ILogger _logger = logger;
    private readonly ConcurrentQueue<object> _work = new();
    private readonly Dictionary<string, PlayerStats> _stats = [];

    public void OnMapPiecesMessage(IServerPlayer fromPlayer, MapPiecesMessage mapPiecesMsg)
    {
        foreach (var chunk in mapPiecesMsg.Pieces.Chunk(MaxPiecesPerSave))
        {
            this._work.Enqueue(new UploadedPieces(fromPlayer, chunk.ToDictionary()));
        }
    }

    public void OnRequestSelectionMessage(IServerPlayer fromPlayer, RequestSelectionMessage requestNewMsg)
    {
        this._work.Enqueue(new RequestedSelection(fromPlayer, requestNewMsg.UpdatedAfter));
    }

    public void OnPieceSelectionMessage(IServerPlayer fromPlayer, PieceSelectionMessage requestSelectedMsg)
    {
        if (requestSelectedMsg.Positions is not null)
        {
            foreach (var chunk in requestSelectedMsg.Positions.Chunk(MaxPiecesPerSend))
            {
                this._work.Enqueue(new PieceSelection(fromPlayer, new(chunk)));
            }
        }

        if (requestSelectedMsg.RefreshPositions is not null)
        {
            foreach (var chunk in requestSelectedMsg.RefreshPositions.Chunk(MaxPiecesPerSend))
            {
                this._work.Enqueue(new PieceRefreshSelection(fromPlayer, new(chunk)));
            }
        }
    }

    public int OffThreadInterval() => IntervalMs;

    public void OnSeparateThreadTick()
    {
        if (!this._work.TryDequeue(out var item)) return;

        switch (item)
        {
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
            case BatchedSend(var pieces, var playerUid):
                this.tickBatchedSend(pieces, playerUid);
                break;
        }
    }

    private void tickUploadedPieces(IServerPlayer player, MapPieces pieces)
    {
        var updatedPos = this._mapDb.SetMapPieces(pieces, player.PlayerUID);
        this.stats(player.PlayerUID).ReceivedPieces += pieces.Count;

        var changed = pieces.Select(kv => kv.Key.ToChunkIndex()).Intersect(updatedPos).ToHashSet();
        if (changed.Count == 0) return;

        foreach (var target in this._api.Server.Players.Where(p =>
            p.ConnectionState == EnumClientState.Playing &&
            p.PlayerUID != player.PlayerUID &&
            p.Entity.Pos.HorDistanceTo(player.Entity.Pos) > MinDistanceForUpdate))
        {
            this.queueSend(changed, target.PlayerUID);
        }
    }

    private void tickRequestSelection(IServerPlayer player, long? updatedAfter)
    {
        var positions = this._mapDb.ListMapPiecePositions(updatedAfter);
        if (positions.Count == 0)
        {
            this._logger.VerboseDebug(
                "{0} Requested selection from {1} was empty, skipping",
                LogPrefix, player.PlayerName
            );
            return;
        }

        this._channel.SendPacket(
            new PieceSelectionMessage { Positions = positions, Complete = updatedAfter is null },
            player
        );
        this._logger.VerboseDebug(
            "{0} Sending {1} a selection of {2:N0} positions",
            LogPrefix, player.PlayerName, positions.Count
        );
    }

    private void tickPieceSelection(IServerPlayer player, HashSet<ulong> positions)
    {
        var pieces = this._mapDb.GetMapPieces(positions);
        this._channel.SendPacket(new MapPiecesMessage { Pieces = pieces }, player);
    }

    private void tickPieceRefreshSelection(IServerPlayer player, Dictionary<ulong, byte[]> refreshPositions)
    {
        var pieces = this._mapDb.GetMapPieces(refreshPositions);
        this._channel.SendPacket(new MapPiecesMessage { Pieces = pieces }, player);
    }

    private void tickBatchedSend(HashSet<ulong> positions, string playerUid)
    {
        var player = this._api.Server.Players
            .FirstOrDefault(p => p.PlayerUID == playerUid && p.ConnectionState == EnumClientState.Playing);
        if (player is null) return;

        var pieces = this._mapDb.GetMapPieces(positions);
        this._channel.SendPacket(new MapPiecesMessage { Pieces = pieces }, player);
        this.stats(playerUid).SentPieces += pieces.Count;
    }

    private void queueSend(HashSet<ulong> positions, string playerUid)
    {
        foreach (var batch in positions.Chunk(MaxPiecesPerSend))
        {
            this._work.Enqueue(new BatchedSend(new(batch), playerUid));
        }
    }

    private PlayerStats stats(string playerUid)
    {
        if (this._stats.TryGetValue(playerUid, out var stats)) return stats;

        this._stats.Add(playerUid, stats = new());
        return stats;
    }

    public void ThreadDispose()
    {
        this._mapDb.Dispose();
        this._logger.Debug(
            "{0} Sent {1:N0} and received {2:N0} piece(s) from {3:N0} player(s)",
            LogPrefix,
            this._stats.Sum(s => s.Value.SentPieces),
            this._stats.Sum(s => s.Value.ReceivedPieces),
            this._stats.Count
        );
    }

    private static readonly string LogPrefix = $"[{nameof(ServerMessageHandler)}]";

    private record struct UploadedPieces(IServerPlayer Player, MapPieces Pieces);
    private record struct RequestedSelection(IServerPlayer Player, long? UpdatedAfter);
    private record struct PieceSelection(IServerPlayer Player, HashSet<ulong> Positions);
    private record struct PieceRefreshSelection(IServerPlayer Player, Dictionary<ulong, byte[]> Positions);
    private record struct BatchedSend(HashSet<ulong> Positions, string PlayerUid);

    private class PlayerStats()
    {
        public long SentPieces { get; set; } = 0;
        public long ReceivedPieces { get; set; } = 0;
    }
}

