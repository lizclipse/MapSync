namespace MapSync.Tools;

public class ClientChunkedChannel<T> : ChunkedChannel<T, object?> where T : class
{
    public class MessageEventArgs : EventArgs
    {
        public required T Message { get; init; }
    }
    public event EventHandler<ClientChunkedChannel<T>, MessageEventArgs>? Message;

    private readonly IClientNetworkChannel _channel;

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
        => this.sendMessage(message, null);

    protected override void sendPacket<TPacket>(TPacket packet, object? _)
        => this._channel.SendPacket(packet);

    protected void onHeader(ChunkedMessageHeader<T> header)
        => this.onHeader(header, null);
    protected void onChunk(ChunkedMessage<T> chunk)
        => this.onChunk(chunk, null);

    protected override void onMessage(T msg, IServerPlayer? fromPlayer)
    {
        this.Message?.Invoke(this, new() { Message = msg });
    }

    protected override string LogPrefix => $"{nameof(ClientChunkedChannel<>)}<{typeof(T).Name}>";
}
