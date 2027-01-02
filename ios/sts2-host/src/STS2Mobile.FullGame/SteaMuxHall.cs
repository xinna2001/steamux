using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using STS2Mobile.GamePatcher;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Cloud;
using STS2Mobile.Steam.Depot;
using STS2Mobile.Steam.Workshop;

namespace STS2Mobile.FullGame;

/// <summary>
/// SteaMux Spatial Obsidian UI on iOS (Godot 4.5.1 + PingFang SC + Cached Anti-Aliased Vector Icons).
/// Aligned 1:1 with final-approved-v1 mockups 01-06:
/// - 01 Poster Wall (2-col clean 2:3 Steam posters, cyan filter chips, sculpted S brand header + ARMux update pill)
/// - 02 Banner + 3-Col Squircle Grid
/// - 03/05 Game Detail (full-bleed hero with smooth vertical fade, compact &lt; 游戏库 pill, overlapping 2:3 mini poster,
///   emerald ▶ 开始游戏 transforming in-place into dark-emerald download card, borderless monoline 3-action card)
/// - 06 Import &amp; Settings (faded hero header strip, emerald local-save card, manual Cloud, 10-slot Backups, ZIP import/export)
/// - 07/08 Stacked 2-row Cloud Replace Confirmation Sheet with ShieldCheck note
/// - 09 Mod Config &amp; 10/11 Browse Mods (Workshop + Nexus Mods)
/// - 12 Scoped One-Tap Update Sheet with left emerald checkboxes
/// - 16 Account &amp; Settings with cyan UserCircle avatar + ARMux-style dual-origin SideStore self-updater
/// </summary>
public sealed partial class SteaMuxHall : Control
{
    private enum HallScreen
    {
        Library,
        GameDetail,
        ImportAndSettings,
        ModConfig,
        BrowseMods,
        AccountAndSettings,
    }

    private static readonly Color BgCanvas = new("05080e");
    private static readonly Color BgCard = new("0d141e");
    private static readonly Color BgSheetCard = new("111a27");
    private static readonly Color BgElevated = new("152030");
    private static readonly Color BgInput = new("091018");
    private static readonly Color BorderSubtle = new("1a2738");
    private static readonly Color BorderHairline = new("162232");
    private static readonly Color BorderSheet = new("1f2e42");

    private static readonly Color Emerald = new("2ecc8f");
    private static readonly Color EmeraldDarkInk = new("04140d");
    private static readonly Color EmeraldCardBg = new("091e18");
    private static readonly Color EmeraldCardBorder = new("1b4d3b");

    private static readonly Color Cyan = new("38bdf8");
    private static readonly Color CyanChipBg = new("0e2439");
    private static readonly Color CyanSegmentBg = new("10273d");
    private static readonly Color CyanPillBorder = new("25638f");

    private static readonly Color Amber = new("f59e0b");
    private static readonly Color IconMonoline = new("cbd5e1");
    private static readonly Color InkPrimary = new("f8fafc");
    private static readonly Color InkSecondary = new("94a3b8");
    private static readonly Color InkMuted = new("64748b");
    private static readonly Color Danger = new("ff453a");

    private const int SidePad = 44;

    private readonly Launcher _launcher;
    private readonly EdgeSwipeDetector _edgeSwipe = new();
    private HallScreen _screen = HallScreen.Library;
    private HallScreen _lastRebuiltScreen = HallScreen.Library;
    private uint _selectedAppId = 2868840;
    private WorkshopBrowseSort _workshopSort = WorkshopBrowseSort.Trend;
    private int _workshopPage = 1;
    private int _workshopTotal;
    private bool _workshopLoadingMore;
    private string _workshopQuery = "";
    private string? _workshopStatusNote;
    private int _workshopRequestToken = 1;
    private IReadOnlyList<WorkshopItem> _workshopItems = [];
    private HashSet<ulong> _workshopInstalledIds = [];
    private ulong? _openWorkshopDetailItemId;

    private NexusBrowseSort _nexusSort = NexusBrowseSort.Endorsements;
    private int _nexusOffset;
    private int _nexusTotal;
    private bool _nexusLoadingMore;
    private string _nexusQuery = "";
    private string? _nexusStatusNote;
    private int _nexusRequestToken = 1;
    private IReadOnlyList<SteaMuxNexusModEntry> _nexusItems = [];
    private HashSet<int> _nexusInstalledIds = [];

    private bool _isAuthSheetOpen;
    private bool _isSelfUpdateSheetOpen;
    private string? _tourVersionLabel;

    // Saved Library scroll & Spatial Shared-Element Card <-> Fullscreen Hero Morph
    private int _savedLibraryScrollVertical;
    private int _workshopSortScrollH;
    private int _nexusSortScrollH;
    private readonly Dictionary<uint, (Control Card, int Radius)> _libraryCardRefs = new();
    private (uint AppId, Control Card, int Radius)? _libraryFeaturedBannerRef;
    private bool _openedFromFeaturedBanner;
    private uint _heroMorphClosingAppId;
    private Control _heroMorphLayer = null!;
    private ColorRect _heroMorphScrim = null!;
    private PanelContainer _heroMorphCard = null!;
    private StyleBoxFlat _heroMorphCardStyle = null!;
    private TextureRect _heroMorphPosterRect = null!;
    private TextureRect _heroMorphHeroRect = null!;
    private TextureRect _heroMorphFadeRect = null!;
    private Label _heroMorphTitleLbl = null!;
    private bool _heroMorphActive;
    private bool _heroMorphExpanding;
    private double _heroMorphElapsed;
    private double _heroMorphDuration = 0.30;
    private Rect2 _heroMorphStartRect;
    private Rect2 _heroMorphEndRect;
    private float _heroMorphStartRadius;
    private float _heroMorphEndRadius;

    private float _safeTopInset = 76f;
    private float _safeBottomInset = 36f;
    private float _lastKeyboardPx = -1f;
    private float _lastSheetContentMinY = -1f;
    private Vector2 _lastSheetCanvasSize = Vector2.Zero;
    private double _toastRemainingSec;

    private VBoxContainer _mainStack = null!;
    private Control _floatingBackLayer = null!;
    private MarginContainer _toastWrap = null!;
    private PanelContainer _toastBanner = null!;
    private Label _toastLabel = null!;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _pageBody = null!;
    private ColorRect _bottomNavSep = null!;
    private MarginContainer _bottomNavWrap = null!;
    private HBoxContainer _bottomNav = null!;

    // Live-updated widgets during in-place download (Screen 05)
    private ProgressBar? _inlineDownloadBar;
    private Label? _inlineDownloadTitleLabel;
    private Label? _inlineDownloadPctLabel;
    private Label? _inlineDownloadDetailLabel;

    // Centered floating modal card layer (dynamically avoids iOS keyboard + Chinese candidate bar)
    private Control _sheetLayer = null!;
    private MarginContainer _sheetViewportBox = null!;
    private VBoxContainer _sheetAlign = null!;
    private PanelContainer _sheetPanel = null!;
    private ScrollContainer _sheetScroll = null!;
    private VBoxContainer _sheetContent = null!;
    private LineEdit? _authUserEdit;
    private LineEdit? _authPassEdit;
    private bool _authKeepSignedIn = true;
    private bool _authInputsLocked;
    private Action<bool>? _authKeepSignedInSetEditable;
    private HBoxContainer? _authStatusRow;
    private Label? _authStatusLabel;
    private Control? _authRetryPill;
    private VBoxContainer? _authGuardBox;
    private LineEdit? _authGuardEdit;
    private Control? _authSubmitButton;

    // Full-screen busy overlay
    private Control _busyOverlay = null!;
    private Control _launchBackdrop = null!;
    private TextureRect _launchArt = null!;
    private Control _busyCard = null!;
    private StyleBoxFlat _standardBusyStyle = null!;
    private StyleBoxFlat _launchStyle = null!;
    private Label _busyLabel = null!;
    private Label _busyHeading = null!;
    private Label _busyPercent = null!;
    private ProgressBar _busyProgress = null!;
    private bool _busyCancelling;
    private Control? _inlineDownloadStack;
    private bool _preparingEffects;
    private Control? _detailActions;
    private Control _cancelBusyBtn = null!;

    public SteaMuxHall()
    {
        _launcher = null!;
    }

    public SteaMuxHall(Launcher launcher)
    {
        _launcher = launcher;
        _selectedAppId = SteaMuxCatalog.Contains(launcher.HallPrefs.LastSelectedAppId)
            ? launcher.HallPrefs.LastSelectedAppId
            : 2868840;
        AnchorRight = 1;
        AnchorBottom = 1;
        DeviceAppearance.SetOverride(LauncherAppearanceMode.Dark);
        Theme = LauncherTheme.CreateDark();
        BuildShell();
        Rebuild();
    }

    public override void _Ready()
    {
        SetProcess(true);
        string tourDir = OS.GetEnvironment("STEAMUX_TOUR_DIR");
        if (!string.IsNullOrWhiteSpace(tourDir))
        {
            RunAutomatedVisualTourAsync(tourDir).FireAndForget("SteaMux visual tour");
        }
    }

    public override void _Process(double delta)
    {
        if (_heroMorphActive && _heroMorphLayer != null)
        {
            if (!_heroMorphExpanding && _screen == HallScreen.Library)
            {
                int targetScroll = Math.Max(0, _savedLibraryScrollVertical);
                if (targetScroll > 0 && _scroll.ScrollVertical != targetScroll)
                {
                    var vbar = _scroll.GetVScrollBar();
                    double minBodyH = _pageBody.GetCombinedMinimumSize().Y;
                    if (minBodyH > vbar.MaxValue)
                        vbar.MaxValue = minBodyH;
                    _scroll.ScrollVertical = targetScroll;
                    int appliedScroll = _scroll.ScrollVertical;
                    if (appliedScroll > 0 && MathF.Abs(_pageBody.Position.Y + appliedScroll) > 0.5f)
                        _pageBody.Position = new Vector2(_pageBody.Position.X, -appliedScroll);
                }
                if (ResolveLibraryReturnTarget(_heroMorphClosingAppId) is { } liveTarget &&
                    TryCaptureControlRectInHall(liveTarget.Card) is { } liveRect)
                {
                    _heroMorphEndRect = liveRect;
                    _heroMorphEndRadius = liveTarget.Radius;
                }
            }

            _heroMorphElapsed += Math.Min(delta, 0.05);
            float t = Math.Clamp((float)(_heroMorphElapsed / Math.Max(0.01, _heroMorphDuration)), 0f, 1f);
            float ease = 1f - MathF.Pow(1f - t, 3f);

            Vector2 pos = _heroMorphStartRect.Position.Lerp(_heroMorphEndRect.Position, ease);
            Vector2 size = _heroMorphStartRect.Size.Lerp(_heroMorphEndRect.Size, ease);
            _heroMorphCard.Position = pos;
            _heroMorphCard.CustomMinimumSize = size;
            _heroMorphCard.Size = size;

            int radius = Math.Max(0, (int)MathF.Round(Mathf.Lerp(_heroMorphStartRadius, _heroMorphEndRadius, ease)));
            _heroMorphCardStyle.CornerRadiusTopLeft = radius;
            _heroMorphCardStyle.CornerRadiusTopRight = radius;
            _heroMorphCardStyle.CornerRadiusBottomLeft = radius;
            _heroMorphCardStyle.CornerRadiusBottomRight = radius;

            float heroAlpha = _heroMorphExpanding ? ease : (1f - ease);
            _heroMorphHeroRect.Modulate = new Color(1f, 1f, 1f, heroAlpha);
            _heroMorphPosterRect.Modulate = new Color(1f, 1f, 1f, 1f - heroAlpha * 0.85f);
            _heroMorphFadeRect.Modulate = new Color(1f, 1f, 1f, 0.35f + 0.65f * heroAlpha);
            _heroMorphTitleLbl.Modulate = new Color(1f, 1f, 1f, _heroMorphExpanding ? (1f - Math.Clamp(t * 1.6f, 0f, 1f)) : Math.Clamp((1f - t) * 1.4f, 0f, 1f));

            float mainAlpha = _heroMorphExpanding
                ? Math.Clamp((t - 0.18f) / 0.82f, 0f, 1f)
                : Math.Clamp(0.32f + 0.68f * ease, 0f, 1f);
            _mainStack.Modulate = new Color(1f, 1f, 1f, mainAlpha);
            _floatingBackLayer.Modulate = new Color(1f, 1f, 1f, _heroMorphExpanding ? Math.Clamp((t - 0.35f) / 0.65f, 0f, 1f) : 0f);
            _heroMorphScrim.Color = new Color(0.02f, 0.03f, 0.06f, (1f - ease) * (_heroMorphExpanding ? 0.56f : 0.42f));

            if (t >= 1f)
            {
                _heroMorphActive = false;
                _heroMorphLayer.Visible = false;
                _mainStack.Modulate = Colors.White;
                _floatingBackLayer.Modulate = Colors.White;
                if (!_heroMorphExpanding && _screen == HallScreen.Library)
                {
                    _scroll.ScrollVertical = _savedLibraryScrollVertical;
                }
            }
        }

        if (_toastWrap != null && _toastWrap.Visible)
        {
            _toastRemainingSec -= delta;
            if (_toastRemainingSec <= 0)
            {
                _toastWrap.Visible = false;
                _toastWrap.Modulate = Colors.White;
            }
            else if (_toastRemainingSec < 0.28)
            {
                float alpha = Math.Clamp((float)(_toastRemainingSec / 0.28), 0f, 1f);
                _toastWrap.Modulate = new Color(1f, 1f, 1f, alpha);
            }
        }

        if (_sheetLayer != null && _sheetLayer.Visible)
        {
            UpdateSheetKeyboardLayout(force: false);
        }
    }

    public bool CanNavigateBack => _screen is HallScreen.GameDetail or HallScreen.ImportAndSettings or HallScreen.ModConfig or HallScreen.BrowseMods;

    public void NavigateBack()
    {
        if (_heroMorphActive) return;
        switch (_screen)
        {
            case HallScreen.BrowseMods:
                _screen = HallScreen.ModConfig;
                _scroll.ScrollVertical = 0;
                Rebuild();
                break;
            case HallScreen.ModConfig:
            case HallScreen.ImportAndSettings:
                _screen = HallScreen.GameDetail;
                _scroll.ScrollVertical = 0;
                Rebuild();
                break;
            case HallScreen.GameDetail:
                CloseGameDetailToLibraryWithMorph();
                break;
        }
    }

