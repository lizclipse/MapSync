using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using MapSync.Data;
using MapSync.Patches;
using MapSync.Tools;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MapSync;

public class MapSyncServerModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    private ILogger Logger => this.Mod.Logger;

    private readonly CompositeDisposable _disposables = [];
    private ICoreServerAPI _api = null!;
    private ServerMessageHandler? _msgHandler;
    private ServerChunkedChannel<MapPiecesMessage>? _mapPiecesChannel;
    private ServerChunkedChannel<PieceSelectionMessage>? _pieceSelectionChannel;
    private WaypointEventHandler? _waypointHandler;

    public override void StartServerSide(ICoreServerAPI api)
    {
        this._api = api;
        var channel = api.Network.GetChannel(Constants.Channel);
        this._mapPiecesChannel = new(api, this.Logger, channel) { Compression = true };
        this._disposables.Add(this._mapPiecesChannel, () => this._mapPiecesChannel = null);
        this._pieceSelectionChannel = new(api, this.Logger, channel) { Compression = true };
        this._disposables.Add(this._pieceSelectionChannel, () => this._pieceSelectionChannel = null);

        // This is disposed by the handler thread.
        var mapDb = new ServerMapDb(this.Logger);
        var mapDbPath = Path.Join(api.GetOrCreateModDataPath(), "map.db");
        string? error = null;
        var mapDbOpened = mapDb.OpenOrCreate(
            mapDbPath, ref error,
            requireWriteAccess: true, corruptionProtection: true, doIntegrityCheck: false
        );

        // If the map cant be opened, then we cant actually save anything, so it's best to just bail ig
        if (!mapDbOpened)
        {
            this.Logger.Error($"Failed to open DB: {error}");
            return;
        }

        this._msgHandler = new(api, this._mapPiecesChannel, this._pieceSelectionChannel, mapDb, this.Logger);
        api.Server.AddServerThread(ServerMessageHandler.Name, this._msgHandler);

        channel.SetMessageHandler<RequestSelectionMessage>(this._msgHandler.OnRequestSelectionMessage);
        this._mapPiecesChannel.Message += this._msgHandler.OnMapPiecesMessage;
        this._pieceSelectionChannel.Message += this._msgHandler.OnPieceSelectionMessage;
        api.Event.PlayerDisconnect += this._msgHandler.OnPlayerDisconnect;
        this._disposables.Add(() => api.Event.PlayerDisconnect -= this._msgHandler.OnPlayerDisconnect);

        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, this.onRunning);

        this.Logger.Notification($"Started with map DB path {Path.GetRelativePath(api.DataBasePath, mapDbPath)}");
    }

    private void onRunning()
    {
        var worldMapManager = this._api.ModLoader.GetModSystem<WorldMapManager>();
        var waypointLayer = worldMapManager?.MapLayers.OfType<WaypointMapLayer>().FirstOrDefault();
        if (waypointLayer is null)
        {
            this.Logger.Error("Failed to get waypoint map layer");
            return;
        }

        this._waypointHandler = new(this._api, waypointLayer, this.Logger);
        this._disposables.Add(this._waypointHandler, () => this._waypointHandler = null);
    }

    public override void Dispose()
    {
        this._disposables.Dispose();
        this.Logger.Notification("Destroyed");
    }

    private class WaypointEventHandler : IDisposable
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
}
