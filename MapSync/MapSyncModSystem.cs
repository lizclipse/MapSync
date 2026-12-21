using MapSync.Data;

using Vintagestory.API.Common;

namespace MapSync;

public class MapSyncModSystem : ModSystem
{
    public override void Start(ICoreAPI api)
    {
        api.Network.RegisterChannel(Constants.Channel)
            .RegisterMessageType<RequestSelectionMessage>()
            .RegisterChunkedMessageTypes<MapPiecesMessage>()
            .RegisterChunkedMessageTypes<PieceSelectionMessage>();
    }
}
