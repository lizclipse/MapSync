using HarmonyLib;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), nameof(WaypointMapLayer.OnLoaded))]
internal static class WaypointMapLayerOnLoadedPatch
{
    internal static bool Called { get; private set; }
    internal static event EventHandler<WaypointMapLayer, EventArgs>? MethodCalled;

    internal static void Postfix(WaypointMapLayer __instance)
    {
        MethodCalled?.Invoke(__instance, EventArgs.Empty);
        Called = true;
    }
}
