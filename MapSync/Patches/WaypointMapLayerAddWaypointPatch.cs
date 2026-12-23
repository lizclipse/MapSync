using System;

using HarmonyLib;

using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), nameof(WaypointMapLayer.AddWaypoint))]
public static class WaypointMapLayerAddWaypointPatch
{
    public static event Action<Waypoint, IServerPlayer>? MethodCalled;

    public static void Prefix(Waypoint waypoint)
    {
        // Some code-paths in the game dont set this properly and I want to use it to keep things
        // consistent.
        waypoint.Guid ??= Guid.NewGuid().ToString();
    }

    public static void Postfix(Waypoint waypoint, IServerPlayer player)
    {
        MethodCalled?.Invoke(waypoint, player);
    }
}
