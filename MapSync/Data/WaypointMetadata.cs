using System;
using System.Collections.Generic;

using ProtoBuf;

namespace MapSync.Data;

[ProtoContract]
public class WaypointMetadata
{
    /// <summary>
    /// A mapping from common ID -> individual waypoint IDs.
    /// </summary>
    /// <remarks>
    /// Waypoint sharing works by making sure that all players have copies of all waypoints, but
    /// GUIDs are intended to be unique globally which means that it's probably not great to set
    /// the same waypoint for each player to the same ID.
    /// Instead, a mapping from a common ID to the IDs for that shared waypoint for each individual
    /// player is used.
    /// </remarks>
    [ProtoMember(1)]
    public Dictionary<Guid, HashSet<string>> Mapping { get; set; } = [];
}
