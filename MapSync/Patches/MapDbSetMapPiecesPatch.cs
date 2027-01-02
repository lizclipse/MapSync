using System.Reflection;
using System.Runtime.CompilerServices;

using HarmonyLib;

using Microsoft.Data.Sqlite;

using Vintagestory.ServerMods;

namespace MapSync.Patches;

[HarmonyPatch(typeof(MapDB), nameof(MapDB.SetMapPieces))]
internal static class MapDbSetMapPiecesPatch
{
    internal class MethodCalledEventArgs : EventArgs
    {
        public required MapPieces Pieces { get; init; }
        public required HashSet<ulong>? Updated { get; init; }
    }
    internal static event EventHandler<MapDB, MethodCalledEventArgs>? MethodCalled;

    internal static readonly HashSet<MapDB> ReplacementWhitelist = [];

    // This replaces the method entirely so the pieces that have actually changed can be tracked.
    // This sort of thing I think is usually better done with a transpiler patch but that would
    // require spending hours learning CIL and shit and I'm not doing that.
    [HarmonyPriority(Priority.Last)]
    internal static bool Prefix(MapDB __instance, MapPieces pieces, out State __state)
    {
        __state = new();
        if (!ReplacementWhitelist.Contains(__instance)) return false;

        if (SqliteConnField?.GetValue(__instance) is not SqliteConnection sqliteConn) return false;
        var setMapPieceCmd = getSetCmd(__instance, sqliteConn);

        using SqliteTransaction sqliteTransaction = sqliteConn.BeginTransaction();
        setMapPieceCmd.Transaction = sqliteTransaction;

        var updated = new HashSet<ulong>();
        foreach (var (pos, piece) in pieces)
        {
            var idx = pos.ToChunkIndex();
            setMapPieceCmd.Parameters["@pos"].Value = idx;
            setMapPieceCmd.Parameters["@data"].Value = SerializerUtil.Serialize(piece);

            if (setMapPieceCmd.ExecuteNonQuery() > 0) updated.Add(idx);
        }

        sqliteTransaction.Commit();

        __state = new(updated);
        return true;
    }

    internal static void Postfix(MapDB __instance, MapPieces pieces, State __state)
    {
        // Code outside may clear the dict, so we need a copy to throw at event handlers.
        MethodCalled?.Invoke(__instance, new()
        {
            Pieces = pieces.ShallowClone(),
            Updated = __state.Updated,
        });
    }

    [HarmonyPatch(nameof(MapDB.Dispose))]
    [HarmonyPostfix]
    internal static void Dispose(MapDB __instance)
    {
        if (!SetMapPieceCmds.TryGetValue(__instance, out var cmd)) return;
        cmd.Dispose();
        SetMapPieceCmds.Remove(__instance);
    }

    internal record struct State(HashSet<ulong>? Updated);

    private static readonly FieldInfo? SqliteConnField = typeof(MapDB).GetField(
        "sqliteConn",
        BindingFlags.NonPublic | BindingFlags.Instance
    );

    private static readonly FieldInfo? SetMapPieceCmdField = typeof(MapDB).GetField(
        "setMapPieceCmd",
        BindingFlags.NonPublic | BindingFlags.Instance
    );

    private static readonly ConditionalWeakTable<MapDB, SqliteCommand> SetMapPieceCmds = [];

    private static SqliteCommand getSetCmd(MapDB mapDb, SqliteConnection conn)
    {
        if (SetMapPieceCmds.TryGetValue(mapDb, out var cmd)) return cmd;

        cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO mappiece
                (position, data)
            VALUES
                (@pos, @data)
            ON CONFLICT(position) DO UPDATE SET
                data = @data
            WHERE data != @data
        """;
        cmd.Parameters.Add("@pos", SqliteType.Integer, 1);
        cmd.Parameters.Add("@data", SqliteType.Blob);
        cmd.Prepare();
        SetMapPieceCmds.Add(mapDb, cmd);
        return cmd;
    }
}
