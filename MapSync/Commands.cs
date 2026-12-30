namespace MapSync;

public abstract class Commands
{
    protected abstract ModLang Lang { get; }

    public abstract void Register();

    protected string l(TextCommandCallingArgs cmdArgs, string key, params object[] args)
        => this.Lang.GetL(cmdArgs.GetLangCode(), key, args);
}
