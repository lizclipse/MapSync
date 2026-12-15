using ProtoBuf;

namespace MapSync.Data;

[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
public class MapPiecesMessage
{
    public MapPieces Pieces { get; set; } = [];
}
