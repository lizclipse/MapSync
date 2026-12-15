using System;

using HarmonyLib;

using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(MapDB), nameof(MapDB.SetMapPieces))]
public static class MapDbSetMapPiecesPatch
{
    public static event Action<MapPieces>? MethodCalled;

    public static void Prefix(MapPieces pieces)
    {
        MethodCalled?.Invoke(pieces);
    }
}
