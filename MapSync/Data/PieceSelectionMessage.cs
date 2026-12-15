using System.Collections.Generic;

using ProtoBuf;

namespace MapSync.Data;

[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
public class PieceSelectionMessage
{
    /// <summary>
    /// A set of positions to retrieve from the server.
    /// </summary>
    public HashSet<ulong>? Positions { get; set; }
    /// <summary>
    /// A map of positions -> hash (MD5) to refresh.
    ///
    /// The server will only send the positions that have changed, skipping any that have
    /// matching hashes.
    /// </summary>
    /// <remarks>
    /// MD5 is used since it's small and quick, and it doesnt really matter if there are
    /// collisions since the only result would be that the server occasionally sends an unnecessary
    /// update.
    ///
    /// This is used in the reconciliation phase to ensure that the client hasnt missed any pieces.
    /// </remarks>
    public Dictionary<ulong, byte[]>? RefreshPositions { get; set; }
    public bool Complete { get; set; } = false;
}
