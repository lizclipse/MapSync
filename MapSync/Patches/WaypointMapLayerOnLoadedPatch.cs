using System;

using HarmonyLib;

using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), nameof(WaypointMapLayer.OnLoaded))]
internal static class WaypointMapLayerOnLoadedPatch
{
    internal static bool Called { get; private set; }
    internal static event Action? MethodCalled;

    internal static void Postfix()
    {
        MethodCalled?.Invoke();
        Called = true;
    }
}
