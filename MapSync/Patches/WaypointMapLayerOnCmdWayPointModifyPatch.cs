using System;
using System.Linq;

using HarmonyLib;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), "OnCmdWayPointModify")]
internal static class WaypointMapLayerOnCmdWayPointModifyPatch
{
    internal static event Action<Waypoint, IServerPlayer>? MethodCalled;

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

        MethodCalled?.Invoke(playerWaypoints[wpIndex], player);
    }
}
