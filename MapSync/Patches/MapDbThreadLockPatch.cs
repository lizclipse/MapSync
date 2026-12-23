using System.Collections.Generic;
using System.Reflection;
using System.Threading;

using HarmonyLib;

using Vintagestory.GameContent;

namespace MapSync.Patches;

// It seems that the message handlers can regularly be on a different thread to the map layer,
// which means that our calls into the DB can happen at the same time as a transaction and
// the SQLite API seems to really not like that.
// This patch forces all the methods that could interfer with our calls to obey a thread lock
// so that in-progress transactions can be completed before we try and do our own thing.
[HarmonyPatch(typeof(MapDB))]
internal static class MapDbThreadLockPatch
{
    internal static readonly Lock ThreadLock = new();

    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.GetMapPiece));
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.GetMapPieces));
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.SetMapPieces));
    }

    internal static void Prefix()
    {
        ThreadLock.Enter();
    }

    internal static void Finalizer()
    {
        ThreadLock.Exit();
    }
}
