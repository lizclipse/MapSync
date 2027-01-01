using ProtoBuf;

namespace MapSync.Data;

[ProtoContract]
public class MapPiecesMessage
{
    [ProtoMember(1)]
    public CompressedMapPieces Pieces { get; set; } = [];
}
