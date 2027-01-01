namespace MapSync.Tools;

public class GameTimer(ICoreAPI api) : IDisposable
{
    public int Interval { get; set; }
    public bool Repeat { get; set; }
    public bool Running => this._listenerId.HasValue;

    public class ElapsedEventArgs : EventArgs
    {
        public required float DeltaTime { get; init; }
    }
    public EventHandler<GameTimer, ElapsedEventArgs>? Elapsed;

    private long? _listenerId;

    public void Start()
    {
        if (this._listenerId is not null) return;
        this._listenerId = api.Event.RegisterCallback(this.onCallback, this.Interval, permittedWhilePaused: true);
    }

    public void Cancel()
    {
        if (this._listenerId is null) return;
        api.Event.UnregisterCallback(this._listenerId.Value);
        this._listenerId = null;
    }

    public void Restart()
    {
        this.Cancel();
        this.Start();
    }

    private void onCallback(float dt)
    {
        this._listenerId = null;
        this.Elapsed?.Invoke(this, new() { DeltaTime = dt });
        if (this.Repeat) this.Start();
    }

    public void Dispose()
    {
        this.Cancel();
    }
}
