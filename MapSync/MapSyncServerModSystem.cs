using System.IO;
using System.Linq;

using MapSync.Data;
using MapSync.Patches;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync;

public class MapSyncServerModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    private ILogger Logger => this.Mod.Logger;

    private ICoreServerAPI _api = null!;
    private ServerMessageHandler? _msgHandler;
    private ServerChunkedChannel<MapPiecesMessage>? _mapPiecesChannel;
    private ServerChunkedChannel<PieceSelectionMessage>? _pieceSelectionChannel;
    private ServerWaypointHandler? _waypointHandler;

    public override void StartServerSide(ICoreServerAPI api)
    {
        this._api = api;
        var channel = api.Network.GetChannel(Constants.Channel);
        this._mapPiecesChannel = new(api, this.Logger, channel) { Compression = true };
        this._pieceSelectionChannel = new(api, this.Logger, channel);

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
        this._api.Event.GameWorldSave += this._waypointHandler.OnSave;
        this._api.Event.PlayerReady += this._waypointHandler.OnPlayerJoined;
        WaypointMapLayerAddWaypointPatch.MethodCalled += this._waypointHandler.OnAdded;
        WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled += this._waypointHandler.OnModified;
        WaypointMapLayerOnCmdWayPointRemovePatch.MethodCalled += this._waypointHandler.OnRemoved;

        if (WaypointMapLayerOnLoadedPatch.Called) this._waypointHandler.OnLoaded();
        else WaypointMapLayerOnLoadedPatch.MethodCalled += this._waypointHandler.OnLoaded;
    }

    public override void Dispose()
    {
        if (this._waypointHandler is not null)
        {

            this._api.Event.GameWorldSave -= this._waypointHandler.OnSave;
            this._api.Event.PlayerReady -= this._waypointHandler.OnPlayerJoined;
            WaypointMapLayerAddWaypointPatch.MethodCalled -= this._waypointHandler.OnAdded;
            WaypointMapLayerOnCmdWayPointModifyPatch.MethodCalled -= this._waypointHandler.OnModified;
            WaypointMapLayerOnCmdWayPointRemovePatch.MethodCalled -= this._waypointHandler.OnRemoved;
            WaypointMapLayerOnLoadedPatch.MethodCalled -= this._waypointHandler.OnLoaded;
            this._waypointHandler = null;
        }
        this._mapPiecesChannel?.Dispose();
        this._mapPiecesChannel = null;
        this._pieceSelectionChannel?.Dispose();
        this._pieceSelectionChannel = null;
        this.Logger.Notification("Destroyed");
    }
}
