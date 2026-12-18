using ProtoBuf;

namespace MapSync.Data;

[ProtoContract]
public class RequestSelectionMessage
{
    [ProtoMember(1)]
    public long? UpdatedAfter { get; set; }
}
