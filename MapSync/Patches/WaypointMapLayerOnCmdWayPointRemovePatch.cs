using System;
using System.Linq;

using HarmonyLib;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), "OnCmdWayPointRemove")]
internal static class WaypointMapLayerOnCmdWayPointRemovePatch
{
    internal static event Action<string, IServerPlayer>? MethodCalled;

    private static bool? s_calledState = null;

    internal static void Prefix(WaypointMapLayer __instance, out State __state, TextCommandCallingArgs args)
    {
        s_calledState = false;
        var wpIndex = (int)args.Parsers[0].GetValue();
        var player = (IServerPlayer)args.Caller.Player;
        var waypoints = __instance.Waypoints.Where(p => p.OwningPlayerUid == player.PlayerUID).ToArray();
        __state = new(waypoints, player, wpIndex);
    }

    [HarmonyPatch("ResendWaypoints")]
    [HarmonyPostfix()]
    internal static void ResendWaypointsPostfix()
    {
        if (!s_calledState.HasValue) return;
        s_calledState = true;
    }

    internal static void Postfix(State __state)
    {
        var called = s_calledState;
        s_calledState = null;
        if (called != true) return;

        MethodCalled?.Invoke(__state.Waypoints[__state.Index].Guid, __state.Player);
    }

    internal record struct State(Waypoint[] Waypoints, IServerPlayer Player, int Index);
}
