using ProtoBuf;

namespace MapSync.Data;

[ProtoContract]
public class MapPiecesMessage
{
    [ProtoMember(1)]
    public MapPieces Pieces { get; set; } = [];
}
