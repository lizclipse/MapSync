using System;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync.Tools;

public class ServerChunkedChannel<T> : ChunkedChannel<T, IServerPlayer> where T : class
{
    public event Action<IServerPlayer, T>? Message;

    private readonly IServerNetworkChannel _channel;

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
        => this.sendMessage(message, toPlayer);

    protected override void sendPacket<TPacket>(TPacket packet, IServerPlayer toPlayer)
        => this._channel.SendPacket(packet, toPlayer);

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
