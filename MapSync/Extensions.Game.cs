using System.Reflection;
using System.Runtime.CompilerServices;

namespace MapSync;

public static partial class Extensions
{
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
