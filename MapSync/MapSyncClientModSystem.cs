using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using HarmonyLib;

using MapSync.Data;
using MapSync.Patches;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace MapSync;

public class MapSyncClientModSystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
    public override double ExecuteOrder() => 1;

    private static readonly int ReconciliationIntervalMs = 600_000; // in millis

    private ICoreClientAPI _api = null!;
    private IClientNetworkChannel _channel = null!;
    private ClientMapPieceUploader? _pieceUploader;
    private ClientMapDb? _mapDb;
    private GameTimer? _reconciliationTimer;
    private DateTimeOffset _lastReconciliation;
    private Harmony? _harmony;
    private Integrations.FastMap? _intgFastMap;
    private readonly ConditionalWeakTable<MapPieces, object> _receivedPieces = [];
    private StatusHudElement? _statusHud;

    private string ModId => this.Mod.Info.ModID;
    private ILogger Logger => this.Mod.Logger;

    public override void StartClientSide(ICoreClientAPI api)
    {
        this._api = api;
        this._channel = api.Network.GetChannel(Constants.Channel)
            .SetMessageHandler<MapPiecesMessage>(this.onMapPiecesMsg)
            .SetMessageHandler<PieceSelectionMessage>(this.onPieceSelectionMsg);
        this._pieceUploader = new(api, this._channel, this.Logger);
        this._pieceUploader.PiecesSent += this.onPiecesSent;

        if (!Harmony.HasAnyPatches(this.ModId))
        {

            this._harmony = new(this.ModId);
            this._harmony.PatchAll();
        }

        this._reconciliationTimer = new(api) { Interval = ReconciliationIntervalMs, Repeat = true };
        this._reconciliationTimer.Elapsed += this.onReconcile;
        MapDbSetMapPiecesPatch.MethodCalled += this.onPiecesSaved;

        this._intgFastMap = Integrations.FastMap.GetSystem(api);
        if (this._intgFastMap is not null) this.Logger.Notification("FastMap integration active");

        // Defer extracting the underlying map DB and initial reconciliation until the game has
        // fully started and loaded everything.
        api.Event.RegisterCallback(this.onFirstTick, 1);

        try
        {
            this._statusHud = new(this._api, this.Logger, this.ModId);
        }
        catch (Exception ex)
        {
            this.Logger.Error($"Failed to load status HUD textures: {ex}");
        }
    }

    public void SendPieces(MapPieces pieces)
        => this._pieceUploader?.Enqueue(pieces);

    public void RequestSelection(long? updatedAfter = null)
        => this._channel.SendPacket(new RequestSelectionMessage { UpdatedAfter = updatedAfter });

    public void RequestPieces(
        IEnumerable<ulong>? positions = null,
        IEnumerable<KeyValuePair<ulong, byte[]>>? refreshPositions = null
    )
        => this._channel.SendPacket(new PieceSelectionMessage
        {
            Positions = positions is HashSet<ulong> pos
                ? pos
                : positions is not null
                    ? new(positions)
                    : null,
            RefreshPositions = refreshPositions is Dictionary<ulong, byte[]> refPos
                ? refPos
                : refreshPositions is not null
                    ? new(refreshPositions)
                    : null,
        });

    private void onFirstTick(float dt)
    {
        MapDB? mapDb;
        if ((mapDb = Integrations.FastMap.GetMapDb(this._api)) is not null)
            this.Logger.Notification("Loaded map DB from Fast Map terrain layer");
        if (mapDb is null && (mapDb = ClientMapDb.GetMapDb(this._api)) is not null)
            this.Logger.Notification("Loaded map DB from vanilla terrain layer");

        if (mapDb is not null)
        {
            try
            {
                this._mapDb = new ClientMapDb(mapDb);
            }
            catch (MissingFieldException ex)
            {
                this.Logger.Error($"MapDB internals have changed: {ex}");
            }
        }
        else
        {
            this.Logger.Error("Unable to find map terrain layer");
        }

        this.RequestSelection();
        this._lastReconciliation = DateTimeOffset.Now;
        this._reconciliationTimer?.Start();
        this.Logger.Notification("Requested full map DB update");
    }

    private void onReconcile()
    {
        this.RequestSelection(this._lastReconciliation.ToUnixTimeSeconds());
        this.Logger.Debug($"Requested new map pieces since {this._lastReconciliation.TimeOfDay}");
        this._lastReconciliation = DateTimeOffset.Now;
    }

    private void onPiecesSaved(MapPieces pieces)
    {
        if (this._receivedPieces.TryGetValue(pieces, out _))
        {
            this.Logger.VerboseDebug("Skipped forwarding received pieces back to server");
            return;
        }

        this.SendPieces(pieces);
        this.Logger.Debug($"Detected {pieces.Count:N0} new piece(s) being saved, forwarding to server");
    }

    private void onMapPiecesMsg(MapPiecesMessage mapPiecesMsg)
    {
        var pieces = mapPiecesMsg.Pieces;
        if (pieces.Count == 0) return;
        if (this._mapDb is null)
        {
            this.Logger.Debug("Skipped saving new pieces due to missing map DB");
            return;
        }

        // We listen to when new pieces are saved so we can forward them to the server automatically,
        // however we dont want that to happen here since these pieces came from there.
        // Using a weak table like this means that we can track which pieces we recieved without
        // holding any refs to it and allowing the GC to work like normal.
        this._receivedPieces.Add(pieces, new());

        // Attempt to push thru Fast Map first if it's installed
        if (
            (this._intgFastMap?.ImportMapPieces(mapPiecesMsg.Pieces)
                ?? Integrations.FastMapMapPieceImportResult.NotHandled)
            == Integrations.FastMapMapPieceImportResult.NotHandled
        )
        {
            this._mapDb.Underlying.SetMapPieces(pieces);
        }

        this._statusHud?.OnActivity();
    }

    private void onPiecesSent(HashSet<ulong> positions)
        => this._statusHud?.OnActivity();

    private void onPieceSelectionMsg(PieceSelectionMessage pieceSelectionMsg)
    {
        var remotePoss = pieceSelectionMsg.Positions;
        if (remotePoss is null) return;
        if (this._mapDb is null)
        {
            this.Logger.Debug("Skipped handling piece selection due to missing map DB");
            return;
        }

        // When the client receives a set of positions, it means that server expects the client to
        // send its own set that consists of the positions it does not have.
        // If the `Complete` property is true, then it means that the set we got contained every
        // single position the server has stored, which means we can assume any positions
        // missing in the set that we _do_ have need to be uploaded.
        var localPoss = this._mapDb.ListMapPiecePositions();

        // new remote pieces = remote - local
        var newPieces = new HashSet<ulong>(remotePoss);
        newPieces.ExceptWith(localPoss);

        // updated pieces = local && remote
        var existingPieces = new HashSet<ulong>(localPoss);
        existingPieces.IntersectWith(remotePoss);
        var existingHashes = this._mapDb.GetMapPieceHashes(existingPieces);

        if (newPieces.Count > 0 || existingHashes.Count > 0)
        {
            // This prevents any single message from being too large, which the server seems to
            // dislike I think.
            // The refresh prop is more important here since the hashes will add to the message
            // size quite considerably compared.
            if (newPieces.Count > 0)
            {
                foreach (var batch in newPieces.Chunk(15_000))
                {
                    this.RequestPieces(positions: batch);
                }
            }
            if (existingHashes.Count > 0)
            {
                foreach (var batch in existingHashes.Chunk(5_000))
                {
                    this.RequestPieces(refreshPositions: batch);
                }
            }

            this.Logger.Debug(
                $"Requesting {newPieces.Count:N0} new piece(s) and {existingHashes.Count:N0} (possibly) updated piece(s)"
            );
        }
        else
        {
            this.Logger.VerboseDebug("No pieces to request from server");
        }

        if (pieceSelectionMsg.Complete && this._pieceUploader is not null)
        {
            // new local pieces = local - remote
            var newLocalPieces = new HashSet<ulong>(localPoss);
            newLocalPieces.ExceptWith(remotePoss);

            var mapPieces = newLocalPieces
                .Select(p => p.ToFastVec2i())
                .Select(p => KeyValuePair.Create(p, this._mapDb.Underlying.GetMapPiece(p)))
                .Where(p => p.Value is not null)
                .ToDictionary();
            this._pieceUploader.Enqueue(mapPieces);
            this.Logger.Debug($"Sending {mapPieces.Count:N0} local-only piece(s) to the server");
        }
    }

    public override void Dispose()
    {
        MapDbSetMapPiecesPatch.MethodCalled -= this.onPiecesSaved;
        this._statusHud?.Dispose();
        this._statusHud = null;
        this._intgFastMap = null;
        this._reconciliationTimer?.Dispose();
        this._reconciliationTimer = null;
        this._harmony?.UnpatchAll();
        this._harmony = null;
        this._mapDb?.Dispose();
        this._mapDb = null;
        this._pieceUploader?.Dispose();
        this._pieceUploader = null;
    }
}
