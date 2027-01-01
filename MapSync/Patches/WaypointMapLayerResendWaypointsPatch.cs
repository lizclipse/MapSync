using HarmonyLib;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), "ResendWaypoints")]
internal static class WaypointMapLayerResendWaypointsPatch
{
    internal class MethodCalledArgs : EventArgs
    {
        public required IServerPlayer ToPlayer { get; init; }
    }
    internal static event EventHandler<WaypointMapLayer, MethodCalledArgs>? PreMethodCalled;
    internal static event EventHandler<WaypointMapLayer, MethodCalledArgs>? MethodCalled;

    internal static void Prefix(WaypointMapLayer __instance, IServerPlayer toPlayer)
    {
        PreMethodCalled?.Invoke(__instance, new() { ToPlayer = toPlayer });
    }

    internal static void Postfix(WaypointMapLayer __instance, IServerPlayer toPlayer)
    {
        MethodCalled?.Invoke(__instance, new() { ToPlayer = toPlayer });
    }
}
