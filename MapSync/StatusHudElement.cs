using Cairo;

namespace MapSync;

public class StatusHudElement : HudElement
{
    public override bool Focusable => false;
    public override double DrawOrder => 0.2;
    public override double InputOrder => 0.6; // Just below the HUD map

    public double SendRate
    {
        get; set
        {
            if (value.IsEqualTo(field)) return;
            field = value;
            this.updateHoverText();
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
            this.updateHoverText();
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

    private const long DebounceTimeMs = 2_000;
    private const int DebounceCheckIntervalMs = 200;
    private const int ShowBytesLeftMin = 1 * 1024 * 1024; // 1MiB
    private const double IconSize = 20;
    private const double IconPadding = 2;

    private readonly CompositeDisposable _disposables = [];
    private readonly ILogger _logger;
    private readonly ModLang _lang;
    private readonly BitmapRef _syncingImg;
    private readonly GuiDialogWorldMap _mapDialog;
    private readonly GameTimer _debounceTimer;
    private long _lastActivityMs = 0;

    private static readonly string SettingsMinimapPositionKey = "minimapHudPosition";

    public StatusHudElement(ICoreClientAPI capi, ILogger logger, ModLang lang) : base(capi)
    {
        this._logger = logger;
        this._lang = lang;
        this._syncingImg = capi.Assets.Get(SyncingAssetLoc).ToBitmap(capi);
        this._disposables.Add(this._syncingImg);
        this._mapDialog = this.capi.ModLoader
            .GetModSystem<WorldMapManager>()?.worldMapDlg
             ?? throw new MissingFieldException("Map dialog missing");

        this._debounceTimer = new(capi) { Interval = DebounceCheckIntervalMs, Repeat = true };
        this._debounceTimer.Elapsed += this.onDebounceCheck;
        this._disposables.Add(this._debounceTimer);

        this.compose();
        capi.Settings.AddWatcher<int>(SettingsMinimapPositionKey, this.onSettingsChange);
        this._mapDialog.OnOpened += this.onMapDialogOpened;
    }

    public void OnActivity()
    {
        if (!this.capi.EnsureMainThread(this.OnActivity)) return;

        this._lastActivityMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        this._debounceTimer.Start();
        this.updateHoverText();
        this.TryOpen();
    }

    public override void OnGuiOpened()
        => this._logger.VerboseDebug("Status HUD shown");

    public override void OnGuiClosed()
        => this._logger.VerboseDebug("Status HUD hidden");

    private void onDebounceCheck(GameTimer sender, GameTimer.ElapsedEventArgs args)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - this._lastActivityMs < DebounceTimeMs) return;

        this._debounceTimer.Cancel();
        this.TryClose();
    }

    private void onMapDialogOpened()
        => this.compose();

    private void onSettingsChange(int minimapPosition)
        => this.compose();

    private void updateHoverText()
    {
        if (!this.capi.EnsureMainThread(this.updateHoverText)) return;

        var txtMain = this._lang.Get("status_hud_syncing_hover");

        var txtUp = this._lang.Get(
            $"status_hud_send_rate{(this.SendBytesLeft >= ShowBytesLeftMin ? "_with_total" : "")}",
            this.SendRate.ToSizeFormat(),
            this.SendBytesLeft.ToSizeFormat()
        );

        var txtDown = this._lang.Get(
            $"status_hud_receive_rate{(this.ReceiveCompressedBytesLeft >= ShowBytesLeftMin ? "_with_total" : "")}",
            this.ReceiveRate.ToSizeFormat(),
            this.ReceiveCompressedBytesLeft.ToSizeFormat(),
            Extensions.DateSavingRate(
                compressed: this.ReceiveCompressedBytesLeft,
                uncompressed: this.ReceiveUncompressedBytesLeft
            )
        );

        this.SingleComposer
            .GetHoverText(KeyHoverText)
            .SetNewText(string.Join("\n", [txtMain, txtUp, txtDown]));
    }

    private void compose()
    {
        if (!this.capi.EnsureMainThread(this.compose)) return;

        this.SingleComposer?.Dispose();

        var mapBounds = this._mapDialog.SingleComposer.Bounds;
        var dialogBounds = new ElementBounds
        {
            ParentBounds = mapBounds,
            BothSizing = ElementSizing.FitToChildren,
        };

        var iconBounds = ElementBounds.FixedSize(EnumDialogArea.CenterMiddle, IconSize, IconSize);
        ElementBounds? bgBounds = null;

        var rescale = 1.0 / RuntimeEnv.GUIScale;
        var offset = IconSize + (IconPadding * 2);
        if (this._mapDialog.DialogType == EnumDialogType.HUD)
        {
            var topOffset = this._mapDialog.DialogType == EnumDialogType.Dialog
                ? GuiStyle.TitleBarHeight : 0;
            switch (this.capi.Settings.Int[SettingsMinimapPositionKey])
            {
                case 1: // Left Top
                    dialogBounds.fixedX = 0;
                    dialogBounds.fixedY = topOffset;
                    break;
                case 2: // Left Bottom
                    dialogBounds.fixedX = 0;
                    dialogBounds.fixedY = (mapBounds.InnerHeight * rescale) - offset;
                    break;
                case 3: // Right Bottom
                    dialogBounds.fixedX = (mapBounds.InnerWidth * rescale) - offset;
                    dialogBounds.fixedY = (mapBounds.InnerHeight * rescale) - offset;
                    break;
                default: // Right top
                    dialogBounds.fixedX = (mapBounds.InnerWidth * rescale) - offset;
                    dialogBounds.fixedY = topOffset;
                    break;
            }

            bgBounds = ElementStdBounds.DialogBackground()
                .WithFixedPadding(IconPadding)
                .WithChild(iconBounds);
        }
        else
        {
            dialogBounds.fixedX = (mapBounds.InnerWidth * rescale) - IconSize - 65;
            dialogBounds.fixedY = (GuiStyle.TitleBarHeight - IconSize) / 2;
        }

        this.SingleComposer = this.capi.Gui.CreateCompo($"{Constants.Prefix} Status", dialogBounds)
            .AddIf(bgBounds is not null)
                .AddShadedDialogBG(bgBounds, withTitleBar: false, strokeWidth: 0)
            .EndIf()
            .AddStaticCustomDraw(iconBounds, this.onSyncingImageDraw)
            .AddAutoSizeHoverText(
                this._lang.Get("status_hud_syncing_hover"),
                CairoFont.WhiteDetailText(), 300, iconBounds.FlatCopy(), KeyHoverText
            );
        this.SingleComposer.GetHoverText(KeyHoverText).ZPosition = 1100f;

        this.SingleComposer.Compose();
    }

    private void onSyncingImageDraw(Context ctx, ImageSurface surface, ElementBounds bounds)
        => surface.Image(
            this._syncingImg,
            (int)bounds.drawX, (int)bounds.drawY, (int)bounds.InnerWidth, (int)bounds.InnerHeight
        );

    public override void Dispose()
    {
        this._disposables.Dispose();
        base.Dispose();
    }

    private static readonly string KeyHoverText = "hover_text";

    private static readonly AssetLocation SyncingAssetLoc = new(
        Constants.Domain, $"{Constants.AssetsTextures}/arrows-rotate-solid.png"
    );
}
