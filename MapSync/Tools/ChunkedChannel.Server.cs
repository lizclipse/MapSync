namespace MapSync.Tools;

public class ServerChunkedChannel<T> : ChunkedChannel<T, IServerPlayer> where T : class
{
    public class MessageEventArgs : EventArgs
    {
        public required IServerPlayer SourcePlayer { get; init; }
        public required T Message { get; init; }
    }
    public event EventHandler<ServerChunkedChannel<T>, MessageEventArgs>? Message;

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

    public int CancelFor(string playerUid)
    {
        using var _ = this._lock.EnterScope();
        var originalCount = this._chunks.Count;
        var chunks = this._chunks.Where((chunk) => chunk.Metadata.PlayerUID != playerUid).ToArray();
        this._chunks.Clear();
        foreach (var chunk in chunks) this._chunks.Enqueue(chunk);
        return originalCount - this._chunks.Count;
    }

    protected override void sendPacket<TPacket>(TPacket packet, IServerPlayer toPlayer)
        => this._channel.SendPacket(packet, toPlayer);

    protected void onHeader(IServerPlayer fromPlayer, ChunkedMessageHeader<T> header)
        => this.onHeader(header, fromPlayer);
    protected void onChunk(IServerPlayer fromPlayer, ChunkedMessage<T> chunk)
        => this.onChunk(chunk, fromPlayer);

    protected override void onMessage(T msg, IServerPlayer? fromPlayer)
    {
        if (fromPlayer is not null) this.Message?.Invoke(this, new()
        {
            SourcePlayer = fromPlayer,
            Message = msg,
        });
    }

    protected override string LogPrefix => $"{nameof(ServerChunkedChannel<>)}<{typeof(T).Name}>";
}
