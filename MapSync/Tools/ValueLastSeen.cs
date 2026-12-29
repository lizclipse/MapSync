using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

using Vintagestory.API.Common;
using Vintagestory.API.Util;

namespace MapSync.Tools;

public class ValueLastSeen<T> : IDisposable where T : notnull
{
    private readonly CompositeDisposable _disposables = [];
    private readonly ConcurrentDictionary<T, long> _values = [];
    private readonly GameTimer _expiryCheck;
    private readonly int _expiry;

    public ValueLastSeen(ICoreAPI api, int expiryMs)
    {
        this._expiryCheck = new(api) { Interval = 5_000, Repeat = true };
        this._expiryCheck.Elapsed += this.onCheck;
        this._disposables.Add(this._expiryCheck);
        this._expiry = expiryMs;
    }

    public void Add(T item)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        this._values[item] = now;
        this._expiryCheck.Start();
    }

    public void AddAll(IEnumerable<T> items)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var item in items)
            this._values[item] = now;
        this._expiryCheck.Start();
    }

    public bool Contains(T item)
    {
        if (!this._values.TryGetValue(item, out var lastSeenMs)) return false;
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - lastSeenMs >= this._expiry)
        {
            this._values.Remove(item);
            this.tryStopCheck();
            return false;
        }

        return true;
    }

    public bool Remove(T item)
    {
        if (!this.Contains(item)) return false;
        this._values.Remove(item);
        return true;
    }

    private void onCheck(float dt)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        this._values.RemoveAll((item, lastSeenMs) => now - lastSeenMs >= this._expiry);
        this.tryStopCheck();
    }

    private void tryStopCheck()
    {
        if (this._values.IsEmpty) this._expiryCheck.Cancel();
    }

    public void Dispose() => this._disposables.Dispose();
}
