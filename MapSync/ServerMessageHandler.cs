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

    private const int Interval = 200;
    private const int MaxPiecesPerBatch = 10;
    private const int MinDistanceForUpdate = 50;

    private readonly ICoreServerAPI _api = api;
    private readonly IServerNetworkChannel _channel = channel;
    private readonly ServerMapDb _mapDb = mapDb;
    private readonly ILogger _logger = logger;
    private readonly ConcurrentQueue<object> _work = new();

    public void OnMapPiecesMessage(IServerPlayer fromPlayer, MapPiecesMessage mapPiecesMsg)
    {
        foreach (var chunk in mapPiecesMsg.Pieces.Chunk(MaxPiecesPerBatch))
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
        if (requestSelectedMsg.Positions is null) return;

        foreach (var chunk in requestSelectedMsg.Positions.Chunk(MaxPiecesPerBatch))
        {
            this._work.Enqueue(new PieceSelection(fromPlayer, new(chunk)));
        }
    }

    public int OffThreadInterval() => Interval;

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
            case BatchedSend(var pieces, var playerUid):
                this.tickBatchedSend(pieces, playerUid);
                break;
        }
    }

    private void tickUploadedPieces(IServerPlayer player, MapPieces pieces)
    {
        var updatedPos = this._mapDb.SetMapPieces(pieces, player.PlayerUID);

        var changed = pieces.IntersectBy(updatedPos, kv => kv.Key.ToChunkIndex()).ToDictionary();
        if (changed.Count == 0) return;

        var total = 0;
        foreach (var target in this._api.Server.Players.Where(p =>
            p.ConnectionState == EnumClientState.Playing &&
            p.PlayerUID != player.PlayerUID &&
            p.Entity.Pos.HorDistanceTo(player.Entity.Pos) > MinDistanceForUpdate))
        {
            this.queueSend(changed, target.PlayerUID);
            total++;
        }

        this._logger.VerboseDebug(
            "{0} {1:N0} piece(s) changed from {2}, queued send batches for {3} client(s)",
            LogPrefix, changed.Count, player.PlayerName, total
        );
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
        this.queueSend(pieces, player.PlayerUID);
    }

    private void tickBatchedSend(MapPieces pieces, string playerUid)
    {
        var player = this._api.Server.Players
            .FirstOrDefault(p => p.PlayerUID == playerUid && p.ConnectionState == EnumClientState.Playing);
        if (player is null) return;

        var msg = new MapPiecesMessage { Pieces = pieces };
        var data = SerializerUtil.Serialize(msg);
        this._channel.SendPacket(msg, data, player);

        this._logger.VerboseDebug(
            "{0} Sent {1:N0} piece(s) to {2} ({3:N} bytes)",
            LogPrefix, pieces.Count, player.PlayerName, data.Length
        );
    }

    private void queueSend(MapPieces pieces, string playerUid)
    {
        this._work.Enqueue(new BatchedSend(pieces, playerUid));
    }

    public void ThreadDispose()
    {
        this._mapDb.Dispose();
        this._logger.Debug("{0} Shutting down", LogPrefix);
    }

    private static readonly string LogPrefix = $"[{nameof(ServerMessageHandler)}]";

    private record struct UploadedPieces(IServerPlayer Player, MapPieces Pieces);
    private record struct RequestedSelection(IServerPlayer Player, long? UpdatedAfter);
    private record struct PieceSelection(IServerPlayer Player, HashSet<ulong> Positions);
    private record struct BatchedSend(MapPieces Pieces, string PlayerUid);
}

