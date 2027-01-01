namespace MapSync;

public class MapSyncServerModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    private ILogger Logger => this.Mod.Logger;

    private readonly CompositeDisposable _disposables = [];
    private ICoreServerAPI _api = null!;
    private ServerConfig _config = new();
    private ServerMessageHandler? _msgHandler;
    private ServerChunkedChannel<MapPiecesMessage>? _mapPiecesChannel;
    private ServerChunkedChannel<PieceSelectionMessage>? _pieceSelectionChannel;
    private WaypointWatcher? _waypointWatcher;
    private ServerCommands? _commands;

    public override void StartServerSide(ICoreServerAPI api)
    {
        this._api = api;
        if (api.TryLoadModConfig<ServerConfig>(Constants.ConfigServer, out var config, out var configError))
            this._config = config;
        else if (configError is not null)
            this.Logger.Warning($"Failed to load config: {configError}");
        else
            this._api.StoreModConfig(this._config, Constants.ConfigServer);

        this._config.PropertyChanged += this.onConfigChanged;

        var channel = api.Network.GetChannel(Constants.Channel);
        // Map piece compression is mostly handled client-side at the per-piece level, so
        // doing compression here would be more overhead than saving
        this._mapPiecesChannel = new(api, this.Logger, channel);
        this._disposables.Add(this._mapPiecesChannel, () => this._mapPiecesChannel = null);
        this._pieceSelectionChannel = new(api, this.Logger, channel) { Compression = true };
        this._disposables.Add(this._pieceSelectionChannel, () => this._pieceSelectionChannel = null);

        // This is disposed by the handler thread.
        var mapDb = new ServerMapDb(this.Logger);
        var mapDbPath = api.GetOrCreateModDataPath().AppendPath("map.db");
        string? dbOpenError = null;
        var mapDbOpened = mapDb.OpenOrCreate(
            mapDbPath, ref dbOpenError,
            requireWriteAccess: true, corruptionProtection: true, doIntegrityCheck: false
        );

        // If the map cant be opened, then we cant actually save anything, so it's best to just bail ig
        if (!mapDbOpened)
        {
            this.Logger.Error($"Failed to open DB: {dbOpenError}");
            return;
        }

        this._msgHandler = new(api, this._mapPiecesChannel, this._pieceSelectionChannel, mapDb, this.Logger);
        api.Server.AddServerThread(ServerMessageHandler.Name, this._msgHandler);

        channel.SetMessageHandler<RequestSelectionMessage>(this._msgHandler.OnRequestSelectionMessage);
        this._mapPiecesChannel.Message
            += (sender, args) => this._msgHandler.OnMapPiecesMessage(args.SourcePlayer, args.Message);
        this._pieceSelectionChannel.Message
            += (sender, args) => this._msgHandler.OnPieceSelectionMessage(args.SourcePlayer, args.Message);

        api.Event.PlayerDisconnect += this._msgHandler.OnPlayerDisconnect;
        this._disposables.Add(() => api.Event.PlayerDisconnect -= this._msgHandler.OnPlayerDisconnect);

        if (this._config.WaypointSyncingEnabled)
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, this.startWaypointSync);
        else this.Logger.Notification("Waypoint syncing disabled");

        this._commands = new(api, new(this.Mod.Info.ModID), this._config, new CommandExecutor(
            api, this.Logger, this._msgHandler, this._mapPiecesChannel, mapDbPath
        ));
        this._commands.Register();

        this.Logger.Notification($"Started with map DB path {Path.GetRelativePath(api.DataBasePath, mapDbPath)}");
    }

    private void onConfigChanged(ServerConfig sender, ServerConfig.PropertyChangedEventArgs args)
    {
        this._api.StoreModConfig(this._config, Constants.ConfigServer);

        switch (args.PropertyName)
        {
            case nameof(ServerConfig.WaypointSyncingEnabled):
                if (this._config.WaypointSyncingEnabled) this.startWaypointSync();
                else this.stopWaypointSync();
                break;
        }
    }

    private void startWaypointSync()
    {
        if (this._waypointWatcher is not null) return;
        var waypointLayer = this._api.GetWaypointMapLayer();
        if (waypointLayer is null)
        {
            this.Logger.Error("Failed to get waypoint map layer");
            return;
        }

        this._waypointWatcher = new(this._api, waypointLayer, this.Logger);
        this._disposables.Add(this._waypointWatcher, () => this._waypointWatcher = null);
        this.Logger.Notification("Waypoint syncing started");
    }

    private void stopWaypointSync()
    {
        if (this._waypointWatcher is null) return;
        this._disposables.DisposeOf(this._waypointWatcher);
        this.Logger.Notification("Waypoint syncing stopped");
    }

    public override void Dispose()
    {
        this._disposables.Dispose();
        this.Logger.Notification("Destroyed");
    }

    private sealed class CommandExecutor(
        ICoreServerAPI api,
        ILogger logger,
        ServerMessageHandler messageHandler,
        ServerChunkedChannel<MapPiecesMessage> mapPiecesChannel,
        string mapDbPath
    ) : ServerCommands.IExecutor
    {
        public int TotalWaypoints => api.GetWaypointMapLayer()?.Waypoints.Count ?? 0;
        public int TotalWaypointsPerPlayer
        {
            get
            {
                var totalPlayers = api
                    .GetWaypointMapLayer()
                    ?.Waypoints
                    .Select(w => w.OwningPlayerUid)
                    .ToHashSet()
                    .Count ?? 0;
                return totalPlayers == 0 ? 0 : this.TotalWaypoints / totalPlayers;
            }
        }

        public bool TryCreateWaypointBackup(
            [NotNullWhen(true)] out string? finalPath,
            [NotNullWhen(false)] out string? error
        )
        {
            var layer = api.GetWaypointMapLayer();
            if (layer is null)
            {
                finalPath = null;
                error = "Failed to get waypoint map layer";
                return false;
            }

            return new ServerWaypointHandler(api, layer, logger)
                .TryCreateManualBackup(out finalPath, out error);
        }

        public long TotalBytesSent => mapPiecesChannel.SentBytesTotal;
        public long TotalBytesReceived => mapPiecesChannel.ReceivedBytesTotal;
        public long BacklogBytes => mapPiecesChannel.SendBytesLeft;
        public IEnumerable<ServerMessageHandler.PlayerStats> PlayerMessageStats => messageHandler.Stats;

        public long? DbSize
        {
            get
            {
                try
                {
                    return new FileInfo(mapDbPath).Length;
                }
                catch (Exception ex)
                {
                    logger.Warning($"Unable to get db info: {ex}");
                    return null;
                }
            }
        }
    }
}
