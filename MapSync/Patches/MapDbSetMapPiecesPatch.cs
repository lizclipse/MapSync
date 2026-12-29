using System;

using HarmonyLib;

using Vintagestory.GameContent;
using Vintagestory.ServerMods;

namespace MapSync.Patches;

[HarmonyPatch(typeof(MapDB), nameof(MapDB.SetMapPieces))]
internal static class MapDbSetMapPiecesPatch
{
    internal static event Action<MapPieces>? MethodCalled;

    internal static void Postfix(MapPieces pieces)
    {
        // Code outside may clear the dict, so we need a copy to throw at event handlers.
        MethodCalled?.Invoke(pieces.ShallowClone());
    }
}
