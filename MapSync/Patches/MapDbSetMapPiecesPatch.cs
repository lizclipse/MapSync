using HarmonyLib;

using Vintagestory.ServerMods;

namespace MapSync.Patches;

[HarmonyPatch(typeof(MapDB), nameof(MapDB.SetMapPieces))]
internal static class MapDbSetMapPiecesPatch
{
    internal class MethodCalledEventArgs : EventArgs
    {
        public required MapPieces Pieces { get; set; }
    }
    internal static event EventHandler<MapDB, MethodCalledEventArgs>? MethodCalled;

    internal static void Postfix(MapDB __instance, MapPieces pieces)
    {
        // Code outside may clear the dict, so we need a copy to throw at event handlers.
        MethodCalled?.Invoke(__instance, new() { Pieces = pieces.ShallowClone() });
    }
}
