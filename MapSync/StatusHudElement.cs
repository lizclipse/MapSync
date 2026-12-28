using System;

using Cairo;

using MapSync.Tools;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace MapSync;

public class StatusHudElement : HudElement
{
    public override bool Focusable => false;
    public override double DrawOrder => 0.2;
    public override double InputOrder => 2;

    public double SendRate
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.recompose();
        }
    }
    public double SendBytesLeft
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.OnActivity();
        }
    }
    public double ReceiveRate
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.recompose();
        }
    }
    public double ReceiveUncompressedBytesLeft
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.OnActivity();
        }
    }
    public double ReceiveCompressedBytesLeft
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.OnActivity();
        }
    }

    private const float DebounceTimeMs = 2_000;
    private const int DebounceCheckIntervalMs = 200;
    private const int ShowBytesLeftMin = 10 * 1024 * 1024; // 10MiB

    private readonly CompositeDisposable _disposables = [];
    private readonly ILogger _logger;
    private readonly ModLang _lang;
    private readonly BitmapRef _syncingImg;
    private readonly GameTimer _debounceTimer;
    private long _lastActivityMs = 0;

    private static readonly string SettingsMinimapPositionKey = "minimapHudPosition";

    public StatusHudElement(ICoreClientAPI capi, ILogger logger, ModLang lang) : base(capi)
    {
        this._logger = logger;
        this._lang = lang;
        this._syncingImg = capi.Assets.Get(SyncingAssetLoc).ToBitmap(capi);
        this._disposables.Add(this._syncingImg);
        this._debounceTimer = new(capi) { Interval = DebounceCheckIntervalMs, Repeat = true };
        this._debounceTimer.Elapsed += this.onDebounceCheck;
        this._disposables.Add(this._debounceTimer);
        this.compose();
        capi.Settings.AddWatcher<int>(SettingsMinimapPositionKey, this.onSettingsChange);
    }

    public void OnActivity()
    {
        this._lastActivityMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        this._debounceTimer.Start();
        this.compose();
        this.TryOpen();
    }

    public override void OnGuiOpened()
        => this._logger.Debug("Status HUD shown");

    public override void OnGuiClosed()
        => this._logger.Debug("Status HUD hidden");

    private void onDebounceCheck(float dt)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - this._lastActivityMs < DebounceTimeMs) return;

        this._debounceTimer.Cancel();
        this.TryClose();
    }

    private void onSettingsChange(int minimapPosition)
        => this.recompose();

    private void recompose()
    {
        if (this.IsOpened()) this.compose();
    }

    private void compose()
    {
        var dialogBounds = ElementStdBounds.AutosizedMainDialog
            .WithAlignment(this.getMinimapPosition(out double offsetX, out double offsetY))
            .WithFixedAlignmentOffset(offsetX, offsetY);

        var bgBounds = ElementStdBounds.DialogBackground()
            .WithFixedPadding(2);

        var iconBounds = ElementBounds.FixedSize(EnumDialogArea.CenterMiddle, 20, 20);
        bgBounds.WithChild(iconBounds);

        var txtUp = this._lang.Get(
            $"status_hud_send_rate{(this.SendBytesLeft >= ShowBytesLeftMin ? "_with_total" : "")}",
            this.SendRate.ToSizeFormat(),
            this.SendBytesLeft.ToSizeFormat()
        );

        var txtDown = this._lang.Get(
            $"status_hud_receive_rate{(this.ReceiveUncompressedBytesLeft >= ShowBytesLeftMin ? "_with_total" : "")}",
            this.ReceiveRate.ToSizeFormat(),
            this.ReceiveCompressedBytesLeft.ToSizeFormat(),
            Extensions.DateSavingRate(
                compressed: this.ReceiveCompressedBytesLeft,
                uncompressed: this.ReceiveUncompressedBytesLeft
            )
        );

        this.SingleComposer = this.capi.Gui.CreateCompo($"{Constants.Prefix} Status", dialogBounds)
            .AddShadedDialogBG(bgBounds, withTitleBar: false, strokeWidth: 0)
            .AddStaticCustomDraw(iconBounds, this.onSyncingImageDraw)
            .AddHoverText(
                this._lang.Get("status_hud_syncing_hover", txtUp, txtDown),
                CairoFont.WhiteDetailText(), 220, iconBounds.FlatCopy()
            )
            .Compose();
    }

    private void onSyncingImageDraw(Context ctx, ImageSurface surface, ElementBounds bounds)
        => surface.Image(
            this._syncingImg,
            (int)bounds.drawX, (int)bounds.drawY, (int)bounds.InnerWidth, (int)bounds.InnerHeight
        );

    // Shamelessly nabbed from
    // https://github.com/anegostudios/vsessentialsmod/blob/81c063ad7237bf743cd816451a5473061cbc09d8/Systems/WorldMap/GuiDialogWorldMap.cs#L431-L445
    private EnumDialogArea getMinimapPosition(out double offsetX, out double offsetY)
    {
        EnumDialogArea position;
        offsetX = GuiStyle.DialogToScreenPadding;
        offsetY = GuiStyle.DialogToScreenPadding + 230;
        switch (this.capi.Settings.Int[SettingsMinimapPositionKey])
        {
            case 1: position = EnumDialogArea.LeftTop; break;
            case 2: position = EnumDialogArea.LeftBottom; offsetY = -offsetY; break;
            case 3: position = EnumDialogArea.RightBottom; offsetX = -offsetX; offsetY = -offsetY; break;
            default: position = EnumDialogArea.RightTop; offsetX = -offsetX; break;
        }

        return position;
    }

    public override void Dispose()
    {
        this._disposables.Dispose();
        base.Dispose();
    }

    private static readonly AssetLocation SyncingAssetLoc = new(
        Constants.Domain, $"{Constants.AssetsTextures}/arrows-rotate-solid.png"
    );
}
