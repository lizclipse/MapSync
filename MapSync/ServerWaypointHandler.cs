using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MapSync;

public class ServerWaypointHandler(
    ICoreServerAPI api,
    WaypointMapLayer layer,
    ILogger logger
)
{
    private readonly ICoreServerAPI _api = api;
    private readonly WaypointMapLayer _layer = layer;
    private readonly ILogger _logger = logger;

    private WaypointMetadata _metadata = new();
    private Dictionary<string, Guid> _revMapping = [];

    public void OnLoaded()
    {
        if (!Extensions.ResendWaypointsMethodShimActive)
            this._logger.Error("Unable to find ResendWaypoints method in waypoint map layer");

        // Since this mod messes with player waypoints it's worth backup them up beforehand so that
        // they arent lost if something goes wrong (or if someone wishes to disable this system).
        this.tryCreateBackup(out _, out _);
        this.loadMetadata();
        this.fullSync();
    }

    public void OnSave()
    {
        this._api.WorldManager.SaveGame.StoreData(DataKey, SerializerUtil.Serialize(this._metadata));
    }

    public IEnumerable<string> OnAdded(Waypoint waypoint, IServerPlayer byPlayer)
    {
        var wpIds = new HashSet<string>([waypoint.Guid]);
        var playerUids = new HashSet<string>();
        var mappingId = Guid.CreateVersion7();
        foreach (var playerUid in this.playersExcept(byPlayer.PlayerUID))
        {
            var wp = waypoint.CloneFor(playerUid);
            wpIds.Add(wp.Guid);
            this._layer.Waypoints.Add(wp);
            playerUids.Add(playerUid);
            this._revMapping.Add(wp.Guid, mappingId);
        }

        this._metadata.Mapping.Add(mappingId, wpIds);
        this._revMapping.Add(waypoint.Guid, mappingId);
        this._logger.Notification(
            $"Player {byPlayer.PlayerName} added waypoint {waypoint.Guid} (creating group {mappingId}), updating online players"
        );
        this.resendWaypoints(playerUids);
        return wpIds.AsReadOnly();
    }

    public void OnModified(Waypoint waypoint, IServerPlayer byPlayer)
    {
        if (!this.tryGetWaypointGroupMapping(waypoint.Guid, out var mappingId)) return;
        if (!this.tryGetMappingWaypoints(mappingId, out var wpIds)) return;

        foreach (var wp in this._layer.Waypoints.Where(w => wpIds.Contains(w.Guid)))
        {
            wp.Title = waypoint.Title;
            wp.Color = waypoint.Color;
            wp.Icon = waypoint.Icon;
        }

        this._logger.Notification(
            $"Player {byPlayer.PlayerName} modified waypoint {waypoint.Guid} (part of group {mappingId}), updating online players"
        );
        this.resendWaypoints(this.playersExcept(byPlayer.PlayerUID));
    }

    public IEnumerable<string> OnRemoved(string waypointId, IServerPlayer byPlayer)
    {
        if (!this.tryGetWaypointGroupMapping(waypointId, out var mappingId)) return [];
        if (!this.tryGetMappingWaypoints(mappingId, out var wpIds)) return [];

        this._layer.Waypoints.RemoveAll(wp => wpIds.Contains(wp.Guid));
        this._metadata.Mapping.Remove(mappingId);
        this._revMapping.RemoveAll((wpId, mappingId) => wpIds.Contains(wpId));
        this._logger.Notification(
            $"Player {byPlayer.PlayerName} removed waypoint {waypointId} (deleting group {mappingId}), updating online players"
        );
        this.resendWaypoints(this.playersExcept(byPlayer.PlayerUID));
        return wpIds;
    }

    public void OnPlayerJoined(IServerPlayer player)
    {
        var existingPlayers = this._layer.Waypoints.Select(w => w.OwningPlayerUid).ToHashSet();
        if (existingPlayers.Contains(player.PlayerUID)) return;
        // It's easier to just do a full sync to add all the waypoints to the new player instead
        // of manually figuring it out.
        this.fullSync();
        this._layer.ResendWaypointsTo(player);
    }

    public bool TryCreateManualBackup(
        [NotNullWhen(true)] out string? finalPath,
        [NotNullWhen(false)] out string? error
    )
        => this.tryCreateBackup(out finalPath, out error, $"waypoints-backup {DateTimeOffset.Now:yyyy-MM-dd HH-mm-ss}.json");

    private void loadMetadata()
    {
        var data = this._api.WorldManager.SaveGame.GetData(DataKey);
        if (data is not null) this._metadata = SerializerUtil.Deserialize<WaypointMetadata>(data);
        try
        {
            this.regenerateRevMapping();
        }
        catch (ArgumentException ex)
        {
            this._logger.Error($"Failed to build reverse mapping, rebuilding mapping from scratch: {ex}");
            this._metadata.Mapping = [];
        }
    }

    private void fullSync()
    {
        // First, collect all the waypoints that havent been sorted out by us.
        var unsynced = new Dictionary<string, List<Waypoint>>();
        foreach (var wp in this._layer.Waypoints)
        {
            if (this._revMapping.ContainsKey(wp.Guid)) continue;
            unsynced.GetValueOrAdd(wp.MatcherId(), []).Add(wp);
        }
        if (unsynced.Count == 0) return;

        // If we found any, then we need a map of wp id -> wp and wp matcher id -> mapping
        var currentWps = this.waypoints();
        var matcherIdToMapping = this._metadata.Mapping
            .SelectMany(IEnumerable<KeyValuePair<string, KeyValuePair<Guid, HashSet<string>>>> (kv) =>
            {
                var wpGuid = kv.Value.FirstOrDefault();
                return wpGuid is null
                    ? []
                    : !currentWps.TryGetValue(wpGuid, out var wp)
                        ? []
                        : [KeyValuePair.Create(wp.MatcherId(), kv)];
            })
            .ToDictionary();

        foreach (var (matcherId, wps) in unsynced)
        {
            // Map all waypoints that are basically identical between players that have already
            // been seen into the mapping table.
            if (matcherIdToMapping.TryGetValue(matcherId, out var mapping))
            {
                mapping.Value.AddRange(wps.Select(w => w.Guid));
            }
            else
            {
                // For any waypoints that we've never seen before, we create a new table entry.
                var id = Guid.CreateVersion7();
                var wpIds = wps.Select(w => w.Guid).ToHashSet();
                this._metadata.Mapping.Add(id, wpIds);
                matcherIdToMapping.Add(matcherId, KeyValuePair.Create(id, wpIds));
            }
        }

        // Now that the mapping table references all existing waypoints, we can fill out the missing
        // ones based on which players dont have copies.
        var playerUids = this._api.World.AllPlayers.Select(p => p.PlayerUID).ToHashSet();
        foreach (var (mappingId, wpIds) in this._metadata.Mapping)
        {
            Waypoint? template = null;
            var presentFor = new HashSet<string>();
            foreach (var wpId in wpIds.ToArray()) // We may edit wpIds mid-iter so it's best to use a copy
            {
                if (!currentWps.TryGetValue(wpId, out var wp))
                {
                    // The mapping is referencing a waypint that no longer exists.
                    wpIds.Remove(wpId);
                    continue;
                }

                template ??= wp;
                playerUids.Add(wp.OwningPlayerUid); // In case it was missed earlier
                presentFor.Add(wp.OwningPlayerUid);
            }

            if (template is null)
            {
                // This can only be reached if the current mapping is empty.
                this._metadata.Mapping.Remove(mappingId);
                continue;
            }

            var missingFor = playerUids.Except(presentFor).ToHashSet();
            foreach (var playerUid in missingFor)
            {
                var wp = template.CloneFor(playerUid);
                this._layer.Waypoints.Add(wp);
                wpIds.Add(wp.Guid); // This adds it to the primary mapping table
            }
        }

        this.regenerateRevMapping();
    }

    private IEnumerable<string> playersExcept(string playerUid)
     => this._api.World.AllPlayers.Select(p => p.PlayerUID).Except([playerUid]);

    private void resendWaypoints(IEnumerable<string> playerUids)
    {
        // Defer resending to next frame to avoid hitting the resend detection patch recursively.
        this._api.Event.EnqueueMainThreadTask(() =>
        {
            foreach (var player in this._api.Server.Players
                .Where(p => p.ConnectionState == EnumClientState.Playing)
                .IntersectBy(playerUids, p => p.PlayerUID)
            )
            {
                this._layer.ResendWaypointsTo(player);
            }
        }, $"{Constants.Prefix}_ResendWaypoints");
    }

    private ReadOnlyDictionary<string, Waypoint> waypoints()
        => this._layer.Waypoints
            .Select(wp => KeyValuePair.Create(wp.Guid, wp))
            .ToDictionary()
            .AsReadOnly();

    private void regenerateRevMapping()
        => this._revMapping = this._metadata.Mapping
            .SelectMany(kv => kv.Value.Select(v => KeyValuePair.Create(v, kv.Key)))
            .ToDictionary();

    private bool tryGetWaypointGroupMapping(string waypointIds, out Guid mappingId)
    {
        if (this._revMapping.TryGetValue(waypointIds, out mappingId)) return true;
        this._logger.Warning($"Reverse mapping is missing waypoint {waypointIds}");

        var searchResult = this._metadata.Mapping
            .Cast<KeyValuePair<Guid, HashSet<string>>?>()
            .FirstOrDefault(kv => kv?.Value.Contains(waypointIds) ?? false);

        if (!searchResult.HasValue)
        {
            this._logger.Error($"Unable to find mapping for {waypointIds}");
            return false;
        }

        mappingId = searchResult.Value.Key;
        return true;
    }

    private bool tryGetMappingWaypoints(Guid mappingId, [NotNullWhen(true)] out HashSet<string>? waypointIds)
    {
        if (this._metadata.Mapping.TryGetValue(mappingId, out waypointIds)) return true;

        this._logger.Error($"Reverse mapping is pointing to unknown mapping {mappingId}");
        return false;
    }

    private bool tryCreateBackup(
        [NotNullWhen(true)] out string? finalPath,
        [NotNullWhen(false)] out string? error,
        string name = "waypoints-backup.json"
    )
    {
        var dataPath = this._api.GetOrCreateModDataPath();
        var wpBackupPath = dataPath.AppendPath(name);
        if (Path.Exists(wpBackupPath))
        {
            finalPath = null;
            error = "Backup already exists";
            return false;
        }

        try
        {
            File.WriteAllText(wpBackupPath, JsonUtil.ToPrettyString(this._layer.Waypoints));
            this._logger.Notification($"Wrote waypoints to backup path {Path.GetRelativePath(dataPath, wpBackupPath)}");
            finalPath = wpBackupPath;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            this._logger.Error($"Failed to backup waypoints: {ex}");
            finalPath = null;
            error = ex.ToString();
            return false;
        }
    }

    private static readonly string DataKey = $"{Constants.Prefix}_WaypointMetadata";
}
