using System.Text;

namespace MapSync;

public class ServerCommands(
    ICoreServerAPI api,
    ModLang lang,
    ConfigServer config,
    ServerCommands.IExecutor executor
)
{
    public interface IExecutor
    {
        int TotalWaypoints { get; }
        int TotalWaypointsPerPlayer { get; }
        bool TryCreateWaypointBackup(
            [NotNullWhen(true)] out string? finalPath,
            [NotNullWhen(false)] out string? error
        );

        long TotalBytesSent { get; }
        long TotalBytesReceived { get; }
        long BacklogBytes { get; }
        long? DbSize { get; }
        IEnumerable<ServerMessageHandler.PlayerStats> PlayerMessageStats { get; }
    }

    private readonly ICoreServerAPI _api = api;
    private readonly ModLang _lang = lang;
    private readonly ConfigServer _config = config;
    private readonly IExecutor _executor = executor;

    public void Register()
    {
        var l = this._lang;
        var parsers = this._api.ChatCommands.Parsers;
        this._api.ChatCommands.GetOrCreate("mapsync")
            .WithDescription(l.K("cmd__desc"))
            .RequiresPrivilege(Privilege.chat)

            .BeginSubCommand("waypoints")
                .WithDescription(l.K("cmd_waypoints__desc"))
                .RequiresPrivilege(Privilege.controlserver)

                .BeginSubCommand("status")
                    .WithDescription(l.K("cmd_waypoints_status__desc"))
                    .HandleWith(this.onWaypointsStatus)
                .EndSubCommand()

                .BeginSubCommand("enable")
                    .WithDescription(l.K("cmd_waypoints_enable__desc"))
                    .HandleWith(this.onWaypointsEnable)
                .EndSubCommand()

                .BeginSubCommand("disable")
                    .WithDescription(l.K("cmd_waypoints_disable__desc"))
                    .WithAdditionalInformation(l.K("cmd_waypoints_disable__info"))
                    .HandleWith(this.onWaypointsDisable)
                .EndSubCommand()

                .BeginSubCommand("backup")
                    .WithDescription(l.K("cmd_waypoints_backup__desc"))
                    .WithAdditionalInformation(l.K("cmd_waypoints_backup__info"))
                    .HandleWith(this.onWaypointsBackup)
                .EndSubCommand()
            .EndSubCommand()

            .BeginSubCommand("stats")
                .WithDescription(l.K("cmd_stats__desc"))
                .RequiresPrivilege(Privilege.controlserver)
                .HandleWith(this.onStats)
            .EndSubCommand()

            .Validate();
    }

    private TextCommandResult onWaypointsStatus(TextCommandCallingArgs args)
        => TextCommandResult.Success(this._config.WaypointSyncingEnabled
            ? this.l(args,
                "cmd_waypoints_status__enabled",
                this._executor.TotalWaypoints, this._executor.TotalWaypointsPerPlayer
            )
            : this.l(args, "cmd_waypoints_status__disabled"));

    private TextCommandResult onWaypointsEnable(TextCommandCallingArgs args)
    {
        if (this._config.WaypointSyncingEnabled)
            return TextCommandResult.Success(this.l(args, "cmd_waypoints_enable__already"));

        this._config.WaypointSyncingEnabled = true;
        return TextCommandResult.Success(this.l(args, "cmd_waypoints_enable__done"));
    }

    private TextCommandResult onWaypointsDisable(TextCommandCallingArgs args)
    {
        if (!this._config.WaypointSyncingEnabled)
            return TextCommandResult.Success(this.l(args, "cmd_waypoints_disable__already"));

        this._config.WaypointSyncingEnabled = false;
        return TextCommandResult.Success(this.l(args, "cmd_waypoints_disable__done"));
    }

    private TextCommandResult onWaypointsBackup(TextCommandCallingArgs args)
        => this._executor.TryCreateWaypointBackup(out var finalPath, out var error)
            ? TextCommandResult.Success(
                this.l(args, "cmd_waypoints_backup__created", finalPath)
            )
            : TextCommandResult.Error(
                this.l(args, "cmd_waypoints_backup__failed", error),
                "waypoints_backup__failed"
            );

    private TextCommandResult onStats(TextCommandCallingArgs args)
    {
        var txt = new StringBuilder(this.l(args,
            "cmd_stats__overview",
            this._executor.TotalBytesSent.ToSizeFormat(),
            this._executor.TotalBytesReceived.ToSizeFormat(),
            this._executor.BacklogBytes.ToSizeFormat()
        ));

        if (this._executor.DbSize is long dbSize)
        {
            txt.AppendLine();
            txt.Append(this.l(args, "cmd_stats__db_size", dbSize.ToSizeFormat()));
        }

        var playerMsgStats = this._executor.PlayerMessageStats;
        if (playerMsgStats.Any())
        {
            txt.AppendLine();
            foreach (var stats in playerMsgStats)
            {
                txt.AppendLine();
                txt.Append(this.l(args,
                    "cmd_stats__player",
                    stats.Player.LastKnownPlayername, stats.SentPieces, stats.ReceivedPieces
                ));
            }
        }

        return TextCommandResult.Success(txt.ToString());
    }

    private string l(TextCommandCallingArgs cmdArgs, string key, params object[] args)
        => this._lang.GetL(cmdArgs.GetLangCode(), key, args);
}
