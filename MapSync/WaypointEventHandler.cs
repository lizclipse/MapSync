using System;
using System.Collections.Generic;
using System.Linq;

using MapSync.Patches;
using MapSync.Tools;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MapSync;

public class WaypointEventHandler : IDisposable
{
    private readonly CompositeDisposable _disposables = [];
    private readonly ICoreServerAPI _api;
    private readonly WaypointMapLayer _layer;
    private readonly ServerWaypointHandler _handler;

    private HashSet<string> _knownWps;

    public WaypointEventHandler(ICoreServerAPI api, WaypointMapLayer layer, ILogger logger)
    {
        this._api = api;
        this._layer = layer;
        this._handler = new(api, layer, logger);

        this._api.Event.GameWorldSave += this._handler.OnSave;
        this._disposables.Add(() => this._api.Event.GameWorldSave -= this._handler.OnSave);

        this._api.Event.PlayerReady += this._handler.OnPlayerJoined;
        this._disposables.Add(() => this._api.Event.PlayerReady -= this._handler.OnPlayerJoined);

        WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled += this._handler.OnModified;
        this._disposables.Add(() => WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled -= this._handler.OnModified);

        WaypointMapLayerResendWaypointsPatch.PreMethodCalled += this.onBeforeResend;
        this._disposables.Add(() => WaypointMapLayerResendWaypointsPatch.PreMethodCalled -= this.onBeforeResend);

        WaypointMapLayerResendWaypointsPatch.MethodCalled += this.onResend;
        this._disposables.Add(() => WaypointMapLayerResendWaypointsPatch.MethodCalled -= this.onResend);

        if (WaypointMapLayerOnLoadedPatch.Called) this._handler.OnLoaded();
        else
        {
            WaypointMapLayerOnLoadedPatch.MethodCalled += this._handler.OnLoaded;
            this._disposables.Add(() => WaypointMapLayerOnLoadedPatch.MethodCalled -= this._handler.OnLoaded);
        }

        this._knownWps = layer.Waypoints.Select(w => w.Guid).ToHashSet();
    }

    private void onBeforeResend(IServerPlayer player)
    {
        // Make sure that all waypoints have a valid GUID.
        foreach (var wp in this._layer.Waypoints)
            wp.Guid ??= Guid.NewGuid().ToString();
    }

    private void onResend(IServerPlayer player)
    {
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

        foreach (var wp in addedWps) this._knownWps.AddRange(this._handler.OnAdded(wp, player));
        foreach (var wpId in removedWps)
            this._knownWps.RemoveWhere(this._handler.OnRemoved(wpId, player).ToHashSet().Contains);
    }

    public void Dispose() => this._disposables.Dispose();
}
