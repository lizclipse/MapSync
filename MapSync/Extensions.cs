using System;
using System.IO;
using System.Runtime.CompilerServices;

using Microsoft.Data.Sqlite;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace MapSync;

public static class Extensions
{
    public static FastVec2i ToFastVec2i(this ulong chunkId)
    {
        // Shamelessly stolen from K's Cartography Table
        // https://github.com/kaisentlaia/KsCartographyTable/blob/ed7a028a51687cfe7d1d5293bdd68e3960f3400c/KsCartographyTable/src/GameContent/Systems/WorldMap/ChunkLayer/ServerMapDB.cs#L208-L222
        int x = (int)(chunkId & 0x7FFFFFF);           // Lower 27 bits
        int z = (int)((chunkId >> 27) & 0x7FFFFFF);   // Upper 27 bits

        // Sign extend for negative values (27-bit to 32-bit)
        if ((x & 0x4000000) != 0)  // If bit 26 is set (negative)
            x |= unchecked((int)0xF8000000);  // Set upper bits to 1

        if ((z & 0x4000000) != 0)  // If bit 26 is set (negative)
            z |= unchecked((int)0xF8000000);  // Set upper bits to 1

        return new FastVec2i(x, z);

    }

    public static T GetFieldValue<T>(this SqliteDataReader reader, string column)
        => reader.GetFieldValue<T>(reader.GetOrdinal(column));

    public static string GetOrCreateModDataPath(this ICoreAPI api, params string[] path)
        => api.GetOrCreateDataPath(Path.Join(["ModData", api.World.SavegameIdentifier, "MapSync", .. path]));

    public static Action CreateMainThreadHandler(
        this ICoreAPI api,
        Action handler,
        [CallerArgumentExpression(nameof(handler))] string? handlerName = null
    ) => () => api.Event.EnqueueMainThreadTask(() => handler(), $"MapSync_{handlerName ?? "handler"}");

    public static Action<T> CreateMainThreadHandler<T>(
        this ICoreAPI api,
        Action<T> handler,
        [CallerArgumentExpression(nameof(handler))] string? handlerName = null
    ) => val => api.Event.EnqueueMainThreadTask(() => handler(val), $"MapSync_{handlerName ?? "handler"}");
}
