namespace MapSync.Tools;

public class ByteRateTracker : IDisposable
{
    public long Total { get; private set; }
    public int Period
    {
        get => this._avg.TimeConstant;
        set
        {
            this._avg.TimeConstant = value;
            this._timer.Interval = value;
        }
    }
    public double Rate => this._avg.Current;

    public class UpdatedEventArgs : EventArgs
    {
        public required double Rate { get; init; }
    }
    public event EventHandler<ByteRateTracker, UpdatedEventArgs>? Updated;

    private readonly CompositeDisposable _disposables = [];
    private readonly TimedExponentialMovingAverage _avg = new();
    private readonly GameTimer _timer;
    private long _acc = 0;

    public ByteRateTracker(ICoreAPI api)
    {
        this._timer = new(api) { Repeat = true };
        this._timer.Elapsed += this.onPeriod;
        this._timer.Start();
        this._disposables.Add(this._timer);
    }

    public void Transmitted(long bytes)
    {
        this._acc += bytes;
        this.Total += bytes;
    }

    private void onPeriod(GameTimer sender, GameTimer.ElapsedEventArgs args)
    {
        if (this._acc == 0) this._avg.Reset();
        else this._avg.Step(this._acc);
        this._acc = 0;
        this.Updated?.Invoke(this, new() { Rate = this.Rate });
    }

    public void Dispose() => this._disposables.Dispose();
}
