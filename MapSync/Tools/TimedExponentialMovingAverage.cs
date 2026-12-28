using System;

namespace MapSync.Tools;

// Derived from https://en.wikipedia.org/wiki/Exponential_smoothing#Time_constant
public class TimedExponentialMovingAverage
{
    public int TimeConstant { get; set; } = 1_000;
    public double Current => this._lastReading?.Smoothed ?? 0;

    private Reading? _lastReading;

    public double Step(double value)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!this._lastReading.HasValue)
        {
            this._lastReading = new(value, now);
            return this.Current;
        }

        var (previousSmoothed, previousNow) = this._lastReading.Value;
        var smoothingFactor = 1 - Math.Exp(-((now - previousNow) / (double)this.TimeConstant));
        var smoothed = smoothingFactor * value + (1 - smoothingFactor) * previousSmoothed;

        this._lastReading = new(smoothed, now);
        return this.Current;
    }

    public void Reset() => this._lastReading = null;

    private record struct Reading(double Smoothed, long TimestampMs);
}
