namespace MapSync.Tools;

public abstract class ChunkedChannel<TMessage, TMetadata> : IDisposable where TMessage : class
{
    private const int CheckIntervalMs = 10_000;
    private const int RatePeriodMs = 1_000;
    private const float TimeoutMs = 600_000;

    public bool Compression { get; set; }

    public long SendBytesLeft => this._chunks.Sum(c => c.Message.Data.Length);
    public long SentBytesTotal => this._rateSent.Total;
    public double SendRate => this._rateSent.Rate;

    public event EventHandler<ChunkedChannel<TMessage, TMetadata>, EventArgs>? SentData;
    public class SendBytesLeftChangedEventArgs : EventArgs
    {
        public required long BytesLeft { get; init; }
    }
    public event EventHandler<ChunkedChannel<TMessage, TMetadata>, SendBytesLeftChangedEventArgs>? SendBytesLeftChanged;
    public event EventHandler<ByteRateTracker, ByteRateTracker.UpdatedEventArgs>? SendRateChanged
    {
        add { this._rateSent.Updated += value; }
        remove { this._rateSent.Updated -= value; }
    }

    public long ReceiveUncompressedBytesLeft => this._messages.Values.Sum(m => m.Header?.RawSize ?? 0);
    public long ReceiveCompressedBytesLeft
        => this._messages.Values.Sum(m => m.Header?.TransmitSize ?? 0)
        - this._messages.Values.SelectMany(m => m.Chunks).Sum(c => c.Data.Length);
    public long ReceivedBytesTotal => this._rateReceived.Total;
    public double ReceiveRate => this._rateReceived.Rate;

    public event EventHandler<ChunkedChannel<TMessage, TMetadata>, EventArgs>? ReceivedData;
    public class ReceiveBytesLeftChangedEventArgs : EventArgs
    {
        public required long UncompressedBytesLeft { get; init; }
        public required long CompressedBytesLeft { get; init; }
    }
    public event EventHandler<ChunkedChannel<TMessage, TMetadata>, ReceiveBytesLeftChangedEventArgs>? ReceiveBytesLeftChanged;
    public event EventHandler<ByteRateTracker, ByteRateTracker.UpdatedEventArgs>? ReceiveRateChanged
    {
        add { this._rateReceived.Updated += value; }
        remove { this._rateReceived.Updated -= value; }
    }

    protected readonly ILogger _logger;
    protected readonly Lock _lock = new();
    protected readonly Queue<QueuedChunk> _chunks = new();

    private readonly CompositeDisposable _disposables = [];
    private readonly GameTimer _timer;
    private readonly ByteRateTracker _rateSent;
    private readonly ByteRateTracker _rateReceived;
    private readonly Dictionary<Guid, PartialMessage> _messages = [];

    protected ChunkedChannel(ICoreAPI api, ILogger logger)
    {
        this._logger = logger;

        this._timer = new(api) { Interval = CheckIntervalMs, Repeat = true };
        this._timer.Elapsed += this.onCheckElapsed;
        this._timer.Start();
        this._disposables.Add(this._timer);

        this._rateSent = new(api) { Period = RatePeriodMs };
        this._disposables.Add(this._rateSent);

        this._rateReceived = new(api) { Period = RatePeriodMs };
        this._disposables.Add(this._rateReceived);
    }

    protected void sendMessage(TMessage message, TMetadata metadata)
    {
        using var _ = this._lock.EnterScope();
        if (!ChunkedMessage.TryIntoChunks(
            message,
            out var header,
            out var chunks,
            out var error,
            out var dataSavingRate,
            this.Compression
        ))
        {
            this._logger.Error($"{this.LogPrefix} Failed to convert message into chunks: {error}");
            return;
        }

        var dbgRawSize = header.RawSize.ToSizeFormat();
        var dbgTransSize = header.TransmitSize.ToSizeFormat();
        var dbgDataSaveRate = Extensions.DateSavingRate(compressed: header.TransmitSize, uncompressed: header.RawSize);
        this._logger.VerboseDebug(
            $"{this.LogPrefix} Sending message of size {dbgRawSize}, transmission size: {dbgTransSize} (data saving of {dbgDataSaveRate:N2}), total pieces: {chunks.Length}"
        );

        this.sendPacket(header, metadata);
        foreach (var chunk in chunks) this._chunks.Enqueue(new(chunk, metadata));
        this.SentData?.Invoke(this, EventArgs.Empty);
        this.SendBytesLeftChanged?.Invoke(this, new() { BytesLeft = this.SendBytesLeft });
    }

