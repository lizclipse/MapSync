using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync;

public abstract class ChunkedChannel<T> : IDisposable where T : class
{
    public event Action? ReceivedData;

    protected readonly ILogger _logger;

    private readonly GameTimer _timer;
    private readonly Dictionary<Guid, PartialMessage> _messages = [];
    private bool _disposed = false;

    protected ChunkedChannel(ICoreAPI api, ILogger logger)
    {
        this._timer = new(api) { Interval = TimeoutIntervalMs, Repeat = true };
        this._timer.Elapsed += this.onTimeoutElapsed;
        this._logger = logger;
    }

    public abstract bool Tick();

    protected void onHeader(ChunkedMessageHeader<T> header, IServerPlayer? fromPlayer)
    {
        if (this._disposed) return;
        var msg = this.getPartial(header.Id);
        msg.Header = header;
        msg.Player = fromPlayer;

        this.ReceivedData?.Invoke();
        this.handleIfCompleted(msg);
    }

    protected void onChunk(ChunkedMessage<T> chunk, IServerPlayer? fromPlayer)
    {
        if (this._disposed) return;
        var msg = this.getPartial(chunk.Id);
        msg.Chunks.Add(chunk);
        msg.Player = fromPlayer;

        this.ReceivedData?.Invoke();
        this.handleIfCompleted(msg);
    }

    private PartialMessage getPartial(Guid id)
    {
        if (this._messages.TryGetValue(id, out var progress))
        {
            progress.MillisSinceActivity = 0;
            return progress;
        }
        progress = new(id);
        this._messages.Add(id, progress);
        return progress;
    }

    private void handleIfCompleted(PartialMessage partialMsg)
    {
        if (!partialMsg.Complete) return;
        this._messages.Remove(partialMsg.Id);
        if (!ChunkedMessageExtensions.TryFromChunks(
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

    protected abstract void onMessage(T msg, IServerPlayer? fromPlayer);

    private void onTimeoutElapsed(float dt)
    {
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
    }

    public void Dispose()
    {
        if (this._disposed) return;
        this._timer.Dispose();
        this._disposed = true;
    }

    private class PartialMessage(Guid id)
    {
        public Guid Id { get; } = id;
        public float MillisSinceActivity { get; set; } = 0;
        public IServerPlayer? Player { get; set; }
        public ChunkedMessageHeader<T>? Header { get; set; }
        public List<ChunkedMessage<T>> Chunks { get; } = [];

        [MemberNotNullWhen(true, nameof(Header))]
        public bool Complete => this.Header is not null && this.Chunks.Count == this.Header.Total;
    }

    protected abstract string LogPrefix { get; }

    private const int TimeoutIntervalMs = 1_000;
    private const float TimeoutMs = 600_000;
}
