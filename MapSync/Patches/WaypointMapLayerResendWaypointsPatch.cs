using System;

using HarmonyLib;

using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync.Patches;

[HarmonyPatch(typeof(WaypointMapLayer), "ResendWaypoints")]
internal static class WaypointMapLayerResendWaypointsPatch
{
    internal static event Action<IServerPlayer>? PreMethodCalled;
    internal static event Action<IServerPlayer>? MethodCalled;

    internal static void Prefix(IServerPlayer toPlayer)
    {
        PreMethodCalled?.Invoke(toPlayer);
    }

    internal static void Postfix(IServerPlayer toPlayer)
    {
        MethodCalled?.Invoke(toPlayer);
    }
}
