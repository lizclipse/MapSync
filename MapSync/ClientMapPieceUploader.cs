using System;
using System.Collections.Generic;
using System.Linq;

using MapSync.Data;

using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace MapSync;

public class ClientMapPieceUploader : IDisposable
{
    public event Action<HashSet<ulong>>? PiecesSent;

    private const int IntervalMs = 100;
    private const int MaxPiecesPerBatch = 10;

    private readonly ICoreClientAPI _api;
    private readonly IClientNetworkChannel _channel;
    private readonly ILogger _logger;
    private long _sentPieces = 0;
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
        this._sentPieces++;
        this.PiecesSent?.Invoke(pieces.Select(p => p.Key.ToChunkIndex()).ToHashSet());
    }

    public void Dispose()
    {
        this._api.Event.UnregisterGameTickListener(this._listenerId);
        this._logger.Debug($"{LogPrefix} Sent {this._sentPieces:N0} piece(s) to the server");
    }

    private static readonly string LogPrefix = $"[{nameof(ClientMapPieceUploader)}]";
}