    protected abstract void sendPacket<T>(T package, TMetadata metadata);

    public bool Tick()
    {
        using var _ = this._lock.EnterScope();
        if (!this._chunks.TryDequeue(out var item)) return false;
        (var chunk, var metadata) = item;
        this.sendPacket(chunk, metadata);
        this._rateSent.Transmitted(chunk.Data.Length);
        this.SentData?.Invoke(this, EventArgs.Empty);
        this.SendBytesLeftChanged?.Invoke(this, new() { BytesLeft = this.SendBytesLeft });
        return true;
    }

    protected void onHeader(ChunkedMessageHeader<TMessage> header, IServerPlayer? fromPlayer)
    {
        if (this._disposables.Disposed) return;
        using var _ = this._lock.EnterScope();
        var msg = this.getPartial(header.Id);
        msg.Header = header;
        msg.Player = fromPlayer;

        this.processPartial(msg);
    }

    protected void onChunk(ChunkedMessage<TMessage> chunk, IServerPlayer? fromPlayer)
    {
        if (this._disposables.Disposed) return;
        using var _ = this._lock.EnterScope();
        var msg = this.getPartial(chunk.Id);
        msg.Chunks.Add(chunk);
        msg.Player = fromPlayer;
        this._rateReceived.Transmitted(chunk.Data.Length);

        this.processPartial(msg);
    }

    private PartialMessage getPartial(Guid id)
    {
        var progress = this._messages.GetValueOrAdd(id, new(id));
        progress.MillisSinceActivity = 0;
        return progress;
    }

    private void processPartial(PartialMessage partialMsg)
    {
        this.ReceivedData?.Invoke(this, EventArgs.Empty);
        this.ReceiveBytesLeftChanged?.Invoke(this, new()
        {
            UncompressedBytesLeft = this.ReceiveUncompressedBytesLeft,
            CompressedBytesLeft = this.ReceiveCompressedBytesLeft
        });
        if (!partialMsg.Complete) return;
        this._messages.Remove(partialMsg.Id);
        if (!ChunkedMessage.TryFromChunks(
            partialMsg.Header,
            partialMsg.Chunks,
            out var fullMsg,
            out var error
        ))
        {
            this._logger.Error($"{this.LogPrefix} Failed to process chunked message: {error}");
            return;
        }

        this.onMessage(fullMsg, partialMsg.Player);
    }

    protected abstract void onMessage(TMessage msg, IServerPlayer? fromPlayer);

    private void onCheckElapsed(GameTimer sender, GameTimer.ElapsedEventArgs args)
    {
        using var _ = this._lock.EnterScope();
        var timedOut = new HashSet<Guid>();
        foreach (var (id, prog) in this._messages)
        {
            prog.MillisSinceActivity += this._timer.Interval + args.DeltaTime;
            if (prog.MillisSinceActivity >= TimeoutMs) timedOut.Add(id);
        }

        foreach (var id in timedOut)
        {
            this._messages.Remove(id);
            this._logger.Warning($"{this.LogPrefix} Message {id} timed-out");
        }
    }

    public void Dispose() => this._disposables.Dispose();

    private class PartialMessage(Guid id)
    {
        public Guid Id { get; } = id;
        public float MillisSinceActivity { get; set; } = 0;
        public IServerPlayer? Player { get; set; }
        public ChunkedMessageHeader<TMessage>? Header { get; set; }
        public List<ChunkedMessage<TMessage>> Chunks { get; } = [];

        [MemberNotNullWhen(true, nameof(Header))]
        public bool Complete => this.Header is not null && this.Chunks.Count == this.Header.Total;
    }

    protected abstract string LogPrefix { get; }

    protected record struct QueuedChunk(ChunkedMessage<TMessage> Message, TMetadata Metadata);
}
