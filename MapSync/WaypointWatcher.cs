namespace MapSync;

public class WaypointWatcher : IDisposable
{
    private readonly CompositeDisposable _disposables = [];
    private readonly ICoreServerAPI _api;
    private readonly WaypointMapLayer _layer;
    private readonly ServerWaypointHandler _handler;

    private HashSet<string> _knownWps;

    public WaypointWatcher(ICoreServerAPI api, WaypointMapLayer layer, ILogger logger)
    {
        this._api = api;
        this._layer = layer;
        this._handler = new(api, layer, logger);

        this._api.Event.GameWorldSave += this._handler.OnSave;
        this._disposables.Add(() => this._api.Event.GameWorldSave -= this._handler.OnSave);

        this._api.Event.PlayerReady += this._handler.OnPlayerJoined;
        this._disposables.Add(() => this._api.Event.PlayerReady -= this._handler.OnPlayerJoined);

        WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled += this.onModified;
        this._disposables.Add(() => WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled -= this.onModified);

        WaypointMapLayerResendWaypointsPatch.PreMethodCalled += this.onBeforeResend;
        this._disposables.Add(() => WaypointMapLayerResendWaypointsPatch.PreMethodCalled -= this.onBeforeResend);

        WaypointMapLayerResendWaypointsPatch.MethodCalled += this.onResend;
        this._disposables.Add(() => WaypointMapLayerResendWaypointsPatch.MethodCalled -= this.onResend);

        if (WaypointMapLayerOnLoadedPatch.Called) this._handler.OnLoaded();
        else
        {
            WaypointMapLayerOnLoadedPatch.MethodCalled += this.onLoaded;
            this._disposables.Add(() => WaypointMapLayerOnLoadedPatch.MethodCalled -= this.onLoaded);
        }

        this._knownWps = layer.Waypoints.Select(w => w.Guid).ToHashSet();
    }

    // Just for sanity's sake we're double-checking that all the patch events are coming from the
    // instance that we expect

    private void onModified(
        WaypointMapLayer sender,
        WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalledEventArgs args
    )
    {
        if (sender != this._layer) return;
        this._handler.OnModified(args.Waypoint, args.SourcePlayer);
    }

    private void onLoaded(WaypointMapLayer sender, EventArgs args)
    {
        if (sender != this._layer) return;
        this._handler.OnLoaded();
    }

    private void onBeforeResend(
        WaypointMapLayer sender,
        WaypointMapLayerResendWaypointsPatch.MethodCalledEventArgs args
    )
    {
        if (sender != this._layer) return;
        // Make sure that all waypoints have a valid GUID.
        foreach (var wp in this._layer.Waypoints)
            wp.Guid ??= Guid.NewGuid().ToString();
    }

    private void onResend(
        WaypointMapLayer sender,
        WaypointMapLayerResendWaypointsPatch.MethodCalledEventArgs args
    )
    {
        if (sender != this._layer) return;
        var latestWps = this._layer.Waypoints
            .Select(w => KeyValuePair.Create(w.Guid, w))
            .ToDictionary();

        var addedWps = latestWps
            .ExceptBy(this._knownWps, w => w.Key)
            .Select(kv => kv.Value)
            .ToList();

        var removedWps = this._knownWps
            .Except(latestWps.Keys)
            .ToList();

        this._knownWps = latestWps.Keys.ToHashSet();

        foreach (var wp in addedWps) this._knownWps.AddRange(this._handler.OnAdded(wp, args.ToPlayer));
        foreach (var wpId in removedWps)
            this._knownWps.RemoveWhere(this._handler.OnRemoved(wpId, args.ToPlayer).ToHashSet().Contains);
    }

    public void Dispose() => this._disposables.Dispose();
}
