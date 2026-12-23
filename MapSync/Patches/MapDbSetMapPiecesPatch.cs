using System;

using HarmonyLib;

using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(MapDB), nameof(MapDB.SetMapPieces))]
internal static class MapDbSetMapPiecesPatch
{
    internal static event Action<MapPieces>? MethodCalled;

    internal static void Postfix(MapPieces pieces)
    {
        MethodCalled?.Invoke(pieces);
    }
}
