using System.Linq;

using HarmonyLib;

using MapSync.Data;

using Vintagestory.API.Common;

namespace MapSync;

public class MapSyncModSystem : ModSystem
{
    private string ModId => this.Mod.Info.ModID;
    private ILogger Logger => this.Mod.Logger;

    private Harmony? _harmony;

    public override void StartPre(ICoreAPI api)
    {
        if (Harmony.HasAnyPatches(this.ModId)) return;

        this._harmony = new(this.ModId);
        this._harmony.PatchAll();
        var patchedMethods = string.Join(
            ", ",
            this._harmony.GetPatchedMethods().Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
        );
        this.Logger.Debug($"Applied patches to {patchedMethods}");

    }

    public override void Start(ICoreAPI api)
    {
        api.Network.RegisterChannel(Constants.Channel)
            .RegisterMessageType<RequestSelectionMessage>()
            .RegisterChunkedMessageTypes<MapPiecesMessage>()
            .RegisterChunkedMessageTypes<PieceSelectionMessage>();
    }

    public override void Dispose()
    {
        this._harmony?.UnpatchAll();
        this._harmony = null;
    }
}
