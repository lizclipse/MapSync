using System.Linq;

using HarmonyLib;

using MapSync.Data;
using MapSync.Tools;

using Vintagestory.API.Common;

namespace MapSync;

public class MapSyncModSystem : ModSystem
{
    private string ModId => this.Mod.Info.ModID;
    private ILogger Logger => this.Mod.Logger;

    private readonly CompositeDisposable _disposables = [];

    public override void StartPre(ICoreAPI api)
    {
        if (Harmony.HasAnyPatches(this.ModId)) return;

        var harmony = new Harmony(this.ModId);
        harmony.PatchAll();
        this._disposables.Add(() => harmony.UnpatchAll());

        var patchedMethods = string.Join(
            ", ",
            harmony.GetPatchedMethods().Select(m => $"{m.DeclaringType?.FullName}.{m.Name}")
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

    public override void Dispose() => this._disposables.Dispose();
}
