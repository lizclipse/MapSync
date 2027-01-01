using System.Collections;

namespace MapSync.Tools;

public static class Disposable
{
    public static IDisposable Create(Action action) => new DisposableAction(action);
    public static IDisposable Create(CancellationTokenSource cts) => new DisposableCancellationTokenSource(cts);

    private sealed class DisposableAction(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class DisposableCancellationTokenSource(CancellationTokenSource cts) : IDisposable
    {
        public void Dispose() => cts.Cancel();
    }
}

public class CompositeDisposable :
    IDisposable, IEnumerable<IDisposable>, IEnumerable, ICollection<IDisposable>
{
    private readonly Dictionary<IDisposable, Action[]> _disposables = [];

    public bool Disposed { get; private set; }
    public int Count => this._disposables.Count;
    public bool IsReadOnly => this.Disposed;

    public CompositeDisposable() { }

    public CompositeDisposable(IEnumerable<IDisposable> items)
        => this._disposables.AddRange(items
            .Select(i => KeyValuePair.Create<IDisposable, Action[]>(i, [])).ToDictionary()
        );

    public void Add(IDisposable item, params Action[] cleanups)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        this._disposables.Add(item, cleanups);
    }

    public void Add(IDisposable item)
        => this.Add(item, []);

    public IDisposable Add(Action cleanup)
    {
        var d = Disposable.Create(cleanup);
        this.Add(d);
        return d;
    }

    public IDisposable Add(CancellationTokenSource cts)
    {
        var d = Disposable.Create(cts);
        this.Add(d);
        return d;
    }

    public bool Remove(IDisposable item)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        return this._disposables.Remove(item);
    }

    public bool DisposeOf(IDisposable item)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        if (!this._disposables.TryGetValue(item, out var cleanups)) return false;
        this._disposables.Remove(item);
        var exceptions = runDispose(item, cleanups);
        forwardExceptions("Exception while disposing", exceptions);
        return true;
    }

    public void Clear()
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        this._disposables.Clear();
    }

    public bool Contains(IDisposable item)
        => this._disposables.ContainsKey(item);

    public void CopyTo(IDisposable[] array, int arrayIndex)
        => this._disposables.Keys.CopyTo(array, arrayIndex);

    public IEnumerator<IDisposable> GetEnumerator()
        => this._disposables.Keys.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator()
        => this.GetEnumerator();

    public void Dispose()
    {
        var exceptions = new List<Exception>();
        foreach (var (disposable, cleanups) in this._disposables)
            exceptions.AddRange(runDispose(disposable, cleanups));

        this._disposables.Clear();

        forwardExceptions("Some disposables encountered exceptions when disposing", exceptions);
    }

    private static IReadOnlyCollection<Exception> runDispose(IDisposable disposable, Action[] cleanups)
    {
        var exceptions = new List<Exception>();

        try { disposable.Dispose(); }
        catch (Exception ex) { exceptions.Add(ex); }

        foreach (var cleanup in cleanups)
        {
            try { cleanup(); }
            catch (Exception ex) { exceptions.Add(ex); }
        }

        return exceptions;
    }

    private static void forwardExceptions(string message, IReadOnlyCollection<Exception> exceptions)
    {
        if (exceptions.Count == 1) throw exceptions.First();
        else if (exceptions.Count > 1) throw new AggregateException(message, exceptions);
    }
}
