using ProtoBuf;

namespace MapSync.Data;

[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
public class RequestSelectionMessage
{
    public long? UpdatedAfter { get; set; }
}
