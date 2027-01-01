using HarmonyLib;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), "OnCmdWayPointModify")]
internal static class WaypointMapLayerOnCmdWayPointModifyPatch
{
    internal class MethodCalledArgs : EventArgs
    {
        public required Waypoint Waypoint { get; init; }
        public required IServerPlayer SourcePlayer { get; init; }
    }
    internal static event EventHandler<WaypointMapLayer, MethodCalledArgs>? MethodCalled;

    private static bool? s_calledState = null;

    internal static void Prefix()
    {
        s_calledState = false;
    }

    [HarmonyPatch("ResendWaypoints")]
    [HarmonyPostfix()]
    internal static void ResendWaypointsPostfix()
    {
        if (!s_calledState.HasValue) return;
        s_calledState = true;
    }

    internal static void Postfix(WaypointMapLayer __instance, TextCommandCallingArgs args)
    {
        var called = s_calledState;
        s_calledState = null;
        if (called != true) return;

        var wpIndex = (int)args.Parsers[0].GetValue();
        var player = (IServerPlayer)args.Caller.Player;
        var playerWaypoints = __instance.Waypoints.Where(p => p.OwningPlayerUid == player.PlayerUID).ToArray();

        MethodCalled?.Invoke(__instance, new()
        {
            Waypoint = playerWaypoints[wpIndex],
            SourcePlayer = player,
        });
    }
}
