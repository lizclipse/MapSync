using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;

using ProtoBuf;

namespace MapSync;

public static partial class Extensions
{
    extension(ICoreAPI api)
    {
        public string GetOrCreateModDataPath(params string[] path)
            => api.GetOrCreateDataPath(Path.Join(["ModData", "MapSync", api.World.SavegameIdentifier, .. path]));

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

        public WaypointMapLayer? GetWaypointMapLayer()
            => api.ModLoader
                .GetModSystem<WorldMapManager>()
                ?.MapLayers
                .OfType<WaypointMapLayer>()
                .FirstOrDefault();

        public bool EnsureMainThread(
            Action fallback,
            [CallerArgumentExpression(nameof(fallback))] string name = "method"
        )
        {
            if (!Thread.CurrentThread.IsBackground) return true;
            api.Event.EnqueueMainThreadTask(fallback, name);
            return false;
        }
    }

    public static byte[] SerializeCompress<T>(T data)
    {
        using var compressedStream = new MemoryStream();
        using var deflateStream = new DeflateStream(compressedStream, CompressionMode.Compress);
        Serializer.Serialize(deflateStream, data);
        deflateStream.Flush();
        return compressedStream.ToArray();
    }

    public static T DecompressDeserialize<T>(byte[] data)
    {
        using var compressedStream = new MemoryStream(data);
        using var inflateStream = new DeflateStream(compressedStream, CompressionMode.Decompress);
        return Serializer.Deserialize<T>(inflateStream);
    }

    extension(IEnumerable<KeyValuePair<FastVec2i, MapPieceDB>> pieces)
    {
        public CompressedMapPieces Compress() => pieces
            .Select(kv => KeyValuePair.Create(
                kv.Key.ToChunkIndex(),
                SerializeCompress(kv.Value)
            ))
            .ToDictionary();
    }

    extension(IEnumerable<KeyValuePair<ulong, byte[]>> pieces)
    {
        public MapPieces Decompress() => pieces
            .Select(kv => KeyValuePair.Create(
                kv.Key.ToFastVec2i(),
                DecompressDeserialize<MapPieceDB>(kv.Value)
            ))
            .ToDictionary();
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
