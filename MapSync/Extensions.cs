using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

using Microsoft.Data.Sqlite;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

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

    public static Action<T1, T2> CreateMainThreadHandler<T1, T2>(
        this ICoreAPI api,
        Action<T1, T2> handler,
        [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
    ) => (val1, val2) => api.Event.EnqueueMainThreadTask(() => handler(val1, val2), $"{Constants.Prefix}_{handlerName}");

    public static Action<T> CreateMainThreadHandler<T>(
        this ICoreAPI api,
        Action<T> handler,
        [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
    ) => val => api.Event.EnqueueMainThreadTask(() => handler(val), $"{Constants.Prefix}_{handlerName}");

    public static Action CreateMainThreadHandler(
        this ICoreAPI api,
        Action handler,
        [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
    ) => () => api.Event.EnqueueMainThreadTask(() => handler(), $"{Constants.Prefix}_{handlerName}");

    public static string MatcherId(this Waypoint waypoint)
        => $"({waypoint.Position.AsVec3i})|`{waypoint.Title}`|Color({waypoint.Color})|Icon({waypoint.Icon})";

    public static Waypoint CloneFor(this Waypoint original, string playerUid)
        => new()
        {
            Position = original.Position.Clone(),
            Title = original.Title,
            Color = original.Color,
            Icon = original.Icon,
            Pinned = original.Pinned,
            OwningPlayerUid = playerUid,
            Guid = Guid.NewGuid().ToString(),
        };

    public static TValue GetValueOrAdd<TKey, TValue>(this IDictionary<TKey, TValue> dict, TKey key, TValue defaultValue)
    {
        if (dict.TryGetValue(key, out var value)) return value;
        value = defaultValue;
        dict.Add(key, value);
        return value;
    }

    public static void ResendWaypointsTo(this WaypointMapLayer layer, IServerPlayer toPlayer)
        => ResendWaypointsMethod?.Invoke(layer, [toPlayer]);

    internal static bool ResendWaypointsMethodShimActive => ResendWaypointsMethod is not null;
    private static readonly MethodInfo? ResendWaypointsMethod = typeof(WaypointMapLayer).GetMethod(
        "ResendWaypoints",
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
        [typeof(IServerPlayer)]
    );

    public const int DataSizeStep = 1024;
    private static readonly string[] Suffixes = ["B", "KiB", "MiB", "GiB", "TiB"];
    public static string ToSizeFormat(this double size)
    {
        var suffix = Suffixes[0];
        foreach (var suf in Suffixes)
        {
            if (size < DataSizeStep)
            {
                suffix = suf;
                break;
            }
            size /= DataSizeStep;
        }

        return $"{size:N1} {suffix}";
    }

    public static string ToSizeFormat(this float size) => ToSizeFormat((double)size);
    public static string ToSizeFormat(this decimal size) => ToSizeFormat((double)size);
    public static string ToSizeFormat(this int size) => ToSizeFormat((double)size);
    public static string ToSizeFormat(this long size) => ToSizeFormat((double)size);
    public static string ToSizeFormat(this ulong size) => ToSizeFormat((double)size);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsZero(this float value, float epsilon = float.Epsilon)
        => Math.Abs(value) < epsilon;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsZero(this double value, double epsilon = double.Epsilon)
        => Math.Abs(value) < epsilon;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsEqualTo(this float value, float other, float epsilon = float.Epsilon)
        => Math.Abs(value - other) < epsilon;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsEqualTo(this double value, double other, double epsilon = double.Epsilon)
        => Math.Abs(value - other) < epsilon;

    public static double DateSavingRate(double compressed, double uncompressed)
        => !uncompressed.IsZero() ? Math.Abs(1.0 - (compressed / uncompressed)) : 0.0;
}
