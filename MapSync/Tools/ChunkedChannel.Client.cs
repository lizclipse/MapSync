using System;
using System.Collections.Concurrent;

using MapSync.Data;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync.Tools;

public class ClientChunkedChannel<T> : ChunkedChannel<T> where T : class
{
    public bool Compression { get; set; }
    public event Action<T>? Message;

    private readonly IClientNetworkChannel _channel;
    private readonly ConcurrentQueue<ChunkedMessage<T>> _chunks = new();

    public ClientChunkedChannel(
        ICoreAPI api,
        ILogger logger,
        IClientNetworkChannel channel
    ) : base(api, logger)
    {
        this._channel = channel
            .SetMessageHandler<ChunkedMessageHeader<T>>(this.onHeader)
            .SetMessageHandler<ChunkedMessage<T>>(this.onChunk);
    }

    public void Send(T message)
    {
        if (!ChunkedMessage.TryIntoChunks(message, out var header, out var chunks, out var error, this.Compression))
        {
            this._logger.Error($"{this.LogPrefix} Failed to convert message into chunks: {error}");
            return;
        }

        this._channel.SendPacket(header);
        foreach (var chunk in chunks) this._chunks.Enqueue(chunk);
    }

    public override bool Tick()
    {
        if (!this._chunks.TryDequeue(out var chunk)) return false;
        this._channel.SendPacket(chunk);
        return true;
    }

    protected void onHeader(ChunkedMessageHeader<T> header)
        => this.onHeader(header, null);
    protected void onChunk(ChunkedMessage<T> chunk)
        => this.onChunk(chunk, null);

    protected override void onMessage(T msg, IServerPlayer? fromPlayer)
    {
        this.Message?.Invoke(msg);
    }

    protected override string LogPrefix => $"{nameof(ClientChunkedChannel<>)}<{typeof(T).Name}>";
}
