using Vintagestory.API.Config;

namespace MapSync.Tools;

public class ModLang(string modId)
{
    public string K(string key) => $"{modId}:{key}";
    public string Get(string key, params object[] args) => Lang.Get(this.K(key), args);
    public string GetL(string langcode, string key, params object[] args)
        => Lang.GetL(langcode, this.K(key), args);
}
