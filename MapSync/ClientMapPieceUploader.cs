using System;
using System.Collections.Generic;
using System.Linq;

using MapSync.Data;

using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace MapSync;

public class ClientMapPieceUploader : IDisposable
{
    public event Action<int>? PiecesSent;

    private const int IntervalMs = 100;
    private const int MaxPiecesPerBatch = 20;

    private readonly ICoreClientAPI _api;
    private readonly IClientNetworkChannel _channel;
    private readonly ILogger _logger;
    private readonly long _listenerId;
    private readonly Queue<MapPieces> _batches = new();

    public ClientMapPieceUploader(
        ICoreClientAPI api,
        IClientNetworkChannel channel,
        ILogger logger
)
    {
        this._api = api;
        this._channel = channel;
        this._logger = logger;
        this._listenerId = api.Event.RegisterGameTickListener(this.onTick, IntervalMs);
    }

    public void Enqueue(MapPieces pieces)
    {
        foreach (var chunk in pieces.Chunk(MaxPiecesPerBatch))
        {
            this._batches.Enqueue(chunk.ToDictionary());
        }
    }

    private void onTick(float dt)
    {
        if (!this._batches.TryDequeue(out var pieces)) return;

        this._channel.SendPacket(new MapPiecesMessage { Pieces = pieces });
        this._logger.Debug("{0} Sent {1:N0} piece(s) to the server", LogPrefix, pieces.Count);
        this.PiecesSent?.Invoke(pieces.Count);
    }

    public void Dispose()
    {
        this._api.Event.UnregisterGameTickListener(this._listenerId);
    }

    private static readonly string LogPrefix = $"[{nameof(ClientMapPieceUploader)}]";
}
