using System;
using System.Collections.Concurrent;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync.Tools;

public class ServerChunkedChannel<T> : ChunkedChannel<T> where T : class
{
    public bool Compression { get; set; }
    public event Action<IServerPlayer, T>? Message;

    private readonly IServerNetworkChannel _channel;
    private readonly ConcurrentQueue<(ChunkedMessage<T>, IServerPlayer)> _chunks = new();

    public ServerChunkedChannel(
        ICoreAPI api,
        ILogger logger,
        IServerNetworkChannel channel
    ) : base(api, logger)
    {
        this._channel = channel
            .SetMessageHandler<ChunkedMessageHeader<T>>(this.onHeader)
            .SetMessageHandler<ChunkedMessage<T>>(this.onChunk);
    }

    public void Send(T message, IServerPlayer toPlayer)
    {
        if (!ChunkedMessage.TryIntoChunks(message, out var header, out var chunks, out var error, this.Compression))
        {
            this._logger.Error($"{this.LogPrefix} Failed to convert message into chunks: {error}");
            return;
        }

        this._channel.SendPacket(header, toPlayer);
        foreach (var chunk in chunks) this._chunks.Enqueue((chunk, toPlayer));
    }

    public override bool Tick()
    {
        if (!this._chunks.TryDequeue(out var chunkPlayer)) return false;
        (var chunk, var toPlayer) = chunkPlayer;
        this._channel.SendPacket(chunk, toPlayer);
        return true;
    }

    protected void onHeader(IServerPlayer fromPlayer, ChunkedMessageHeader<T> header)
        => this.onHeader(header, fromPlayer);
    protected void onChunk(IServerPlayer fromPlayer, ChunkedMessage<T> chunk)
        => this.onChunk(chunk, fromPlayer);

    protected override void onMessage(T msg, IServerPlayer? fromPlayer)
    {
        if (fromPlayer is not null) this.Message?.Invoke(fromPlayer, msg);
    }

    protected override string LogPrefix => $"{nameof(ServerChunkedChannel<>)}<{typeof(T).Name}>";
}
