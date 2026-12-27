using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync.Tools;

public abstract class ChunkedChannel<TMessage, TMetadata> : IDisposable where TMessage : class
{
    public bool Compression { get; set; }
    public double AverageSendRate { get; private set; }
    public double AverageReceiveRate { get; private set; }
    public event Action? ReceivedData;
    public event Action<double, double>? AverageRatesChanged;

    protected readonly ILogger _logger;
    protected readonly Lock _lock = new();
    protected readonly Queue<(ChunkedMessage<TMessage>, TMetadata)> _chunks = new();

    private readonly CompositeDisposable _disposables = [];
    private readonly GameTimer _timer;
    private readonly TimedExponentialMovingAverage _avgReceived = new() { TimeConstant = CheckIntervalMs };
    private int _bytesReceived = 0;
    private readonly TimedExponentialMovingAverage _avgSent = new() { TimeConstant = CheckIntervalMs };
    private int _bytesSent = 0;
    private readonly Dictionary<Guid, PartialMessage> _messages = [];

    protected ChunkedChannel(ICoreAPI api, ILogger logger)
    {
        this._timer = new(api) { Interval = CheckIntervalMs, Repeat = true };
        this._timer.Elapsed += this.onCheckElapsed;
        this._timer.Start();
        this._disposables.Add(this._timer);
        this._logger = logger;
    }

    protected void sendMessage(TMessage message, TMetadata metadata)
    {
        using var _ = this._lock.EnterScope();
        if (!ChunkedMessage.TryIntoChunks(
            message,
            out var header,
            out var chunks,
            out var error,
            this.Compression
        ))
        {
            this._logger.Error($"{this.LogPrefix} Failed to convert message into chunks: {error}");
            return;
        }

        this.sendPacket(header, metadata);
        foreach (var chunk in chunks) this._chunks.Enqueue((chunk, metadata));
    }

    protected abstract void sendPacket<T>(T package, TMetadata metadata);

    public bool Tick()
    {
        using var _ = this._lock.EnterScope();
        if (!this._chunks.TryDequeue(out var item)) return false;
        (var chunk, var metadata) = item;
        this.sendPacket(chunk, metadata);
        this._bytesSent += chunk.Data.Length;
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
        this._bytesReceived += chunk.Data.Length;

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
        this.ReceivedData?.Invoke();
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

    private void onCheckElapsed(float dt)
    {
        using var _ = this._lock.EnterScope();
        var timedOut = new HashSet<Guid>();
        foreach (var (id, prog) in this._messages)
        {
            prog.MillisSinceActivity += dt;
            if (prog.MillisSinceActivity >= TimeoutMs) timedOut.Add(id);
        }

        foreach (var id in timedOut)
        {
            this._messages.Remove(id);
            this._logger.Warning($"{this.LogPrefix} Message {id} timed-out");
        }

        this.AverageSendRate = this._avgSent.Step(this._bytesSent);
        this._bytesSent = 0;
        this.AverageReceiveRate = this._avgReceived.Step(this._bytesReceived);
        this._bytesReceived = 0;
        this.AverageRatesChanged?.Invoke(this.AverageSendRate, this.AverageReceiveRate);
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

    private const int CheckIntervalMs = 5_000;
    private const float TimeoutMs = 600_000;
}
