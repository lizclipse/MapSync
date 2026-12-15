using System.Diagnostics.CodeAnalysis;
using System.IO;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync;

public class MapSyncServerModSystem : ModSystem
{
    private ServerMessageHandler _msgHandler = null!;

    private ILogger Logger => this.Mod.Logger;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    public override void StartServerSide(ICoreServerAPI api)
    {
        var channel = api.Network.GetChannel(Constants.CHANNEL);

        var mapDb = new ServerMapDb(this.Logger);
        string? error = null;
        var mapDbOpened = mapDb.OpenOrCreate(
            Path.Join(api.GetOrCreateModDataPath(), "map.db"), ref error,
            requireWriteAccess: true, corruptionProtection: true, doIntegrityCheck: false
        );

        // If the map cant be opened, then we cant actually save anything, so it's best to just bail ig
        if (!mapDbOpened)
        {
            this.Logger.Error("Failed to open DB: {0}", error);
            return;
        }

        this._msgHandler = new(api, channel, mapDb, this.Logger);
        api.Server.AddServerThread(ServerMessageHandler.Name, this._msgHandler);

        channel
            .SetMessageHandler<MapPiecesMessage>(this._msgHandler.OnMapPiecesMessage)
            .SetMessageHandler<RequestSelectionMessage>(this._msgHandler.OnRequestSelectionMessage)
            .SetMessageHandler<PieceSelectionMessage>(this._msgHandler.OnPieceSelectionMessage);
    }
}
