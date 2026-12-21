using System.Diagnostics.CodeAnalysis;
using System.IO;

using MapSync.Data;

using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace MapSync;

public class MapSyncServerModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
    public override double ExecuteOrder() => 1;

    private ServerMessageHandler _msgHandler = null!;
    private ServerChunkedChannel<MapPiecesMessage> _mapPiecesChannel = null!;
    private ServerChunkedChannel<PieceSelectionMessage> _pieceSelectionChannel = null!;

    private ILogger Logger => this.Mod.Logger;

    public override void StartServerSide(ICoreServerAPI api)
    {
        var channel = api.Network.GetChannel(Constants.Channel);
        this._mapPiecesChannel = new(api, this.Logger, channel) { Compression = true };
        this._pieceSelectionChannel = new(api, this.Logger, channel);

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

        this._msgHandler = new(api, this._mapPiecesChannel, this._pieceSelectionChannel, mapDb, this.Logger);
        api.Server.AddServerThread(ServerMessageHandler.Name, this._msgHandler);

        channel.SetMessageHandler<RequestSelectionMessage>(this._msgHandler.OnRequestSelectionMessage);
        this._mapPiecesChannel.Message += this._msgHandler.OnMapPiecesMessage;
        this._pieceSelectionChannel.Message += this._msgHandler.OnPieceSelectionMessage;
    }

    public override void Dispose()
    {
        this._mapPiecesChannel.Dispose();
        this._pieceSelectionChannel.Dispose();
    }
}
