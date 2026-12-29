using System.Reflection;
using System.Runtime.CompilerServices;

using HarmonyLib;

using Vintagestory.GameContent;

namespace MapSync.Patches;

// The core game seems to not implement this correctly, so this is a patch to fix that behaviour
// so that it's less likely that we'll lose pieces.
[HarmonyPatch(typeof(ChunkMapLayer), nameof(ChunkMapLayer.OnOffThreadTick))]
internal static class ChunkMapLayerOnOffThreadTickPatch
{
    private static readonly FieldInfo? ToSaveListField = typeof(ChunkMapLayer).GetField(
        "toSaveList",
        BindingFlags.NonPublic | BindingFlags.Instance
    );
    private static readonly FieldInfo? MapdbField = typeof(ChunkMapLayer).GetField(
        "mapdb",
        BindingFlags.NonPublic | BindingFlags.Instance
    );

    private static readonly ConditionalWeakTable<ChunkMapLayer, Container<float>> DiskSaveAccums = [];

    internal static void Postfix(ChunkMapLayer __instance, float dt)
    {
        var diskSaveAccum = DiskSaveAccums.GetOrAdd(__instance, new Container<float>());
        diskSaveAccum.Value += dt;

        if (diskSaveAccum.Value < 4f) return;
        diskSaveAccum.Value = 0;

        if (ToSaveListField?.GetValue(__instance) is not MapPieces toSave) return;
        if (toSave.Count == 0) return;

        if (MapdbField?.GetValue(__instance) is not MapDB mapDb) return;
        mapDb.SetMapPieces(toSave);
        toSave.Clear();
    }

    private sealed record class Container<T> where T : struct
    {
        public T Value { get; set; }
    }
}
