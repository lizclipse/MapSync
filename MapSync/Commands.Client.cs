using System.Text;

namespace MapSync;

public class ClientCommands(
    ICoreClientAPI api,
    ModLang lang,
    ClientCommands.IExecutor executor
) : Commands
{
    public interface IExecutor
    {
        long TotalBytesSent { get; }
        long TotalBytesReceived { get; }
        long BacklogBytes { get; }
        long? DbSize { get; }
    }

    protected override ModLang Lang => lang;

    private readonly ICoreClientAPI _api = api;
    private readonly IExecutor _executor = executor;

    public override void Register()
    {
        var l = this.Lang;
        this._api.ChatCommands.GetOrCreate(Constants.Command)
            .WithDescription(l.K("clcmd__desc"))
            .RequiresPrivilege(Privilege.chat)

            .BeginSubCommand("stats")
                .WithDescription(l.K("clcmd_stats__desc"))
                .HandleWith(this.onStats)
            .EndSubCommand()

            .Validate();
    }

    private TextCommandResult onStats(TextCommandCallingArgs args)
    {
        var txt = new StringBuilder(this.l(args,
            "clcmd_stats__overview",
            this._executor.TotalBytesSent.ToSizeFormat(),
            this._executor.TotalBytesReceived.ToSizeFormat(),
            this._executor.BacklogBytes.ToSizeFormat()
        ));

        if (this._executor.DbSize is long dbSize)
        {
            txt.AppendLine();
            txt.Append(this.l(args, "clcmd_stats__db_size", dbSize.ToSizeFormat()));
        }

        return TextCommandResult.Success(txt.ToString());
    }
}
