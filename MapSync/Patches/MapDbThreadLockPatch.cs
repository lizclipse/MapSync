using System;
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
public static class MapDbThreadLockPatch
{
    public static readonly Lock ThreadLock = new();

    public static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.GetMapPiece));
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.GetMapPieces));
        yield return AccessTools.Method(typeof(MapDB), nameof(MapDB.SetMapPieces));
    }

    public static void Prefix()
    {
        ThreadLock.Enter();
    }

    public static void Finalizer()
    {
        ThreadLock.Exit();
    }
}
