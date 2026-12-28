using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

using Microsoft.Data.Sqlite;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace MapSync;

public static class Extensions
{
    extension(string value)
    {
        public string AppendPath(params string[] path)
            => Path.Join([value, .. path]);
    }

    public const int DataSizeStep = 1024;
    private static readonly string[] Suffixes = ["B", "KiB", "MiB", "GiB", "TiB"];
    extension(double value)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsZero(double epsilon = double.Epsilon)
            => Math.Abs(value) < epsilon;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEqualTo(double other, double epsilon = double.Epsilon)
            => Math.Abs(value - other) < epsilon;

        public string ToSizeFormat()
        {
            var size = value;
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
    }

    public static double DateSavingRate(double compressed, double uncompressed)
        => !uncompressed.IsZero() ? Math.Abs(1.0 - (compressed / uncompressed)) : 0.0;

    extension(float value)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsZero(float epsilon = float.Epsilon)
            => Math.Abs(value) < epsilon;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEqualTo(float other, float epsilon = float.Epsilon)
            => Math.Abs(value - other) < epsilon;

        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(decimal value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(int value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(long value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);
    }

    extension(ulong value)
    {
        public string ToSizeFormat() => ToSizeFormat((double)value);

        public FastVec2i ToFastVec2i()
        {
            // Shamelessly stolen from K's Cartography Table
            // https://github.com/kaisentlaia/KsCartographyTable/blob/ed7a028a51687cfe7d1d5293bdd68e3960f3400c/KsCartographyTable/src/GameContent/Systems/WorldMap/ChunkLayer/ServerMapDB.cs#L208-L222
            int x = (int)(value & 0x7FFFFFF);           // Lower 27 bits
            int z = (int)((value >> 27) & 0x7FFFFFF);   // Upper 27 bits

            // Sign extend for negative values (27-bit to 32-bit)
            if ((x & 0x4000000) != 0)  // If bit 26 is set (negative)
                x |= unchecked((int)0xF8000000);  // Set upper bits to 1

            if ((z & 0x4000000) != 0)  // If bit 26 is set (negative)
                z |= unchecked((int)0xF8000000);  // Set upper bits to 1

            return new FastVec2i(x, z);

        }
    }

    extension<TKey, TValue>(IDictionary<TKey, TValue> dict)
    {
        public TValue GetValueOrAdd(TKey key, TValue defaultValue)
        {
            if (dict.TryGetValue(key, out var value)) return value;
            value = defaultValue;
            dict.Add(key, value);
            return value;
        }
    }

    extension(SqliteDataReader reader)
    {
        public T GetFieldValue<T>(string column)
            => reader.GetFieldValue<T>(reader.GetOrdinal(column));
    }

    extension(ICoreAPI api)
    {
        public string GetOrCreateModDataPath(params string[] path)
            => api.GetOrCreateDataPath(Path.Join(["ModData", api.World.SavegameIdentifier, "MapSync", .. path]));

        public bool TryLoadModConfig<T>(
            string filename,
            [NotNullWhen(true)] out T? config,
            out string? error
        )
        {
            try
            {
                config = api.LoadModConfig<T>(filename);
                error = null;
                return config is not null;
            }
            catch (Exception ex)
            {
                config = default;
                error = ex.Message;
                return false;
            }
        }

        public Action<T1, T2> CreateMainThreadHandler<T1, T2>(
            Action<T1, T2> handler,
            [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
        ) => (val1, val2) => api.Event.EnqueueMainThreadTask(() => handler(val1, val2), $"{Constants.Prefix}_{handlerName}");

        public Action<T> CreateMainThreadHandler<T>(
            Action<T> handler,
            [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
        ) => val => api.Event.EnqueueMainThreadTask(() => handler(val), $"{Constants.Prefix}_{handlerName}");

        public Action CreateMainThreadHandler(
            Action handler,
            [CallerArgumentExpression(nameof(handler))] string handlerName = "handler"
        ) => () => api.Event.EnqueueMainThreadTask(() => handler(), $"{Constants.Prefix}_{handlerName}");

        public WaypointMapLayer? GetWaypointMapLayer()
            => api.ModLoader
                .GetModSystem<WorldMapManager>()
                ?.MapLayers
                .OfType<WaypointMapLayer>()
                .FirstOrDefault();
    }

    extension(TextCommandCallingArgs args)
    {
        public string GetLangCode() => (args.Caller.Player as IServerPlayer)?.LanguageCode ?? Lang.CurrentLocale;
    }

    extension(Waypoint waypoint)
    {
        public string MatcherId()
            => $"({waypoint.Position.AsVec3i})|`{waypoint.Title}`|Color({waypoint.Color})|Icon({waypoint.Icon})";

        public Waypoint CloneFor(string playerUid)
            => new()
            {
                Position = waypoint.Position.Clone(),
                Title = waypoint.Title,
                Color = waypoint.Color,
                Icon = waypoint.Icon,
                Pinned = waypoint.Pinned,
                OwningPlayerUid = playerUid,
                Guid = Guid.NewGuid().ToString(),
            };
    }

    extension(WaypointMapLayer layer)
    {
        public void ResendWaypointsTo(IServerPlayer toPlayer)
            => ResendWaypointsMethod?.Invoke(layer, [toPlayer]);
    }

    internal static bool ResendWaypointsMethodShimActive => ResendWaypointsMethod is not null;
    private static readonly MethodInfo? ResendWaypointsMethod = typeof(WaypointMapLayer).GetMethod(
        "ResendWaypoints",
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
        [typeof(IServerPlayer)]
    );
}