    public void HandleEdgeSwipe(InputEvent @event)
    {
        if (_busyOverlay != null && _busyOverlay.Visible)
        {
            _edgeSwipe.Reset();
            return;
        }
        bool modalOpen = _sheetLayer != null && _sheetLayer.Visible;
        if (!modalOpen && !CanNavigateBack)
        {
            _edgeSwipe.Reset();
            return;
        }

        if (@event is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                _edgeSwipe.OnTouchDown(touch.Index, touch.Position.X, touch.Position.Y, 0f);
            }
            else if (_edgeSwipe.OnTouchUp(touch.Index, touch.Position.X, touch.Position.Y))
            {
                if (modalOpen) CloseSheet();
                else NavigateBack();
                GetViewport().SetInputAsHandled();
            }
        }
        else if (@event is InputEventScreenDrag drag)
        {
            _edgeSwipe.OnDrag(drag.Index, drag.Position.X, drag.Position.Y);
        }
    }

    internal void OnAppResumed()
    {
        UpdateSafeInsets();
        _launcher.SelfUpdater.StartCheck();
        Rebuild();
    }

    private void BuildShell()
    {
        UpdateSafeInsets();

        var bg = new ColorRect
        {
            Color = BgCanvas,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(bg);

        _mainStack = new VBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _mainStack.AddThemeConstantOverride("separation", 0);
        AddChild(_mainStack);

        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ScrollDeadzone = 24,
        };
        _scroll.ScrollStarted += () => CancelPressedButtonsIn(_pageBody);
        _scroll.GetVScrollBar().ValueChanged += _ => OnMainScrollValueChanged();
        _mainStack.AddChild(_scroll);

        _pageBody = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
        };
        _pageBody.AddThemeConstantOverride("separation", 28);
        _scroll.AddChild(_pageBody);

        _bottomNavSep = new ColorRect
        {
            Color = BorderHairline,
            CustomMinimumSize = new Vector2(0, 2),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _mainStack.AddChild(_bottomNavSep);

        _bottomNavWrap = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _bottomNav = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, 134),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _bottomNavWrap.AddChild(_bottomNav);
        _mainStack.AddChild(_bottomNavWrap);

        // Non-scrolling pinned top-left Back button overlay (>= 44pt / 128px hit target, never scrolls away!)
        _floatingBackLayer = new Control
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_floatingBackLayer);

        // Shared-Element Card <-> Full-Screen Hero Morph Layer (blocks duplicate rapid taps while animating!)
        _heroMorphLayer = new Control
        {
            Visible = false,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _heroMorphScrim = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.06f, 0.5f),
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _heroMorphLayer.AddChild(_heroMorphScrim);

        _heroMorphCard = new PanelContainer
        {
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _heroMorphCardStyle = new StyleBoxFlat
        {
            BgColor = BgCard,
            BorderColor = BorderSubtle,
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 28,
            CornerRadiusTopRight = 28,
            CornerRadiusBottomLeft = 28,
            CornerRadiusBottomRight = 28,
            AntiAliasing = true,
            AntiAliasingSize = 1.5f,
        };
        _heroMorphCard.AddThemeStyleboxOverride("panel", _heroMorphCardStyle);

        var morphInner = new Control
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _heroMorphPosterRect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _heroMorphHeroRect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _heroMorphFadeRect = new TextureRect
        {
            Texture = SteaMuxIcons.GetHeroFadeTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var morphTitlePad = new MarginContainer
        {
            AnchorTop = 1,
            AnchorRight = 1,
            AnchorBottom = 1,
            OffsetTop = -96,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        morphTitlePad.AddThemeConstantOverride("margin_left", 28);
        morphTitlePad.AddThemeConstantOverride("margin_right", 28);
        morphTitlePad.AddThemeConstantOverride("margin_bottom", 22);
        _heroMorphTitleLbl = MakeLabel("", 38, InkPrimary, bold: true);
        _heroMorphTitleLbl.VerticalAlignment = VerticalAlignment.Bottom;
        morphTitlePad.AddChild(_heroMorphTitleLbl);

        morphInner.AddChild(_heroMorphPosterRect);
        morphInner.AddChild(_heroMorphHeroRect);
        morphInner.AddChild(_heroMorphFadeRect);
        morphInner.AddChild(morphTitlePad);
        _heroMorphCard.AddChild(morphInner);
        _heroMorphLayer.AddChild(_heroMorphCard);
        AddChild(_heroMorphLayer);

        // Sleek Non-Blocking Auto-Dismissing Pill Toast (MouseFilter.Ignore throughout; clears Back & primary CTA!)
        _toastWrap = new MarginContainer
        {
            Visible = false,
            AnchorRight = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var toastCenter = new CenterContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _toastBanner = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _toastBanner.AddThemeStyleboxOverride("panel", Box(new Color(0.05f, 0.14f, 0.11f, 0.95f), Emerald, 2, 99, 32, 16));
        _toastLabel = MakeLabel("", 29, InkPrimary, bold: true, wrap: true);
        _toastLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _toastLabel.CustomMinimumSize = new Vector2(0, 0);
        _toastBanner.AddChild(_toastLabel);
        toastCenter.AddChild(_toastBanner);
        _toastWrap.AddChild(toastCenter);
        AddChild(_toastWrap);

        // Centered Floating Obsidian Modal Card Layer (88% width, 4 rounded corners, zero grabber, keyboard-aware)
        _sheetLayer = new Control
        {
            Visible = false,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        var sheetDimBackdrop = new ColorRect
        {
            Color = new Color(0.01f, 0.02f, 0.04f, 0.78f),
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _sheetLayer.AddChild(sheetDimBackdrop);

        var dimmer = new Button
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Flat = true,
            FocusMode = FocusModeEnum.None,
        };
        var emptyDimStyle = new StyleBoxEmpty();
        foreach (string st in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            dimmer.AddThemeStyleboxOverride(st, emptyDimStyle);
        dimmer.Pressed += CloseSheet;
        _sheetLayer.AddChild(dimmer);

        _sheetViewportBox = new MarginContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _sheetAlign = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _sheetPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Stop,
        };
        var sheetStyle = new StyleBoxFlat
        {
            BgColor = new Color("0f1723"),
            BorderColor = new Color("223247"),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 40,
            CornerRadiusTopRight = 40,
            CornerRadiusBottomLeft = 40,
            CornerRadiusBottomRight = 40,
            ContentMarginLeft = 40,
            ContentMarginRight = 40,
            ContentMarginTop = 34,
            ContentMarginBottom = 38,
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = 28,
            AntiAliasing = true,
            AntiAliasingSize = 1.5f,
        };
        _sheetPanel.AddThemeStyleboxOverride("panel", sheetStyle);

        _sheetScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ScrollDeadzone = 20,
        };
        _sheetScroll.ScrollStarted += () => CancelPressedButtonsIn(_sheetContent);
        _sheetContent = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
        };
        _sheetContent.AddThemeConstantOverride("separation", 24);
        _sheetScroll.AddChild(_sheetContent);
        _sheetPanel.AddChild(_sheetScroll);
        _sheetAlign.AddChild(_sheetPanel);
        _sheetViewportBox.AddChild(_sheetAlign);
        _sheetLayer.AddChild(_sheetViewportBox);
        AddChild(_sheetLayer);

        // One compact panel for startup, verified transfers, imports and other background work.
        // Only show numbers for operations that report real progress.
        _busyOverlay = new Control
        {
            Visible = false, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Stop,
        };
        _busyOverlay.AddChild(new ColorRect
        {
            Color = new Color(0.014f, 0.028f, 0.05f, 0.68f), AnchorRight = 1, AnchorBottom = 1,
        });
        // Cover the portrait hall before requesting a landscape surface. KeepAspectCovered
        // crops the existing banner instead of stretching the portrait UI during rotation.
        _launchBackdrop = new ColorRect
        {
            Visible = false, AnchorRight = 1, AnchorBottom = 1, Color = BgCanvas, ClipContents = true,
        };
        _launchArt = new TextureRect
        {
            AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, Modulate = new Color(1, 1, 1, 0.33f),
        };
        _launchBackdrop.AddChild(_launchArt);
        _launchBackdrop.AddChild(new TextureRect
        {
            Texture = SteaMuxIcons.GetHeroFadeTexture(), AnchorRight = 1, AnchorBottom = 1,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
        });
        _busyOverlay.AddChild(_launchBackdrop);
        var busyCenter = new CenterContainer { AnchorRight = 1, AnchorBottom = 1 };
        var busyCard = new PanelContainer { CustomMinimumSize = new Vector2(882, 0) };
        var busyStyle = Box(BgCard, BorderSheet, 2, 52, 52, 46);
        busyStyle.ShadowSize = 40;
        busyStyle.ShadowColor = new Color(0, 0, 0, 0.28f);
        busyStyle.ShadowOffset = new Vector2(0, 16);
        _busyCard = busyCard;
        _standardBusyStyle = busyStyle;
        _launchStyle = Box(Colors.Transparent, Colors.Transparent, 0, 0, 52, 46);
        busyCard.AddThemeStyleboxOverride("panel", busyStyle);
        var busyStack = new VBoxContainer();
        busyStack.AddThemeConstantOverride("separation", 24);
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 14);
        line.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.BrandS, Emerald, 44));
        var wordmark = MakeLabel("SteaMux", 35, Emerald, bold: true);
        wordmark.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(wordmark);
        _busyPercent = MakeLabel("", 35, InkPrimary, bold: true);
        line.AddChild(_busyPercent);
        busyStack.AddChild(line);
        _busyHeading = MakeLabel("正在处理", 46, InkPrimary, bold: true, wrap: true);
        busyStack.AddChild(_busyHeading);
        _busyLabel = MakeLabel("请稍候", 36, InkSecondary, wrap: true);
        _busyLabel.MaxLinesVisible = 4;
        _busyLabel.CustomMinimumSize = new Vector2(0, 52);
        busyStack.AddChild(_busyLabel);
        _busyProgress = MakeProgressBar(12);
        busyStack.AddChild(_busyProgress);
        _cancelBusyBtn = MakeSheetCancelTextButton("取消", () =>
        {
            _busyCancelling = true;
            _busyHeading.Text = "正在取消";
            _busyLabel.Text = "正在结束当前操作，请稍候";
            _busyPercent.Visible = false;
            _busyProgress.Indeterminate = true;
            _cancelBusyBtn.Visible = false;
            _launcher.HallCancelActiveOperation();
        });
        busyStack.AddChild(_cancelBusyBtn);
        busyCard.AddChild(busyStack);
        busyCenter.AddChild(busyCard);
        _busyOverlay.AddChild(busyCenter);
        AddChild(_busyOverlay);

        SyncSafeMarginContainers();
    }

    private void UpdateSafeInsets()
    {
        Vector2 canvas = IsInsideTree() ? GetViewportRect().Size : Vector2.Zero;
        if (canvas.X <= 0) canvas = new Vector2(1080, 1920);
        Vector2I win = DisplayServer.WindowGetSize();
        Rect2I safe = DisplayServer.GetDisplaySafeArea();
        float scale = win.X > 0 ? canvas.X / win.X : 1f;
        float top = safe.Size.Y > 0 && win.Y > 0 ? safe.Position.Y * scale : 72f;
        float bottom = safe.Size.Y > 0 && win.Y > 0 ? (win.Y - safe.End.Y) * scale : 34f;
        double nativeTop = SafeAreaCanvas.TopInset();
        if (nativeTop > 0 && canvas.Y > 0) top = MathF.Max(top, (float)(nativeTop * canvas.Y));

        _safeTopInset = Math.Clamp(top, 36f, 168f);
        _safeBottomInset = Math.Clamp(bottom, 18f, 96f);
    }

    private void SyncSafeMarginContainers()
    {
        if (_bottomNavWrap != null)
        {
            _bottomNavWrap.AddThemeConstantOverride("margin_left", 24);
            _bottomNavWrap.AddThemeConstantOverride("margin_right", 24);
            _bottomNavWrap.AddThemeConstantOverride("margin_top", 4);
            _bottomNavWrap.AddThemeConstantOverride("margin_bottom", (int)_safeBottomInset);
        }
        if (_toastWrap != null)
        {
            _toastWrap.AddThemeConstantOverride("margin_left", 68);
            _toastWrap.AddThemeConstantOverride("margin_right", 68);
            _toastWrap.AddThemeConstantOverride("margin_top", (int)_safeTopInset + 148);
        }
    }

    public void ShowBannerToast(string message, bool isError)
    {
        bool longText = message.Length > 26;
        _toastLabel.AutowrapMode = longText ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        _toastLabel.CustomMinimumSize = new Vector2(longText ? 760 : 0, 0);
        _toastLabel.Text = message;
        _toastBanner.AddThemeStyleboxOverride("panel", Box(
            isError ? new Color(0.18f, 0.07f, 0.09f, 0.95f) : new Color(0.05f, 0.14f, 0.11f, 0.95f),
            isError ? Danger : Emerald,
            2, longText ? 32 : 99, 32, 16));
        _toastRemainingSec = 2.25;
        _toastWrap.Modulate = Colors.White;
        _toastWrap.Visible = true;
    }

    private static ProgressBar MakeProgressBar(float height)
    {
        var bar = new ProgressBar
        {
            MinValue = 0, MaxValue = 1, Step = 0, ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore,
        };
        bar.AddThemeStyleboxOverride("background", Box(new Color("13382c"), Colors.Transparent, 0, 6, 0, 0));
        bar.AddThemeStyleboxOverride("fill", Box(Emerald, Colors.Transparent, 0, 6, 0, 0));
        return bar;
    }

    public void SetBusyOverlay(string? status, bool cancellable = true, string? heading = null, double? fraction = null)
    {
        if (string.IsNullOrEmpty(status))
        {
            _busyOverlay.Visible = false;
            _busyProgress.Indeterminate = false;
            _busyCancelling = false;
            return;
        }
        if (_busyCancelling) return;
        if (_launchBackdrop.Visible)
        {
            _launchBackdrop.Visible = false;
            _busyCard.AddThemeStyleboxOverride("panel", _standardBusyStyle);
        }
        _busyHeading.Visible = !string.IsNullOrEmpty(heading);
        _busyHeading.Text = heading ?? "";
        _busyLabel.Text = status.TrimEnd('.', '…');
        _busyLabel.AddThemeColorOverride("font_color", _busyHeading.Visible ? InkSecondary : InkPrimary);
        _busyPercent.Visible = fraction.HasValue;
        _busyProgress.Indeterminate = !fraction.HasValue;
        if (fraction is double value)
        {
            _busyProgress.Value = Math.Clamp(value, 0, 1);
            _busyPercent.Text = InstallProgress.FormatPercent(_busyProgress.Value);
        }
        _cancelBusyBtn.Visible = cancellable;
        _busyOverlay.Visible = true;
    }

    public void ShowGameLaunch(string stage, bool cancellable = true)
    {
        SetBusyOverlay(stage, cancellable, heading: "杀戮尖塔 2");
        _launchArt.Texture ??= _launcher.HallArt.TryGetOrFetch(2868840, hero: true, () => { });
        _busyCard.AddThemeStyleboxOverride("panel", _launchStyle);
        _launchBackdrop.Visible = true;
    }

    public bool IsSheetVisible => _sheetLayer != null && GodotObject.IsInstanceValid(_sheetLayer) && _sheetLayer.Visible;

    private void PresentSheet()
    {
        AllowScrollPassThrough(_sheetContent);
        _sheetLayer.Visible = true;
        _lastKeyboardPx = -1f;
        _lastSheetContentMinY = -1f;
        UpdateSheetKeyboardLayout(force: true);
        Callable.From(() =>
        {
            if (_sheetLayer.Visible)
                UpdateSheetKeyboardLayout(force: true);
        }).CallDeferred();
    }

    private void UpdateSheetKeyboardLayout(bool force)
    {
        UpdateSafeInsets();
        Vector2 canvas = GetViewportRect().Size;
        if (canvas.X <= 0 || canvas.Y <= 0) canvas = new Vector2(1080, 2340);

        Vector2I win = DisplayServer.WindowGetSize();
        float scale = win.Y > 0 ? canvas.Y / win.Y : 1f;
        float godotKbPx = DisplayServer.VirtualKeyboardGetHeight() * scale;
        float nativeKbPx = (float)(AppAbout.KeyboardBottomFraction() * canvas.Y);
        float kbPx = MathF.Max(0f, MathF.Max(nativeKbPx, godotKbPx));

        // 88% screen width on phones, capped cleanly on iPad / wide tablets
        float cardW = Math.Clamp(canvas.X * 0.88f, 640f, 940f);
        int sideMargin = Math.Max(28, (int)MathF.Round((canvas.X - cardW) * 0.5f));
        float actualCardW = MathF.Max(480f, canvas.X - sideMargin * 2f);
        float innerW = MathF.Max(400f, actualCardW - 80f);

        // Assign exact wrapped width to _sheetContent BEFORE reading GetCombinedMinimumSize().Y so multi-line labels
        // never measure at 0/narrow width (which previously inflated first-open height to 2009px)!
        if (MathF.Abs(_sheetContent.CustomMinimumSize.X - innerW) > 0.5f)
            _sheetContent.CustomMinimumSize = new Vector2(innerW, 0);
        if (MathF.Abs(_sheetContent.Size.X - innerW) > 0.5f)
            _sheetContent.Size = new Vector2(innerW, _sheetContent.Size.Y);

        float contentMinY = _sheetContent.GetCombinedMinimumSize().Y;
        if (!force &&
            MathF.Abs(kbPx - _lastKeyboardPx) < 2f &&
            canvas.DistanceTo(_lastSheetCanvasSize) < 2f &&
            MathF.Abs(contentMinY - _lastSheetContentMinY) < 2f)
        {
            return;
        }

        _lastKeyboardPx = kbPx;
        _lastSheetCanvasSize = canvas;
        _lastSheetContentMinY = contentMinY;

        float topBound = kbPx > 10f ? _safeTopInset + 10f : _safeTopInset + 22f;
        float bottomInset = kbPx > 10f ? kbPx + 12f : _safeBottomInset + 28f;
        float availH = MathF.Max(340f, canvas.Y - topBound - bottomInset);

        _sheetViewportBox.AddThemeConstantOverride("margin_left", sideMargin);
        _sheetViewportBox.AddThemeConstantOverride("margin_right", sideMargin);
        _sheetViewportBox.AddThemeConstantOverride("margin_top", (int)topBound);
        _sheetViewportBox.AddThemeConstantOverride("margin_bottom", (int)bottomInset);

        float maxInnerH = MathF.Max(240f, availH - 72f);
        float scrollH = contentMinY > 0f ? MathF.Min(contentMinY, maxInnerH) : 0f;
        _sheetScroll.CustomMinimumSize = new Vector2(innerW, scrollH);
        _sheetScroll.Size = new Vector2(innerW, scrollH);
        _sheetPanel.CustomMinimumSize = Vector2.Zero;
        _sheetPanel.Size = Vector2.Zero;
        _sheetPanel.ResetSize();
        _sheetAlign.QueueSort();

        if (kbPx > 10f && GetViewport()?.GuiGetFocusOwner() is Control focused && _sheetContent.IsAncestorOf(focused))
        {
            Callable.From(() =>
            {
                if (!_sheetLayer.Visible || !GodotObject.IsInstanceValid(focused)) return;
                // When Steam Guard or password input is focused on compact screens (e.g. 50% keyboard),
                // scroll so both the focused field and the primary submit button below it stay fully visible!
                if (_authSubmitButton != null && GodotObject.IsInstanceValid(_authSubmitButton) &&
                    (focused == _authGuardEdit || focused != _authUserEdit))
                {
                    float submitBottom = _authSubmitButton.Position.Y + _authSubmitButton.Size.Y;
                    if (submitBottom - focused.Position.Y <= scrollH)
                    {
                        _sheetScroll.EnsureControlVisible(_authSubmitButton);
                        return;
                    }
                }
                _sheetScroll.EnsureControlVisible(focused);
            }).CallDeferred();
        }
    }

    private Action? _onSheetDismissed;

    public void CloseSheet()
    {
        bool wasAuthOpen = _isAuthSheetOpen;
        var dismiss = _onSheetDismissed;
        _onSheetDismissed = null;
        _isAuthSheetOpen = false;
        _isSelfUpdateSheetOpen = false;
        _openWorkshopDetailItemId = null;
        _sheetLayer.Visible = false;
        _lastSheetContentMinY = -1f;
        if (_authPassEdit != null && GodotObject.IsInstanceValid(_authPassEdit))
            _authPassEdit.Text = "";
        _authUserEdit = null;
        _authPassEdit = null;
        _authInputsLocked = false;
        _authStatusRow = null;
        _authStatusLabel = null;
        _authRetryPill = null;
        _authGuardBox = null;
        _authGuardEdit = null;
        _authSubmitButton = null;
        ClearChildren(_sheetContent);
        _sheetScroll.CustomMinimumSize = Vector2.Zero;
        _sheetPanel.ResetSize();
        DisplayServer.VirtualKeyboardHide();
        if (wasAuthOpen)
        {
            _launcher?.HallCancelAuthIfPending();
        }
        dismiss?.Invoke();
    }

    internal void OnAccountContextChanged(string newAccountKey)
    {
        _workshopRequestToken++;
        _workshopItems = [];
        _workshopPage = 1;
        _workshopTotal = 0;
        _workshopLoadingMore = false;
        _workshopInstalledIds = [];
        _workshopStatusNote = null;
        _nexusRequestToken++;
        _nexusOffset = 0;
        _nexusLoadingMore = false;
        _nexusInstalledIds = _launcher.MultiGames.ReadInstalledNexusIds(_selectedAppId);
        Rebuild();
    }

    internal void RefreshSelfUpdateSheetIfOpen()
    {
        if (_isSelfUpdateSheetOpen && _sheetLayer.Visible)
        {
            OpenSelfUpdateSheet(triggerFreshCheck: false);
        }
    }

    // The legacy launcher lives behind this hall. Its confirmation prompt must not
    // leave the player waiting behind the full-screen launch surface.
    public async Task<bool> ConfirmModLockAsync(System.Threading.CancellationToken attempt)
    {
        SetBusyOverlay(null);
        CloseSheet();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _onSheetDismissed = () => answer.TrySetResult(false);
        _sheetContent.AddChild(MakeSheetHeader("保护 Steam 登录信息",
            "代码模组会在应用内运行。请开启登录保护，使用面容 ID 或设备密码确认对 Steam 登录信息的访问。"));
        _sheetContent.AddChild(MakeSheetPrimaryButton("开启保护并继续", () =>
        {
            _onSheetDismissed = null;
            CloseSheet();
            answer.TrySetResult(true);
        }));
        _sheetContent.AddChild(MakeSheetCancelTextButton("暂不启动", CloseSheet));
        PresentSheet();
        try { return await answer.Task.WaitAsync(attempt); }
        finally
        {
            if (!answer.Task.IsCompleted && IsInsideTree()) CloseSheet();
        }
    }

    public async Task<bool> ConfirmPreparationRetryAsync(string detailText, System.Threading.CancellationToken cancel)
    {
        SetBusyOverlay(null);
        CloseSheet();
        Visible = true;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _onSheetDismissed = () => answer.TrySetResult(false);
        _sheetContent.AddChild(MakeSheetHeader("游戏资源准备未完成", detailText));
        _sheetContent.AddChild(MakeSheetPrimaryButton("重试", () =>
        {
            _onSheetDismissed = null;
            CloseSheet();
            answer.TrySetResult(true);
        }));
        _sheetContent.AddChild(MakeSheetCancelTextButton("返回游戏库", CloseSheet));
        PresentSheet();
        try { return await answer.Task.WaitAsync(cancel); }
        finally
        {
            if (!answer.Task.IsCompleted && IsInsideTree()) CloseSheet();
        }
    }

    public void OpenCellularConfirmSheet(string title, string bodyText, Action onConfirm)
    {
        CloseSheet();
        _sheetContent.AddChild(MakeSheetHeader(title, ""));
        _sheetContent.AddChild(MakeLabel(bodyText, 30, InkSecondary, wrap: true));
        _sheetContent.AddChild(MakeSheetPrimaryButton("继续下载", () =>
        {
            CloseSheet();
            onConfirm();
        }));
        PresentSheet();
    }

    // When the player scrolled away or opened another sheet, use the native progress
    // card. Never leave an invisible progress bar behind a transparent touch shield.
    internal bool CanShowInlineSetup =>
        IsVisibleInTree() && _screen == HallScreen.GameDetail && _selectedAppId == 2868840 &&
        !_busyOverlay.Visible && !IsSheetVisible && !_heroMorphActive &&
        _inlineDownloadStack is { } card && GodotObject.IsInstanceValid(card) && card.IsVisibleInTree() &&
        _scroll.GetGlobalRect().Encloses(card.GetGlobalRect()) && card.Size.Y > 0;

    internal void SetPreparingEffects(bool preparing)
    {
        _preparingEffects = preparing;
        _floatingBackLayer.Visible = !preparing;
        // The native warmup layer blocks these controls until a clean restart.
        if (_detailActions is { } actions && GodotObject.IsInstanceValid(actions))
        {
            actions.Modulate = preparing ? new Color(1, 1, 1, .33f) : Colors.White;
            actions.ProcessMode = preparing ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit;
        }
    }

    public void UpdateDownloadUiOnly(double fraction, string title, string detail)
    {
        double clamped = Math.Clamp(fraction, 0.0, 1.0);
        if (_inlineDownloadBar != null && GodotObject.IsInstanceValid(_inlineDownloadBar))
            _inlineDownloadBar.Value = clamped;
        if (_inlineDownloadTitleLabel != null && GodotObject.IsInstanceValid(_inlineDownloadTitleLabel))
            _inlineDownloadTitleLabel.Text = title;
        if (_inlineDownloadPctLabel != null && GodotObject.IsInstanceValid(_inlineDownloadPctLabel))
            _inlineDownloadPctLabel.Text = InstallProgress.FormatPercent(clamped);
        if (_inlineDownloadDetailLabel != null && GodotObject.IsInstanceValid(_inlineDownloadDetailLabel))
            _inlineDownloadDetailLabel.Text = detail;
    }

    public void Rebuild()
    {
        if (_launcher == null) return;
        UpdateSafeInsets();
        SyncSafeMarginContainers();

        bool sameScreen = _lastRebuiltScreen == _screen;
        int preservedScroll = sameScreen ? _scroll.ScrollVertical : 0;
        _lastRebuiltScreen = _screen;

        _detailActions = null;
        _inlineDownloadStack = null;
        _inlineDownloadBar = null;
        _inlineDownloadTitleLabel = null;
        _inlineDownloadPctLabel = null;
        _inlineDownloadDetailLabel = null;

        ClearChildren(_pageBody);
        ClearChildren(_bottomNav);
        ClearChildren(_floatingBackLayer);

        bool showBottomTabs = _screen is HallScreen.Library or HallScreen.AccountAndSettings;
        _bottomNavSep.Visible = showBottomTabs;
        _bottomNavWrap.Visible = showBottomTabs;
        if (showBottomTabs) BuildBottomTabs();

        RebuildFloatingBackButton();

        switch (_screen)
        {
            case HallScreen.Library:
                BuildLibraryScreen();
                break;
            case HallScreen.GameDetail:
                BuildGameDetailScreen();
                break;
            case HallScreen.ImportAndSettings:
                BuildImportAndSettingsScreen();
                break;
            case HallScreen.ModConfig:
                BuildModConfigScreen();
                break;
            case HallScreen.BrowseMods:
                BuildBrowseModsScreen();
                break;
            case HallScreen.AccountAndSettings:
                BuildAccountAndSettingsScreen();
                break;
        }

        // Ensure every container/row inside _pageBody passes drag events cleanly to _scroll!
        AllowScrollPassThrough(_pageBody);

        if (sameScreen && preservedScroll > 0)
        {
            _scroll.ScrollVertical = preservedScroll;
            HallScreen expectedScreen = _screen;
            Callable.From(() =>
            {
                if (_screen == expectedScreen && GodotObject.IsInstanceValid(_scroll))
                    _scroll.ScrollVertical = preservedScroll;
            }).CallDeferred();
        }
    }

    private void OnMainScrollValueChanged()
    {
        if (_screen == HallScreen.Library && !_heroMorphActive)
        {
            _savedLibraryScrollVertical = _scroll.ScrollVertical;
            return;
        }
        if (_screen != HallScreen.BrowseMods) return;

        var vbar = _scroll.GetVScrollBar();
        if (vbar.MaxValue <= vbar.Page + 64) return;
        double distFromBottom = vbar.MaxValue - (vbar.Value + vbar.Page);
        if (distFromBottom > 340) return;

        var game = SteaMuxCatalog.Find(_selectedAppId);
        if (game.SupportsWorkshop)
        {
            if (!_workshopLoadingMore && _launcher.HallIsSignedIn && _workshopItems.Count > 0 && _workshopItems.Count < _workshopTotal)
                TriggerLoadMoreWorkshop(game.AppId);
        }
        else
        {
            if (!_nexusLoadingMore && _nexusItems.Count > 0 && _nexusItems.Count < _nexusTotal)
                TriggerLoadMoreNexus(game.AppId);
        }
    }

    private void BuildBottomTabs()
    {
        bool onShelf = _screen == HallScreen.Library;
        _bottomNav.AddChild(MakeTabItem("游戏库", SteaMuxIconKind.ShelfTab, onShelf, () =>
        {
            _screen = HallScreen.Library;
            Rebuild();
        }));
        _bottomNav.AddChild(MakeTabItem("账号与设置", SteaMuxIconKind.UserTab, !onShelf, () =>
        {
            _screen = HallScreen.AccountAndSettings;
            Rebuild();
        }));
    }

    private static Control MakeTabItem(string label, SteaMuxIconKind icon, bool active, Action onTap)
    {
        var btn = new Button
        {
            Flat = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.None,
        };
        var empty = new StyleBoxEmpty();
        foreach (string s in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            btn.AddThemeStyleboxOverride(s, empty);
        btn.Pressed += onTap;

        var col = new VBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        col.AddThemeConstantOverride("separation", 10);
        Color tint = active ? Cyan : InkMuted;
        col.AddChild(SteaMuxIconView.Create(icon, tint, 46));
        var lbl = MakeLabel(label, 28, tint, bold: active);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(lbl);
        btn.AddChild(col);
        return btn;
    }

    // =========================================================================
    // 01 & 02: 游戏库 (双列海报墙 + 精选横幅与三列圆角方图标)
    // =========================================================================
    private void BuildLibraryScreen()
    {
        _libraryCardRefs.Clear();
        _libraryFeaturedBannerRef = null;
        var prefs = _launcher.HallPrefs;
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 28);

        // 1. Top Brand Header + Optional ARMux Update Pill + Right 2-Segment Layout Switcher
        var header = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 16);

        var logoFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(72, 72),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        logoFrame.AddThemeStyleboxOverride("panel", Box(new Color("0b131e"), new Color("1f354c"), 2, 20, 0, 0));
        if (SteaMuxBrandLogo.GetTexture() is { } brandTex)
        {
            logoFrame.AddChild(new TextureRect
            {
                Texture = brandTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }
        else
        {
            var fallbackCenter = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
            fallbackCenter.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.BrandS, Cyan, 44));
            logoFrame.AddChild(fallbackCenter);
        }
        header.AddChild(logoFrame);

        var brandTitle = MakeLabel("SteaMux", 50, InkPrimary, bold: true);
        brandTitle.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(brandTitle);

        if (_launcher.SelfUpdater.HasUpdate && !string.IsNullOrEmpty(_launcher.SelfUpdater.LatestVersion))
        {
            var updatePill = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            updatePill.AddThemeStyleboxOverride("panel", Box(new Color("0e273c"), Cyan, 2, 99, 20, 10));
            string ver = _launcher.SelfUpdater.LatestVersion.TrimStart('v', 'V');
            updatePill.AddChild(MakeLabel($"发现 v{ver} · 一键更新", 24, Cyan, bold: true));
            updatePill.AddChild(OverlayTap(OpenSelfUpdateSheet));
            header.AddChild(updatePill);
        }

        header.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        header.AddChild(BuildLayoutModeSwitcher(prefs.Layout));
        body.AddChild(header);

        // 2. Featured / Recent Hero Card
        var heroGame = SteaMuxCatalog.Find(prefs.LastSelectedAppId);
        bool heroInstalled = _launcher.HallIsAppInstalled(heroGame.AppId);
        body.AddChild(BuildLibraryHeroCard(heroGame, heroInstalled, large: prefs.Layout == SteaMuxLibraryLayout.BannerAndIcons));

        // 3. Filter Pills: STRICT ORDER -> 已安装 X  then  全部 3
        int installedCount = _launcher.HallInstalledGamesCount();
        int totalGames = SteaMuxCatalog.Games.Count;
        var filterRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        filterRow.AddThemeConstantOverride("separation", 18);
        filterRow.AddChild(MakeFilterChip($"已安装 {installedCount}", prefs.FilterInstalledOnly, () =>
        {
            prefs.FilterInstalledOnly = true;
            prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
            Rebuild();
        }));
        filterRow.AddChild(MakeFilterChip($"全部 {totalGames}", !prefs.FilterInstalledOnly, () =>
        {
            prefs.FilterInstalledOnly = false;
            prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
            Rebuild();
        }));
        body.AddChild(filterRow);

        var games = prefs.FilterInstalledOnly
            ? SteaMuxCatalog.Games.Where(g => _launcher.HallIsAppInstalled(g.AppId)).ToList()
            : SteaMuxCatalog.Games.ToList();

        if (games.Count == 0)
        {
            var emptyCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            emptyCard.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 32, 40, 56));
            var emptyCol = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            emptyCol.AddThemeConstantOverride("separation", 18);
            var emptyTitle = MakeLabel("还没有已安装的游戏", 38, InkPrimary, bold: true);
            emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
            var emptySub = MakeLabel("切换到「全部 3」点开任意正版游戏，即可直连 Steam 下载或从本地 ZIP 导入。", 31, InkSecondary, wrap: true);
            emptySub.HorizontalAlignment = HorizontalAlignment.Center;
            emptyCol.AddChild(emptyTitle);
            emptyCol.AddChild(emptySub);
            var showAllBtn = MakePillButton("查看全部 3 款游戏", CyanChipBg, Cyan, () =>
            {
                prefs.FilterInstalledOnly = false;
                prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            }, border: Cyan);
            showAllBtn.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            emptyCol.AddChild(showAllBtn);
            emptyCard.AddChild(emptyCol);
            body.AddChild(emptyCard);
        }
        else if (prefs.Layout == SteaMuxLibraryLayout.PosterWall)
        {
            // 01: 2-Column Clean 2:3 Official Steam Poster Wall (NO corner badges over art!)
            var grid = new GridContainer
            {
                Columns = 2,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            grid.AddThemeConstantOverride("h_separation", 26);
            grid.AddThemeConstantOverride("v_separation", 28);
            foreach (var game in games)
                grid.AddChild(BuildPosterWallCard(game, _launcher.HallIsAppInstalled(game.AppId)));
            body.AddChild(grid);
        }
        else
        {
            // 02: 3-Column 260x260 Rounded-Squircle Grid
            var grid = new GridContainer
            {
                Columns = 3,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            grid.AddThemeConstantOverride("h_separation", 26);
            grid.AddThemeConstantOverride("v_separation", 30);
            foreach (var game in games)
                grid.AddChild(BuildSquareIconCard(game, _launcher.HallIsAppInstalled(game.AppId)));
            body.AddChild(grid);
        }

        _pageBody.AddChild(WrapPadded(body, top: (int)_safeTopInset + 14, bottom: 32));
    }

    private Control BuildLayoutModeSwitcher(SteaMuxLibraryLayout active)
    {
        var wrap = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        wrap.AddThemeStyleboxOverride("panel", Box(new Color("0b121b"), new Color("1d2c3f"), 2, 22, 6, 6));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);

        Control SegBtn(SteaMuxIconKind icon, SteaMuxLibraryLayout target)
        {
            bool sel = active == target;
            var p = new PanelContainer { CustomMinimumSize = new Vector2(76, 60) };
            p.AddThemeStyleboxOverride("panel", Box(
                sel ? CyanSegmentBg : Colors.Transparent,
                sel ? Cyan : Colors.Transparent,
                sel ? 2 : 0,
                16, 14, 10));
            var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
            center.AddChild(SteaMuxIconView.Create(icon, sel ? Cyan : InkSecondary, 38));
            p.AddChild(center);
            p.AddChild(OverlayTap(() =>
            {
                _launcher.HallPrefs.Layout = target;
                _launcher.HallPrefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            }));
            return p;
        }

        row.AddChild(SegBtn(SteaMuxIconKind.LayoutPoster, SteaMuxLibraryLayout.PosterWall));
        row.AddChild(SegBtn(SteaMuxIconKind.LayoutBannerGrid, SteaMuxLibraryLayout.BannerAndIcons));
        wrap.AddChild(row);
        return wrap;
    }

    private Control BuildLibraryHeroCard(SteaMuxGameEntry game, bool installed, bool large)
    {
        float height = large ? 404f : 308f;
        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        card.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 32, 0, 0));

        var layer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var heroTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: true, Rebuild);
        layer.AddChild(new TextureRect
        {
            Texture = heroTex ?? SteaMuxIcons.GetPosterPlaceholderTexture(game.AppId, game.AccentColor),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            Modulate = heroTex != null ? new Color(1f, 1f, 1f, 0.72f) : Colors.White,
            MouseFilter = MouseFilterEnum.Ignore,
        });
        layer.AddChild(new TextureRect
        {
            Texture = SteaMuxIcons.GetHeroFadeTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            AnchorRight = 1,
            AnchorBottom = 1,
            Modulate = new Color(1f, 1f, 1f, 0.88f),
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var contentPad = new MarginContainer { AnchorRight = 1, AnchorBottom = 1 };
        contentPad.AddThemeConstantOverride("margin_left", 36);
        contentPad.AddThemeConstantOverride("margin_right", 36);
        contentPad.AddThemeConstantOverride("margin_top", 26);
        contentPad.AddThemeConstantOverride("margin_bottom", 28);

        var outerCol = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var saveSnap = _launcher.HallReadLocalSaveSnapshot(game.AppId);
        string topStatus = installed
            ? (saveSnap.ActiveFiles > 0 ? $"● 最近游玩  ·  {saveSnap.StatusLine}" : "● 已安装就绪  ·  本地独立存档")
            : (game.InProcessNativeReady ? "● 原生内嵌直玩  ·  独立存档保护" : "● 支持多 DLC 合包下载与导出");
        var topBadge = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        topBadge.AddThemeStyleboxOverride("panel", Box(
            new Color(7f / 255f, 12f / 255f, 19f / 255f, 0.76f),
            new Color("1e3d35"),
            2, 99, 20, 8));
        topBadge.AddChild(MakeLabel(topStatus, 26, new Color("6ee7b7"), bold: true));
        outerCol.AddChild(topBadge);
        outerCol.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });

        var bottomRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        bottomRow.AddThemeConstantOverride("separation", 20);
        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", 6);
        titles.AddChild(MakeLabel(game.TitleZh, 48, InkPrimary, bold: true));

        string heroSub = installed ? saveSnap.CardSubtitle : $"{game.GenreSubtitle}  ·  {game.SizeEstimate}";
        titles.AddChild(MakeLabel(heroSub, 28, new Color("cbd5e1")));
        bottomRow.AddChild(titles);

        string heroCtaLabel = game.InProcessNativeReady
            ? (installed ? "继续玩" : "下载游戏")
            : (installed ? "管理合包" : "下载游戏");
        var heroCtaIcon = installed && game.InProcessNativeReady ? SteaMuxIconKind.Play : SteaMuxIconKind.Download;
        var cta = MakeRoundedPillCta(heroCtaLabel, Emerald, EmeraldDarkInk, () => OpenGameDetail(game.AppId, card, 32, fromFeaturedBanner: true), heroCtaIcon);
        cta.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        bottomRow.AddChild(cta);

        outerCol.AddChild(bottomRow);
        contentPad.AddChild(outerCol);
        layer.AddChild(contentPad);
        layer.AddChild(OverlayTap(() => OpenGameDetail(game.AppId, card, 32, fromFeaturedBanner: true)));
        card.AddChild(layer);
        _libraryFeaturedBannerRef = (game.AppId, card, 32);
        return card;
    }

    private Control BuildPosterWallCard(SteaMuxGameEntry game, bool installed)
    {
        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 660),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        card.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 28, 0, 0));

        var stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        stack.AddThemeConstantOverride("separation", 0);

        // Clean 2:3 Poster Area — ZERO corner badge pills over poster art, proportioned so Row 2 title + subtitle fit cleanly above tab bar!
        var artHost = BuildPosterArtworkControl(game, minHeight: 530f, showPlaceholderText: true);
        artHost.SizeFlagsVertical = SizeFlags.ExpandFill;
        stack.AddChild(artHost);

        // #0D141E Bottom Footer
        var footerBg = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        footerBg.AddThemeStyleboxOverride("panel", Box(BgCard, Colors.Transparent, 0, 0, 24, 20));
        var meta = new VBoxContainer();
        meta.AddThemeConstantOverride("separation", 6);
        meta.AddChild(MakeLabel(game.TitleZh, 35, InkPrimary, bold: true));

        string secondary;
        if (installed)
        {
            var (_, totalMods, _) = _launcher.HallReadUnifiedMods(game.AppId);
            var mergedDlcs = _launcher.HallReadMergedDlcs(game.AppId);
            secondary = totalMods > 0
                ? $"已安装  ·  {totalMods} 个 Mod"
                : (mergedDlcs.MergedDlcCount > 0 ? $"已安装  ·  已合并 {mergedDlcs.MergedDlcCount} 个 DLC" : "已安装  ·  0 个 Mod");
        }
        else
        {
            secondary = $"未下载  ·  {game.SizeEstimate}";
        }
        meta.AddChild(MakeLabel(secondary, 27, InkSecondary));
        footerBg.AddChild(meta);
        stack.AddChild(footerBg);

        var overlayWrap = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        stack.SetAnchorsPreset(LayoutPreset.FullRect);
        overlayWrap.AddChild(stack);
        overlayWrap.AddChild(OverlayTap(() => OpenGameDetail(game.AppId, card, 28)));
        card.AddChild(overlayWrap);
        _libraryCardRefs[game.AppId] = (card, 28);
        return card;
    }

    private Control BuildSquareIconCard(SteaMuxGameEntry game, bool installed)
    {
        var outer = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Begin,
        };
        outer.AddThemeConstantOverride("separation", 14);

        var centerIcon = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var iconFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(260, 260),
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        iconFrame.AddThemeStyleboxOverride("panel", Box(BgCard, new Color("1e2d40"), 2, 56, 0, 0));

        var host = BuildPosterArtworkControl(game, minHeight: 260f, showPlaceholderText: true, compactSquircle: true);
        host.CustomMinimumSize = new Vector2(260, 260);
        host.AddChild(OverlayTap(() => OpenGameDetail(game.AppId, iconFrame, 56)));
        iconFrame.AddChild(host);
        _libraryCardRefs[game.AppId] = (iconFrame, 56);
        centerIcon.AddChild(iconFrame);
        outer.AddChild(centerIcon);

        var title = MakeLabel(game.TitleZh, 32, InkPrimary, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        outer.AddChild(title);

        string subText = installed ? "已安装" : game.SizeEstimate;
        var sub = MakeLabel(subText, 26, InkSecondary);
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        outer.AddChild(sub);
        return outer;
    }

    private Control BuildPosterArtworkControl(SteaMuxGameEntry game, float minHeight, bool showPlaceholderText, bool compactSquircle = false)
    {
        var host = new Control
        {
            CustomMinimumSize = new Vector2(0, minHeight),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };

        var posterTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: false, Rebuild);
        if (posterTex != null)
        {
            Texture2D displayTex = posterTex;
            int pw = posterTex.GetWidth(), ph = posterTex.GetHeight();
            if (ph > pw && pw > 0)
            {
                if (compactSquircle && minHeight <= 261f && (game.AppId == 413150 || game.AppId == 1942280))
                {
                    // 84% bottom-centered square clears top logo pixels cleanly on both Stardew Valley & Brotato squircles!
                    int side = Math.Max(64, (int)MathF.Round(pw * 0.84f));
                    int x0 = (pw - side) / 2;
                    int y0 = Math.Max(0, ph - side);
                    displayTex = new AtlasTexture
                    {
                        Atlas = posterTex,
                        Region = new Rect2(x0, y0, side, side),
                    };
                }
                else if (!compactSquircle && minHeight >= 500f && game.AppId == 1942280)
                {
                    // Anchor Brotato poster card to y=0 so its top 'BROTATO' title logo is never clipped by center-cropping!
                    int cropH = Math.Clamp((int)MathF.Round(pw * 1.16f), pw, ph);
                    displayTex = new AtlasTexture
                    {
                        Atlas = posterTex,
                        Region = new Rect2(0, 0, pw, cropH),
                    };
                }
            }
            host.AddChild(new TextureRect
            {
                Texture = displayTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                AnchorRight = 1,
                AnchorBottom = 1,
                MouseFilter = MouseFilterEnum.Ignore,
            });
            return host;
        }

        // Sleek dark gradient poster placeholder when offline or while fetching
        host.AddChild(new TextureRect
        {
            Texture = SteaMuxIcons.GetPosterPlaceholderTexture(game.AppId, game.AccentColor),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        });

        if (showPlaceholderText)
        {
            var pad = Pad(22, 22);
            pad.SetAnchorsPreset(LayoutPreset.FullRect);
            pad.MouseFilter = MouseFilterEnum.Ignore;
            var centerCol = new VBoxContainer
            {
                Alignment = BoxContainer.AlignmentMode.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            centerCol.AddThemeConstantOverride("separation", compactSquircle ? 6 : 12);

            var enLbl = MakeLabel(game.TitleEn.ToUpperInvariant(), compactSquircle ? 22 : 28, game.AccentColor, bold: true, wrap: true);
            enLbl.HorizontalAlignment = HorizontalAlignment.Center;
            centerCol.AddChild(enLbl);

            var zhLbl = MakeLabel(game.TitleZh, compactSquircle ? 30 : 38, InkPrimary, bold: true, wrap: true);
            zhLbl.HorizontalAlignment = HorizontalAlignment.Center;
            centerCol.AddChild(zhLbl);

            pad.AddChild(centerCol);
            host.AddChild(pad);
        }

        return host;
    }

    private float ComputeDetailHeroBannerHeight()
    {
        float viewportHeight = MathF.Max(1920f, GetViewportRect().Size.Y);
        return Math.Clamp(viewportHeight * 0.405f, MathF.Max(660f, _safeTopInset + 520f), 1020f);
    }

    private Rect2? TryCaptureControlRectInHall(Control? control)
    {
        if (control == null || !GodotObject.IsInstanceValid(control) || !control.IsInsideTree())
            return null;
        Rect2 global = control.GetGlobalRect();
        Vector2 hallOrigin = GetGlobalRect().Position;
        Rect2 local = new(global.Position - hallOrigin, global.Size);
        return local.Size.X > 24f && local.Size.Y > 24f ? local : null;
    }

    private void StartHeroMorphAnimation(uint appId, Rect2 startRect, Rect2 endRect, float startRadius, float endRadius, bool expanding)
    {
        var game = SteaMuxCatalog.Find(appId);
        var posterTex = _launcher.HallArt.TryGetOrFetch(appId, hero: false, () => { });
        var heroTex = _launcher.HallArt.TryGetOrFetch(appId, hero: true, () => { });
        var fallbackTex = SteaMuxIcons.GetPosterPlaceholderTexture(appId, game.AccentColor);

        _heroMorphPosterRect.Texture = posterTex ?? heroTex ?? fallbackTex;
        _heroMorphHeroRect.Texture = heroTex ?? posterTex ?? fallbackTex;
        _heroMorphTitleLbl.Text = game.TitleZh;

        _heroMorphStartRect = startRect;
        _heroMorphEndRect = endRect;
        _heroMorphStartRadius = startRadius;
        _heroMorphEndRadius = endRadius;
        _heroMorphExpanding = expanding;
        _heroMorphDuration = expanding ? 0.30 : 0.24;
        _heroMorphElapsed = 0;
        _heroMorphActive = true;

        _heroMorphCard.Position = startRect.Position;
        _heroMorphCard.CustomMinimumSize = startRect.Size;
        _heroMorphCard.Size = startRect.Size;
        int initRad = Math.Max(0, (int)MathF.Round(startRadius));
        _heroMorphCardStyle.CornerRadiusTopLeft = initRad;
        _heroMorphCardStyle.CornerRadiusTopRight = initRad;
        _heroMorphCardStyle.CornerRadiusBottomLeft = initRad;
        _heroMorphCardStyle.CornerRadiusBottomRight = initRad;

        _heroMorphHeroRect.Modulate = new Color(1f, 1f, 1f, expanding ? 0f : 1f);
        _heroMorphPosterRect.Modulate = new Color(1f, 1f, 1f, expanding ? 1f : 0.15f);
        _heroMorphLayer.Visible = true;
    }

    private (Control Card, int Radius)? ResolveLibraryReturnTarget(uint appId)
    {
        if (_openedFromFeaturedBanner &&
            _libraryFeaturedBannerRef is { } banner &&
            banner.AppId == appId &&
            GodotObject.IsInstanceValid(banner.Card))
        {
            return (banner.Card, banner.Radius);
        }
        if (_libraryCardRefs.TryGetValue(appId, out var cardRef) && GodotObject.IsInstanceValid(cardRef.Card))
            return cardRef;
        return null;
    }

    private void OpenGameDetail(uint appId, Control? sourceCard = null, int sourceRadius = 28, bool fromFeaturedBanner = false)
    {
        if (_heroMorphActive) return;

        Rect2? capturedCardRect = null;
        if (_screen == HallScreen.Library)
        {
            _savedLibraryScrollVertical = _scroll.ScrollVertical;
            _openedFromFeaturedBanner = fromFeaturedBanner;
            capturedCardRect = TryCaptureControlRectInHall(sourceCard);
            if (capturedCardRect == null && ResolveLibraryReturnTarget(appId) is { } fallbackRef)
            {
                capturedCardRect = TryCaptureControlRectInHall(fallbackRef.Card);
                sourceRadius = fallbackRef.Radius;
            }
        }
        else
        {
            _openedFromFeaturedBanner = false;
        }

        if (_selectedAppId != appId)
        {
            _workshopRequestToken++;
            _workshopItems = [];
            _workshopPage = 1;
            _workshopTotal = 0;
            _workshopLoadingMore = false;
            _workshopInstalledIds = [];
            _workshopQuery = "";
            _workshopStatusNote = null;
            _workshopSortScrollH = 0;
            _nexusRequestToken++;
            _nexusItems = [];
            _nexusOffset = 0;
            _nexusTotal = 0;
            _nexusLoadingMore = false;
            _nexusInstalledIds = [];
            _nexusQuery = "";
            _nexusStatusNote = null;
            _nexusSortScrollH = 0;
        }
        _selectedAppId = appId;
        _launcher.HallPrefs.LastSelectedAppId = appId;
        _launcher.HallPrefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
        _screen = HallScreen.GameDetail;
        _scroll.ScrollVertical = 0;
        Rebuild();

        bool isTour = !string.IsNullOrWhiteSpace(OS.GetEnvironment("STEAMUX_TOUR_DIR"));
        if (!isTour && capturedCardRect is { } startRect)
        {
            Vector2 canvas = GetViewportRect().Size;
            if (canvas.X <= 0) canvas = new Vector2(1080, 2340);
            Rect2 heroEndRect = new(0f, 0f, canvas.X, ComputeDetailHeroBannerHeight());
            _mainStack.Modulate = new Color(1f, 1f, 1f, 0f);
            _floatingBackLayer.Modulate = new Color(1f, 1f, 1f, 0f);
            StartHeroMorphAnimation(appId, startRect, heroEndRect, sourceRadius, 0f, expanding: true);
        }
    }

    private void CloseGameDetailToLibraryWithMorph()
    {
        if (_heroMorphActive) return;
        uint closingAppId = _selectedAppId;
        _heroMorphClosingAppId = closingAppId;
        int restoredScroll = Math.Max(0, _savedLibraryScrollVertical);
        Vector2 canvas = GetViewportRect().Size;
        if (canvas.X <= 0) canvas = new Vector2(1080, 2340);
        Rect2 heroStartRect = new(0f, MathF.Max(-220f, -_scroll.ScrollVertical), canvas.X, ComputeDetailHeroBannerHeight());

        _screen = HallScreen.Library;
        Rebuild();

        if (restoredScroll > 0)
        {
            var vbar = _scroll.GetVScrollBar();
            double minBodyH = _pageBody.GetCombinedMinimumSize().Y;
            if (minBodyH > vbar.MaxValue)
                vbar.MaxValue = minBodyH;
            _scroll.ScrollVertical = restoredScroll;
            int applied = _scroll.ScrollVertical;
            if (applied > 0)
                _pageBody.Position = new Vector2(_pageBody.Position.X, -applied);
        }

        bool isTour = !string.IsNullOrWhiteSpace(OS.GetEnvironment("STEAMUX_TOUR_DIR"));
        Callable.From(() =>
        {
            if (_screen != HallScreen.Library || !GodotObject.IsInstanceValid(_scroll))
                return;
            if (restoredScroll > 0)
            {
                var vbar = _scroll.GetVScrollBar();
                double minBodyH = _pageBody.GetCombinedMinimumSize().Y;
                if (minBodyH > vbar.MaxValue)
                    vbar.MaxValue = minBodyH;
                _scroll.ScrollVertical = restoredScroll;
                int applied = _scroll.ScrollVertical;
                if (applied > 0 && MathF.Abs(_pageBody.Position.Y + applied) > 0.5f)
                    _pageBody.Position = new Vector2(_pageBody.Position.X, -applied);
            }
            if (!isTour && ResolveLibraryReturnTarget(closingAppId) is { } targetRef &&
                TryCaptureControlRectInHall(targetRef.Card) is { } liveCardRect)
            {
                _heroMorphEndRect = liveCardRect;
                _heroMorphEndRadius = targetRef.Radius;
            }
        }).CallDeferred();

        if (!isTour)
        {
            var known = ResolveLibraryReturnTarget(closingAppId);
            Rect2 provisionalTarget = known is { } kr && TryCaptureControlRectInHall(kr.Card) is { } immediateRect
                ? immediateRect
                : new(SidePad, Math.Clamp(520f - restoredScroll * 0.2f, _safeTopInset + 140f, canvas.Y - 480f), (canvas.X - SidePad * 2f - 26f) * 0.5f, 620f);
            int targetRadius = known?.Radius ?? 28;
            _mainStack.Modulate = new Color(1f, 1f, 1f, 0.35f);
            StartHeroMorphAnimation(closingAppId, heroStartRect, provisionalTarget, 0f, targetRadius, expanding: false);
        }
    }

    private bool _tourPreviewDownloading;
    private bool _tourPreparingEffects;

    // =========================================================================
    // 03 & 05: 游戏详情 (全宽渐隐 Hero + 悬浮 < 游戏库 + 2:3 迷你海报 + 原位下载卡片 + 极简无框图标三行)
    // =========================================================================
    private void BuildGameDetailScreen()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        bool installed = _launcher.HallIsAppInstalled(game.AppId);
        bool downloading = _tourPreviewDownloading || _launcher.HallIsAppDownloading(game.AppId);
        bool hasPending = _launcher.HallHasAppPendingDownload(game.AppId);

        // 1. Full-Bleed Top Hero Banner + Smooth Vertical Fade + Overlapping 2:3 Mini Poster
        // Dynamic ~40.5% viewport hero banner places primary CTA right at ~49.8% vertical proportion on 19.5:9 iPhone screens!
        float viewportHeight = MathF.Max(1920f, GetViewportRect().Size.Y);
        float heroBannerHeight = Math.Clamp(viewportHeight * 0.405f, MathF.Max(660f, _safeTopInset + 520f), 1020f);
        float compositeHeight = heroBannerHeight + 148f;

        var heroComposite = new Control
        {
            CustomMinimumSize = new Vector2(0, compositeHeight),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };

        var bannerBox = new Control
        {
            AnchorRight = 1,
            CustomMinimumSize = new Vector2(0, heroBannerHeight),
            OffsetBottom = heroBannerHeight,
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };

        var heroTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: true, Rebuild);
        bannerBox.AddChild(new TextureRect
        {
            Texture = heroTex ?? SteaMuxIcons.GetPosterPlaceholderTexture(game.AppId, game.AccentColor),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        });
        bannerBox.AddChild(new TextureRect
        {
            Texture = SteaMuxIcons.GetHeroFadeTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        });
        heroComposite.AddChild(bannerBox);

        // Overlapping bottom row: 184x264 mini poster + right metadata column
        var overlapWrap = new MarginContainer
        {
            AnchorTop = 1,
            AnchorRight = 1,
            AnchorBottom = 1,
            OffsetTop = -268f,
            OffsetBottom = 0f,
        };
        overlapWrap.AddThemeConstantOverride("margin_left", SidePad);
        overlapWrap.AddThemeConstantOverride("margin_right", SidePad);

        var titleRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titleRow.AddThemeConstantOverride("separation", 28);

        var posterThumb = new PanelContainer
        {
            CustomMinimumSize = new Vector2(184, 264),
            SizeFlagsVertical = SizeFlags.ShrinkEnd,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        posterThumb.AddThemeStyleboxOverride("panel", Box(BgCard, new Color("263548"), 2, 22, 0, 0));
        posterThumb.AddChild(BuildPosterArtworkControl(game, minHeight: 264f, showPlaceholderText: true, compactSquircle: false));
        titleRow.AddChild(posterThumb);

        var metaCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkEnd,
        };
        metaCol.AddThemeConstantOverride("separation", 10);
        metaCol.AddChild(MakeLabel(game.TitleZh, 54, InkPrimary, bold: true, wrap: true));

        var mergedDlcs = _launcher.HallReadMergedDlcs(game.AppId);
        string verLabel = installed ? _launcher.HallInstalledVersionLabel(game.AppId) : "";
        string subLine = installed
            ? (mergedDlcs.MergedDlcCount > 0
                ? $"{game.TitleEn}  ·  {verLabel}  ·  已自动合并 {mergedDlcs.MergedDlcCount} 个 DLC"
                : $"{game.TitleEn}  ·  {verLabel}")
            : game.TitleEn;
        metaCol.AddChild(MakeLabel(subLine, 32, InkSecondary, wrap: true));

        var (saveStatusLine, _, _) = _launcher.HallReadLocalSaveInfo(game.AppId);
        var statusRow = new HBoxContainer();
        statusRow.AddThemeConstantOverride("separation", 10);
        if (downloading)
        {
            statusRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Download, Cyan, 32));
            string dlNote = game.AppId == 2868840
                ? (_launcher.HallIsSpireAlreadyPrepared() ? "正在更新本机资源" : "首次安装包含贴图与特效准备")
                : "下载完成后自动合入所购 DLC";
            statusRow.AddChild(MakeLabel(dlNote, 30, Cyan, bold: true));
        }
        else if (installed)
        {
            statusRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Phone, Emerald, 32));
            statusRow.AddChild(MakeLabel(saveStatusLine, 30, Emerald, bold: true));
        }
        else
        {
            statusRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Download, Cyan, 32));
            string uninst = hasPending ? $"已暂停可续传 · {game.SizeEstimate}" : $"尚未下载 · {game.SizeEstimate}";
            statusRow.AddChild(MakeLabel(uninst, 30, Cyan, bold: true));
        }
        metaCol.AddChild(statusRow);
        metaCol.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        titleRow.AddChild(metaCol);

        overlapWrap.AddChild(titleRow);
        heroComposite.AddChild(overlapWrap);
        _pageBody.AddChild(heroComposite);

        // 2. Lower Padded Content: Primary Emerald Button (or In-Place Download Card) + Strictly 3 Action Rows
        var lowerCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        lowerCol.AddThemeConstantOverride("separation", 28);

        if (downloading)
        {
            lowerCol.AddChild(BuildInlineDownloadProgressCard());
        }
        else
        {
            var startStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            startStack.AddThemeConstantOverride("separation", 16);

            bool pendingDl = !installed && _launcher.HallHasAppPendingDownload(game.AppId);
            bool failedDl = !installed && _launcher.HallDidDownloadFail(game.AppId);
            string primaryCtaText = game.InProcessNativeReady
                ? (installed ? "开始游戏" : (pendingDl ? "继续下载" : (failedDl ? "重试下载" : "下载游戏")))
                : (installed ? "查看合包与导出" : (pendingDl ? "继续下载" : (failedDl ? "重试下载" : "下载游戏")));
            var primaryCtaIcon = installed
                ? (game.InProcessNativeReady ? SteaMuxIconKind.Play : SteaMuxIconKind.ExportShare)
                : SteaMuxIconKind.Download;

            startStack.AddChild(MakeFullPrimaryButton(
                primaryCtaText,
                Emerald,
                EmeraldDarkInk,
                () => _launcher.HallPrimaryPlayOrDownload(game.AppId),
                primaryCtaIcon,
                height: 132f,
                radius: 30));

            if (!game.InProcessNativeReady)
            {
                string honestBoundary = installed
                    ? "本机暂不支持直接游玩\n正版本体与已合并 DLC 可一键导出到系统「文件」"
                    : "本机暂不支持直接游玩\n支持 Steam 多 DLC 自动合包下载、本机存档备份与导出";
                var hintLbl = MakeLabel(honestBoundary, 27, InkSecondary, wrap: true);
                hintLbl.HorizontalAlignment = HorizontalAlignment.Center;
                startStack.AddChild(hintLbl);
            }
            else if (!installed)
            {
                string spireHint = pendingDl
                    ? "游戏本体尚未下载完成，本机存档已保留，请继续下载后再游玩"
                    : "想接着电脑进度玩？在「导入与设置」下载存档";
                var hintLbl = MakeLabel(spireHint, 28, InkSecondary);
                hintLbl.HorizontalAlignment = HorizontalAlignment.Center;
                startStack.AddChild(hintLbl);
            }

            lowerCol.AddChild(startStack);
        }

        // Strictly 3 Action Rows Card (clean borderless monoline icons #CBD5E1, NO square icon well boxes!)
        var (enabledMods, totalMods, _) = _launcher.HallReadUnifiedMods(game.AppId);
        bool modsMaster = _launcher.HallModsMasterEnabled(game.AppId);
        string modRight = modsMaster && enabledMods > 0
            ? $"已选择 {enabledMods} 个"
            : (totalMods > 0 ? $"共 {totalMods} 个" : "浏览 Mod");

        var threeRowsCard = MakeCardGroup(radius: 32);
        var rowsStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rowsStack.AddThemeConstantOverride("separation", 0);

        rowsStack.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ModPuzzle,
            "Mod 配置",
            modRight,
            rightPillText: null,
            mutedNoChevron: false,
            () =>
            {
                _screen = HallScreen.ModConfig;
                _scroll.ScrollVertical = 0;
                Rebuild();
            }));
        rowsStack.AddChild(MakeHairline());

        rowsStack.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ImportBox,
            "导入与设置",
            "游戏与存档",
            rightPillText: null,
            mutedNoChevron: false,
            () =>
            {
                _screen = HallScreen.ImportAndSettings;
                _scroll.ScrollVertical = 0;
                Rebuild();
            }));

        if (installed)
        {
            rowsStack.AddChild(MakeHairline());
            rowsStack.AddChild(MakeMonolineActionRow(
                SteaMuxIconKind.UpdateSync,
                "一键更新",
                _launcher.GameCheckLabel(game.AppId),
                rightPillText: null,
                mutedNoChevron: false,
                () => _launcher.HallOpenOneTapUpdateSheetAsync(game.AppId).FireAndForget("Check updates")));
        }

        threeRowsCard.AddChild(rowsStack);
        lowerCol.AddChild(threeRowsCard);
        _detailActions = threeRowsCard;
        if (_preparingEffects) SetPreparingEffects(true);

        _pageBody.AddChild(WrapPadded(lowerCol, top: 4, bottom: (int)_safeBottomInset + 28));
    }

    private Control BuildInlineDownloadProgressCard()
    {
        var stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        stack.AddThemeConstantOverride("separation", 16);

        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 148),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        card.AddThemeStyleboxOverride("panel", Box(EmeraldCardBg, new Color("1e5643"), 2, 30, 34, 24));

        var innerCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        innerCol.AddThemeConstantOverride("separation", 20);

        var topRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        topRow.AddThemeConstantOverride("separation", 16);
        topRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Download, Emerald, 36));

        string initTitle = _launcher.HallDownloadTitle.Length > 0 ? _launcher.HallDownloadTitle : "正在下载游戏";
        _inlineDownloadTitleLabel = MakeLabel(initTitle, 36, InkPrimary, bold: true);
        _inlineDownloadTitleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        topRow.AddChild(_inlineDownloadTitleLabel);

        _inlineDownloadStack = stack;
        _inlineDownloadPctLabel = MakeLabel(InstallProgress.FormatPercent(_launcher.HallDownloadFraction), 35, InkPrimary, bold: true);
        topRow.AddChild(_inlineDownloadPctLabel);
        if (_launcher.HallDownloadCanPause && !_tourPreparingEffects)
            topRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Pause, InkPrimary, 34));
        innerCol.AddChild(topRow);

        _inlineDownloadBar = MakeProgressBar(12);
        _inlineDownloadBar.Value = Math.Clamp(_launcher.HallDownloadFraction, 0.0, 1.0);
        innerCol.AddChild(_inlineDownloadBar);

        var clickHost = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 100) };
        innerCol.SetAnchorsPreset(LayoutPreset.FullRect);
        clickHost.AddChild(innerCol);
        if (_launcher.HallDownloadCanPause && !_tourPreparingEffects)
            clickHost.AddChild(OverlayTap(_launcher.HallCancelActiveOperation));
        card.AddChild(clickHost);
        stack.AddChild(card);

        string initDetail = _launcher.HallDownloadDetail.Length > 0 ? _launcher.HallDownloadDetail : "正在连接 Steam 内容节点...";
        _inlineDownloadDetailLabel = MakeLabel(initDetail, 30, InkSecondary, wrap: true);
        _inlineDownloadDetailLabel.HorizontalAlignment = HorizontalAlignment.Center;
        stack.AddChild(_inlineDownloadDetailLabel);

        return stack;
    }

    // =========================================================================
    // 06: 导入与设置 (02-img right 1:1)
    // =========================================================================
    private void BuildImportAndSettingsScreen()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        _pageBody.AddChild(BuildFadedSubpageHeader(game.AppId, "导入与设置"));

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 26);

        var saveSnap = _launcher.HallReadLocalSaveSnapshot(game.AppId);
        int backupCount = saveSnap.BackupCount;
        bool hasLocalSaves = saveSnap.ActiveFiles > 0;

        // Top Local Save Status Card (Emerald when saves exist, clean neutral dark card when empty!)
        var statusCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        statusCard.AddThemeStyleboxOverride("panel", Box(
            hasLocalSaves ? EmeraldCardBg : BgCard,
            hasLocalSaves ? EmeraldCardBorder : BorderSubtle,
            2, 30, 32, 28));
        var statusRow = new HBoxContainer();
        statusRow.AddThemeConstantOverride("separation", 24);
        var phoneWell = new PanelContainer
        {
            CustomMinimumSize = new Vector2(84, 84),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        phoneWell.AddThemeStyleboxOverride("panel", Box(
            hasLocalSaves ? new Color("0d2e24") : new Color("121d2b"),
            hasLocalSaves ? new Color("1e634b") : new Color("223349"),
            2, 22, 18, 18));
        phoneWell.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Phone, hasLocalSaves ? Emerald : InkSecondary, 44));
        statusRow.AddChild(phoneWell);

        var statusTextCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        statusTextCol.AddThemeConstantOverride("separation", 6);
        statusTextCol.AddChild(MakeLabel(hasLocalSaves ? "已保存到手机" : "暂无本机存档", 38, InkPrimary, bold: true));
        statusTextCol.AddChild(MakeLabel(saveSnap.CardSubtitle, 29, InkSecondary, wrap: true));
        statusRow.AddChild(statusTextCol);
        statusCard.AddChild(statusRow);
        body.AddChild(statusCard);

        // Group 1: Steam 云存档（仅《杀戮尖塔 2》支持 SteamKit2 云端直连；其余开源引擎游戏诚实说明 ZIP 互传）
        if (game.AppId == 2868840)
        {
            body.AddChild(MakeSectionHeaderWithRight("Steam 云存档", "仅手动传输"));
            var cloudCard = MakeCardGroup(radius: 30);
            var cloudRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            cloudRows.AddThemeConstantOverride("separation", 0);
            cloudRows.AddChild(MakeMonolineSubtitleRow(
                SteaMuxIconKind.CloudUpload,
                "上传到 Steam 云",
                "想在电脑上接着玩",
                "",
                () => _launcher.HallPrepareCloudSheetAsync(game.AppId, uploading: true).FireAndForget("Cloud upload sheet")));
            cloudRows.AddChild(MakeHairline());
            cloudRows.AddChild(MakeMonolineSubtitleRow(
                SteaMuxIconKind.CloudDownload,
                "从 Steam 云下载",
                "想在手机上接着玩",
                "",
                () => _launcher.HallPrepareCloudSheetAsync(game.AppId, uploading: false).FireAndForget("Cloud download sheet")));
            cloudCard.AddChild(cloudRows);
            body.AddChild(cloudCard);
            body.AddChild(MakeLabel("只在这台手机上玩，可以跳过这两项。", 28, InkMuted, wrap: true));
        }
        else
        {
            body.AddChild(MakeLabel($"《{game.TitleZh}》存档按 Steam 账号独立隔离保存在本机；跨电脑互传请使用下方「导出存档 / 导入存档文件」。", 28, InkMuted, wrap: true));
        }

        // Group 2: 手机存档
        body.AddChild(MakeSectionHeader("手机存档"));
        var localCard = MakeCardGroup(radius: 30);
        var localRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        localRows.AddThemeConstantOverride("separation", 0);
        localRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ClockHistory,
            "备份与恢复",
            backupCount > 0 ? $"{backupCount} 份历史" : "查看历史",
            rightPillText: null,
            mutedNoChevron: false,
            () => OpenBackupsFlowAsync(game.AppId).FireAndForget("Open backups")));
        localRows.AddChild(MakeHairline());
        localRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ExportShare,
            "导出存档",
            "保存到文件",
            rightPillText: null,
            mutedNoChevron: false,
            () => _launcher.HallExportSavesAsync(game.AppId).FireAndForget("Export saves")));
        localRows.AddChild(MakeHairline());
        localRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.Folder,
            game.AppId == 2868840 ? "导出模组目录" : "导出游戏与模组目录",
            _launcher.HallDescribeExportableDirectory(game.AppId),
            rightPillText: null,
            mutedNoChevron: false,
            () => _launcher.HallExportMergedDepotAsync(game.AppId).FireAndForget("Export game and mods")));
        localCard.AddChild(localRows);
        body.AddChild(localCard);

        // Group 3: 本地导入
        body.AddChild(MakeSectionHeader("本地导入"));
        var importCard = MakeCardGroup(radius: 30);
        var importRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        importRows.AddThemeConstantOverride("separation", 0);
        if (game.AppId == 2868840 && _launcher.HallIsAppInstalled(2868840))
        {
            importRows.AddChild(MakeMonolineActionRow(
                SteaMuxIconKind.UpdateSync,
                "切换游戏版本",
                _launcher.HallInstalledVersionLabel(2868840),
                rightPillText: null,
                mutedNoChevron: false,
                () => OpenSpireBranchSelectSheet(switchingInstalled: true)));
            importRows.AddChild(MakeHairline());
        }
        importRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ImportBox,
            "导入游戏文件",
            _launcher.HallIsAppInstalled(game.AppId) ? _launcher.HallInstalledVersionLabel(game.AppId) : "",
            rightPillText: null,
            mutedNoChevron: false,
            () => OpenGameFileImportSheet(game.AppId)));
        importRows.AddChild(MakeHairline());
        importRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ZipArchive,
            "导入存档文件",
            "",
            rightPillText: null,
            mutedNoChevron: false,
            () => _launcher.HallOpenFilePicker(game.AppId, SteaMuxPickMode.SaveZip)));
        importCard.AddChild(importRows);
        body.AddChild(importCard);

        // Group 4: 空间与卸载管理（默认保留本机存档）
        var (_, totalModsCount, _) = _launcher.HallReadUnifiedMods(game.AppId);
        bool installedOrPartial = _launcher.HallIsAppInstalled(game.AppId) || _launcher.HallHasAppPendingDownload(game.AppId);
        body.AddChild(MakeSectionHeader("空间与卸载管理（默认保留本机存档）"));
        var cleanCard = MakeCardGroup(radius: 30);
        var cleanRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cleanRows.AddThemeConstantOverride("separation", 0);
        cleanRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ModPuzzle,
            "一键清空全部 Mod",
            totalModsCount > 0 ? $"已安装 {totalModsCount} 个 · 保留本体与存档" : "暂无已安装 Mod",
            rightPillText: null,
            mutedNoChevron: totalModsCount == 0,
            () =>
            {
                if (totalModsCount == 0)
                {
                    ShowBannerToast("当前尚未安装任何 Mod", isError: false);
                    return;
                }
                OpenClearAllModsSheet(game.AppId);
            }));
        cleanRows.AddChild(MakeHairline());
        cleanRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.Trash,
            "卸载游戏本体",
            installedOrPartial ? "本体与 Mod 一并卸除 · 保留存档" : "尚未安装",
            rightPillText: null,
            mutedNoChevron: !installedOrPartial,
            () =>
            {
                if (!installedOrPartial)
                {
                    ShowBannerToast("当前游戏尚未下载安装", isError: false);
                    return;
                }
                OpenUninstallGameSheet(game.AppId);
            }));
        cleanCard.AddChild(cleanRows);
        body.AddChild(cleanCard);
        body.AddChild(MakeLabel("提示：若从手机桌面直接「删除 App」，系统会一并清除应用内的游戏、Mod 与本机存档（删除应用前请先导出存档或手动同步 Steam 云）。", 27, InkMuted, wrap: true));

        _pageBody.AddChild(WrapPadded(body, top: 4, bottom: (int)_safeBottomInset + 32));
    }

    private async Task OpenBackupsFlowAsync(uint appId)
    {
        if (appId == 2868840 && !_launcher.HallIsSignedIn)
        {
            OpenSteamLoginPromptSheet(appId);
            return;
        }
        var list = await _launcher.HallLoadBackupsAsync(appId);
        OpenBackupsSheet(appId, list);
    }

    // =========================================================================
    // 09: Mod 配置 (极简一体入口：内置加载器自动挂载 + 单一直达浏览卡片)
    // =========================================================================
    private void BuildModConfigScreen()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        _pageBody.AddChild(BuildFadedSubpageHeader(game.AppId, "Mod 配置"));

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 26);

        bool masterOn = _launcher.HallModsMasterEnabled(game.AppId);
        var (enabledCount, totalCount, modItems) = _launcher.HallReadUnifiedMods(game.AppId);

        // 1. Master Switch Card
        var masterCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        masterCard.AddThemeStyleboxOverride("panel", Box(
            masterOn ? EmeraldCardBg : BgCard,
            masterOn ? EmeraldCardBorder : BorderSubtle,
            2, 30, 34, 28));
        var masterRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        masterRow.AddThemeConstantOverride("separation", 20);
        var masterCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        masterCol.AddThemeConstantOverride("separation", 6);
        masterCol.AddChild(MakeLabel("启用 Mod", 38, InkPrimary, bold: true));
        string loaderHint = game.AppId == 413150
            ? "按 SMAPI 规范校验清单、前置依赖与目录（iOS 暂不支持本机运行《星露谷物语》，可在「导入与设置 → 导出游戏与模组目录」一键导出）"
            : "开启后使用独立 Mod 存档槽，关闭后切回原版存档";
        masterCol.AddChild(MakeLabel(loaderHint, 28, InkSecondary, wrap: true));
        masterRow.AddChild(masterCol);
        masterRow.AddChild(MakeTogglePill(masterOn, () => _launcher.HallToggleModsMaster(game.AppId)));
        masterCard.AddChild(masterRow);
        body.AddChild(masterCard);

        // 2. Single Unified Mod Store Card (Workshop for Spire 2 / Brotato; In-App Nexus Mods for Stardew Valley)
        string storeTitle = game.SupportsWorkshop ? "浏览创意工坊" : "浏览 Nexus 模组";
        string storeSubtitle = game.SupportsWorkshop
            ? "自动检查并下载工坊声明的缺失前置"
            : "在线搜索星露谷 SMAPI 模组，点按即可一键安装启用";
        var storeCard = MakeCardGroup(radius: 30);
        storeCard.AddChild(MakeMonolineSubtitleRow(
            game.SupportsWorkshop ? SteaMuxIconKind.WorkshopCube : SteaMuxIconKind.Compass,
            storeTitle,
            storeSubtitle,
            "",
            () => OpenBrowseModsForSelectedGame()));
        body.AddChild(storeCard);

        // 3. My Mods Header: 我的 Mod  X / Y 已启用   + 本地导入 (>= 44pt touch target)
        var myHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var myTitle = MakeLabel($"我的 Mod   已选择 {enabledCount} / {totalCount}", 32, InkSecondary, bold: true);
        myTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        myTitle.VerticalAlignment = VerticalAlignment.Center;
        myHeader.AddChild(myTitle);

        var importTapHost = new Control { CustomMinimumSize = new Vector2(210, 108) };
        var importAction = new HBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        importAction.AddThemeConstantOverride("separation", 8);
        importAction.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Plus, Cyan, 28));
        var impLbl = MakeLabel("本地导入", 31, Cyan, bold: true);
        impLbl.VerticalAlignment = VerticalAlignment.Center;
        importAction.AddChild(impLbl);
        importTapHost.AddChild(importAction);
        importTapHost.AddChild(OverlayTap(() => _launcher.HallOpenFilePicker(game.AppId, SteaMuxPickMode.ModZip)));
        myHeader.AddChild(importTapHost);
        body.AddChild(myHeader);

        // 4. Installed Mods Card
        var myCard = MakeCardGroup(radius: 30);
        if (modItems.Count == 0)
        {
            bool recoveryPending = game.AppId != 2868840 && _launcher.MultiGames.IsModRecoveryPending(game.AppId);
            var emptyPad = Pad(36, 44);
            var emptyCol = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            emptyCol.AddThemeConstantOverride("separation", 12);
            var t1 = MakeLabel(recoveryPending ? "正在恢复模组" : "尚未安装模组", 35, recoveryPending ? Cyan : InkPrimary, bold: true);
            t1.HorizontalAlignment = HorizontalAlignment.Center;
            string sourceGuide = recoveryPending
                ? "正在保护并恢复上次未完成的模组目录更新，原有模组与配置均不会丢失，请稍后刷新。"
                : (game.SupportsWorkshop
                    ? "点按上方「浏览创意工坊」一键安装，或从本地导入 ZIP。"
                    : "点按上方「浏览 Nexus 模组」在线一键安装，无需手动配环境。");
            var t2 = MakeLabel(sourceGuide, 29, InkSecondary, wrap: true);
            t2.HorizontalAlignment = HorizontalAlignment.Center;
            emptyCol.AddChild(t1);
            emptyCol.AddChild(t2);
            emptyPad.AddChild(emptyCol);
            myCard.AddChild(emptyPad);
        }
        else
        {
            var listCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            listCol.AddThemeConstantOverride("separation", 0);
            for (int i = 0; i < modItems.Count; i++)
            {
                if (i > 0) listCol.AddChild(MakeHairline());
                listCol.AddChild(BuildInstalledModRow(game.AppId, modItems[i], i));
            }
            myCard.AddChild(listCol);
        }
        body.AddChild(myCard);

        _pageBody.AddChild(WrapPadded(body, top: 4, bottom: (int)_safeBottomInset + 32));
    }

    private void OpenBrowseModsForSelectedGame()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        _screen = HallScreen.BrowseMods;
        _scroll.ScrollVertical = 0;
        Rebuild();
        if (game.SupportsWorkshop)
        {
            if (_launcher.HallIsSignedIn && _workshopItems.Count == 0)
            {
                int tok = ++_workshopRequestToken;
                _workshopPage = 1;
                _workshopLoadingMore = false;
                _launcher.HallSearchWorkshopAsync(game.AppId, _workshopQuery, _workshopSort, page: 1, append: false, requestToken: tok)
                    .FireAndForget("Initial workshop");
            }
        }
        else if (_nexusItems.Count == 0)
        {
            int tok = ++_nexusRequestToken;
            _nexusOffset = 0;
            _nexusLoadingMore = false;
            _launcher.HallSearchNexusModsAsync(game.AppId, _nexusQuery, _nexusSort, offset: 0, append: false, requestToken: tok)
                .FireAndForget("Initial nexus");
        }
    }

    private void TriggerLoadMoreWorkshop(uint appId)
    {
        if (_workshopLoadingMore || !_launcher.HallIsSignedIn) return;
        _workshopLoadingMore = true;
        int nextPage = _workshopPage + 1;
        int tok = ++_workshopRequestToken;
        Rebuild();
        _launcher.HallSearchWorkshopAsync(appId, _workshopQuery, _workshopSort, page: nextPage, append: true, requestToken: tok)
            .FireAndForget("Workshop next page");
    }

    private void TriggerLoadMoreNexus(uint appId)
    {
        if (_nexusLoadingMore) return;
        _nexusLoadingMore = true;
        int nextOffset = _nexusItems.Count;
        int tok = ++_nexusRequestToken;
        Rebuild();
        _launcher.HallSearchNexusModsAsync(appId, _nexusQuery, _nexusSort, offset: nextOffset, append: true, requestToken: tok)
            .FireAndForget("Nexus next page");
    }

    public void OpenSpireModProblem(string? reason)
    {
        CloseSheet();
        _selectedAppId = 2868840;
        _screen = HallScreen.ModConfig;
        _scroll.ScrollVertical = 0;
        Rebuild();
        _sheetContent.AddChild(MakeSheetHeader("模组准备失败", "请检查下方模组的状态，补齐前置或关闭有问题的模组后再启动。"));
        if (!string.IsNullOrWhiteSpace(reason))
            _sheetContent.AddChild(MakeLabel(reason, 29, Amber, wrap: true));
        _sheetContent.AddChild(MakeSheetPrimaryButton("查看模组", CloseSheet));
        PresentSheet();
    }

    private void ConfirmRemoveMod(uint appId, SteaMuxUnifiedModItem item)
    {
        CloseSheet();
        _sheetContent.AddChild(MakeSheetHeader("移除此模组？", item.Name));
        _sheetContent.AddChild(MakeLabel("这会移除本机的模组文件。只想暂停使用，可以直接关闭开关。", 30, InkSecondary, wrap: true));
        _sheetContent.AddChild(MakeFullPrimaryButton("确认移除", new Color("341920"), Danger, () =>
        {
            CloseSheet();
            _launcher.HallDeleteModAsync(appId, item.Id).FireAndForget("Delete mod");
        }, height: 124f, radius: 26));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    private Control BuildInstalledModRow(uint appId, SteaMuxUnifiedModItem item, int index)
    {
        var (icon, wellBg, wellFg) = (index % 3) switch
        {
            0 => (SteaMuxIconKind.ChartBar, new Color("0f2236"), Cyan),
            1 => (SteaMuxIconKind.Compass, new Color("241b11"), Amber),
            _ => (SteaMuxIconKind.Layers, new Color("1b1630"), new Color("a78bfa")),
        };

        var pad = Pad(30, 22);
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 18);
        row.AddChild(MakeIconBadge(icon, wellBg, wellFg));

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        textCol.AddThemeConstantOverride("separation", 6);
        textCol.AddChild(MakeLabel(item.Name, 35, InkPrimary, bold: true, wrap: true));
        if (item.LoadStatus is { } state)
        {
            textCol.AddChild(MakeLabel($"{item.SourceLabel}  ·  {item.VersionLabel}", 26, InkSecondary, wrap: true));
            textCol.AddChild(MakeLabel(state.Text, 29, state.Warning ? Amber : item.On ? Cyan : InkSecondary, wrap: true));
        }
        else
        {
            bool selected = _launcher.HallIsSingleModUserSelected(appId, item.Id);
            string sub = item.IssueWarning ?? (!selected
                ? $"已手动关闭  ·  {item.SourceLabel}  ·  {item.VersionLabel}"
                : $"{item.SourceLabel}  ·  {item.VersionLabel}");
            textCol.AddChild(MakeLabel(sub, 28, item.IssueWarning != null ? Amber : InkSecondary, wrap: true));
        }
        row.AddChild(textCol);

        row.AddChild(MakeIconTap(SteaMuxIconKind.Trash, InkMuted, 54, () => ConfirmRemoveMod(appId, item)));
        row.AddChild(MakeTogglePill(item.On,
            () => _launcher.HallToggleSingleModAsync(appId, item.Id).FireAndForget("Toggle mod")));

        pad.AddChild(row);
        return pad;
    }

    // =========================================================================
    // 10 & 11: 模组浏览与直装 (对齐 Sts2MobileLauncher：预览头像 + 多维排序 + 详情弹窗 + 滚动自动分页)
    // =========================================================================
    private void BuildBrowseModsScreen()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        string pageTitle = game.SupportsWorkshop ? "创意工坊" : "Nexus 模组";
        _pageBody.AddChild(BuildFadedSubpageHeader(game.AppId, pageTitle));

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 22);

        if (game.SupportsWorkshop)
        {
            // 1. Search Box (supports keyword OR pasting Steam Workshop URL / PublishedFileID)
            var searchBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            searchBox.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 26, 26, 8));
            var searchInner = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            searchInner.AddThemeConstantOverride("separation", 14);
            searchInner.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Search, InkMuted, 36));

            var queryEdit = new LineEdit
            {
                Text = _workshopQuery,
                PlaceholderText = $"搜索《{game.TitleZh}》模组，或粘贴工坊链接 / ID",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 92),
            };
            var emptyField = new StyleBoxEmpty();
            queryEdit.AddThemeStyleboxOverride("normal", emptyField);
            queryEdit.AddThemeStyleboxOverride("focus", emptyField);
            queryEdit.AddThemeStyleboxOverride("read_only", emptyField);
            queryEdit.TextChanged += t => _workshopQuery = t;
            queryEdit.TextSubmitted += t =>
            {
                _workshopQuery = t;
                if (_workshopSort == WorkshopBrowseSort.Subscribed && t.Trim().Length > 0)
                    _workshopSort = WorkshopBrowseSort.Trend;
                _workshopPage = 1;
                _workshopLoadingMore = false;
                _scroll.ScrollVertical = 0;
                int tok = ++_workshopRequestToken;
                _launcher.HallSearchWorkshopAsync(game.AppId, _workshopQuery, _workshopSort, page: 1, append: false, requestToken: tok)
                    .FireAndForget("Workshop search");
            };
            searchInner.AddChild(queryEdit);

            if (_workshopQuery.Length > 0)
            {
                var clearBtn = MakeIconTap(SteaMuxIconKind.Close, InkSecondary, 44, () =>
                {
                    _workshopQuery = "";
                    _workshopPage = 1;
                    _workshopLoadingMore = false;
                    int tok = ++_workshopRequestToken;
                    Rebuild();
                    if (_launcher.HallIsSignedIn)
                    {
                        _launcher.HallSearchWorkshopAsync(game.AppId, "", _workshopSort, page: 1, append: false, requestToken: tok)
                            .FireAndForget("Clear workshop search");
                    }
                });
                clearBtn.CustomMinimumSize = new Vector2(72, 72);
                searchInner.AddChild(clearBtn);
            }
            searchBox.AddChild(searchInner);
            body.AddChild(searchBox);

            // 2. Horizontal Sort Filter Strip (近期热门 / 最多订阅 / 最新发布 / 最近更新 / 最高评分 / 我已订阅)
            var sortStrip = new ScrollContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.ShowNever,
                VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
                ScrollDeadzone = 18,
            };
            sortStrip.GetHScrollBar().ValueChanged += v => _workshopSortScrollH = Math.Max(0, (int)Math.Round(v));
            var sortChips = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
            sortChips.AddThemeConstantOverride("separation", 14);
            Control? activeWorkshopChip = null;
            foreach (var (sortVal, sortLabel) in new (WorkshopBrowseSort Sort, string Label)[]
            {
                (WorkshopBrowseSort.Trend, "近期热门"),
                (WorkshopBrowseSort.MostSubscribed, "最多订阅"),
                (WorkshopBrowseSort.MostRecent, "最新发布"),
                (WorkshopBrowseSort.LastUpdated, "最近更新"),
                (WorkshopBrowseSort.TopRated, "最高评分"),
                (WorkshopBrowseSort.Subscribed, "我已订阅"),
            })
            {
                bool active = _workshopSort == sortVal;
                var sortCopy = sortVal;
                var chipCtrl = MakeFilterChip(sortLabel, active, () =>
                {
                    if (_workshopSort == sortCopy && _workshopItems.Count > 0) return;
                    _workshopSortScrollH = sortStrip.ScrollHorizontal;
                    _workshopSort = sortCopy;
                    _workshopPage = 1;
                    _workshopLoadingMore = false;
                    _workshopItems = [];
                    _workshopStatusNote = _launcher.HallIsSignedIn ? "正在切换排序加载..." : null;
                    _scroll.ScrollVertical = 0;
                    int tok = ++_workshopRequestToken;
                    Rebuild();
                    if (_launcher.HallIsSignedIn)
                    {
                        string q = sortCopy == WorkshopBrowseSort.Subscribed ? "" : _workshopQuery;
                        _launcher.HallSearchWorkshopAsync(game.AppId, q, sortCopy, page: 1, append: false, requestToken: tok)
                            .FireAndForget("Switch workshop sort");
                    }
                });
                if (active) activeWorkshopChip = chipCtrl;
                sortChips.AddChild(chipCtrl);
            }
            sortStrip.AddChild(sortChips);
            body.AddChild(sortStrip);
            RestoreStripHorizontalScroll(sortStrip, activeWorkshopChip, _workshopSortScrollH, v => _workshopSortScrollH = v);

            // 3. Section Header with Result Count
            var listHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            string sectionTitle = _workshopQuery.Trim().Length > 0 && _workshopSort != WorkshopBrowseSort.Subscribed
                ? $"搜索「{_workshopQuery.Trim()}」"
                : DescribeWorkshopSortHeading(_workshopSort);
            var leftLabel = MakeLabel(sectionTitle, 30, InkSecondary, bold: true);
            leftLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            leftLabel.VerticalAlignment = VerticalAlignment.Center;
            listHeader.AddChild(leftLabel);

            if (_workshopTotal > 0 || _workshopItems.Count > 0)
            {
                int shownTotal = Math.Max(_workshopTotal, _workshopItems.Count);
                var countLbl = MakeLabel($"共 {FormatCountZh(shownTotal)} 项", 27, InkMuted);
                countLbl.VerticalAlignment = VerticalAlignment.Center;
                listHeader.AddChild(countLbl);
            }
            body.AddChild(listHeader);

            if (!_launcher.HallIsSignedIn && _workshopItems.Count == 0)
            {
                bool locked = _launcher.HallSteamPersistenceState == SteamAuthPersistenceState.TemporarilyLocked;
                var signCard = MakeCardGroup(radius: 30);
                var signPad = Pad(36, 40);
                var signCol = new VBoxContainer();
                signCol.AddThemeConstantOverride("separation", 20);
                string signHint = locked
                    ? "当前手机钥匙串暂时处于锁定状态，解锁手机后将自动恢复已保存的 Steam 登录态；也可直接重新验证。"
                    : $"登录 Steam 后即可按热门、最新、订阅量浏览并一键安装《{game.TitleZh}》创意工坊模组。";
                signCol.AddChild(MakeLabel(signHint, 31, InkSecondary, wrap: true));
                signCol.AddChild(MakeFullPrimaryButton("登录 Steam", Emerald, EmeraldDarkInk, () => OpenSteamLoginPromptSheet(game.AppId), height: 120f));
                signPad.AddChild(signCol);
                signCard.AddChild(signPad);
                body.AddChild(signCard);
            }
            else if (_workshopStatusNote != null && _workshopItems.Count == 0)
            {
                var loadingCard = MakeCardGroup(radius: 30);
                var p = Pad(36, 40);
                p.AddChild(MakeLabel(_workshopStatusNote, 32, InkSecondary, wrap: true));
                loadingCard.AddChild(p);
                body.AddChild(loadingCard);
            }
            else
            {
                var listCard = MakeCardGroup(radius: 30);
                var listCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                listCol.AddThemeConstantOverride("separation", 0);
                for (int i = 0; i < _workshopItems.Count; i++)
                {
                    if (i > 0) listCol.AddChild(MakeHairline());
                    listCol.AddChild(BuildWorkshopModRow(game.AppId, _workshopItems[i], i));
                }
                if (_workshopItems.Count == 0)
                {
                    var p = Pad(36, 40);
                    p.AddChild(MakeLabel("未找到匹配的创意工坊模组，可切换上方筛选标签或更换关键词。", 31, InkSecondary, wrap: true));
                    listCol.AddChild(p);
                }
                listCard.AddChild(listCol);
                body.AddChild(listCard);

                if (_workshopItems.Count > 0 && _workshopItems.Count < _workshopTotal)
                {
                    var moreCenter = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    string moreText = _workshopLoadingMore
                        ? "正在加载更多模组..."
                        : $"加载更多模组（已显示 {_workshopItems.Count} / {_workshopTotal}）";
                    moreCenter.AddChild(MakePillButton(
                        moreText,
                        CyanChipBg,
                        Cyan,
                        () => TriggerLoadMoreWorkshop(game.AppId),
                        border: CyanPillBorder));
                    body.AddChild(moreCenter);
                }
            }
        }
        else
        {
            // Native In-App Nexus Mods Search + Sort Chips + Preview Avatars + Detail Sheet + Pagination
            var searchBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            searchBox.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 26, 26, 8));
            var searchInner = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            searchInner.AddThemeConstantOverride("separation", 14);
            searchInner.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Search, InkMuted, 36));

            var nxQueryEdit = new LineEdit
            {
                Text = _nexusQuery,
                PlaceholderText = $"搜索《{game.TitleZh}》SMAPI 模组",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 92),
            };
            var emptyField = new StyleBoxEmpty();
            nxQueryEdit.AddThemeStyleboxOverride("normal", emptyField);
            nxQueryEdit.AddThemeStyleboxOverride("focus", emptyField);
            nxQueryEdit.AddThemeStyleboxOverride("read_only", emptyField);
            nxQueryEdit.TextChanged += t => _nexusQuery = t;
            nxQueryEdit.TextSubmitted += t =>
            {
                _nexusQuery = t;
                _nexusOffset = 0;
                _nexusLoadingMore = false;
                _scroll.ScrollVertical = 0;
                int tok = ++_nexusRequestToken;
                _launcher.HallSearchNexusModsAsync(game.AppId, _nexusQuery, _nexusSort, offset: 0, append: false, requestToken: tok)
                    .FireAndForget("Nexus search");
            };
            searchInner.AddChild(nxQueryEdit);

            if (_nexusQuery.Length > 0)
            {
                var clearBtn = MakeIconTap(SteaMuxIconKind.Close, InkSecondary, 44, () =>
                {
                    _nexusQuery = "";
                    _nexusOffset = 0;
                    _nexusLoadingMore = false;
                    int tok = ++_nexusRequestToken;
                    Rebuild();
                    _launcher.HallSearchNexusModsAsync(game.AppId, "", _nexusSort, offset: 0, append: false, requestToken: tok)
                        .FireAndForget("Clear Nexus search");
                });
                clearBtn.CustomMinimumSize = new Vector2(72, 72);
                searchInner.AddChild(clearBtn);
            }
            searchBox.AddChild(searchInner);
            body.AddChild(searchBox);

            // Horizontal Sort Filter Strip (最多推荐 / 热门下载 / 最新发布 / 最近更新)
            var nxSortStrip = new ScrollContainer
            {
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.ShowNever,
                VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
                ScrollDeadzone = 18,
            };
            nxSortStrip.GetHScrollBar().ValueChanged += v => _nexusSortScrollH = Math.Max(0, (int)Math.Round(v));
            var nxSortChips = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
            nxSortChips.AddThemeConstantOverride("separation", 14);
            Control? activeNexusChip = null;
            foreach (var (sortVal, sortLabel) in new (NexusBrowseSort Sort, string Label)[]
            {
                (NexusBrowseSort.Endorsements, "最多推荐"),
                (NexusBrowseSort.Downloads, "热门下载"),
                (NexusBrowseSort.Newest, "最新发布"),
                (NexusBrowseSort.LastUpdated, "最近更新"),
            })
            {
                bool active = _nexusSort == sortVal;
                var sortCopy = sortVal;
                var chipCtrl = MakeFilterChip(sortLabel, active, () =>
                {
                    if (_nexusSort == sortCopy && _nexusItems.Count > 0) return;
                    _nexusSortScrollH = nxSortStrip.ScrollHorizontal;
                    _nexusSort = sortCopy;
                    _nexusOffset = 0;
                    _nexusLoadingMore = false;
                    _nexusItems = [];
                    _nexusStatusNote = "正在切换排序加载...";
                    _scroll.ScrollVertical = 0;
                    int tok = ++_nexusRequestToken;
                    Rebuild();
                    _launcher.HallSearchNexusModsAsync(game.AppId, _nexusQuery, sortCopy, offset: 0, append: false, requestToken: tok)
                        .FireAndForget("Switch Nexus sort");
                });
                if (active) activeNexusChip = chipCtrl;
                nxSortChips.AddChild(chipCtrl);
            }
            nxSortStrip.AddChild(nxSortChips);
            body.AddChild(nxSortStrip);
            RestoreStripHorizontalScroll(nxSortStrip, activeNexusChip, _nexusSortScrollH, v => _nexusSortScrollH = v);

            // Header row: 模组排序标题  |  [● 已授权 / 仅本次 / 暂时锁定 / 绑定 Nexus 账号]
            var nxHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            string nxHeading = _nexusQuery.Trim().Length > 0
                ? $"搜索「{_nexusQuery.Trim()}」"
                : (_nexusSort switch
                {
                    NexusBrowseSort.Downloads => "总下载量最高",
                    NexusBrowseSort.Newest => "最新发布模组",
                    NexusBrowseSort.LastUpdated => "最近更新模组",
                    _ => "社区最多推荐",
                });
            var nxTitle = MakeLabel(nxHeading, 30, InkSecondary, bold: true);
            nxTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            nxTitle.VerticalAlignment = VerticalAlignment.Center;
            nxHeader.AddChild(nxTitle);

            var nxAuthState = _launcher.HallNexus.AuthState;
            var (authPillLabel, authBg, authFg, authBorder) = nxAuthState switch
            {
                SteaMuxNexusAuthState.SavedPersistent => ($"● 已授权 · {_launcher.HallNexus.UserName ?? "Nexus"}", EmeraldCardBg, Emerald, EmeraldCardBorder),
                SteaMuxNexusAuthState.SessionOnly => ($"● 仅本次 · {_launcher.HallNexus.UserName ?? "Nexus"}", CyanChipBg, Cyan, CyanPillBorder),
                SteaMuxNexusAuthState.TemporarilyLocked => ("● 钥匙串暂时锁定", new Color("241b11"), Amber, Amber),
                _ => ("绑定 Nexus 账号", CyanChipBg, Cyan, CyanPillBorder),
            };
            nxHeader.AddChild(MakePillButton(authPillLabel, authBg, authFg, OpenNexusAuthSheet, border: authBorder));
            body.AddChild(nxHeader);

            if (_nexusStatusNote != null && _nexusItems.Count == 0)
            {
                var loadingCard = MakeCardGroup(radius: 30);
                var p = Pad(36, 40);
                p.AddChild(MakeLabel(_nexusStatusNote, 32, InkSecondary, wrap: true));
                loadingCard.AddChild(p);
                body.AddChild(loadingCard);
            }
            else
            {
                var nxStateMap = _launcher.MultiGames.ReadNexusModStates(game.AppId);
                var listCard = MakeCardGroup(radius: 30);
                var listCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                listCol.AddThemeConstantOverride("separation", 0);
                for (int i = 0; i < _nexusItems.Count; i++)
                {
                    if (i > 0) listCol.AddChild(MakeHairline());
                    listCol.AddChild(BuildNexusModRow(game.AppId, _nexusItems[i], i, nxStateMap));
                }
                if (_nexusItems.Count == 0)
                {
                    var p = Pad(36, 40);
                    p.AddChild(MakeLabel("输入英文或中文关键词搜索 Nexus 模组。", 31, InkSecondary, wrap: true));
                    listCol.AddChild(p);
                }
                listCard.AddChild(listCol);
                body.AddChild(listCard);

                if (_nexusItems.Count > 0 && _nexusItems.Count < _nexusTotal)
                {
                    var moreCenter = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    string moreText = _nexusLoadingMore
                        ? "正在加载更多模组..."
                        : $"加载更多模组（已显示 {_nexusItems.Count} / {_nexusTotal}）";
                    moreCenter.AddChild(MakePillButton(
                        moreText,
                        CyanChipBg,
                        Cyan,
                        () => TriggerLoadMoreNexus(game.AppId),
                        border: CyanPillBorder));
                    body.AddChild(moreCenter);
                }
            }
        }

        _pageBody.AddChild(WrapPadded(body, top: 4, bottom: (int)_safeBottomInset + 32));
    }

    private static string DescribeWorkshopSortHeading(WorkshopBrowseSort sort) => sort switch
    {
        WorkshopBrowseSort.Trend => "近期热门（7 天趋势）",
        WorkshopBrowseSort.MostSubscribed => "历史最多订阅",
        WorkshopBrowseSort.MostRecent => "最新发布模组",
        WorkshopBrowseSort.LastUpdated => "最近更新模组",
        WorkshopBrowseSort.TopRated => "最高好评模组",
        WorkshopBrowseSort.Subscribed => "我已订阅的模组",
        _ => "热门模组",
    };

    private static string FormatCountZh(long count)
    {
        if (count >= 100_000_000L)
            return $"{(count / 100_000_000.0):0.#} 亿";
        if (count >= 10_000L)
            return $"{(count / 10_000.0):0.#} 万";
        return count.ToString("N0", CultureInfo.InvariantCulture);
    }

    private Control BuildModPreviewAvatar(string? previewUrl, SteaMuxIconKind fallbackIcon, Color wellBg, Color wellFg, int boxPx = 104, int radius = 22)
    {
        var frame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(boxPx, boxPx),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        frame.AddThemeStyleboxOverride("panel", Box(wellBg, new Color("1f3044"), 2, radius, 0, 0));

        var inner = new Control
        {
            CustomMinimumSize = new Vector2(boxPx, boxPx),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };

        var fallbackCenter = new CenterContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        fallbackCenter.AddChild(SteaMuxIconView.Create(fallbackIcon, wellFg, Math.Max(34, (int)(boxPx * 0.44f))));
        inner.AddChild(fallbackCenter);

        var texRect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        inner.AddChild(texRect);

        if (!string.IsNullOrWhiteSpace(previewUrl))
        {
            string urlCopy = previewUrl;
            var cached = _launcher.HallArt.TryGetOrFetchPreviewUrl(urlCopy, () =>
            {
                if (!GodotObject.IsInstanceValid(texRect) || !GodotObject.IsInstanceValid(fallbackCenter))
                    return;
                var loaded = _launcher.HallArt.TryGetOrFetchPreviewUrl(urlCopy, () => { });
                if (loaded != null)
                {
                    texRect.Texture = loaded;
                    texRect.Visible = true;
                    fallbackCenter.Visible = false;
                }
            });
            if (cached != null)
            {
                texRect.Texture = cached;
                texRect.Visible = true;
                fallbackCenter.Visible = false;
            }
        }

        frame.AddChild(inner);
        return frame;
    }

    private static void RestoreStripHorizontalScroll(ScrollContainer strip, Control? activeChip, int savedScrollH, Action<int> saveScroll)
    {
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(strip)) return;
            int target = Math.Max(0, savedScrollH);
            if (activeChip != null && GodotObject.IsInstanceValid(activeChip) && strip.Size.X > 40f)
            {
                float chipLeft = activeChip.Position.X;
                float chipRight = chipLeft + activeChip.Size.X;
                float viewW = strip.Size.X;
                if (chipRight > target + viewW - 24f)
                    target = (int)MathF.Ceiling(chipRight - viewW + 24f);
                else if (chipLeft < target + 16f)
                    target = Math.Max(0, (int)MathF.Floor(chipLeft - 16f));
            }
            strip.ScrollHorizontal = target;
            saveScroll(strip.ScrollHorizontal);
        }).CallDeferred();
    }

    private static Label MakeSingleLineRowLabel(string text, int fontSize, Color color, bool bold = false)
    {
        var lbl = MakeLabel(text, fontSize, color, bold: bold, wrap: false);
        lbl.AutowrapMode = TextServer.AutowrapMode.Off;
        lbl.ClipText = true;
        lbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return lbl;
    }

    private Control BuildWorkshopModRow(uint appId, WorkshopItem item, int index)
    {
        bool here = _workshopInstalledIds.Contains(item.Id);
        var (icon, wellBg, wellFg) = (index % 4) switch
        {
            0 => (SteaMuxIconKind.ChartBar, new Color("0f2236"), Cyan),
            1 => (SteaMuxIconKind.Compass, new Color("241b11"), Amber),
            2 => (SteaMuxIconKind.ClockHistory, new Color("1b1630"), new Color("a78bfa")),
            _ => (SteaMuxIconKind.ModPuzzle, new Color("0f2520"), Emerald),
        };

        var rowWrap = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 174),
            MouseFilter = MouseFilterEnum.Pass,
        };
        rowWrap.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var rowPad = Pad(28, 22);

        var r = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        r.AddThemeConstantOverride("separation", 20);
        r.AddChild(BuildModPreviewAvatar(item.PreviewUrl, icon, wellBg, wellFg, boxPx: 104, radius: 22));

        var tc = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        tc.AddThemeConstantOverride("separation", 6);
        tc.AddChild(MakeSingleLineRowLabel(item.Title.ReplaceLineEndings(" ").Trim(), 34, InkPrimary, bold: true));

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.AuthorName))
            metaParts.Add(item.AuthorName);
        if (item.Subscriptions > 0)
            metaParts.Add($"{FormatCountZh(item.Subscriptions)} 订阅");
        if (item.VoteScore >= 0.05f)
            metaParts.Add($"{(int)MathF.Round(item.VoteScore * 100f)}% 好评");
        if (item.Bytes > 0)
            metaParts.Add(AppStorage.FormatBytes((long)item.Bytes));
        if (metaParts.Count == 0 && item.TimeUpdated > 0)
            metaParts.Add(DateTimeOffset.FromUnixTimeSeconds(item.TimeUpdated).ToLocalTime().ToString("MM-dd 更新", CultureInfo.InvariantCulture));
        if (metaParts.Count > 0)
            tc.AddChild(MakeSingleLineRowLabel(string.Join("  ·  ", metaParts), 25, Cyan, bold: false));

        string desc = item.Summary.ReplaceLineEndings(" ").Trim();
        if (desc.Length == 0 && item.TagList.Count > 0)
            desc = "标签：" + string.Join(" / ", item.TagList.Take(3));
        if (desc.Length > 0)
            tc.AddChild(MakeSingleLineRowLabel(desc, 27, InkSecondary, bold: false));

        r.AddChild(tc);

        // Right-side placeholder spacer so text never collides with action pill; actual action button sits above row tap!
        var actionSlot = new CenterContainer
        {
            CustomMinimumSize = new Vector2(146, 84),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        r.AddChild(actionSlot);
        rowPad.AddChild(r);
        rowWrap.AddChild(rowPad);

        var itemCopy = item;
        rowWrap.AddChild(OverlayTap(() => _launcher.HallOpenWorkshopModDetailAsync(appId, itemCopy).FireAndForget("Workshop mod detail")));

        var rightOverlay = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var rightPad = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        rightPad.AddThemeConstantOverride("margin_right", 26);
        var rightCenter = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill };
        if (here)
        {
            rightCenter.AddChild(MakeLabel("已安装", 29, Emerald, bold: true));
        }
        else
        {
            var dlBtn = MakePillButton(
                "安装",
                Emerald,
                EmeraldDarkInk,
                () => _launcher.HallInstallWorkshopItemAsync(appId, itemCopy.Id).FireAndForget("Install workshop"));
            rightCenter.AddChild(dlBtn);
        }
        rightPad.AddChild(rightCenter);
        rightOverlay.AddChild(rightPad);
        rowWrap.AddChild(rightOverlay);

        return rowWrap;
    }

    private Control BuildNexusModRow(uint appId, SteaMuxNexusModEntry mod, int index, Dictionary<int, (bool Active, bool HasWarning)> nxStateMap)
    {
        bool hasLocalState = nxStateMap.TryGetValue(mod.ModId, out var localModState);
        bool activeHere = _nexusInstalledIds.Contains(mod.ModId) && (!hasLocalState || localModState.Active);
        var (icon, wellBg, wellFg) = (index % 4) switch
        {
            0 => (SteaMuxIconKind.Compass, new Color("241b11"), Amber),
            1 => (SteaMuxIconKind.ModPuzzle, new Color("0f2520"), Emerald),
            2 => (SteaMuxIconKind.ChartBar, new Color("0f2236"), Cyan),
            _ => (SteaMuxIconKind.Layers, new Color("1b1630"), new Color("a78bfa")),
        };

        var rowWrap = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 174),
            MouseFilter = MouseFilterEnum.Pass,
        };
        rowWrap.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var rowPad = Pad(28, 22);

        var r = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        r.AddThemeConstantOverride("separation", 20);
        r.AddChild(BuildModPreviewAvatar(mod.PictureUrl, icon, wellBg, wellFg, boxPx: 104, radius: 22));

        var tc = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        tc.AddThemeConstantOverride("separation", 6);
        tc.AddChild(MakeSingleLineRowLabel(mod.Name.ReplaceLineEndings(" ").Trim(), 34, InkPrimary, bold: true));

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Author))
            metaParts.Add(mod.Author);
        if (!string.IsNullOrWhiteSpace(mod.Version))
            metaParts.Add("v" + mod.Version.TrimStart('v', 'V'));
        if (mod.Downloads > 0)
            metaParts.Add($"{FormatCountZh(mod.Downloads)} 下载");
        if (mod.Endorsements > 0)
            metaParts.Add($"{FormatCountZh(mod.Endorsements)} 推荐");
        if (metaParts.Count > 0)
            tc.AddChild(MakeSingleLineRowLabel(string.Join("  ·  ", metaParts), 25, Cyan, bold: false));

        string cleanSum = mod.Summary.ReplaceLineEndings(" ").Trim();
        if (cleanSum.Length > 0)
            tc.AddChild(MakeSingleLineRowLabel(cleanSum, 27, InkSecondary, bold: false));

        r.AddChild(tc);

        var actionSlot = new CenterContainer
        {
            CustomMinimumSize = new Vector2(146, 84),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        r.AddChild(actionSlot);
        rowPad.AddChild(r);
        rowWrap.AddChild(rowPad);

        var modCopy = mod;
        rowWrap.AddChild(OverlayTap(() => OpenNexusModDetailSheet(appId, modCopy, activeHere, hasLocalState, localModState.HasWarning)));

        var rightOverlay = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var rightPad = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        rightPad.AddThemeConstantOverride("margin_right", 26);
        var rightCenter = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill };
        if (activeHere)
        {
            rightCenter.AddChild(MakeLabel("已启用", 29, Emerald, bold: true));
        }
        else if (hasLocalState && localModState.HasWarning)
        {
            rightCenter.AddChild(MakeLabel("缺前置", 28, Amber, bold: true));
        }
        else if (hasLocalState)
        {
            rightCenter.AddChild(MakeLabel("未启用", 28, InkSecondary, bold: true));
        }
        else
        {
            rightCenter.AddChild(MakePillButton(
                "安装",
                Emerald,
                EmeraldDarkInk,
                () => _launcher.HallInstallNexusModAsync(appId, modCopy).FireAndForget("Install Nexus mod")));
        }
        rightPad.AddChild(rightCenter);
        rightOverlay.AddChild(rightPad);
        rowWrap.AddChild(rightOverlay);
        return rowWrap;
    }

    public void OpenWorkshopModDetailSheet(uint appId, WorkshopItem item, IReadOnlyList<WorkshopItem>? chain, bool loadingDetails = false)
    {
        CloseSheet();
        _openWorkshopDetailItemId = item.Id;
        PopulateWorkshopModDetailSheetContent(appId, item, chain, loadingDetails);
        PresentSheet();
    }

    public void UpdateWorkshopModDetailSheetIfOpen(uint appId, ulong itemId, WorkshopItem richItem, IReadOnlyList<WorkshopItem>? chain)
    {
        if (!_sheetLayer.Visible || _openWorkshopDetailItemId != itemId)
            return;
        ClearChildren(_sheetContent);
        PopulateWorkshopModDetailSheetContent(appId, richItem, chain, loadingDetails: false);
        AllowScrollPassThrough(_sheetContent);
        UpdateSheetKeyboardLayout(force: true);
    }

    private void PopulateWorkshopModDetailSheetContent(uint appId, WorkshopItem item, IReadOnlyList<WorkshopItem>? chain, bool loadingDetails)
    {
        bool installed = _workshopInstalledIds.Contains(item.Id);
        string authorLine = !string.IsNullOrWhiteSpace(item.AuthorName) ? $"作者：{item.AuthorName}" : $"工坊编号 #{item.Id}";
        _sheetContent.AddChild(MakeSheetHeader(item.Title, authorLine));

        // Top summary card with preview avatar + stats + tags
        var heroBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroBox.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 24, 22));
        var heroRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroRow.AddThemeConstantOverride("separation", 20);
        heroRow.AddChild(BuildModPreviewAvatar(item.PreviewUrl, SteaMuxIconKind.WorkshopCube, new Color("0f2236"), Cyan, boxPx: 132, radius: 24));

        var statCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        statCol.AddThemeConstantOverride("separation", 8);
        if (item.Subscriptions > 0 || item.VoteScore >= 0.05f)
        {
            string popLine = item.Subscriptions > 0 && item.VoteScore >= 0.05f
                ? $"{FormatCountZh(item.Subscriptions)} 人订阅  ·  {(int)MathF.Round(item.VoteScore * 100f)}% 好评"
                : (item.Subscriptions > 0 ? $"{FormatCountZh(item.Subscriptions)} 人订阅" : $"{(int)MathF.Round(item.VoteScore * 100f)}% 好评");
            statCol.AddChild(MakeLabel(popLine, 28, Emerald, bold: true, wrap: true));
        }
        string sizeAndTime = item.Bytes > 0 && item.TimeUpdated > 0
            ? $"大小：{AppStorage.FormatBytes((long)item.Bytes)}  ·  {DateTimeOffset.FromUnixTimeSeconds(item.TimeUpdated).ToLocalTime():yyyy-MM-dd} 更新"
            : (item.Bytes > 0 ? $"大小：{AppStorage.FormatBytes((long)item.Bytes)}" : $"工坊 ID：{item.Id}");
        statCol.AddChild(MakeLabel(sizeAndTime, 27, InkSecondary, wrap: true));
        if (item.TagList.Count > 0)
        {
            statCol.AddChild(MakeLabel("标签：" + string.Join(" · ", item.TagList.Take(5)), 26, Cyan, wrap: true));
        }
        heroRow.AddChild(statCol);
        heroBox.AddChild(heroRow);
        _sheetContent.AddChild(heroBox);

        // Required dependencies section
        var requiredMods = chain != null
            ? chain.Where(x => x.Id != item.Id).ToList()
            : [];
        if (loadingDetails)
        {
            _sheetContent.AddChild(MakeLabel("正在核对前置模组…", 29, Cyan, wrap: true));
        }
        else if (chain == null || chain.Count == 0 || !chain.Any(x => x.Id == item.Id) || item.Problem != null)
        {
            string prompt = _launcher.HallIsSignedIn
                ? "暂时无法核对前置，安装前会重新检查。"
                : "登录 Steam 后可查看前置模组。";
            _sheetContent.AddChild(MakeLabel(prompt, 29, Amber, wrap: true));
        }
        else if (requiredMods.Count == 0)
        {
            _sheetContent.AddChild(MakeLabel("工坊未声明必需的前置模组", 29, InkSecondary, wrap: true));
        }
        else
        {
            int missing = requiredMods.Count(r => !_workshopInstalledIds.Contains(r.Id));
            string summary = missing == 0 ? $"前置模组已安装 · 共 {requiredMods.Count} 个"
                : $"需要 {requiredMods.Count} 个前置模组 · 将补装 {missing} 个";
            _sheetContent.AddChild(MakeLabel(summary, 30, InkPrimary, bold: true, wrap: true));
            foreach (var required in requiredMods)
            {
                bool present = _workshopInstalledIds.Contains(required.Id);
                string note = present ? "已安装" : required.Problem != null ? "暂不可用" : "待安装";
                _sheetContent.AddChild(MakeLabel($"{note}  ·  {required.Title}", 28,
                    present ? InkSecondary : required.Problem != null ? Amber : Cyan, wrap: true));
            }
        }

        string fullText = (!string.IsNullOrWhiteSpace(item.FullDescription) ? item.FullDescription : item.Summary).Trim();
        if (fullText.Length > 1200)
            fullText = fullText[..1200].TrimEnd() + "\n…";
        if (fullText.Length > 0)
        {
            var descCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            descCard.AddThemeStyleboxOverride("panel", Box(new Color("0b121c"), BorderSubtle, 2, 24, 26, 22));
            descCard.AddChild(MakeLabel(fullText, 28, InkSecondary, wrap: true));
            _sheetContent.AddChild(descCard);
        }

        if (item.Problem != null)
        {
            _sheetContent.AddChild(MakeLabel(item.Problem, 28, Amber, wrap: true));
        }

        string ctaLabel = installed
            ? "重新校验并更新此模组"
            : (requiredMods.Count(r => !_workshopInstalledIds.Contains(r.Id)) is > 0 and int missingReq
                ? $"一键安装（含 {missingReq} 个前置模组）"
                : "安装模组");
        _sheetContent.AddChild(MakeSheetPrimaryButton(ctaLabel, () =>
        {
            CloseSheet();
            _launcher.HallInstallWorkshopItemAsync(appId, item.Id).FireAndForget("Install workshop from detail");
        }));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
    }

    private void OpenNexusModDetailSheet(uint appId, SteaMuxNexusModEntry mod, bool activeHere, bool hasLocalState, bool hasWarning)
    {
        CloseSheet();
        string sub = !string.IsNullOrWhiteSpace(mod.Author)
            ? $"作者：{mod.Author}  ·  版本 v{mod.Version.TrimStart('v', 'V')}"
            : $"Nexus #{mod.ModId}  ·  版本 v{mod.Version.TrimStart('v', 'V')}";
        _sheetContent.AddChild(MakeSheetHeader(mod.Name, sub));

        var heroBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroBox.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 24, 22));
        var heroRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroRow.AddThemeConstantOverride("separation", 20);
        heroRow.AddChild(BuildModPreviewAvatar(mod.PictureUrl, SteaMuxIconKind.Compass, new Color("241b11"), Amber, boxPx: 132, radius: 24));

        var statCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        statCol.AddThemeConstantOverride("separation", 8);
        statCol.AddChild(MakeLabel($"{FormatCountZh(mod.Downloads)} 次下载  ·  {FormatCountZh(mod.Endorsements)} 人推荐", 28, Emerald, bold: true, wrap: true));
        if (mod.UpdatedEpochSeconds > 0)
        {
            statCol.AddChild(MakeLabel($"最近更新：{DateTimeOffset.FromUnixTimeSeconds(mod.UpdatedEpochSeconds).ToLocalTime():yyyy-MM-dd}", 27, InkSecondary));
        }
        string stateText = activeHere
            ? "当前状态：已安装并启用"
            : (hasLocalState ? (hasWarning ? "当前状态：已安装（缺少前置模组）" : "当前状态：已安装（当前未启用）") : "支持自动校验 SMAPI 清单与保留用户配置");
        statCol.AddChild(MakeLabel(stateText, 26, hasWarning ? Amber : Cyan, wrap: true));
        heroRow.AddChild(statCol);
        heroBox.AddChild(heroRow);
        _sheetContent.AddChild(heroBox);

        if (!string.IsNullOrWhiteSpace(mod.Summary))
        {
            var descCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            descCard.AddThemeStyleboxOverride("panel", Box(new Color("0b121c"), BorderSubtle, 2, 24, 26, 22));
            descCard.AddChild(MakeLabel(mod.Summary.Trim(), 28, InkSecondary, wrap: true));
            _sheetContent.AddChild(descCard);
        }

        string cta = activeHere ? "重新下载并更新" : "一键下载并安装";
        _sheetContent.AddChild(MakeSheetPrimaryButton(cta, () =>
        {
            CloseSheet();
            _launcher.HallInstallNexusModAsync(appId, mod).FireAndForget("Install Nexus from detail");
        }));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    private void OpenNexusAuthSheet()
    {
        CloseSheet();
        var authState = _launcher.HallNexus.AuthState;
        bool signedIn = _launcher.HallNexus.IsSignedIn;
        bool keepNexusSignedIn = true;

        string subtitle = signedIn
            ? (authState == SteaMuxNexusAuthState.SessionOnly
                ? "当前凭据仅在本次应用运行期间生效，关闭应用后自动清除（不影响 Steam 登录态）。"
                : "已安全保存在本机系统钥匙串，应用覆盖更新后无需重新绑定（与 Steam 登录态相互独立）。")
            : (authState == SteaMuxNexusAuthState.TemporarilyLocked
                ? "手机系统钥匙串当前暂时锁定，解锁屏幕后将自动恢复已保存的 Nexus 绑定；也可重新授权。"
                : "使用 SteaMux 应用标识发起官方 SSO 授权；个人自测亦可粘贴本人 API Key。");

        _sheetContent.AddChild(MakeSheetHeader(
            signedIn ? $"Nexus · {_launcher.HallNexus.UserName}" : "绑定 Nexus 账号",
            subtitle));

        var statusLbl = MakeLabel("", 28, Cyan, wrap: true);
        statusLbl.Visible = false;

        if (signedIn)
        {
            var unbindErrLbl = MakeLabel(
                _launcher.HallNexus.LastSignOutFailed ? "无法从系统钥匙串清除授权，请确认手机已解锁后点击下方重试。" : "",
                28,
                Amber,
                wrap: true);
            unbindErrLbl.Visible = _launcher.HallNexus.LastSignOutFailed;
            _sheetContent.AddChild(unbindErrLbl);

            Control? unbindBtn = null;
            void TryUnbind()
            {
                if (_launcher.HallSignOutNexus())
                    return;
                if (GodotObject.IsInstanceValid(unbindErrLbl))
                {
                    unbindErrLbl.Text = "无法从系统钥匙串清除授权，请确认手机已解锁后点击下方重试。";
                    unbindErrLbl.Visible = true;
                }
                if (unbindBtn != null && GodotObject.IsInstanceValid(unbindBtn) && unbindBtn.GetChildCount() > 0 && unbindBtn.GetChild(0) is CenterContainer cc && cc.GetChildCount() > 0 && cc.GetChild(0) is Label bl)
                {
                    bl.Text = "重试解除绑定";
                }
                UpdateSheetKeyboardLayout(force: true);
            }
            unbindBtn = MakeFullPrimaryButton(
                _launcher.HallNexus.LastSignOutFailed ? "重试解除绑定" : "解除 Nexus 账号绑定",
                new Color("2c1518"),
                Danger,
                TryUnbind,
                height: 118f,
                radius: 26);
            _sheetContent.AddChild(unbindBtn);
            PresentSheet();
            return;
        }

        var (keepCard, setKeepEditable) = MakeKeepSignedInCard(
            initial: true,
            subtitleWhenOn: "保存到系统钥匙串，应用更新后免重登",
            subtitleWhenOff: "仅本次打开有效，退出后不留存凭据",
            on => keepNexusSignedIn = on);
        _sheetContent.AddChild(keepCard);

        bool nexusBusy = false;
        var keyEdit = new LineEdit
        {
            PlaceholderText = "个人自测可选：粘贴本人 Personal API Key",
            Secret = true,
            CustomMinimumSize = new Vector2(0, 108),
        };

        void RunNexusSso()
        {
            if (nexusBusy) return;
            nexusBusy = true;
            keyEdit.Editable = false;
            setKeepEditable(false);
            statusLbl.Visible = true;
            statusLbl.AddThemeColorOverride("font_color", Cyan);
            statusLbl.Text = "正在启动 SteaMux 授权页面...";
            UpdateSheetKeyboardLayout(force: true);

            async Task ExecuteSsoAsync()
            {
                bool attemptDone = false;
                try
                {
                    await _launcher.HallAuthorizeNexusSsoAsync((msg, isTerminal) =>
                    {
                        if (attemptDone && !isTerminal) return;
                        if (isTerminal) attemptDone = true;
                        if (GodotObject.IsInstanceValid(statusLbl))
                        {
                            statusLbl.Visible = true;
                            statusLbl.AddThemeColorOverride("font_color", isTerminal ? Amber : Cyan);
                            statusLbl.Text = msg;
                            UpdateSheetKeyboardLayout(force: true);
                        }
                    }, keepSignedIn: keepNexusSignedIn);
                }
                finally
                {
                    attemptDone = true;
                    // Unconditionally unlock modal controls on every terminal outcome (5xx, 4xx, timeout, cancel, or early return),
                    // never relying on error message keyword matching!
                    nexusBusy = false;
                    if (GodotObject.IsInstanceValid(keyEdit))
                        keyEdit.Editable = true;
                    setKeepEditable(true);
                }
            }
            ExecuteSsoAsync().FireAndForget("Nexus SSO");
        }

        _sheetContent.AddChild(MakeSheetPrimaryButton("使用 SteaMux 标识网页授权", RunNexusSso));
        void SubmitNexusKey()
        {
            if (nexusBusy) return;
            if (keyEdit.Text.Trim().Length == 0)
            {
                statusLbl.Visible = true;
                statusLbl.AddThemeColorOverride("font_color", Danger);
                statusLbl.Text = "请先粘贴有效的 API Key";
                UpdateSheetKeyboardLayout(force: true);
                return;
            }
            nexusBusy = true;
            keyEdit.Editable = false;
            setKeepEditable(false);
            _launcher.HallBindNexusApiKeyAsync(keyEdit.Text, keepNexusSignedIn, err =>
            {
                nexusBusy = false;
                if (GodotObject.IsInstanceValid(keyEdit))
                    keyEdit.Editable = true;
                setKeepEditable(true);
                if (GodotObject.IsInstanceValid(statusLbl))
                {
                    statusLbl.Visible = true;
                    statusLbl.AddThemeColorOverride("font_color", Danger);
                    statusLbl.Text = err;
                    UpdateSheetKeyboardLayout(force: true);
                }
            }).FireAndForget("Bind Nexus key");
        }
        keyEdit.TextSubmitted += _ => SubmitNexusKey();
        _sheetContent.AddChild(keyEdit);
        _sheetContent.AddChild(statusLbl);
        _sheetContent.AddChild(MakeFullPrimaryButton("验证测试密钥", BgElevated, InkPrimary, SubmitNexusKey, height: 112f, radius: 26));
        PresentSheet();
    }

    public void SetWorkshopLoading(uint appId, string accountKey, int requestToken, string message)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        if (requestToken != 0 && requestToken != _workshopRequestToken)
            return;
        _workshopLoadingMore = false;
        _workshopStatusNote = message;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    public void SetWorkshopResults(uint appId, string accountKey, int requestToken, IReadOnlyList<WorkshopItem> items, HashSet<ulong> installedIds) =>
        SetWorkshopPageResults(appId, accountKey, requestToken, items, page: 1, totalCount: items.Count, append: false, installedIds);

    public void SetWorkshopPageResults(
        uint appId,
        string accountKey,
        int requestToken,
        IReadOnlyList<WorkshopItem> items,
        int page,
        int totalCount,
        bool append,
        HashSet<ulong> installedIds)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        if (requestToken != 0 && requestToken != _workshopRequestToken)
            return;

        _workshopLoadingMore = false;
        _workshopPage = Math.Max(1, page);
        if (append && _workshopItems.Count > 0)
        {
            var seen = _workshopItems.Select(x => x.Id).ToHashSet();
            var merged = _workshopItems.ToList();
            foreach (var item in items)
            {
                if (seen.Add(item.Id))
                    merged.Add(item);
            }
            _workshopItems = merged;
            _workshopTotal = items.Count == 0 ? merged.Count : Math.Max(totalCount, merged.Count);
        }
        else
        {
            _workshopItems = items;
            _workshopTotal = Math.Max(totalCount, items.Count);
        }
        _workshopStatusNote = _workshopItems.Count == 0 ? "未找到匹配的创意工坊模组。" : null;
        _workshopInstalledIds = installedIds;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    public void MarkWorkshopInstalledIds(uint appId, string accountKey, HashSet<ulong> installedIds)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        _workshopInstalledIds = installedIds;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    public void SetNexusLoading(uint appId, string accountKey, int requestToken, string message)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        if (requestToken != 0 && requestToken != _nexusRequestToken)
            return;
        _nexusLoadingMore = false;
        _nexusStatusNote = message;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    public void SetNexusResults(uint appId, string accountKey, int requestToken, IReadOnlyList<SteaMuxNexusModEntry> items, HashSet<int> installedIds) =>
        SetNexusPageResults(appId, accountKey, requestToken, items, offset: 0, totalCount: items.Count, append: false, installedIds);

    public void SetNexusPageResults(
        uint appId,
        string accountKey,
        int requestToken,
        IReadOnlyList<SteaMuxNexusModEntry> items,
        int offset,
        int totalCount,
        bool append,
        HashSet<int> installedIds)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        if (requestToken != 0 && requestToken != _nexusRequestToken)
            return;

        _nexusLoadingMore = false;
        _nexusOffset = Math.Max(0, offset);
        if (append && _nexusItems.Count > 0)
        {
            var seen = _nexusItems.Select(x => x.ModId).ToHashSet();
            var merged = _nexusItems.ToList();
            foreach (var item in items)
            {
                if (seen.Add(item.ModId))
                    merged.Add(item);
            }
            _nexusItems = merged;
            _nexusTotal = items.Count == 0 ? merged.Count : Math.Max(totalCount, merged.Count);
        }
        else
        {
            _nexusItems = items;
            _nexusTotal = Math.Max(totalCount, items.Count);
        }
        _nexusStatusNote = _nexusItems.Count == 0 ? "未找到匹配的模组。" : null;
        _nexusInstalledIds = installedIds;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    public void MarkNexusInstalledIds(uint appId, string accountKey, HashSet<int> installedIds)
    {
        if (appId != _selectedAppId || !string.Equals(accountKey, _launcher.HallAccountKey, StringComparison.Ordinal))
            return;
        _nexusInstalledIds = installedIds;
        if (_screen == HallScreen.BrowseMods) Rebuild();
    }

    // =========================================================================
    // 16: 账号与设置 (1:1 对齐极简三卡片样张 16-account-settings.png)
    // =========================================================================
    private void BuildAccountAndSettingsScreen()
    {
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 28);

        body.AddChild(MakeLabel("账号与设置", 60, InkPrimary, bold: true));

        // Card 1: Steam 账号
        bool signedIn = _launcher.HallIsSignedIn;
        var acctCard = MakeCardGroup(radius: 30);
        var acctWrap = new Control { CustomMinimumSize = new Vector2(0, 162), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var acctPad = Pad(32, 30);
        acctPad.SetAnchorsPreset(LayoutPreset.FullRect);
        var acctRow = new HBoxContainer();
        acctRow.AddThemeConstantOverride("separation", 24);

        var avatarWell = new PanelContainer
        {
            CustomMinimumSize = new Vector2(92, 92),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        avatarWell.AddThemeStyleboxOverride("panel", Box(new Color("0c2336"), new Color("1b4364"), 2, 24, 18, 18));
        avatarWell.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.UserCircle, Cyan, 52));
        acctRow.AddChild(avatarWell);

        var acctCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        acctCol.AddThemeConstantOverride("separation", 8);
        acctCol.AddChild(MakeLabel("Steam 账号", 38, InkPrimary, bold: true));
        var steamPersist = _launcher.HallSteamPersistenceState;
        var (subStatus, subColor, subBold) = steamPersist switch
        {
            SteamAuthPersistenceState.SavedPersistent => (
                $"● 已登录{(_launcher.HallAccountName is { Length: > 0 } an ? " · " + an : "")}（已保存）",
                Emerald,
                true),
            SteamAuthPersistenceState.SessionOnly => (
                $"● 已登录{(_launcher.HallAccountName is { Length: > 0 } an2 ? " · " + an2 : "")}（仅本次可用）",
                Cyan,
                true),
            SteamAuthPersistenceState.TemporarilyLocked => (
                "● 凭证暂时锁定（解锁设备后自动恢复）",
                Amber,
                true),
            _ => ("● 未登录", InkSecondary, false),
        };
        acctCol.AddChild(MakeLabel(subStatus, 28, subColor, bold: subBold));
        acctRow.AddChild(acctCol);

        var acctActionLbl = MakeLabel(signedIn ? "切换账号" : "登录", 31, InkSecondary);
        acctActionLbl.VerticalAlignment = VerticalAlignment.Center;
        acctRow.AddChild(acctActionLbl);
        acctRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ChevronRight, InkMuted, 34));
        acctPad.AddChild(acctRow);
        acctWrap.AddChild(acctPad);
        acctWrap.AddChild(OverlayTap(() =>
        {
            if (signedIn) OpenAccountManageSheet();
            else OpenSteamLoginPromptSheet(null);
        }));
        acctCard.AddChild(acctWrap);
        body.AddChild(acctCard);

        // Card 2: 存储空间 + 使用移动数据前询问
        var prefs = _launcher.HallPrefs;
        var storageSnap = _launcher.HallReadStorageSnapshot();
        var sysCard = MakeCardGroup(radius: 30);
        var sysRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        sysRows.AddThemeConstantOverride("separation", 0);
        sysRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.StorageDrive,
            "存储空间",
            $"已安装 {storageSnap.InstalledCount} 款",
            rightPillText: null,
            mutedNoChevron: false,
            OpenStorageInfoSheet));
        sysRows.AddChild(MakeHairline());
        sysRows.AddChild(MakeMonolineSwitchRow(
            SteaMuxIconKind.Cellular,
            "使用移动数据前询问",
            prefs.AskBeforeCellular,
            () =>
            {
                prefs.AskBeforeCellular = !prefs.AskBeforeCellular;
                prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            }));
        sysCard.AddChild(sysRows);
        body.AddChild(sysCard);

        // Card 3: 版本更新 + 隐私说明
        var updater = _launcher.SelfUpdater;
        var metaCard = MakeCardGroup(radius: 30);
        var metaRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        metaRows.AddThemeConstantOverride("separation", 0);

        string updateRight = _tourVersionLabel ?? UpdateAction(updater.State, updater.HasUpdate);
        metaRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.UpdateSync,
            "版本更新",
            updateRight,
            rightPillText: null,
            mutedNoChevron: false,
            OpenSelfUpdateSheet));
        metaRows.AddChild(MakeHairline());
        metaRows.AddChild(MakeMonolineActionRow(
            SteaMuxIconKind.ShieldCheck,
            "隐私说明",
            "",
            rightPillText: null,
            mutedNoChevron: false,
            OpenPrivacySheet));
        metaCard.AddChild(metaRows);
        body.AddChild(metaCard);

        _pageBody.AddChild(WrapPadded(body, top: (int)_safeTopInset + 18, bottom: 32));
    }

    // =========================================================================
    // Bottom Sheets: 07/08 Cloud, 12 One-Tap Update, Ready Sheet, Self-Update, 13, 14, 15, 17, 18
    // =========================================================================

    /// <summary>07 (Upload to Steam Cloud) &amp; 08 (Download from Steam Cloud) Stacked 2-Row Confirmation Sheet (05-img 1:1!).</summary>
    public void OpenCloudConfirmSheet(SteaMuxCloudPreview preview)
    {
        CloseSheet();
        bool up = preview.UploadingToCloud;
        var comparison = preview.Comparison;
        string modeLabel = preview.SourceSet == SaveSetKind.Modded ? "Mod 存档" : "原版存档";
        string otherLabel = preview.SourceSet == SaveSetKind.Modded ? "原版存档" : "Mod 存档";
        bool noUpload = up && comparison.NothingToSend;
        bool removeOnly = up && !noUpload && comparison.ToSend.Count == 0;
        string title = noUpload ? "无需上传" : up ? "更新云端存档？" : "下载到手机？";
        string subtitle = noUpload
            ? "本机没有需要上传的改动，云端文件会保留。"
            : up ? $"用手机上的{modeLabel}更新 Steam 云端进度。"
                 : $"将云端进度写入手机的{modeLabel}，本机{otherLabel}不变。";
        _sheetContent.AddChild(MakeSheetHeader(title, subtitle));

        string localTime = (comparison.LocalNewest ?? preview.LocalSummary.LastChanged) is { } lt
            ? lt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            : comparison.LocalFiles == 0 ? "暂无存档" : "修改时间未知";
        string cloudTime = preview.Comparison.CloudNewest is { } ct
            ? ct.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            : comparison.CloudFiles == 0 ? "暂无存档" : "修改时间未知";

        string localMeta = preview.LocalSummary.Profiles > 0
            ? $"{modeLabel} · {localTime} · {preview.LocalSummary.Profiles} 个档位"
            : $"{modeLabel} · {localTime}";
        string cloudMeta = preview.CloudProfiles > 0
            ? $"{cloudTime} · {preview.CloudProfiles} 个档位"
            : cloudTime;

        var stackCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        stackCard.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 28, 0, 0));
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 0);

        if (up)
        {
            rows.AddChild(MakeCloudCompareRow(SteaMuxIconKind.Phone, "来自手机", localMeta, $"{preview.Comparison.LocalFiles} 个文件"));
            rows.AddChild(MakeSheetHairline());
            rows.AddChild(MakeCloudCompareRow(SteaMuxIconKind.Cloud, "当前云端", cloudMeta, $"{preview.Comparison.CloudFiles} 个文件"));
        }
        else
        {
            rows.AddChild(MakeCloudCompareRow(SteaMuxIconKind.Cloud, "来自 Steam 云", cloudMeta, $"{preview.Comparison.CloudFiles} 个文件"));
            rows.AddChild(MakeSheetHairline());
            rows.AddChild(MakeCloudCompareRow(SteaMuxIconKind.Phone, "当前手机", localMeta, $"{preview.Comparison.LocalFiles} 个文件"));
        }
        stackCard.AddChild(rows);
        _sheetContent.AddChild(stackCard);

        if (noUpload)
        {
            _sheetContent.AddChild(MakeSheetPrimaryButton("关闭", CloseSheet));
            PresentSheet();
            return;
        }

        // Compare individual files. The newest timestamp for the set can hide a newer file on the other side.
        var warnings = new List<string>();
        if (up)
        {
            if (comparison.NewerInCloud > 0)
                warnings.Add($"云端有 {comparison.NewerInCloud} 个文件比手机更新，或修改时间相同但内容不同。上传将覆盖这些文件。");
            if (comparison.ToRemove.Count > 0)
                warnings.Add($"将移除 {comparison.ToRemove.Count} 个只保存在云端的文件。");
            if (!removeOnly)
                _sheetContent.AddChild(MakeLabel($"将上传 {comparison.ToSend.Count} 个新增或变更的文件。", 28, InkSecondary, wrap: true));
        }
        else
        {
            if (comparison.NewerHere > 0)
                warnings.Add($"手机上有 {comparison.NewerHere} 个文件比云端更新。下载将覆盖这些文件。");
            if (comparison.OnlyHere > 0)
                warnings.Add($"本机{modeLabel}中有 {comparison.OnlyHere} 个文件仅保存在手机上，替换后将被移除。");
        }
        if (warnings.Count > 0)
            _sheetContent.AddChild(MakeLabel(string.Join("\n", warnings), 30, Amber, bold: true, wrap: true));

        _sheetContent.AddChild(MakeShieldNote(up
            ? "覆盖或移除云端文件前，会先在手机上备份这些文件。"
            : "替换前会先备份手机上的存档。云端进度不变。"));

        string action = removeOnly ? "备份并移除云端文件" : up ? "备份并上传" : "备份并下载";
        _sheetContent.AddChild(MakeSheetPrimaryButton(action,
            () => _launcher.HallExecuteCloudTransferAsync(preview).FireAndForget("Execute cloud transfer")));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    private static Control MakeCloudCompareRow(SteaMuxIconKind icon, string title, string timeText, string rightSummary)
    {
        var pad = Pad(30, 26);
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 20);
        row.AddChild(SteaMuxIconView.Create(icon, IconMonoline, 40));

        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 4);
        col.AddChild(MakeLabel(title, 34, InkPrimary, bold: true));
        col.AddChild(MakeLabel(timeText, 28, InkSecondary, wrap: true));
        row.AddChild(col);

        var right = MakeLabel(rightSummary, 30, InkSecondary);
        right.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(right);
        pad.AddChild(row);
        return pad;
    }

    /// <summary>12: 一键更新 Bottom Sheet (04-img right 1:1: single grouped card + left emerald checkboxes + 更新 X 项).</summary>
    public void OpenUpdateSheet(SteaMuxUpdatePlan plan, bool comparable = true)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(plan.AppId);
        string scope = plan.AppId == 2868840 ? "当前分支的游戏本体和可用的工坊模组" :
            game.SupportsWorkshop ? "游戏本体、已购 DLC 和可用的工坊模组" : "游戏本体和已购 DLC";
        _sheetContent.AddChild(MakeSheetHeader("一键更新", $"检查{scope}。\n本地导入和 Nexus 模组需单独管理。"));
        if (!comparable)
            _sheetContent.AddChild(MakeLabel("无法核对本体版本，请确认安装来源及版本分支。", 30, Amber, wrap: true));

        if (!plan.GameHasUpdate && plan.ModUpdates.Count == 0)
        {
            if (comparable)
                _sheetContent.AddChild(MakeShieldNote($"《{game.TitleZh}》本次可核对的项目已是最新版。"));
            _sheetContent.AddChild(MakeSheetPrimaryButton("知道了", CloseSheet));
            if (plan.AppId == 2868840)
                _sheetContent.AddChild(MakeSheetCancelTextButton("切换测试版 / 正式版", () => OpenSpireBranchSelectSheet(switchingInstalled: true)));
            PresentSheet();
            return;
        }

        bool updateGame = plan.GameHasUpdate;
        var selectedMods = plan.ModUpdates.Select(m => m.Item.Id).ToHashSet();
        Label? ctaLabel = null;
        Control? primaryBtn = null;

        void RefreshCtaText()
        {
            if (ctaLabel == null || !GodotObject.IsInstanceValid(ctaLabel)) return;
            int count = (updateGame ? 1 : 0) + selectedMods.Count;
            long bytes = (updateGame ? plan.EstimatedGameBytes : 0) +
                         plan.ModUpdates.Where(m => selectedMods.Contains(m.Item.Id)).Sum(m => (long)m.Item.Bytes);
            bool known = (!updateGame || plan.EstimatedGameBytes > 0) &&
                plan.ModUpdates.All(m => !selectedMods.Contains(m.Item.Id) || m.Item.Bytes > 0);
            bool hasEstimated = updateGame && plan.IsEstimatedSize && plan.EstimatedGameBytes > 0;
            if (count == 0)
                ctaLabel.Text = "请至少勾选 1 项";
            else if (known && bytes > 0)
                ctaLabel.Text = $"更新 {count} 项  ·  {(hasEstimated ? "预计 " : "")}{AppStorage.FormatBytes(bytes)}";
            else
                ctaLabel.Text = $"更新 {count} 项";

            if (primaryBtn != null && GodotObject.IsInstanceValid(primaryBtn))
                primaryBtn.Modulate = count > 0 ? Colors.White : new Color(1f, 1f, 1f, 0.45f);
        }

        var groupCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        groupCard.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 28, 0, 0));
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 0);

        int rowIndex = 0;
        if (plan.GameHasUpdate)
        {
            string gameTitle = plan.PendingDlcChanges > 0 ? $"游戏本体与 {plan.PendingDlcChanges} 个 DLC" : "游戏本体";
            string sizeStr = plan.EstimatedGameBytes > 0
                ? $"{(plan.IsEstimatedSize ? "预计 " : "")}{AppStorage.FormatBytes(plan.EstimatedGameBytes)}"
                : "大小待核实";
            rows.AddChild(MakeLeftCheckboxRow(
                gameTitle,
                $"{plan.CurrentGameVersion}  →  {plan.TargetGameVersion}",
                sizeStr,
                initial: true,
                on =>
                {
                    updateGame = on;
                    RefreshCtaText();
                }));
            rowIndex++;
        }

        foreach (var m in plan.ModUpdates)
        {
            if (rowIndex > 0) rows.AddChild(MakeSheetHairline());
            ulong id = m.Item.Id;
            string modSize = m.Item.Bytes > 0 ? AppStorage.FormatBytes((long)m.Item.Bytes) : "工坊更新";
            string updatedAt = DateTimeOffset.FromUnixTimeSeconds(m.Item.TimeUpdated).ToLocalTime().ToString("MM-dd", CultureInfo.InvariantCulture);
            rows.AddChild(MakeLeftCheckboxRow(
                m.Item.Title,
                $"创意工坊  →  {updatedAt} 最新版",
                modSize,
                initial: true,
                on =>
                {
                    if (on) selectedMods.Add(id); else selectedMods.Remove(id);
                    RefreshCtaText();
                }));
            rowIndex++;
        }

        groupCard.AddChild(rows);
        _sheetContent.AddChild(groupCard);
        _sheetContent.AddChild(MakeShieldNote("更新前自动备份存档和模组配置。空间充足时会保留旧版，直到新文件准备好。"));

        primaryBtn = MakeSheetPrimaryButtonWithRef("更新", out ctaLabel, () =>
        {
            if (!updateGame && selectedMods.Count == 0) return;
            _launcher.HallApplySelectedUpdatesAsync(plan, updateGame, selectedMods).FireAndForget("Apply updates");
        });
        RefreshCtaText();
        _sheetContent.AddChild(primaryBtn);
        if (plan.AppId == 2868840)
            _sheetContent.AddChild(MakeSheetCancelTextButton("切换测试版 / 正式版", () => OpenSpireBranchSelectSheet(switchingInstalled: true)));
        PresentSheet();
    }

    internal void NavigateToGameDetailForDownload(uint appId)
    {
        _selectedAppId = appId;
        _screen = HallScreen.GameDetail;
        _scroll.ScrollVertical = 0;
        Rebuild();
    }

    /// <summary>Minimalist branch selector exclusively for Slay the Spire 2 (2868840): Beta (public-beta) vs Stable (public).</summary>
    public void OpenSpireBranchSelectSheet(bool switchingInstalled = false)
    {
        CloseSheet();
        var (currentBranch, betaBadge, stableBadge, betaSub, stableSub) = _launcher.HallReadSpireBranchHints();
        var spire = SteaMuxCatalog.Find(2868840);
        string selectedBranch = switchingInstalled && currentBranch == STS2Mobile.Launcher.GameInstaller.BetaBranch
            ? STS2Mobile.Launcher.GameInstaller.NormalBranch
            : STS2Mobile.Launcher.GameInstaller.BetaBranch;

        _sheetContent.AddChild(MakeSheetHeader(switchingInstalled ? "切换游戏版本" : "选择下载版本", ""));

        var optionsCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        optionsCol.AddThemeConstantOverride("separation", 18);

        var syncers = new List<Action>();
        Control BuildBranchOption(string branchKey, string title, string? badgeText, bool badgeEmerald, string subtitle)
        {
            var card = new PanelContainer
            {
                CustomMinimumSize = new Vector2(0, 142),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            var pad = Pad(28, 24);
            var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 22);

            var radioOuter = new PanelContainer
            {
                CustomMinimumSize = new Vector2(46, 46),
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
            };
            var radioInner = new PanelContainer
            {
                CustomMinimumSize = new Vector2(22, 22),
                SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
            };
            radioInner.AddThemeStyleboxOverride("panel", Box(Emerald, Colors.Transparent, 0, 11, 0, 0));
            radioOuter.AddChild(radioInner);
            row.AddChild(radioOuter);

            var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            textCol.AddThemeConstantOverride("separation", 6);
            var titleRow = new HBoxContainer();
            titleRow.AddThemeConstantOverride("separation", 12);
            titleRow.AddChild(MakeLabel(title, 36, InkPrimary, bold: true));
            if (!string.IsNullOrEmpty(badgeText))
            {
                var pill = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
                pill.AddThemeStyleboxOverride("panel", Box(
                    badgeEmerald ? new Color("10362a") : new Color("162336"),
                    badgeEmerald ? new Color("226b52") : BorderSheet,
                    2, 99, 16, 4));
                pill.AddChild(MakeLabel(badgeText, 24, badgeEmerald ? Emerald : InkSecondary, bold: true));
                titleRow.AddChild(pill);
            }
            textCol.AddChild(titleRow);
            textCol.AddChild(MakeLabel(subtitle, 27, InkSecondary, wrap: true));
            row.AddChild(textCol);

            var rightSize = MakeLabel("~" + spire.SizeEstimate, 29, InkSecondary);
            rightSize.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(rightSize);

            pad.AddChild(row);
            card.AddChild(pad);

            void SyncVisual()
            {
                bool active = string.Equals(selectedBranch, branchKey, StringComparison.Ordinal);
                card.AddThemeStyleboxOverride("panel", Box(
                    active ? EmeraldCardBg : BgSheetCard,
                    active ? Emerald : BorderSheet,
                    active ? 3 : 2,
                    28, 0, 0));
                radioOuter.AddThemeStyleboxOverride("panel", Box(
                    new Color("111b27"),
                    active ? Emerald : new Color("475569"),
                    3, 23, 9, 9));
                radioInner.Visible = active;
            }
            syncers.Add(SyncVisual);

            var tapWrap = new Control { CustomMinimumSize = new Vector2(0, 142), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.SetAnchorsPreset(LayoutPreset.FullRect);
            tapWrap.AddChild(card);
            tapWrap.AddChild(OverlayTap(() =>
            {
                selectedBranch = branchKey;
                foreach (var sync in syncers) sync();
            }));
            return tapWrap;
        }

        optionsCol.AddChild(BuildBranchOption(STS2Mobile.Launcher.GameInstaller.BetaBranch, "Beta 测试版", betaBadge, badgeEmerald: betaBadge != null, betaSub));
        optionsCol.AddChild(BuildBranchOption(STS2Mobile.Launcher.GameInstaller.NormalBranch, "正式版", stableBadge, badgeEmerald: currentBranch == STS2Mobile.Launcher.GameInstaller.NormalBranch, stableSub));
        foreach (var sync in syncers) sync();
        _sheetContent.AddChild(optionsCol);

        string cta = switchingInstalled ? "备份存档并切换" : "开始下载";
        _sheetContent.AddChild(MakeSheetPrimaryButton(cta, () =>
            _launcher.HallStartSpireBranchDownload(selectedBranch, switchingInstalled)));
        PresentSheet();
    }

    private static Control MakeLeftCheckboxRow(
        string title,
        string sub,
        string rightSize,
        bool initial,
        Action<bool> onChanged,
        bool wrapSubtitle = false)
    {
        bool state = initial;
        var wrap = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 128),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        wrap.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var pad = Pad(28, 24);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 22);

        var checkBadge = new PanelContainer
        {
            CustomMinimumSize = new Vector2(52, 52),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        void SyncCheck()
        {
            ClearChildren(checkBadge);
            checkBadge.AddThemeStyleboxOverride("panel", Box(
                state ? Emerald : new Color("1a2636"),
                state ? Emerald : new Color("334155"),
                2, 14, 9, 9));
            if (state)
                checkBadge.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Check, EmeraldDarkInk, 32));
        }
        SyncCheck();
        row.AddChild(checkBadge);

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        textCol.AddThemeConstantOverride("separation", 4);
        textCol.AddChild(wrapSubtitle
            ? MakeLabel(title, 33, InkPrimary, bold: true, wrap: true)
            : MakeSingleLineRowLabel(title, 34, InkPrimary, bold: true));
        textCol.AddChild(wrapSubtitle
            ? MakeLabel(sub, 27, InkSecondary, wrap: true)
            : MakeSingleLineRowLabel(sub, 27, InkSecondary));
        row.AddChild(textCol);

        if (rightSize.Length > 0)
        {
            var sz = MakeLabel(rightSize, 29, InkSecondary);
            sz.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(sz);
        }

        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(() =>
        {
            state = !state;
            onChanged(state);
            SyncCheck();
        }));
        return wrap;
    }

    /// <summary>
    /// Honest Ready &amp; Export Sheet for 413150 (Stardew Valley) and 1942280 (Brotato) showing verified installation + merged DLCs.
    /// </summary>
    public void OpenExternalEngineReadySheet(uint appId)
    {
        ClearChildren(_sheetContent);
        var game = SteaMuxCatalog.Find(appId);
        var merged = _launcher.HallReadMergedDlcs(appId);
        string verLabel = _launcher.HallInstalledVersionLabel(appId);

        _sheetContent.AddChild(MakeSheetHeader(
            $"《{game.TitleZh}》已验证就绪",
            "正版文件与所购扩展内容已完成校验合并。"));

        var readyCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        readyCard.AddThemeStyleboxOverride("panel", Box(EmeraldCardBg, EmeraldCardBorder, 2, 28, 30, 26));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);

        string headline = merged.MergedDlcCount > 0
            ? $"已就绪：本体 + 已自动合并 {merged.MergedDlcCount} 个 DLC"
            : $"已就绪：正版游戏本体（{verLabel}）";
        col.AddChild(MakeLabel(headline, 35, Emerald, bold: true, wrap: true));

        if (merged.AllMergedFiles.Count > 0)
        {
            string packPreview = string.Join("、", merged.AllMergedFiles.Take(4));
            if (merged.AllMergedFiles.Count > 4) packPreview += $" 等 {merged.AllMergedFiles.Count} 个文件";
            col.AddChild(MakeLabel($"已合入文件：{packPreview}", 28, InkSecondary, wrap: true));
        }
        else
        {
            col.AddChild(MakeLabel($"存储目录：Documents/games/{appId}/depot/", 28, InkSecondary, wrap: true));
        }
        readyCard.AddChild(col);
        _sheetContent.AddChild(readyCard);

        string coreName = appId == 413150 ? "FNA (.NET)" : "Godot 3.5";
        _sheetContent.AddChild(MakeLabel(
            $"为确保《杀戮尖塔 2》所用的 Godot 4.5 进程上下文 100% 稳定零冲突，《{game.TitleZh}》独立的 {coreName} iOS 渲染核心正在专项引擎里程碑中集成。当前你已可完整管理其正版本体、自动合入的 DLC、本地存档与 Mod，或将合包目录一键导出到系统「文件」。",
            29, InkSecondary, wrap: true));

        _sheetContent.AddChild(MakeSheetPrimaryButton("导出已合包目录到系统文件",
            () => _launcher.HallExportMergedDepotAsync(appId).FireAndForget("Export merged depot")));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    /// <summary>19: 极简版本更新居中卡片 (1:1 对齐 19-self-update-sheet.png：版本、主动作、发布页链接，仅失败时提示重试).</summary>
    private static string UpdateAction(string state, bool available) => state switch
    {
        "checking" => "正在检查…",
        "ready" => available ? "更新到最新版" : "已是最新版",
        "error" => "检查失败，重试",
        _ => "检查更新",
    };

    public void OpenSelfUpdateSheet() => OpenSelfUpdateSheet(triggerFreshCheck: false);

    public void OpenSelfUpdateSheet(bool triggerFreshCheck)
    {
        CloseSheet();
        _isSelfUpdateSheetOpen = true;
        var u = _launcher.SelfUpdater;
        if (triggerFreshCheck) u.StartCheck();
        else u.Poll();

        RenderVersionResult(u.State, u.HasUpdate, u.CurrentVersion, u.LatestVersion, () =>
        {
            if (!u.InstallViaSideStore()) SteaMuxExternalLinks.OpenReleases();
            CloseSheet();
        });
    }

    private void RenderVersionResult(string state, bool hasUpdate, string current, string latest, Action install)
    {
        bool available = state == "ready" && hasUpdate;
        string action = UpdateAction(state, available);
        string version = available ? $"当前 v{current}  →  v{latest.TrimStart('v', 'V')}" : $"当前版本  v{current}";
        _sheetContent.AddChild(MakeSheetHeader("版本更新", version));
        if (available)
            _sheetContent.AddChild(MakeSheetPrimaryButton(action, install));
        else if (state is "ready" or "checking")
        {
            _sheetContent.AddChild(MakeLabel(action, 40, state == "ready" ? Emerald : InkPrimary, bold: true));
            if (state == "ready")
                _sheetContent.AddChild(MakeSheetCancelTextButton("重新检查", () => OpenSelfUpdateSheet(true)));
        }
        else
        {
            if (state == "error")
                _sheetContent.AddChild(MakeLabel("暂时无法确认最新版本，请稍后重试。", 30, Amber, wrap: true));
            _sheetContent.AddChild(MakeSheetPrimaryButton(action, () => OpenSelfUpdateSheet(true)));
        }

        var releaseHost = new Control { CustomMinimumSize = new Vector2(0, 96), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var releaseCenter = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        releaseCenter.SetAnchorsPreset(LayoutPreset.FullRect);
        var releaseRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        releaseRow.AddThemeConstantOverride("separation", 10);
        releaseRow.AddChild(MakeLabel("版本发布页", 31, InkSecondary, bold: true));
        releaseRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ExternalLink, InkSecondary, 28));
        releaseCenter.AddChild(releaseRow);
        releaseHost.AddChild(releaseCenter);
        releaseHost.AddChild(OverlayTap(() =>
        {
            CloseSheet();
            SteaMuxExternalLinks.OpenReleases();
        }));
        _sheetContent.AddChild(releaseHost);

        PresentSheet();
    }

    private void OpenPrivacySheet()
    {
        CloseSheet();
        _sheetContent.AddChild(MakeSheetHeader("隐私说明", ""));
        _sheetContent.AddChild(MakeLabel(
            "Steam 账号与密码仅通过加密通道直发 Valve 官方节点验证，持久令牌保存在本机系统钥匙串，不向任何第三方上传。\n\n" +
            "游戏存档默认按账号独立保存在本机，仅在你手动选择上传或下载时才会与 Steam 云同步。",
            30, InkSecondary, wrap: true));
        _sheetContent.AddChild(MakeSheetPrimaryButton("知道了", CloseSheet));
        PresentSheet();
    }

    private void OpenStorageInfoSheet()
    {
        CloseSheet();
        var snap = _launcher.HallReadStorageSnapshot();
        string icloudLine = snap.BackupExclusionVerified
            ? "iCloud 自动备份排除标记：已验证生效（不挤占云空间）"
            : "iCloud 自动备份排除标记：下载或导入游戏目录时自动写入";
        string body =
            $"已安装正版游戏：{snap.InstalledCount} / {SteaMuxCatalog.Games.Count} 款\n" +
            $"游戏本体与 Mod 占用：{snap.UsedGamesAndModsText}\n" +
            $"本地存档与快照占用：{snap.UsedSavesText}\n" +
            $"手机剩余可用空间：{snap.FreeText}\n\n" +
            icloudLine;
        _sheetContent.AddChild(MakeSheetHeader("手机存储空间", snap.HasError ? "部分目录统计受限，请稍后重试。" : "游戏文件和存档分开存放。"));
        _sheetContent.AddChild(MakeLabel(body, 30, InkSecondary, wrap: true));

        var cleanableGames = SteaMuxCatalog.Games
            .Where(g => _launcher.HallIsAppInstalled(g.AppId) ||
                        _launcher.HallHasAppPendingDownload(g.AppId) ||
                        _launcher.HallReadUnifiedMods(g.AppId).TotalCount > 0)
            .ToList();
        if (cleanableGames.Count > 0)
        {
            var cleanCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            cleanCard.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 0, 0));
            var cleanList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            cleanList.AddThemeConstantOverride("separation", 0);
            for (int i = 0; i < cleanableGames.Count; i++)
            {
                var g = cleanableGames[i];
                var (gb, mb, _) = _launcher.HallMeasureSingleAppBytes(g.AppId);
                int mc = _launcher.HallReadUnifiedMods(g.AppId).TotalCount;
                bool hasGame = _launcher.HallIsAppInstalled(g.AppId) || _launcher.HallHasAppPendingDownload(g.AppId);
                string rightTxt = hasGame
                    ? $"清理本体 / Mod（{AppStorage.FormatBytes(gb + mb)}）"
                    : $"清空 {mc} 个 Mod（{AppStorage.FormatBytes(mb)}）";
                var gCopy = g;
                cleanList.AddChild(MakeMonolineActionRow(
                    SteaMuxIconKind.Trash,
                    $"《{g.TitleZh}》空间清理",
                    rightTxt,
                    rightPillText: null,
                    mutedNoChevron: false,
                    () =>
                    {
                        if (hasGame) OpenUninstallGameSheet(gCopy.AppId);
                        else OpenClearAllModsSheet(gCopy.AppId);
                    }));
                if (i + 1 < cleanableGames.Count)
                    cleanList.AddChild(MakeSheetHairline());
            }
            cleanCard.AddChild(cleanList);
            _sheetContent.AddChild(cleanCard);
        }

        _sheetContent.AddChild(MakeSheetPrimaryButton("知道了", CloseSheet));
        PresentSheet();
    }

    public void OpenClearAllModsSheet(uint appId)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(appId);
        var (_, totalMods, _) = _launcher.HallReadUnifiedMods(appId);
        var (_, modBytes, _) = _launcher.HallMeasureSingleAppBytes(appId);
        string sizeLabel = modBytes > 0 ? $"（预计释放 {AppStorage.FormatBytes(modBytes)}）" : "";

        _sheetContent.AddChild(MakeSheetHeader(
            $"清空《{game.TitleZh}》全部 Mod？",
            $"将移除全部 {totalMods} 个已安装模组并关闭 Mod 总开关。"));
        _sheetContent.AddChild(MakeShieldNote("游戏本体文件、原版存档、Mod 存档与历史备份快照均完整保留，不会被删除。"));
        _sheetContent.AddChild(MakeFullPrimaryButton(
            $"确认清空全部 Mod{sizeLabel}",
            new Color("2c1518"),
            Danger,
            () => _launcher.HallClearAllModsAsync(appId).FireAndForget("Clear all mods"),
            SteaMuxIconKind.Trash,
            height: 124f,
            radius: 28));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    public void OpenUninstallGameSheet(uint appId)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(appId);
        var (gameBytes, modBytes, _) = _launcher.HallMeasureSingleAppBytes(appId);
        long totalBytes = gameBytes + modBytes;
        string ctaText = totalBytes > 0 ? $"一键卸载（{AppStorage.FormatBytes(totalBytes)}）" : "一键卸载";

        _sheetContent.AddChild(MakeSheetHeader(
            $"卸载《{game.TitleZh}》？",
            "本体与 Mod 一并卸除，本机存档保留。"));

        var btnPanel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 126),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        btnPanel.AddThemeStyleboxOverride("panel", Box(new Color("2c1518"), new Color("5c2329"), 2, 28, 32, 20));
        var btnCenter = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        btnCenter.AddChild(MakeLabel(ctaText, 36, Danger, bold: true));
        var btnHost = new Control { CustomMinimumSize = new Vector2(0, 126), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        btnPanel.SetAnchorsPreset(LayoutPreset.FullRect);
        btnCenter.SetAnchorsPreset(LayoutPreset.FullRect);
        btnHost.AddChild(btnPanel);
        btnHost.AddChild(btnCenter);
        btnHost.AddChild(OverlayTap(() =>
            _launcher.HallUninstallGameAsync(appId, alsoClearMods: true, alsoDeleteSaves: false, confirmedSaveAccountKey: null).FireAndForget("Uninstall game")));
        _sheetContent.AddChild(btnHost);

        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    private static string BackupSummary(SteaMuxBackupSlot slot)
    {
        int files = slot.NativeEntry?.CombinedSaveFiles ?? slot.Files;
        long bytes = slot.NativeEntry?.CombinedSaveBytes ?? slot.TotalBytes;
        return $"{files} 个文件 · {AppStorage.FormatBytes(bytes)}";
    }

    private static string BackupLabel(SteaMuxBackupSlot slot) => slot.NativeEntry?.Kind switch
    {
        SaveBackupKind.BeforeCloudSend => "上传前的云端备份",
        SaveBackupKind.BeforeModdedSync => "Mod 同步前备份",
        _ => slot.IsManual ? "手动备份" : "自动备份",
    };

    /// <summary>13: 备份与恢复 Bottom Sheet.</summary>
    public void OpenBackupsSheet(uint appId, IReadOnlyList<SteaMuxBackupSlot> backups)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeSheetHeader("备份与恢复", "显示最近 10 份备份。恢复前会先备份手机上的现有进度。"));

        if (backups.Count == 0)
        {
            _sheetContent.AddChild(MakeLabel("当前还没有历史备份记录。每次存档替换或一键更新前都会自动生成备份，你也可以随时手动创建快照。", 30, InkSecondary, wrap: true));
        }
        else
        {
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, MathF.Min(500f, backups.Count * 142f)),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            };
            var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 14);
            foreach (var b in backups.Take(10))
            {
                var itemBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                itemBox.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 24, 26, 20));
                var r = new HBoxContainer();
                r.AddThemeConstantOverride("separation", 16);
                var tc = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                tc.AddThemeConstantOverride("separation", 4);
                tc.AddChild(MakeLabel($"{BackupLabel(b)} · {b.CreatedUtc.ToLocalTime():MM-dd HH:mm}", 32, InkPrimary, bold: true, wrap: true));
                tc.AddChild(MakeLabel(BackupSummary(b), 27, InkSecondary, wrap: true));
                r.AddChild(tc);
                var slotCopy = b;
                r.AddChild(MakePillButton("恢复", new Color("0e273c"), Cyan,
                    () => OpenRestoreConfirmSheet(appId, slotCopy, backups),
                    border: CyanPillBorder));
                itemBox.AddChild(r);
                list.AddChild(itemBox);
            }
            scroll.AddChild(list);
            _sheetContent.AddChild(scroll);
        }

        _sheetContent.AddChild(MakeSheetPrimaryButton("备份当前进度",
            () => _launcher.HallCreateManualBackupAsync(appId).FireAndForget("Create manual backup")));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    private void OpenRestoreConfirmSheet(uint appId, SteaMuxBackupSlot slot, IReadOnlyList<SteaMuxBackupSlot> allBackups)
    {
        ClearChildren(_sheetContent);
        var game = SteaMuxCatalog.Find(appId);
        string kindZh = BackupLabel(slot);
        string acctLabel = _launcher.HallAccountName ?? (_launcher.HallIsSignedIn ? _launcher.HallAccountKey : "本机默认槽位");
        string scopeLabel = slot.NativeEntry switch
        {
            { Kind: SaveBackupKind.BeforeModdedSync } => "仅替换 Mod 存档，原版存档不变",
            { Kind: SaveBackupKind.BeforeCloudSend } => "写入原版存档。已有 Mod 存档时，也会更新其对应档位",
            { HasModded: false } => "恢复原版存档。备份不含 Mod 存档，当前 Mod 存档将被移除",
            _ => "用备份替换原版和 Mod 存档，备份以外的进度将被移除",
        };

        _sheetContent.AddChild(MakeSheetHeader("确认恢复这份备份？", "仅更改这台手机上的存档，Steam 云端不变。"));

        var detailBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        detailBox.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 28, 22));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(MakeLabel($"《{game.TitleZh}》  ·  {kindZh}", 34, InkPrimary, bold: true, wrap: true));
        col.AddChild(MakeLabel($"时间：{slot.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  ·  {BackupSummary(slot)}", 28, InkSecondary, wrap: true));
        col.AddChild(MakeLabel($"账号：{acctLabel}", 28, InkSecondary, wrap: true));
        col.AddChild(MakeLabel(scopeLabel, 30, Amber, bold: true, wrap: true));
        detailBox.AddChild(col);
        _sheetContent.AddChild(detailBox);

        _sheetContent.AddChild(MakeShieldNote("恢复前会自动备份当前进度，可在「备份与恢复」中找回。"));
        _sheetContent.AddChild(MakeSheetPrimaryButton("备份当前进度并恢复",
            () => _launcher.HallRestoreBackupAsync(appId, slot).FireAndForget("Restore backup")));
        _sheetContent.AddChild(MakeSheetCancelTextButton("返回备份列表", () => OpenBackupsSheet(appId, allBackups)));
        PresentSheet();
    }

    /// <summary>14: 导入游戏文件 Bottom Sheet.</summary>
    private void OpenGameFileImportSheet(uint appId)
    {
        ClearChildren(_sheetContent);
        var game = SteaMuxCatalog.Find(appId);
        string formatHint = appId switch
        {
            413150 => "选择从电脑 Steam 目录打包的《星露谷物语》ZIP 压缩包（含 Stardew Valley.dll 与 Content 资源目录）。",
            1942280 => "请选择电脑上《土豆兄弟》的游戏目录 ZIP 压缩包。\n需包含 Brotato.pck。包内的 DLC 会一起导入。",
            _ => "选择从电脑 Steam 目录打包的正版《杀戮尖塔 2》完整游戏目录 ZIP 压缩包，校验通过后自动完成移动端转码。",
        };
        _sheetContent.AddChild(MakeSheetHeader("导入游戏文件", formatHint));
        _sheetContent.AddChild(MakeSheetPrimaryButton("选择正版游戏 ZIP 压缩包",
            () => _launcher.HallOpenFilePicker(appId, SteaMuxPickMode.GameZip)));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    /// <summary>15: 导入这份存档？ Bottom Sheet.</summary>
    public void OpenSaveImportConfirmSheet(SteaMuxSaveZipInspection inspection)
    {
        ClearChildren(_sheetContent);
        var game = SteaMuxCatalog.Find(inspection.AppId);
        _sheetContent.AddChild(MakeSheetHeader("导入这份存档？", $"《{game.TitleZh}》 · 请核对将被替换的存档类型。"));

        var infoBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        infoBox.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 28, 22));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        col.AddChild(MakeLabel(System.IO.Path.GetFileName(inspection.ArchivePath), 34, InkPrimary, bold: true, wrap: true));
        col.AddChild(MakeLabel(
            $"共 {inspection.Files} 个文件  ·  解压后 {AppStorage.FormatBytes(inspection.UncompressedBytes)}",
            28, InkSecondary, wrap: true));
        col.AddChild(MakeSheetHairline());
        col.AddChild(MakeLabel(
            inspection.HasStandard ? "● 原版存档：将替换本机原版进度" : "○ 原版存档：压缩包未包含 · 本机原版存档保留不变",
            28, inspection.HasStandard ? Emerald : InkSecondary, bold: inspection.HasStandard, wrap: true));
        string modDesc = inspection.HasModded
            ? "● Mod 存档：将替换本机 Mod 进度（Mod 附属配置保留）"
            : (inspection.HasModSidecarsOnly
                ? "○ Mod 存档：未包含进度（仅含附属配置，本机 Mod 进度保留不变）"
                : "○ Mod 存档：压缩包未包含 · 本机 Mod 存档保留不变");
        col.AddChild(MakeLabel(
            modDesc,
            28, inspection.HasModded ? Cyan : InkSecondary, bold: inspection.HasModded, wrap: true));
        infoBox.AddChild(col);
        _sheetContent.AddChild(infoBox);

        if (inspection.HasStandard || inspection.HasModded)
            _sheetContent.AddChild(MakeLabel("按存档类型整体替换。该类型下未打包的本机档位也会被移除。", 28, Amber, wrap: true));
        _sheetContent.AddChild(MakeShieldNote("如有本机存档，将先自动备份再导入。"));
        _sheetContent.AddChild(MakeSheetPrimaryButton("备份并导入",
            () => _launcher.HallConfirmSaveZipImportAsync(inspection).FireAndForget("Confirm save zip")));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", () =>
        {
            PickedModImport.Discard(inspection.ArchivePath);
            CloseSheet();
        }));
        PresentSheet();
    }

    /// <summary>04: 登录 Steam 居中卡片（保留密码占位圆点只读防重交 + ARMux 同款「保持登录」持久化开关 + 节点预检）。</summary>
    public void OpenSteamLoginPromptSheet() => OpenSteamLoginPromptSheet(null, null);

    public void OpenSteamLoginPromptSheet(uint? contextAppId, string? prefillAccount = null)
    {
        _ = contextAppId;
        if (_launcher.HallHasActiveTransferOrOp)
        {
            CloseSheet();
            ShowBannerToast("当前有下载或资源准备任务进行中，请等待完成或取消后再切换账号", isError: true);
            return;
        }
        CloseSheet();
        _isAuthSheetOpen = true;
        _authKeepSignedIn = true;
        _authInputsLocked = false;
        _sheetContent.AddChild(MakeSheetHeader("登录 Steam", ""));

        var fieldNormal = Box(new Color("0a1019"), new Color("1f2e42"), 2, 24, 30, 22);
        var fieldFocus = Box(new Color("0a1019"), Cyan, 2, 24, 30, 22);
        var fieldReadOnly = Box(new Color("080d15"), new Color("182434"), 2, 24, 30, 22);

        string initialUser = prefillAccount ?? _launcher.HallAccountName ?? "";
        var userEdit = new LineEdit
        {
            Text = initialUser,
            PlaceholderText = "Steam 账号",
            CustomMinimumSize = new Vector2(0, 114),
        };
        userEdit.AddThemeStyleboxOverride("normal", fieldNormal);
        userEdit.AddThemeStyleboxOverride("focus", fieldFocus);
        userEdit.AddThemeStyleboxOverride("read_only", fieldReadOnly);

        var passEdit = new LineEdit
        {
            PlaceholderText = "密码",
            Secret = true,
            CustomMinimumSize = new Vector2(0, 114),
        };
        passEdit.AddThemeStyleboxOverride("normal", fieldNormal);
        passEdit.AddThemeStyleboxOverride("focus", fieldFocus);
        passEdit.AddThemeStyleboxOverride("read_only", fieldReadOnly);

        string lastObservedUser = initialUser;
        userEdit.TextChanged += nextUser =>
        {
            // Clear password field ONLY when switching to a different account name or closing the sheet!
            if (!string.Equals(nextUser.Trim(), lastObservedUser.Trim(), StringComparison.OrdinalIgnoreCase) &&
                lastObservedUser.Trim().Length > 0 &&
                passEdit.Editable &&
                passEdit.Text.Length > 0)
            {
                passEdit.Text = "";
            }
            lastObservedUser = nextUser;
        };

        _authUserEdit = userEdit;
        _authPassEdit = passEdit;
        _sheetContent.AddChild(userEdit);
        _sheetContent.AddChild(passEdit);

        var (keepCard, setAuthKeepEditable) = MakeKeepSignedInCard(
            initial: true,
            subtitleWhenOn: "保存到系统钥匙串，应用覆盖更新后免重登",
            subtitleWhenOff: "仅本次会话有效，退出应用后自动清除",
            on => _authKeepSignedIn = on);
        _authKeepSignedInSetEditable = setAuthKeepEditable;
        _sheetContent.AddChild(keepCard);

        _authGuardBox = new VBoxContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _authGuardBox.AddThemeConstantOverride("separation", 16);
        _authGuardEdit = new LineEdit
        {
            PlaceholderText = "Steam 令牌验证码",
            CustomMinimumSize = new Vector2(0, 114),
        };
        _authGuardEdit.AddThemeStyleboxOverride("normal", fieldNormal);
        _authGuardEdit.AddThemeStyleboxOverride("focus", fieldFocus);
        _authGuardEdit.AddThemeStyleboxOverride("read_only", fieldReadOnly);
        _authGuardBox.AddChild(_authGuardEdit);
        _sheetContent.AddChild(_authGuardBox);

        _authStatusRow = new HBoxContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _authStatusRow.AddThemeConstantOverride("separation", 16);
        _authStatusLabel = MakeLabel("", 28, Cyan, wrap: true);
        _authStatusLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _authStatusLabel.VerticalAlignment = VerticalAlignment.Center;
        _authStatusRow.AddChild(_authStatusLabel);

        _authRetryPill = MakePillButton(
            "重试",
            CyanChipBg,
            Cyan,
            () =>
            {
                UpdateAuthSheetStatus("正在重新检测 Steam 官方节点...", spinning: true, isError: false, showRetry: false);
                _launcher.HallPrecheckSteamRoutesAsync(forceRefresh: true).FireAndForget("Retry Steam route precheck");
            },
            border: CyanPillBorder);
        _authRetryPill.Visible = false;
        _authRetryPill.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _authStatusRow.AddChild(_authRetryPill);
        _sheetContent.AddChild(_authStatusRow);

        void SubmitAction()
        {
            if (_authGuardBox != null && _authGuardBox.Visible)
            {
                string code = _authGuardEdit != null ? _authGuardEdit.Text.Trim() : "";
                if (code.Length == 0)
                {
                    UpdateAuthSheetStatus("请输入 Steam 令牌验证码", spinning: false, isError: true);
                    return;
                }
                DisplayServer.VirtualKeyboardHide();
                _launcher.HallSubmitGuardCode(code);
                return;
            }
            if (_authInputsLocked || _launcher.HallIsAuthInFlight)
                return;

            string u = userEdit.Text.Trim(), p = passEdit.Text;
            if (u.Length == 0 || p.Length == 0)
            {
                UpdateAuthSheetStatus("请输入 Steam 账号和密码", spinning: false, isError: true);
                return;
            }
            DisplayServer.VirtualKeyboardHide();
            // Keep Secret •••••••• dots visible in read-only state during login & Steam Guard (never blank out mid-submit!).
            SetAuthInputsEditable(false);
            _launcher.HallSignInPasswordAsync(u, p, keepSignedIn: _authKeepSignedIn).FireAndForget("Password login");
        }

        userEdit.TextSubmitted += _ => passEdit.GrabFocus();
        passEdit.TextSubmitted += _ => SubmitAction();
        if (_authGuardEdit != null)
            _authGuardEdit.TextSubmitted += _ => SubmitAction();

        var loginBtn = MakeFullPrimaryButton("登录", Emerald, EmeraldDarkInk, SubmitAction, height: 122f, radius: 26);
        _authSubmitButton = loginBtn;
        _sheetContent.AddChild(loginBtn);

        PresentSheet();
        _launcher.HallPrecheckSteamRoutesAsync(forceRefresh: true).FireAndForget("Steam route precheck");
    }

    public void SetAuthInputsEditable(bool editable)
    {
        _authInputsLocked = !editable;
        bool guardOpen = _authGuardBox != null && GodotObject.IsInstanceValid(_authGuardBox) && _authGuardBox.Visible;
        if (_authUserEdit != null && GodotObject.IsInstanceValid(_authUserEdit))
            _authUserEdit.Editable = editable;
        if (_authPassEdit != null && GodotObject.IsInstanceValid(_authPassEdit))
        {
            _authPassEdit.Editable = editable;
            _authPassEdit.Modulate = editable ? Colors.White : new Color(1f, 1f, 1f, 0.75f);
        }
        // Lock "保持登录" once credentials are submitted and throughout Steam Guard verification so the visual toggle
        // never drifts out of sync with the keepSignedIn choice captured for this login attempt!
        _authKeepSignedInSetEditable?.Invoke(editable && !guardOpen);
        if (_authSubmitButton != null && GodotObject.IsInstanceValid(_authSubmitButton))
        {
            _authSubmitButton.Modulate = (editable || guardOpen) ? Colors.White : new Color(1f, 1f, 1f, 0.55f);
        }
    }

    private static (Control Card, Action<bool> SetEditable) MakeKeepSignedInCard(bool initial, string subtitleWhenOn, string subtitleWhenOff, Action<bool> onChanged)
    {
        bool state = initial;
        bool editable = true;
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", Box(new Color("0b131e"), new Color("1c2b3e"), 2, 24, 24, 18));
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 18);

        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        col.AddThemeConstantOverride("separation", 4);
        col.AddChild(MakeLabel("保持登录", 32, InkPrimary, bold: true));
        var subLbl = MakeLabel(state ? subtitleWhenOn : subtitleWhenOff, 25, state ? Emerald : InkSecondary, wrap: true);
        col.AddChild(subLbl);
        row.AddChild(col);

        var toggleHost = new CenterContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        void RebuildToggle()
        {
            ClearChildren(toggleHost);
            toggleHost.AddChild(MakeTogglePill(state, () =>
            {
                if (!editable) return;
                state = !state;
                subLbl.Text = state ? subtitleWhenOn : subtitleWhenOff;
                subLbl.AddThemeColorOverride("font_color", state ? Emerald : InkSecondary);
                onChanged(state);
                RebuildToggle();
                AllowScrollPassThrough(toggleHost);
            }));
        }
        RebuildToggle();
        row.AddChild(toggleHost);
        card.AddChild(row);

        void SetEditable(bool nextEditable)
        {
            editable = nextEditable;
            if (GodotObject.IsInstanceValid(card))
                card.Modulate = editable ? Colors.White : new Color(1f, 1f, 1f, 0.58f);
        }

        return (card, SetEditable);
    }

    public void UpdateAuthSheetStatus(string text, bool spinning, bool isError = false, bool showRetry = false)
    {
        if (_authStatusLabel == null || !GodotObject.IsInstanceValid(_authStatusLabel)) return;
        if (isError && !spinning && text != "请输入 Steam 令牌验证码")
        {
            if (_authGuardEdit != null && GodotObject.IsInstanceValid(_authGuardEdit))
                _authGuardEdit.Text = "";
            if (_authGuardBox != null && GodotObject.IsInstanceValid(_authGuardBox))
                _authGuardBox.Visible = false;
            SetAuthInputsEditable(true);
        }
        _authStatusLabel.Text = text;
        _authStatusLabel.AddThemeColorOverride("font_color", isError ? Amber : (spinning ? Cyan : Amber));
        bool visible = text.Length > 0;
        _authStatusLabel.Visible = visible;
        if (_authRetryPill != null && GodotObject.IsInstanceValid(_authRetryPill))
            _authRetryPill.Visible = visible && showRetry;
        if (_authStatusRow != null && GodotObject.IsInstanceValid(_authStatusRow))
            _authStatusRow.Visible = visible;
        if (_sheetLayer.Visible)
            UpdateSheetKeyboardLayout(force: true);
    }

    public void ShowAuthGuardInput(string hint)
    {
        if (_authGuardBox != null && GodotObject.IsInstanceValid(_authGuardBox))
            _authGuardBox.Visible = true;
        // Keep account & •••••••• password dots locked/visible while enabling submit for the Guard code!
        SetAuthInputsEditable(false);
        if (hint.Contains("不正确", StringComparison.Ordinal) || hint.Contains("错误", StringComparison.Ordinal))
        {
            if (_authGuardEdit != null && GodotObject.IsInstanceValid(_authGuardEdit))
                _authGuardEdit.Text = "";
        }
        UpdateAuthSheetStatus(hint, spinning: false);
        _authGuardEdit?.GrabFocus();
    }

    /// <summary>18: 当前账号未拥有这款游戏 Bottom Sheet (with mini game context card).</summary>
    public void OpenNotOwnedSheet(uint appId)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(appId);
        _sheetContent.AddChild(MakeSheetHeader(
            "当前账号未拥有这款游戏",
            $"当前登录的 Steam 账号尚未入库《{game.TitleZh}》。请切换为购买了该游戏的账号，或在「导入与设置」中导入本地正版文件。"));

        var miniGameCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        miniGameCard.AddThemeStyleboxOverride("panel", Box(BgSheetCard, BorderSheet, 2, 26, 24, 20));
        var miniRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        miniRow.AddThemeConstantOverride("separation", 20);
        var miniArt = new PanelContainer
        {
            CustomMinimumSize = new Vector2(88, 128),
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        miniArt.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 14, 0, 0));
        miniArt.AddChild(BuildPosterArtworkControl(game, minHeight: 128f, showPlaceholderText: false, compactSquircle: false));
        miniRow.AddChild(miniArt);

        var miniCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        miniCol.AddThemeConstantOverride("separation", 6);
        miniCol.AddChild(MakeLabel(game.TitleZh, 36, InkPrimary, bold: true));
        miniCol.AddChild(MakeLabel($"{game.TitleEn}  ·  Steam AppID {game.AppId}", 27, InkSecondary, wrap: true));
        miniCol.AddChild(MakeLabel("未检测到当前账号持有许可证", 27, Amber, bold: true));
        miniRow.AddChild(miniCol);
        miniGameCard.AddChild(miniRow);
        _sheetContent.AddChild(miniGameCard);

        _sheetContent.AddChild(MakeSheetPrimaryButton("切换 Steam 账号", () => OpenSteamLoginPromptSheet(appId)));
        _sheetContent.AddChild(MakeFullPrimaryButton("查看 Steam 商店页面", BgElevated, Cyan, () =>
        {
            CloseSheet();
            SteaMuxExternalLinks.OpenSteamStore(appId);
        }, SteaMuxIconKind.ExternalLink, height: 118f, radius: 26));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    public void OpenLowSpaceOverwriteConfirmSheet(Action onConfirm, Action? onCancel = null)
    {
        CloseSheet();
        _onSheetDismissed = onCancel;
        _sheetContent.AddChild(MakeSheetHeader(
            "存储空间较紧，是否覆盖更新？",
            "当前剩余空间不足以同时保留新旧两版《杀戮尖塔 2》游戏本体。继续更新将先释放旧版文件，需等待下载完成后才能进入游戏（本机存档与 Mod 配置不受影响）。"));
        _sheetContent.AddChild(MakeSheetPrimaryButton("继续覆盖更新", () =>
        {
            _onSheetDismissed = null;
            CloseSheet();
            onConfirm();
        }));
        _sheetContent.AddChild(MakeSheetCancelTextButton("取消", CloseSheet));
        PresentSheet();
    }

    public void OpenInsufficientSpaceSheet(uint appId, string reason)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(appId);
        _sheetContent.AddChild(MakeSheetHeader(
            "手机剩余存储空间不足",
            $"当前剩余空间不足以完成《{game.TitleZh}》的下载或解压准备，现有本机游戏与存档均未改动。"));
        _sheetContent.AddChild(MakeLabel(reason, 28, Amber, wrap: true));
        _sheetContent.AddChild(MakeLabel("请前往系统「设置 > 通用 > 存储空间」释放空间，或在「导入与设置」中移除不常玩的本地资源后再试。", 26, InkSecondary, wrap: true));
        _sheetContent.AddChild(MakeSheetPrimaryButton("我知道了", CloseSheet));
        PresentSheet();
    }

    public void OpenQueryFailureRetrySheet(uint appId, string reason, Action onRetry, bool incompleteDownloadPending = false)
    {
        CloseSheet();
        var game = SteaMuxCatalog.Find(appId);
        string headerTitle = incompleteDownloadPending
            ? "下载连接中断（待重新核验续传）"
            : "暂时无法完成 Steam 核验";
        string headerSub = incompleteDownloadPending
            ? $"《{game.TitleZh}》游戏本体尚未下载完成，本机存档已保留。请继续下载完成后再游玩。"
            : $"连接《{game.TitleZh}》授权或清单节点时出现网络波动，现有本机游戏与存档均未改动。";
        string primaryLabel = incompleteDownloadPending ? "继续下载" : "重试连接";
        _sheetContent.AddChild(MakeSheetHeader(headerTitle, headerSub));
        _sheetContent.AddChild(MakeLabel(reason, 28, Amber, wrap: true));
        _sheetContent.AddChild(MakeSheetPrimaryButton(primaryLabel, () =>
        {
            CloseSheet();
            onRetry();
        }));
        _sheetContent.AddChild(MakeFullPrimaryButton("切换 Steam 账号", BgElevated, Cyan, () => OpenSteamLoginPromptSheet(appId), height: 118f, radius: 26));
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    private void OpenAccountManageSheet()
    {
        CloseSheet();
        _sheetContent.AddChild(MakeSheetHeader(
            _launcher.HallAccountName ?? "Steam 账号",
            "切换账号不会删除已下载的游戏本体，每个账号的存档各自独立保存。"));

        var lockCard = MakeCardGroup(radius: 26);
        lockCard.AddChild(MakeMonolineSwitchRow(
            SteaMuxIconKind.ShieldCheck,
            "使用面容 ID / 密码保护凭证",
            _launcher.HallTokenLockEnabled,
            () =>
            {
                CloseSheet();
                _launcher.HallToggleTokenLockAsync().FireAndForget("Toggle lock");
            }));
        _sheetContent.AddChild(lockCard);

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 18);
        var switchBtn = MakeFullPrimaryButton("切换账号", BgElevated, Cyan, () =>
        {
            if (_launcher.HallHasActiveTransferOrOp)
            {
                CloseSheet();
                ShowBannerToast("当前有下载或资源准备任务进行中，请等待完成或取消后再切换账号", isError: true);
                return;
            }
            OpenSteamLoginPromptSheet(null);
        }, height: 120f, radius: 26);
        switchBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var outBtn = MakeFullPrimaryButton("退出登录", new Color("2c1518"), Danger, () =>
        {
            if (_launcher.HallHasActiveTransferOrOp)
            {
                CloseSheet();
                ShowBannerToast("当前有下载或资源准备任务进行中，请等待完成或取消后再退出账号", isError: true);
                return;
            }
            _launcher.HallSignOutAsync().FireAndForget("Sign out");
        }, height: 120f, radius: 26);
        outBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(switchBtn);
        actions.AddChild(outBtn);
        _sheetContent.AddChild(actions);
        _sheetContent.AddChild(MakeSheetCancelTextButton("关闭", CloseSheet));
        PresentSheet();
    }

    // =========================================================================
    // Automated Simulator Visual Tour (STEAMUX_TOUR_DIR) — Isolated Temp Sandbox
    // =========================================================================
    private async Task RunAutomatedVisualTourAsync(string tourDir)
    {
        string sandboxRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "steamux-ui-tour-sandbox-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Directory.CreateDirectory(tourDir);
            System.IO.Directory.CreateDirectory(sandboxRoot);

            // Wait for Launcher.StartupAsync() to settle
            for (int i = 0; i < 120 && (_launcher == null || !_launcher.IsHallStartupSettled); i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            // Warm Steam CDN poster & hero artwork
            foreach (var g in SteaMuxCatalog.Games)
            {
                _launcher?.HallArt.TryGetOrFetch(g.AppId, hero: false, Rebuild);
                _launcher?.HallArt.TryGetOrFetch(g.AppId, hero: true, Rebuild);
            }
            for (int i = 0; i < 180 && _launcher?.HallArt.HasInflight == true; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            async Task CaptureAsync(string fileName)
            {
                for (int f = 0; f < 4; f++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                using var img = GetViewport().GetTexture().GetImage();
                img.SavePng(System.IO.Path.Combine(tourDir, fileName));
            }

            // Phase A: Clean Uninstalled / Signed-Out Sandbox States (01..06)
            _launcher!.EnableTourSandbox(sandboxRoot, accountId: null, accountName: null);
            await _launcher.HallWarmCachesAsync();

            // 01: Poster Wall (2-Column 2:3 Official Steam Posters — Row 2 title visible above tab bar!)
            _launcher.HallPrefs.FilterInstalledOnly = false;
            _launcher.HallPrefs.Layout = SteaMuxLibraryLayout.PosterWall;
            _screen = HallScreen.Library;
            CloseSheet();
            Rebuild();
            await CaptureAsync("01-poster-wall.png");

            // 02: Banner + 3-Column Squircle Grid (clean 84% Stardew crop with 0 residual top yellow pixels!)
            _launcher.HallPrefs.Layout = SteaMuxLibraryLayout.BannerAndIcons;
            Rebuild();
            await CaptureAsync("02-banner-grid.png");

            // 03: Game Detail (~49.8% vertical CTA proportion!) + STS2 Exclusive Branch Selector Sheet
            _selectedAppId = 2868840;
            _tourPreviewDownloading = false;
            _screen = HallScreen.GameDetail;
            Rebuild();
            await CaptureAsync("03-game-detail.png");
            OpenSpireBranchSelectSheet(switchingInstalled: false);
            await CaptureAsync("03d-sts2-branch-sheet.png");
            CloseSheet();

            // 04: Steam Login Centered Floating Card (1:1 with 04-steam-login-sheet.png!)
            OpenSteamLoginPromptSheet(2868840);
            await CaptureAsync("04-steam-login-sheet.png");

            // 04b: Chinese Pinyin Keyboard + Candidate Strip Active Proof (card dynamically centers in upper safe zone!)
            if (_authUserEdit != null)
            {
                _authUserEdit.Text = "stardew_cn";
                _authUserEdit.GrabFocus();
            }
            const string keyboardKey = "STEAMUX_TEST_KEYBOARD_FRACTION";
            string? previousKeyboard = System.Environment.GetEnvironmentVariable(keyboardKey);
            try
            {
                System.Environment.SetEnvironmentVariable(keyboardKey, "0.42");
                UpdateSheetKeyboardLayout(force: true);
                await CaptureAsync("04b-steam-login-chinese-keyboard.png");
                if (Math.Abs(AppAbout.KeyboardBottomFraction() - 0.42) > 0.001)
                    throw new InvalidOperationException("The keyboard preview did not engage.");
            }
            finally
            {
                System.Environment.SetEnvironmentVariable(keyboardKey, previousKeyboard);
                UpdateSheetKeyboardLayout(force: true);
            }

            // 04c: Steam Network Pre-check Unreachable Warning Proof
            System.Environment.SetEnvironmentVariable("STEAMUX_TEST_FORCE_ROUTE_STATE", "unreachable");
            OpenSteamLoginPromptSheet(2868840);
            await _launcher.HallPrecheckSteamRoutesAsync();
            await CaptureAsync("04c-steam-login-route-warning.png");
            System.Environment.SetEnvironmentVariable("STEAMUX_TEST_FORCE_ROUTE_STATE", null);
            CloseSheet();

            // 05: In-Place Download Progress Card (68%)
            _tourPreviewDownloading = true;
            _screen = HallScreen.GameDetail;
            Rebuild();
            UpdateDownloadUiOnly(0.681, "正在下载游戏", "2211.8 MB / 2457.6 MB  ·  点按可暂停  ·  约 6.2 MB/s");
            await CaptureAsync("05-inline-download-progress.png");
            _tourPreparingEffects = true;
            Rebuild();
            SetPreparingEffects(true);
            UpdateDownloadUiOnly(0.918, "正在准备画面特效", "第 14 / 158 批 · 准备期间暂时无法操作");
            await CaptureAsync("05b-inline-effects.png");
            GD.Print($"SteaMux tour: visible inline setup = {CanShowInlineSetup}");
            if (_floatingBackLayer.Visible || _detailActions?.ProcessMode != ProcessModeEnum.Disabled)
                throw new InvalidOperationException("Controls incorrectly enabled while preparing effects");
            SetPreparingEffects(false);
            if (!_floatingBackLayer.Visible || _detailActions?.ProcessMode != ProcessModeEnum.Inherit)
                throw new InvalidOperationException("Controls still blocked after preparing effects");
            _tourPreparingEffects = false;
            _tourPreviewDownloading = false;
            Rebuild();
            ShowGameLaunch("正在加载游戏资源", cancellable: false);
            await CaptureAsync("05c-game-launch.png");
            if (_busyLabel.Size.Y < 32 || !_launchBackdrop.Visible)
                throw new InvalidOperationException("Missing launch stage or opaque backdrop");
            SetBusyOverlay("示例模组 · 遗物动画", heading: "下载模组  1 / 2", fraction: 0.713);
            await CaptureAsync("05d-workshop-progress.png");
            if (_busyLabel.Size.Y < 32 || !_busyPercent.Visible || _launchBackdrop.Visible)
                throw new InvalidOperationException("Missing workshop item, progress or incorrect backdrop");
            SetBusyOverlay(null);

            // 06: Import & Settings (honest empty state: 暂无本机存档!)
            _screen = HallScreen.ImportAndSettings;
            Rebuild();
            await CaptureAsync("06-import-settings.png");

            // Phase B: Populate Isolated Temp Sandbox with Authentic Installed Build, 2 Real Mods & Local Saves!
            const string tourAcct = "76561198012345678";
            _launcher.EnableTourSandbox(sandboxRoot, accountId: tourAcct, accountName: "TourPlayer");
            string sbGameDir = System.IO.Path.Combine(sandboxRoot, "game");
            System.IO.Directory.CreateDirectory(sbGameDir);
            new InstalledBuild("public", 18000001UL, 18000001u, "0.115.0", Tested: true).Write(sbGameDir);

            // Seed 2 real ModLibrary-valid mods in isolated sandbox mod-inputs (valid 108-byte Godot 4.5.1 GDPC v3 0-entry pack)
            byte[] validEmptyGdpcV3;
            using (var ms = new System.IO.MemoryStream(108))
            using (var bw = new System.IO.BinaryWriter(ms))
            {
                bw.Write(0x43504447u); // GDPC
                bw.Write(3u);          // PackFormat = 3 (Godot 4.4+)
                bw.Write(4u);          // Major = 4
                bw.Write(5u);          // Minor = 5
                bw.Write(1u);          // Patch = 1
                bw.Write(0u);          // Flags = 0
                bw.Write(108UL);       // FileBase
                bw.Write(104UL);       // Directory offset
                for (int r = 0; r < 16; r++) bw.Write(0u);
                bw.Write(0u);          // 0 entries
                validEmptyGdpcV3 = ms.ToArray();
            }

            string sbModInputs = System.IO.Path.Combine(sandboxRoot, ModPackageImport.FolderName);
            foreach (var (mid, mname, mver, wid) in new[]
            {
                ("damage_meter", "伤害统计", "1.2.0", 3001UL),
                ("card_preview_plus", "卡牌预览增强", "2.0.1", 3005UL),
            })
            {
                string mdir = System.IO.Path.Combine(sbModInputs, mid);
                System.IO.Directory.CreateDirectory(mdir);
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(mdir, mid + ".json"),
                    $"{{\"id\":\"{mid}\",\"name\":\"{mname}\",\"author\":\"SteaMux\",\"description\":\"UI Tour\",\"version\":\"{mver}\",\"has_dll\":false,\"has_pck\":true}}\n");
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(mdir, ModPackageImport.PreparedPack), validEmptyGdpcV3);
                ModSelectionSettings.Read(_launcher.ActiveLauncherFolder)
                    .Added([mid], new ModWorkshopRecord(wid, (uint)DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds(), 1))
                    .Write(_launcher.ActiveLauncherFolder);
            }
            ModLaunchSettings.Write(_launcher.ActiveLauncherFolder, true);

            // Seed isolated Standard + Modded saves using SaveImportStore-compliant 'profile1/saves/progress.save' & 2 real snapshots
            string stdProfile = System.IO.Path.Combine(sandboxRoot, "steam", tourAcct, "profile1", "saves");
            string modProfile = System.IO.Path.Combine(sandboxRoot, "steam", tourAcct, "modded", "profile1", "saves");
            System.IO.Directory.CreateDirectory(stdProfile);
            System.IO.Directory.CreateDirectory(modProfile);
            System.IO.File.WriteAllText(System.IO.Path.Combine(stdProfile, "progress.save"), "{\"act\":2}\n");
            System.IO.File.WriteAllText(System.IO.Path.Combine(modProfile, "progress.save"), "{\"act\":3}\n");
            var sbBackups = new SaveBackupStore(sandboxRoot);
            sbBackups.CreateSafetyBackup(tourAcct, DateTime.UtcNow.AddHours(-5), "-before-restore");
            sbBackups.CreateManualBackup(tourAcct, DateTime.UtcNow.AddMinutes(-18));
            await _launcher.HallWarmCachesAsync();

            // 03b: Installed Game Detail State (consistent base for Screen 12!)
            _selectedAppId = 2868840;
            _screen = HallScreen.GameDetail;
            Rebuild();
            await CaptureAsync("03b-game-detail-installed.png");

            // 07 & 08: Cloud Upload & Download Confirm Sheets over populated Import & Settings!
            _screen = HallScreen.ImportAndSettings;
            Rebuild();
            DateTimeOffset now = DateTimeOffset.Now;
            var localSummary = new SaveImportStore(sandboxRoot).SummarizeLocal(tourAcct).Modded;
            var mockLocal = new List<SaveFileState> { new("profile1/saves/progress.save", "a1b2c3", 24576, now.AddMinutes(-12)) };
            var mockCloud = new List<CloudFileInfo> { new("profile1/saves/progress.save", 28672, now.AddHours(-5), "d4e5f6", null) };
            var mockCmp = CloudSaveComparison.Compare(mockLocal, [new SaveFileState("profile1/saves/progress.save", "d4e5f6", 28672, now.AddHours(-5))]);
            OpenCloudConfirmSheet(new SteaMuxCloudPreview(tourAcct, true, SaveSetKind.Modded, mockCmp, localSummary, 1, 0, mockLocal, mockCloud));
            await CaptureAsync("07-cloud-sheet.png");
            CloseSheet();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            OpenCloudConfirmSheet(new SteaMuxCloudPreview(tourAcct, false, SaveSetKind.Modded, mockCmp, localSummary, 1, 0, mockLocal, mockCloud));
            await CaptureAsync("08-cloud-download-sheet.png");

            // 09: Mod Config (populated with 2 real parsed mods + toggle switches!)
            CloseSheet();
            _screen = HallScreen.ModConfig;
            Rebuild();
            await CaptureAsync("09-mod-config.png");
            // Demonstrate actual last-launch states in the isolated tour profile only.
            new ModStartRecord(now, true, [
                new ModStartResult("damage_meter", "伤害统计", ModStartState.Loaded),
                new ModStartResult("card_preview_plus", "卡牌预览增强", ModStartState.Failed, "游戏版本不兼容"),
            ]).Write(_launcher.ActiveLauncherFolder);
            Rebuild();
            await CaptureAsync("09b-mod-results.png");
            var exampleMods = _launcher.HallReadUnifiedMods(2868840).Items;
            if (!exampleMods.Any(m => m.LoadStatus?.Text == "上次启动已加载") ||
                !exampleMods.Any(m => m.LoadStatus is { Warning: true } outcome && outcome.Text.Contains("上次加载失败")))
                throw new InvalidOperationException("The mods page dropped the launch record.");
            ConfirmRemoveMod(2868840, exampleMods[0]);
            await CaptureAsync("09c-confirm-removal.png");
            CloseSheet();

            // 10 & 11: Browse Mods — Steam Workshop (Spire 2) & In-App Nexus Mods (Stardew Valley)
            uint nowSec = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _selectedAppId = 2868840;
            _workshopSort = WorkshopBrowseSort.Trend;
            _workshopPage = 1;
            _workshopTotal = 128;
            _workshopItems =
            [
                new WorkshopItem(3001, "伤害统计", 0, "查看每回合造成的伤害与出牌效率", nowSec, 3UL << 20, 1, [], [], null,
                    Subscriptions: 48200, VoteScore: 0.97f, Tags: ["界面增强", "统计"], AuthorName: "SpireCraft"),
                new WorkshopItem(3002, "路线规划", 0, "在地图节点上标记多条规划路线与精英统计", nowSec, 2UL << 20, 1, [], [], null,
                    Subscriptions: 36500, VoteScore: 0.95f, Tags: ["地图", "辅助"], AuthorName: "NeowLab"),
                new WorkshopItem(3003, "战斗记录", 0, "回看本局每场战斗生命与出牌记录", nowSec, 4UL << 20, 1, [], [], null,
                    Subscriptions: 21900, VoteScore: 0.94f, Tags: ["复盘"], AuthorName: "DeckArchivist"),
                new WorkshopItem(3004, "遗物图鉴", 0, "按稀有度与触发条件检索全部遗物", nowSec, 5UL << 20, 1, [], [], null,
                    Subscriptions: 19400, VoteScore: 0.96f, Tags: ["图鉴"], AuthorName: "RelicSeeker"),
            ];
            _workshopInstalledIds = [3001, 3005];
            _screen = HallScreen.BrowseMods;
            Rebuild();
            await CaptureAsync("10-browse-mods.png");
            var mainItem = _workshopItems[2];
            OpenWorkshopModDetailSheet(2868840, mainItem, [mainItem]);
            await CaptureAsync("10b-no-prerequisites.png");
            var needsMods = mainItem with { Required = [3001, 3002] };
            OpenWorkshopModDetailSheet(2868840, needsMods, [_workshopItems[0], _workshopItems[1], needsMods]);
            await CaptureAsync("10c-prerequisites.png");
            OpenWorkshopModDetailSheet(2868840, mainItem, chain: null);
            await CaptureAsync("10d-unavailable.png");
            CloseSheet();

            // 11b: Stardew Valley Uninstalled Game Detail Proof (NO 一键更新 row, pinned < 游戏库, non-blocking pill toast!)
            _selectedAppId = 413150;
            _screen = HallScreen.GameDetail;
            Rebuild();
            ShowBannerToast("星露谷模组目录已就绪", isError: false);
            await CaptureAsync("11b-stardew-detail-uninstalled.png");
            _toastWrap.Visible = false;

            // 11: Stardew Valley In-App Nexus Mods Search (honest unauthenticated browse state, zero fake auth/installed badge!)
            _nexusSort = NexusBrowseSort.Endorsements;
            _nexusOffset = 0;
            _nexusTotal = 420;
            _nexusItems =
            [
                new SteaMuxNexusModEntry(4, "CJB Cheats Menu", "农场全功能快捷菜单与时间控制", "1.37.2", 8920000, 185000, Author: "CJBok"),
                new SteaMuxNexusModEntry(239, "NPC Map Locations", "在地图上实时显示全部村民位置", "3.3.1", 7410000, 168000, Author: "Bouhm"),
                new SteaMuxNexusModEntry(541, "Lookup Anything", "一键查看作物、村民喜好与掉落详情", "1.45.0", 6580000, 152000, Author: "Pathoschild"),
                new SteaMuxNexusModEntry(1401, "Tractor Mod", "驾驶拖拉机批量耕地、播种、浇水与收获", "4.20.1", 4920000, 121000, Author: "Pathoschild"),
            ];
            _nexusInstalledIds = [];
            _screen = HallScreen.BrowseMods;
            Rebuild();
            await CaptureAsync("11-browse-mods-nexus.png");

            // 12: The download size is unknown until Steam supplies the transfer plan.
            _selectedAppId = 2868840;
            _screen = HallScreen.GameDetail;
            Rebuild();
            var mockUpdates = new List<WorkshopDownload>
            {
                new(new WorkshopItem(3001, "伤害统计", 0, "", nowSec, 3UL << 20, 2, [], [], null), 2),
                new(new WorkshopItem(3005, "卡牌预览增强", 0, "", nowSec, 7UL << 20, 2, [], [], null), 2),
            };
            OpenUpdateSheet(new SteaMuxUpdatePlan(
                AppId: 2868840,
                GameHasUpdate: true,
                CurrentGameVersion: "v0.115.0",
                TargetGameVersion: "v0.116.0",
                EstimatedGameBytes: 0,
                TargetGameBuild: new BranchBuild("public", 18000000, 1),
                PendingDlcChanges: 0,
                ModUpdates: mockUpdates,
                IsEstimatedSize: true));
            await CaptureAsync("12-update-sheet.png");
            CloseSheet();

            // 13 & 13b: Backups & Restore Sheet + Restore Confirmation Sheet (real SaveBackupStore entries!)
            _screen = HallScreen.ImportAndSettings;
            Rebuild();
            var realSlots = await _launcher.HallLoadBackupsAsync(2868840);
            OpenBackupsSheet(2868840, realSlots);
            await CaptureAsync("13-backups-sheet.png");
            if (realSlots.Count > 0)
            {
                OpenRestoreConfirmSheet(2868840, realSlots[0], realSlots);
                await CaptureAsync("13b-restore-confirm-sheet.png");
            }
            CloseSheet();

            // 14: Local Game ZIP Import Sheet over matching Brotato (1942280) GameDetail!
            _selectedAppId = 1942280;
            _screen = HallScreen.GameDetail;
            Rebuild();
            await CaptureAsync("14a-brotato-detail-honest.png");
            OpenGameFileImportSheet(1942280);
            await CaptureAsync("14-import-game-zip-sheet.png");
            CloseSheet();

            // 14b: Scoped Uninstall Sheet with wrapped full account identifier on small viewports
            _selectedAppId = 2868840;
            _screen = HallScreen.ImportAndSettings;
            Rebuild();
            OpenUninstallGameSheet(2868840);
            await CaptureAsync("14b-uninstall-sheet.png");
            CloseSheet();

            // 15: Local Save ZIP Import Confirmation Sheet (single-scope Standard import preserving Modded saves!)
            _selectedAppId = 2868840;
            _screen = HallScreen.ImportAndSettings;
            Rebuild();
            OpenSaveImportConfirmSheet(new SteaMuxSaveZipInspection(
                AppId: 2868840,
                ArchivePath: "/tmp/sts2-saves-20261231.zip",
                Files: 2,
                Profiles: 1,
                UncompressedBytes: 65536,
                HasModded: false,
                HasStandard: true));
            await CaptureAsync("15-import-save-confirm-sheet.png");
            CloseSheet();

            // 16 & 17: Account & Settings + Storage Space Sheet
            _launcher.HallPrefs.Layout = SteaMuxLibraryLayout.PosterWall;
            _screen = HallScreen.AccountAndSettings;
            Rebuild();
            await CaptureAsync("16-account-settings.png");

            OpenStorageInfoSheet();
            await CaptureAsync("17-storage-sheet.png");
            CloseSheet();

            // 18 & 18b: Ownership Boundary Sheet vs Network/Timeout Retry Sheet over matching Stardew Valley (413150) GameDetail!
            _selectedAppId = 413150;
            _screen = HallScreen.GameDetail;
            Rebuild();
            OpenNotOwnedSheet(413150);
            await CaptureAsync("18-not-owned-boundary-sheet.png");
            OpenQueryFailureRetrySheet(413150, "连接 Steam 清单节点响应超时，可点击下方立即重试。", () => { });
            await CaptureAsync("18b-query-failure-retry-sheet.png");
            CloseSheet();

            // 19: ARMux-Grade Dual-Origin Ed25519 In-App Self-Update Sheet
            _screen = HallScreen.AccountAndSettings;
            Rebuild();
            OpenSelfUpdateSheet(triggerFreshCheck: false);
            await CaptureAsync("19-self-update-sheet.png");
            CloseSheet();
            // Exercise only the renderer. These examples never mutate verified updater state or install anything.
            _tourVersionLabel = UpdateAction("ready", false);
            Rebuild();
            RenderVersionResult("ready", false, "1.0.4", "1.0.4", CloseSheet);
            await CaptureAsync("19b-current.png");
            CloseSheet();
            _tourVersionLabel = UpdateAction("ready", true);
            Rebuild();
            RenderVersionResult("ready", true, "1.0.3", "1.0.4", CloseSheet);
            await CaptureAsync("19c-available.png");
            CloseSheet();
            _tourVersionLabel = UpdateAction("error", false);
            Rebuild();
            RenderVersionResult("error", false, "1.0.2", "", CloseSheet);
            await CaptureAsync("19d-retry.png");
            CloseSheet();
            _tourVersionLabel = null;
            Rebuild();

            // 20: Landscape In-Game Direct-Touch & Safe-Area Reference Spec (1600x740 Annotated PNG)
            await CaptureLandscapeTouchReferenceAsync(System.IO.Path.Combine(tourDir, "20-in-game-touch-reference.png"));

            _launcher.DisableTourSandbox();
            Rebuild();
            System.IO.File.WriteAllText(System.IO.Path.Combine(tourDir, "tour-done.txt"), "done\n");
        }
        catch (Exception error)
        {
            GD.PushError("STEAMUX_TOUR_DIR failed: " + error);
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(tourDir, "tour-error.txt"), error.ToString()); } catch { }
        }
        finally
        {
            _tourVersionLabel = null;
            try { _launcher?.DisableTourSandbox(); } catch { }
            try { if (System.IO.Directory.Exists(sandboxRoot)) System.IO.Directory.Delete(sandboxRoot, recursive: true); } catch { }
        }

        GetTree().Quit(0);
    }

    private async Task CaptureLandscapeTouchReferenceAsync(string outPath)
    {
        var svp = new SubViewport
        {
            Size = new Vector2I(1600, 740),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            TransparentBg = false,
        };
        var root = new Control
        {
            CustomMinimumSize = new Vector2(1600, 740),
            Size = new Vector2(1600, 740),
        };
        root.AddChild(new ColorRect
        {
            Color = new Color("05080e"),
            Position = Vector2.Zero,
            Size = new Vector2(1600, 740),
        });

        static PanelContainer MakeZone(float x, float y, float w, float h, Color fill, Color border, int radius, string title, string sub, Color titleColor)
        {
            var p = new PanelContainer
            {
                Position = new Vector2(x, y),
                CustomMinimumSize = new Vector2(w, h),
                Size = new Vector2(w, h),
            };
            p.AddThemeStyleboxOverride("panel", Box(fill, border, 2, radius, 16, 12));
            var center = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
            var col = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            col.AddThemeConstantOverride("separation", 6);
            var t = MakeLabel(title, 26, titleColor, bold: true);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            col.AddChild(t);
            if (!string.IsNullOrEmpty(sub))
            {
                var s = MakeLabel(sub, 20, InkSecondary);
                s.HorizontalAlignment = HorizontalAlignment.Center;
                col.AddChild(s);
            }
            center.AddChild(col);
            p.AddChild(center);
            return p;
        }

        var topTitle = MakeLabel("20 · 《杀戮尖塔 2》横屏原生直触与安全区规范（纯原版界面 · 零额外悬浮作弊球）", 26, InkPrimary, bold: true);
        topTitle.Position = new Vector2(104, 16);
        root.AddChild(topTitle);

        root.AddChild(MakeZone(18, 190, 72, 340, new Color("0f172a"), new Color("334155"), 22, "灵动岛", "安全区", InkSecondary));
        root.AddChild(MakeZone(104, 62, 1392, 396, new Color("0b1320"), new Color("1e3a5f"), 24,
            "纯原版战斗与怪物意图舞台",
            "单指点按查看详情与选中目标  ·  保持 PC 原版 HUD 纯净无遮挡",
            Cyan));

        for (int c = 0; c < 5; c++)
        {
            float cx = 278 + c * 208;
            float cy = c == 2 ? 468 : 496;
            bool raised = c == 2;
            root.AddChild(MakeZone(
                cx, cy, 188, 196,
                raised ? EmeraldCardBg : new Color("111c2b"),
                raised ? Emerald : new Color("38bdf8"),
                18,
                raised ? "选中抬起" : $"手牌 {c + 1}",
                raised ? "上滑直接打出" : "单指点选预览",
                raised ? Emerald : InkPrimary));
        }

        root.AddChild(MakeZone(1292, 374, 184, 70, new Color("0e261e"), Emerald, 20, "结束回合", "防误触内缩", Emerald));
        root.AddChild(MakeZone(520, 706, 560, 24, new Color("1e293b"), new Color("475569"), 12, "", "", InkMuted));

        svp.AddChild(root);
        AddChild(svp);
        for (int f = 0; f < 4; f++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        using var img = svp.GetTexture().GetImage();
        img.SavePng(outPath);
        RemoveChild(svp);
        svp.QueueFree();
    }

    // =========================================================================
    // Shared 1:1 UI Primitives
    // =========================================================================

    private void RebuildFloatingBackButton()
    {
        if (!CanNavigateBack) return;
        var game = SteaMuxCatalog.Find(_selectedAppId);
        string backTitle = _screen switch
        {
            HallScreen.GameDetail => "游戏库",
            HallScreen.BrowseMods => "Mod 配置",
            _ => game.TitleZh,
        };

        // Hit target >= 44pt (>= 128px high, >= 220px wide on 1080w canvas), pinned above ScrollContainer!
        var hitHost = new Control
        {
            Position = new Vector2(SidePad - 12f, _safeTopInset + 2f),
            CustomMinimumSize = new Vector2(248, 128),
            Size = new Vector2(248, 128),
        };
        var visualCenter = new MarginContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        visualCenter.AddThemeConstantOverride("margin_left", 12);
        visualCenter.AddThemeConstantOverride("margin_top", 18);
        visualCenter.AddThemeConstantOverride("margin_bottom", 18);

        var backPill = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        backPill.AddThemeStyleboxOverride("panel", Box(
            new Color(10f / 255f, 15f / 255f, 24f / 255f, 0.78f),
            new Color("263548"),
            2, 99, 24, 14));
        var backRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        backRow.AddThemeConstantOverride("separation", 8);
        backRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Back, InkPrimary, 30));
        backRow.AddChild(MakeLabel(backTitle, 31, InkPrimary, bold: true));
        backPill.AddChild(backRow);
        visualCenter.AddChild(backPill);
        hitHost.AddChild(visualCenter);
        hitHost.AddChild(OverlayTap(NavigateBack));
        _floatingBackLayer.AddChild(hitHost);
    }

    private Control BuildFadedSubpageHeader(uint appId, string pageTitle)
    {
        float height = _safeTopInset + 228f;
        var headerHost = new Control
        {
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipContents = true,
        };

        var heroTex = _launcher.HallArt.TryGetOrFetch(appId, hero: true, Rebuild);
        headerHost.AddChild(new TextureRect
        {
            Texture = heroTex ?? SteaMuxIcons.GetPosterPlaceholderTexture(appId, SteaMuxCatalog.Find(appId).AccentColor),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            AnchorRight = 1,
            AnchorBottom = 1,
            Modulate = new Color(1f, 1f, 1f, 0.58f),
            MouseFilter = MouseFilterEnum.Ignore,
        });
        headerHost.AddChild(new TextureRect
        {
            Texture = SteaMuxIcons.GetSubpageFadeTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var pad = new MarginContainer { AnchorRight = 1, AnchorBottom = 1 };
        pad.AddThemeConstantOverride("margin_left", SidePad);
        pad.AddThemeConstantOverride("margin_right", SidePad);
        pad.AddThemeConstantOverride("margin_top", (int)_safeTopInset + 132);
        pad.AddThemeConstantOverride("margin_bottom", 8);

        var col = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddChild(MakeLabel(pageTitle, 60, InkPrimary, bold: true));
        pad.AddChild(col);
        headerHost.AddChild(pad);
        return headerHost;
    }

    private Control MakeSheetHeader(string title, string subtitle)
    {
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 10);

        var topRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        topRow.AddThemeConstantOverride("separation", 16);
        var titleLbl = MakeLabel(title, 44, InkPrimary, bold: true, wrap: true);
        titleLbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titleLbl.VerticalAlignment = VerticalAlignment.Center;
        topRow.AddChild(titleLbl);

        // Distinguish 72px visual circle from >= 44pt (140x136 canvas units = >= 47pt even on 375pt iPhone SE) touch target!
        var closeHitHost = new Control
        {
            CustomMinimumSize = new Vector2(140, 136),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var closeAlign = new MarginContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        closeAlign.AddThemeConstantOverride("margin_left", 68);
        closeAlign.AddThemeConstantOverride("margin_top", 32);
        closeAlign.AddThemeConstantOverride("margin_bottom", 32);

        var closeCircle = new PanelContainer
        {
            CustomMinimumSize = new Vector2(72, 72),
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        closeCircle.AddThemeStyleboxOverride("panel", Box(new Color("172333"), new Color("25364c"), 2, 36, 19, 19));
        closeCircle.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Close, InkPrimary, 30));
        closeAlign.AddChild(closeCircle);
        closeHitHost.AddChild(closeAlign);
        closeHitHost.AddChild(OverlayTap(CloseSheet));
        topRow.AddChild(closeHitHost);
        col.AddChild(topRow);

        if (subtitle.Length > 0)
            col.AddChild(MakeLabel(subtitle, 29, InkSecondary, wrap: true));

        return col;
    }

    private static Control MakeShieldNote(string text)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 14);
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ShieldCheck, Emerald, 34));
        var lbl = MakeLabel(text, 28, InkSecondary, wrap: true);
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(lbl);
        return row;
    }

    private static Control MakeSheetPrimaryButton(string text, Action onTap) =>
        MakeFullPrimaryButton(text, Emerald, EmeraldDarkInk, onTap, height: 128f, radius: 28);

    private static Control MakeSheetPrimaryButtonWithRef(string initialText, out Label labelRef, Action onTap)
    {
        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 128),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        panel.AddThemeStyleboxOverride("panel", Box(Emerald, Colors.Transparent, 0, 28, 32, 20));
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        labelRef = MakeLabel(initialText, 40, EmeraldDarkInk, bold: true);
        center.AddChild(labelRef);
        var host = new Control { CustomMinimumSize = new Vector2(0, 128), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.SetAnchorsPreset(LayoutPreset.FullRect);
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(panel);
        host.AddChild(center);
        host.AddChild(OverlayTap(onTap));
        return host;
    }

    private static Control MakeSheetCancelTextButton(string text, Action onTap)
    {
        var host = new Control { CustomMinimumSize = new Vector2(0, 84), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        center.AddChild(MakeLabel(text, 34, IconMonoline, bold: true));
        host.AddChild(center);
        host.AddChild(OverlayTap(onTap));
        return host;
    }

    private static MarginContainer WrapPadded(Control child, int top, int bottom)
    {
        var m = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        m.AddThemeConstantOverride("margin_left", SidePad);
        m.AddThemeConstantOverride("margin_right", SidePad);
        m.AddThemeConstantOverride("margin_top", top);
        m.AddThemeConstantOverride("margin_bottom", bottom);
        m.AddChild(child);
        return m;
    }

    private static PanelContainer MakeCardGroup(int radius = 32)
    {
        var p = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        p.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, radius, 0, 0));
        return p;
    }

    private static ColorRect MakeHairline() => new()
    {
        Color = BorderHairline,
        CustomMinimumSize = new Vector2(0, 2),
        MouseFilter = MouseFilterEnum.Ignore,
    };

    private static ColorRect MakeSheetHairline() => new()
    {
        Color = BorderSheet,
        CustomMinimumSize = new Vector2(0, 2),
        MouseFilter = MouseFilterEnum.Ignore,
    };

    private static Label MakeSectionHeader(string text) => MakeLabel(text, 30, InkSecondary, bold: true);

    private static Control MakeSectionHeaderWithRight(string leftText, string rightText)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var l = MakeLabel(leftText, 30, InkSecondary, bold: true);
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(l);
        row.AddChild(MakeLabel(rightText, 29, InkSecondary));
        return row;
    }

    private static MarginContainer Pad(int x, int y)
    {
        var m = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        m.AddThemeConstantOverride("margin_left", x);
        m.AddThemeConstantOverride("margin_right", x);
        m.AddThemeConstantOverride("margin_top", y);
        m.AddThemeConstantOverride("margin_bottom", y);
        return m;
    }

    private static PanelContainer MakeIconBadge(SteaMuxIconKind kind, Color wellBg, Color glyph, Color? border = null)
    {
        var p = new PanelContainer
        {
            CustomMinimumSize = new Vector2(78, 78),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        p.AddThemeStyleboxOverride("panel", Box(wellBg, border ?? Colors.Transparent, border != null ? 2 : 0, 20, 17, 17));
        p.AddChild(SteaMuxIconView.Create(kind, glyph, 42));
        return p;
    }

    /// <summary>Clean borderless monoline icon row matching 02-img left/right &amp; 06-img right 1:1!</summary>
    private static Control MakeMonolineActionRow(
        SteaMuxIconKind icon,
        string title,
        string rightValue,
        string? rightPillText,
        bool mutedNoChevron,
        Action onTap)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 144), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(34, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 24);
        row.AddChild(SteaMuxIconView.Create(icon, IconMonoline, 42));

        var lbl = MakeLabel(title, 37, InkPrimary, bold: true);
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(lbl);

        if (!string.IsNullOrEmpty(rightPillText))
        {
            var pill = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            pill.AddThemeStyleboxOverride("panel", Box(new Color("0e273c"), CyanPillBorder, 2, 99, 22, 8));
            pill.AddChild(MakeLabel(rightPillText, 27, Cyan, bold: true));
            row.AddChild(pill);
        }
        else if (rightValue.Length > 0)
        {
            var rv = MakeLabel(rightValue, 31, mutedNoChevron ? InkMuted : InkSecondary);
            rv.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(rv);
        }

        if (!mutedNoChevron)
            row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ChevronRight, InkMuted, 34));

        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(onTap));
        return wrap;
    }

    private static Control MakeMonolineSubtitleRow(
        SteaMuxIconKind icon,
        string title,
        string subtitle,
        string rightTag,
        Action onTap)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 158), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(34, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 24);
        row.AddChild(SteaMuxIconView.Create(icon, IconMonoline, 42));

        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        col.AddThemeConstantOverride("separation", 5);
        col.AddChild(MakeLabel(title, 36, InkPrimary, bold: true));
        col.AddChild(MakeLabel(subtitle, 28, InkSecondary, wrap: true));
        row.AddChild(col);

        if (rightTag.Length > 0)
            row.AddChild(MakeLabel(rightTag, 30, InkSecondary));
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ChevronRight, InkMuted, 34));

        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(onTap));
        return wrap;
    }

    private static Control MakeMonolineSwitchRow(
        SteaMuxIconKind icon,
        string title,
        bool on,
        Action onToggle)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 144), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(34, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 24);
        row.AddChild(SteaMuxIconView.Create(icon, IconMonoline, 42));

        var lbl = MakeLabel(title, 36, InkPrimary, bold: true);
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(lbl);

        row.AddChild(MakeTogglePill(on, onToggle));
        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(onToggle));
        return wrap;
    }

    private static Control MakeTogglePill(bool on, Action onToggle)
    {
        var track = new PanelContainer
        {
            CustomMinimumSize = new Vector2(114, 66),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        track.AddThemeStyleboxOverride("panel", Box(on ? Emerald : new Color("243244"), Colors.Transparent, 0, 33, 7, 7));
        var align = new HBoxContainer
        {
            Alignment = on ? BoxContainer.AlignmentMode.End : BoxContainer.AlignmentMode.Begin,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var knob = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), MouseFilter = MouseFilterEnum.Ignore };
        knob.AddThemeStyleboxOverride("panel", Box(Colors.White, Colors.Transparent, 0, 26, 0, 0));
        align.AddChild(knob);
        track.AddChild(align);

        var host = new Control { CustomMinimumSize = new Vector2(114, 66), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        track.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(track);
        host.AddChild(OverlayTap(onToggle));
        return host;
    }

    private static Control MakeFullPrimaryButton(
        string text,
        Color bg,
        Color fg,
        Action onTap,
        SteaMuxIconKind? icon = null,
        float height = 132f,
        int radius = 30)
    {
        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        panel.AddThemeStyleboxOverride("panel", Box(bg, Colors.Transparent, 0, radius, 32, 20));
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 16);
        if (icon is { } ic) row.AddChild(SteaMuxIconView.Create(ic, fg, 38));
        row.AddChild(MakeLabel(text, 40, fg, bold: true));
        center.AddChild(row);
        var host = new Control { CustomMinimumSize = new Vector2(0, height), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.SetAnchorsPreset(LayoutPreset.FullRect);
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(panel);
        host.AddChild(center);
        host.AddChild(OverlayTap(onTap));
        return host;
    }

    private static Control MakeRoundedPillCta(string text, Color bg, Color fg, Action onTap, SteaMuxIconKind? icon = null)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(bg, Colors.Transparent, 0, 99, 32, 18));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 12);
        if (icon is { } ic) row.AddChild(SteaMuxIconView.Create(ic, fg, 30));
        row.AddChild(MakeLabel(text, 32, fg, bold: true));
        p.AddChild(row);
        p.AddChild(OverlayTap(onTap));
        return p;
    }

    private static Control MakePillButton(string text, Color bg, Color fg, Action onTap, SteaMuxIconKind? icon = null, Color? border = null)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(bg, border ?? Colors.Transparent, border != null ? 2 : 0, 99, 26, 12));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        if (icon is { } ic) row.AddChild(SteaMuxIconView.Create(ic, fg, 30));
        row.AddChild(MakeLabel(text, 29, fg, bold: true));
        p.AddChild(row);
        p.AddChild(OverlayTap(onTap));
        return p;
    }

    /// <summary>Cyan-accented filter pill matching 01-img left &amp; right (#0E2439 fill + 2px #38BDF8 border + #38BDF8 text).</summary>
    private static Control MakeFilterChip(string text, bool selected, Action onTap)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(
            selected ? CyanChipBg : BgCard,
            selected ? Cyan : new Color("1e2c3e"),
            2, 99, 32, 14));
        p.AddChild(MakeLabel(text, 30, selected ? Cyan : InkSecondary, bold: selected));
        p.AddChild(OverlayTap(onTap));
        return p;
    }

    private static Control MakeIconTap(SteaMuxIconKind kind, Color tint, float boxSize, Action onTap)
    {
        float hitSize = MathF.Max(124f, boxSize);
        var host = new Control
        {
            CustomMinimumSize = new Vector2(hitSize, hitSize),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var center = new CenterContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        center.AddChild(SteaMuxIconView.Create(kind, tint, boxSize * 0.65f));
        host.AddChild(center);
        host.AddChild(OverlayTap(onTap));
        return host;
    }

    private static Button OverlayTap(Action onTap)
    {
        var b = new Button
        {
            Flat = true,
            AnchorRight = 1,
            AnchorBottom = 1,
            FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Pass,
        };
        var empty = new StyleBoxEmpty();
        foreach (string s in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            b.AddThemeStyleboxOverride(s, empty);
        b.Pressed += onTap;
        return b;
    }

    private static Label MakeLabel(string text, int size, Color color, bool bold = false, bool wrap = false)
    {
        var l = LauncherTheme.Text(text, bold ? LauncherTheme.BodyStrong : LauncherTheme.Body, size, color);
        if (wrap)
        {
            bool hasCjk = false;
            foreach (char ch in text)
            {
                if (ch >= '\u2e80')
                {
                    hasCjk = true;
                    break;
                }
            }
            l.AutowrapMode = hasCjk ? TextServer.AutowrapMode.Arbitrary : TextServer.AutowrapMode.WordSmart;
            l.AddThemeConstantOverride("line_spacing", 6);
        }
        return l;
    }

    private static StyleBoxFlat Box(Color fill, Color border, int borderW, int radius, int padX, int padY) =>
        LauncherTheme.Box(fill, border, borderW, radius, padX, padY);

    /// <summary>
    /// Recursively ensures containers, cards, and buttons inside scrollable views pass touch-drag events
    /// through to the parent <see cref="ScrollContainer"/> instead of swallowing them with Godot's default
    /// <see cref="Control.MouseFilterEnum.Stop"/> (fixing "往下滑也滑不动" across all screens and sheets!).
    /// </summary>
    private static void AllowScrollPassThrough(Node node)
    {
        if (node is LineEdit or TextEdit or ScrollBar or Slider or SpinBox)
            return;

        if (node is BaseButton btn)
        {
            btn.MouseFilter = MouseFilterEnum.Pass;
        }
        else if (node is Label or TextureRect or ColorRect or ProgressBar)
        {
            ((Control)node).MouseFilter = MouseFilterEnum.Ignore;
        }
        else if (node is ScrollContainer sc)
        {
            sc.MouseFilter = MouseFilterEnum.Pass;
        }
        else if (node is Control ctrl && ctrl.MouseFilter == MouseFilterEnum.Stop)
        {
            ctrl.MouseFilter = MouseFilterEnum.Pass;
        }

        foreach (Node child in node.GetChildren())
            AllowScrollPassThrough(child);
    }

    private static void CancelPressedButtonsIn(Node node)
    {
        if (node is BaseButton button && !button.Disabled && button.IsPressed())
        {
            button.Disabled = true;
            button.Disabled = false;
        }
        foreach (Node child in node.GetChildren())
            CancelPressedButtonsIn(child);
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}
