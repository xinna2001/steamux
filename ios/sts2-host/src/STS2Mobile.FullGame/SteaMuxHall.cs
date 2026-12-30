using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Workshop;

namespace STS2Mobile.FullGame;

/// <summary>
/// SteaMux Spatial Obsidian 19-Screen UI on iOS (Godot 4.5.1 + PingFang SC + Lucide vector icons).
/// Strictly implements:
/// 01 Poster Wall / 02 Banner + 3-Col Squircle Icons / 03-05 Game Detail & In-Place Download /
/// 06 Import & Settings / 07-08 Manual Cloud Upload & Download Confirmations /
/// 09 Mod Config / 10-11 Browse Workshop & Nexus Mods / 12 One-Tap Scoped Update /
/// 13 Backup & Restore / 14-15 Local Game & Save ZIP Import / 16 Account & Settings /
/// 17-18 Steam Sign-In & Unowned Game Bottom Sheets.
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
    private static readonly Color BgElevated = new("152030");
    private static readonly Color BgInput = new("091018");
    private static readonly Color BorderSubtle = new("1a2738");
    private static readonly Color Emerald = new("2ecc8f");
    private static readonly Color EmeraldDarkInk = new("04140d");
    private static readonly Color Cyan = new("38bdf8");
    private static readonly Color Amber = new("f59e0b");
    private static readonly Color InkPrimary = new("f8fafc");
    private static readonly Color InkSecondary = new("94a3b8");
    private static readonly Color InkMuted = new("64748b");
    private static readonly Color Danger = new("ff453a");

    private readonly Launcher _launcher;
    private HallScreen _screen = HallScreen.Library;
    private uint _selectedAppId = 2868840;
    private bool _browseNexusTab;
    private bool _workshopSubscribedOnly;
    private string _workshopQuery = "";
    private string? _workshopStatusNote;
    private IReadOnlyList<WorkshopItem> _workshopItems = [];
    private HashSet<ulong> _workshopInstalledIds = [];

    private MarginContainer _safeMargin = null!;
    private VBoxContainer _mainStack = null!;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _pageBody = null!;
    private HBoxContainer _bottomNav = null!;
    private PanelContainer _toastBanner = null!;
    private Label _toastLabel = null!;

    // Live-updated widgets during in-place download (Screen 05)
    private ProgressBar? _inlineDownloadBar;
    private Label? _inlineDownloadLabel;

    // Bottom sheet layer
    private Control _sheetLayer = null!;
    private VBoxContainer _sheetContent = null!;
    private Label? _authStatusLabel;
    private TextureRect? _authQrTexture;
    private VBoxContainer? _authGuardBox;
    private LineEdit? _authGuardEdit;

    // Full-screen busy overlay
    private Control _busyOverlay = null!;
    private Label _busyLabel = null!;

    public SteaMuxHall()
    {
        _launcher = null!;
    }

    public SteaMuxHall(Launcher launcher)
    {
        _launcher = launcher;
        _selectedAppId = launcher.HallPrefs.LastSelectedAppId;
        AnchorRight = 1;
        AnchorBottom = 1;
        DeviceAppearance.SetOverride(LauncherAppearanceMode.Dark);
        Theme = LauncherTheme.CreateDark();
        BuildShell();
        Rebuild();
    }

    private void BuildShell()
    {
        var bg = new ColorRect
        {
            Color = BgCanvas,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(bg);

        _safeMargin = new MarginContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(_safeMargin);
        ApplySafeMargins();

        _mainStack = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _mainStack.AddThemeConstantOverride("separation", 0);
        _safeMargin.AddChild(_mainStack);

        _toastBanner = new PanelContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _toastBanner.AddThemeStyleboxOverride("panel", Box(new Color("10261f"), Emerald, 2, 22, 28, 18));
        var toastRow = new HBoxContainer();
        toastRow.AddThemeConstantOverride("separation", 18);
        _toastLabel = MakeLabel("", 34, InkPrimary, bold: true, wrap: true);
        _toastLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var closeToast = MakeIconTap(SteaMuxIconKind.Close, InkSecondary, 48, () => _toastBanner.Visible = false);
        toastRow.AddChild(_toastLabel);
        toastRow.AddChild(closeToast);
        _toastBanner.AddChild(toastRow);
        _mainStack.AddChild(_toastBanner);

        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ScrollDeadzone = 24,
        };
        _mainStack.AddChild(_scroll);

        _pageBody = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _pageBody.AddThemeConstantOverride("separation", 28);
        _scroll.AddChild(_pageBody);

        var navSep = new ColorRect
        {
            Color = BorderSubtle,
            CustomMinimumSize = new Vector2(0, 2),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _mainStack.AddChild(navSep);

        _bottomNav = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, 142),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _mainStack.AddChild(_bottomNav);

        // Modal Bottom Sheet Layer
        _sheetLayer = new Control
        {
            Visible = false,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        var dimmer = new Button
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Flat = true,
        };
        var dimBox = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.72f) };
        dimmer.AddThemeStyleboxOverride("normal", dimBox);
        dimmer.AddThemeStyleboxOverride("hover", dimBox);
        dimmer.AddThemeStyleboxOverride("pressed", dimBox);
        dimmer.Pressed += CloseSheet;
        _sheetLayer.AddChild(dimmer);

        var sheetAlign = new VBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var sheetPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        var sheetStyle = new StyleBoxFlat
        {
            BgColor = BgCard,
            BorderColor = BorderSubtle,
            BorderWidthTop = 2,
            CornerRadiusTopLeft = 44,
            CornerRadiusTopRight = 44,
            ContentMarginLeft = 44,
            ContentMarginRight = 44,
            ContentMarginTop = 24,
            ContentMarginBottom = 68,
        };
        sheetPanel.AddThemeStyleboxOverride("panel", sheetStyle);

        var sheetOuter = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        sheetOuter.AddThemeConstantOverride("separation", 24);
        var handleCenter = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var handleBar = new PanelContainer { CustomMinimumSize = new Vector2(96, 10) };
        handleBar.AddThemeStyleboxOverride("panel", Box(new Color("334155"), Colors.Transparent, 0, 5, 0, 0));
        handleCenter.AddChild(handleBar);
        sheetOuter.AddChild(handleCenter);

        _sheetContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _sheetContent.AddThemeConstantOverride("separation", 24);
        sheetOuter.AddChild(_sheetContent);
        sheetPanel.AddChild(sheetOuter);
        sheetAlign.AddChild(sheetPanel);
        _sheetLayer.AddChild(sheetAlign);
        AddChild(_sheetLayer);

        // Busy Overlay
        _busyOverlay = new Control
        {
            Visible = false,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _busyOverlay.AddChild(new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.06f, 0.80f),
            AnchorRight = 1,
            AnchorBottom = 1,
        });
        var busyCenter = new CenterContainer { AnchorRight = 1, AnchorBottom = 1 };
        var busyCard = new PanelContainer { CustomMinimumSize = new Vector2(780, 0) };
        busyCard.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 34, 42, 38));
        var busyStack = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        busyStack.AddThemeConstantOverride("separation", 24);
        var spinnerCenter = new CenterContainer();
        spinnerCenter.AddChild(LauncherControls.MakeSpinner(68));
        busyStack.AddChild(spinnerCenter);
        _busyLabel = MakeLabel("正在处理...", 38, InkPrimary, bold: true, wrap: true);
        _busyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        busyStack.AddChild(_busyLabel);
        var cancelBusy = MakePillButton("取消", BgElevated, InkSecondary, () =>
        {
            SetBusyOverlay(null);
            _launcher.HallCancelActiveOperation();
        });
        busyStack.AddChild(cancelBusy);
        busyCard.AddChild(busyStack);
        busyCenter.AddChild(busyCard);
        _busyOverlay.AddChild(busyCenter);
        AddChild(_busyOverlay);
    }

    private void ApplySafeMargins()
    {
        Vector2 canvas = GetViewportRect().Size;
        if (canvas.X <= 0) canvas = new Vector2(1080, 1920);
        Vector2I win = DisplayServer.WindowGetSize();
        Rect2I safe = DisplayServer.GetDisplaySafeArea();
        float scale = win.X > 0 ? canvas.X / win.X : 1f;
        float top = safe.Size.Y > 0 && win.Y > 0 ? safe.Position.Y * scale : 72f;
        float bottom = safe.Size.Y > 0 && win.Y > 0 ? (win.Y - safe.End.Y) * scale : 36f;
        double nativeTop = SafeAreaCanvas.TopInset();
        if (nativeTop > 0 && canvas.Y > 0) top = MathF.Max(top, (float)(nativeTop * canvas.Y));

        _safeMargin.AddThemeConstantOverride("margin_left", 40);
        _safeMargin.AddThemeConstantOverride("margin_right", 40);
        _safeMargin.AddThemeConstantOverride("margin_top", (int)MathF.Max(28f, top + 8f));
        _safeMargin.AddThemeConstantOverride("margin_bottom", (int)MathF.Max(16f, bottom));
    }

    public void ShowBannerToast(string message, bool isError)
    {
        _toastLabel.Text = message;
        _toastBanner.AddThemeStyleboxOverride("panel", Box(
            isError ? new Color("2a1316") : new Color("0f261e"),
            isError ? Danger : Emerald,
            2, 22, 28, 18));
        _toastBanner.Visible = true;
    }

    public void SetBusyOverlay(string? status)
    {
        if (string.IsNullOrEmpty(status))
        {
            _busyOverlay.Visible = false;
            return;
        }
        _busyLabel.Text = status;
        _busyOverlay.Visible = true;
    }

    public void CloseSheet()
    {
        _sheetLayer.Visible = false;
        _authStatusLabel = null;
        _authQrTexture = null;
        _authGuardBox = null;
        _authGuardEdit = null;
        ClearChildren(_sheetContent);
    }

    public void UpdateDownloadUiOnly(double fraction, string label)
    {
        if (_inlineDownloadBar != null && GodotObject.IsInstanceValid(_inlineDownloadBar))
            _inlineDownloadBar.Value = Math.Clamp(fraction, 0.0, 1.0);
        if (_inlineDownloadLabel != null && GodotObject.IsInstanceValid(_inlineDownloadLabel))
            _inlineDownloadLabel.Text = label;
    }

    public void Rebuild()
    {
        if (_launcher == null) return;
        ApplySafeMargins();
        _inlineDownloadBar = null;
        _inlineDownloadLabel = null;
        ClearChildren(_pageBody);
        ClearChildren(_bottomNav);

        bool showBottomTabs = _screen is HallScreen.Library or HallScreen.AccountAndSettings;
        _bottomNav.Visible = showBottomTabs;
        if (showBottomTabs) BuildBottomTabs();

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

    private Control MakeTabItem(string label, SteaMuxIconKind icon, bool active, Action onTap)
    {
        var btn = new Button
        {
            Flat = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.None,
        };
        btn.Pressed += () =>
        {
            DeviceHaptics.LightTap();
            onTap();
        };
        var col = new VBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        col.AddThemeConstantOverride("separation", 8);
        Color tint = active ? Emerald : InkMuted;
        col.AddChild(SteaMuxIconView.Create(icon, tint, 46));
        var lbl = MakeLabel(label, 30, tint, bold: active);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        col.AddChild(lbl);
        btn.AddChild(col);
        return btn;
    }

    // =========================================================================
    // 01 & 02: 游戏库 (双列海报墙 + 精选横幅与三列方图标)
    // =========================================================================
    private void BuildLibraryScreen()
    {
        var prefs = _launcher.HallPrefs;
        bool sts2Installed = _launcher.HallIsGameInstalled;

        // Top Header: Brand + Right 2-Mode Layout Switcher [ ◫ | ⊞ ]
        var header = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 18);

        var logoBadge = new PanelContainer { CustomMinimumSize = new Vector2(76, 76) };
        logoBadge.AddThemeStyleboxOverride("panel", Box(BgCard, new Color("1f3a4d"), 2, 20, 12, 12));
        logoBadge.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.BrandS, Emerald, 48));
        header.AddChild(logoBadge);

        var brandTitle = MakeLabel("SteaMux", 52, InkPrimary, bold: true);
        brandTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(brandTitle);

        header.AddChild(BuildLayoutModeSwitcher(prefs.Layout));
        _pageBody.AddChild(header);

        // Featured / Recent Hero Card
        var heroGame = SteaMuxCatalog.Find(2868840);
        _pageBody.AddChild(BuildLibraryHeroCard(heroGame, sts2Installed, large: prefs.Layout == SteaMuxLibraryLayout.BannerAndIcons));

        // Filter Pills: 全部 5 | 已安装 N
        int installedCount = sts2Installed ? 1 : 0;
        var filterRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        filterRow.AddThemeConstantOverride("separation", 18);
        filterRow.AddChild(MakeFilterChip($"全部 {SteaMuxCatalog.Games.Count}", !prefs.FilterInstalledOnly, () =>
        {
            prefs.FilterInstalledOnly = false;
            prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
            Rebuild();
        }));
        filterRow.AddChild(MakeFilterChip($"已安装 {installedCount}", prefs.FilterInstalledOnly, () =>
        {
            prefs.FilterInstalledOnly = true;
            prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
            Rebuild();
        }));
        _pageBody.AddChild(filterRow);

        var games = prefs.FilterInstalledOnly
            ? SteaMuxCatalog.Games.Where(g => g.AppId == 2868840 && sts2Installed).ToList()
            : SteaMuxCatalog.Games.ToList();

        if (games.Count == 0)
        {
            var emptyCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            emptyCard.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 30, 40, 56));
            var emptyCol = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            emptyCol.AddThemeConstantOverride("separation", 18);
            var emptyTitle = MakeLabel("还没有已安装的游戏", 40, InkPrimary, bold: true);
            emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
            var emptySub = MakeLabel("点开《杀戮尖塔 2》即可直接从 Steam 下载或本地导入正版游戏包。", 34, InkSecondary, wrap: true);
            emptySub.HorizontalAlignment = HorizontalAlignment.Center;
            emptyCol.AddChild(emptyTitle);
            emptyCol.AddChild(emptySub);
            emptyCol.AddChild(MakePillButton("浏览全部游戏", Emerald, EmeraldDarkInk, () =>
            {
                prefs.FilterInstalledOnly = false;
                Rebuild();
            }));
            emptyCard.AddChild(emptyCol);
            _pageBody.AddChild(emptyCard);
        }
        else if (prefs.Layout == SteaMuxLibraryLayout.PosterWall)
        {
            // 01: 2-Column 2:3 Official Steam Poster Wall
            var grid = new GridContainer
            {
                Columns = 2,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            grid.AddThemeConstantOverride("h_separation", 26);
            grid.AddThemeConstantOverride("v_separation", 28);
            foreach (var game in games)
                grid.AddChild(BuildPosterWallCard(game, game.AppId == 2868840 && sts2Installed));
            _pageBody.AddChild(grid);
        }
        else
        {
            // 02: 3-Column Rounded-Square (Squircle) Icons
            var grid = new GridContainer
            {
                Columns = 3,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            grid.AddThemeConstantOverride("h_separation", 22);
            grid.AddThemeConstantOverride("v_separation", 28);
            foreach (var game in games)
                grid.AddChild(BuildSquareIconCard(game, game.AppId == 2868840 && sts2Installed));
            _pageBody.AddChild(grid);
        }

        _pageBody.AddChild(new Control { CustomMinimumSize = new Vector2(0, 24) });
    }

    private Control BuildLayoutModeSwitcher(SteaMuxLibraryLayout active)
    {
        var wrap = new PanelContainer();
        wrap.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 22, 8, 8));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);

        Control SegBtn(SteaMuxIconKind icon, SteaMuxLibraryLayout target)
        {
            bool sel = active == target;
            var p = new PanelContainer { CustomMinimumSize = new Vector2(76, 62) };
            p.AddThemeStyleboxOverride("panel", Box(sel ? BgElevated : Colors.Transparent, Colors.Transparent, 0, 16, 14, 10));
            p.AddChild(SteaMuxIconView.Create(icon, sel ? Emerald : InkSecondary, 40));
            var b = OverlayTap(() =>
            {
                _launcher.HallPrefs.Layout = target;
                _launcher.HallPrefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            });
            p.AddChild(b);
            return p;
        }

        row.AddChild(SegBtn(SteaMuxIconKind.LayoutPoster, SteaMuxLibraryLayout.PosterWall));
        row.AddChild(SegBtn(SteaMuxIconKind.LayoutBannerGrid, SteaMuxLibraryLayout.BannerAndIcons));
        wrap.AddChild(row);
        return wrap;
    }

    private Control BuildLibraryHeroCard(SteaMuxGameEntry game, bool installed, bool large)
    {
        float height = large ? 430f : 350f;
        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        card.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 34, 0, 0));

        var layer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var heroTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: true, Rebuild);
        if (heroTex != null)
        {
            layer.AddChild(new TextureRect
            {
                Texture = heroTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                AnchorRight = 1,
                AnchorBottom = 1,
                Modulate = new Color(1, 1, 1, 0.52f),
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }

        layer.AddChild(new ColorRect
        {
            Color = new Color(0.02f, 0.04f, 0.07f, heroTex != null ? 0.62f : 0.25f),
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var contentPad = new MarginContainer { AnchorRight = 1, AnchorBottom = 1 };
        contentPad.AddThemeConstantOverride("margin_left", 36);
        contentPad.AddThemeConstantOverride("margin_right", 36);
        contentPad.AddThemeConstantOverride("margin_top", 30);
        contentPad.AddThemeConstantOverride("margin_bottom", 32);

        var col = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        col.AddThemeConstantOverride("separation", 14);

        var (saveStatus, _, _) = _launcher.HallReadLocalSaveInfo();
        string topTag = installed ? $"● 最近游玩 · {saveStatus}" : "● 首发完整引擎适配 · 手机本地运行";
        col.AddChild(MakeLabel(topTag, 30, Emerald, bold: true));

        var bottomRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        bottomRow.AddThemeConstantOverride("separation", 20);
        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", 6);
        titles.AddChild(MakeLabel(game.TitleZh, 50, InkPrimary, bold: true));
        titles.AddChild(MakeLabel(installed ? "点按继续本地进度，无需联网等云端" : $"{game.GenreSubtitle} · 支持创意工坊与触控出牌", 32, InkSecondary));
        bottomRow.AddChild(titles);

        var cta = MakePillButton(installed ? "继续玩" : "进入详情", Emerald, EmeraldDarkInk, () =>
        {
            _selectedAppId = game.AppId;
            _screen = HallScreen.GameDetail;
            Rebuild();
        }, icon: SteaMuxIconKind.Play);
        cta.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        bottomRow.AddChild(cta);

        col.AddChild(bottomRow);
        contentPad.AddChild(col);
        layer.AddChild(contentPad);
        layer.AddChild(OverlayTap(() =>
        {
            _selectedAppId = game.AppId;
            _screen = HallScreen.GameDetail;
            Rebuild();
        }));
        card.AddChild(layer);
        return card;
    }

    private Control BuildPosterWallCard(SteaMuxGameEntry game, bool installed)
    {
        var card = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 690),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        card.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 30, 0, 0));

        var stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        stack.AddThemeConstantOverride("separation", 0);

        var artHost = new Control
        {
            CustomMinimumSize = new Vector2(0, 540),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        var posterTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: false, Rebuild);
        if (posterTex != null)
        {
            artHost.AddChild(new TextureRect
            {
                Texture = posterTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                AnchorRight = 1,
                AnchorBottom = 1,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }
        else
        {
            artHost.AddChild(new ColorRect
            {
                Color = game.AccentColor.Darkened(0.78f),
                AnchorRight = 1,
                AnchorBottom = 1,
                MouseFilter = MouseFilterEnum.Ignore,
            });
            var centerGlyph = new CenterContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
            centerGlyph.AddChild(MakeLabel(game.TitleZh[..Math.Min(2, game.TitleZh.Length)], 72, game.AccentColor, bold: true));
            artHost.AddChild(centerGlyph);
        }

        // Top-right clean status pill
        string? badge = installed ? "已安装" : game.PlatformBadge;
        if (badge != null)
        {
            var badgeMargin = new MarginContainer { AnchorLeft = 1, AnchorRight = 1, GrowHorizontal = GrowDirection.Begin };
            badgeMargin.AddThemeConstantOverride("margin_top", 18);
            badgeMargin.AddThemeConstantOverride("margin_right", 18);
            var pill = new PanelContainer();
            Color pillBg = installed ? new Color("0c291f") : new Color("111927");
            Color pillFg = installed ? Emerald : (game.AppId == 322330 ? Amber : InkSecondary);
            pill.AddThemeStyleboxOverride("panel", Box(pillBg, pillFg.Darkened(0.45f), 1, 14, 16, 8));
            pill.AddChild(MakeLabel(badge, 26, pillFg, bold: true));
            badgeMargin.AddChild(pill);
            artHost.AddChild(badgeMargin);
        }
        stack.AddChild(artHost);

        var footer = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        footer.AddThemeConstantOverride("margin_left", 24);
        footer.AddThemeConstantOverride("margin_right", 24);
        footer.AddThemeConstantOverride("margin_top", 18);
        footer.AddThemeConstantOverride("margin_bottom", 20);
        var meta = new VBoxContainer();
        meta.AddThemeConstantOverride("separation", 4);
        meta.AddChild(MakeLabel(game.TitleZh, 36, InkPrimary, bold: true));
        meta.AddChild(MakeLabel(installed ? "已保存到手机" : game.GenreSubtitle, 28, installed ? Emerald : InkMuted));
        footer.AddChild(meta);
        stack.AddChild(footer);

        var overlayWrap = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        overlayWrap.AddChild(stack);
        stack.SetAnchorsPreset(LayoutPreset.FullRect);
        overlayWrap.AddChild(OverlayTap(() => OpenGameDetail(game.AppId)));
        card.AddChild(overlayWrap);
        return card;
    }

    private Control BuildSquareIconCard(SteaMuxGameEntry game, bool installed)
    {
        var outer = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        outer.AddThemeConstantOverride("separation", 12);

        var iconFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 300),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        iconFrame.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 54, 0, 0));

        var host = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var tex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: false, Rebuild);
        if (tex != null)
        {
            host.AddChild(new TextureRect
            {
                Texture = tex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                AnchorRight = 1,
                AnchorBottom = 1,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }
        else
        {
            host.AddChild(new ColorRect { Color = game.AccentColor.Darkened(0.75f), AnchorRight = 1, AnchorBottom = 1 });
        }
        host.AddChild(OverlayTap(() => OpenGameDetail(game.AppId)));
        iconFrame.AddChild(host);
        outer.AddChild(iconFrame);

        var title = MakeLabel(game.TitleZh, 32, InkPrimary, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        outer.AddChild(title);

        string subText = installed ? "已安装" : (game.PlatformBadge ?? game.SizeEstimate);
        Color subColor = installed ? Emerald : (game.AppId == 322330 ? Amber : InkMuted);
        var sub = MakeLabel(subText, 26, subColor);
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        outer.AddChild(sub);
        return outer;
    }

    private void OpenGameDetail(uint appId)
    {
        _selectedAppId = appId;
        _launcher.HallPrefs.LastSelectedAppId = appId;
        _launcher.HallPrefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
        _screen = HallScreen.GameDetail;
        Rebuild();
    }

    // =========================================================================
    // 03 / 04 / 05: 游戏详情 (主按钮原位下载进度 + 固定三行：Mod 配置 / 导入与设置 / 一键更新)
    // =========================================================================
    private void BuildGameDetailScreen()
    {
        var game = SteaMuxCatalog.Find(_selectedAppId);
        bool isSts2 = game.AppId == 2868840;
        bool installed = isSts2 && _launcher.HallIsGameInstalled;
        bool downloading = isSts2 && _launcher.HallIsDownloadingGame;
        bool hasPending = isSts2 && _launcher.HallHasPendingDownload;

        // Top Back Bar
        _pageBody.AddChild(BuildSubNavBar("游戏库", "", () =>
        {
            _screen = HallScreen.Library;
            Rebuild();
        }));

        // Hero + Floating Poster Card
        var heroCard = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        heroCard.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 34, 0, 0));

        var heroStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroStack.AddThemeConstantOverride("separation", 0);

        var bannerBox = new Control { CustomMinimumSize = new Vector2(0, 320), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var heroTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: true, Rebuild);
        if (heroTex != null)
        {
            bannerBox.AddChild(new TextureRect
            {
                Texture = heroTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                AnchorRight = 1,
                AnchorBottom = 1,
                Modulate = new Color(1, 1, 1, 0.65f),
            });
        }
        bannerBox.AddChild(new ColorRect
        {
            Color = new Color(0.05f, 0.08f, 0.12f, 0.45f),
            AnchorRight = 1,
            AnchorBottom = 1,
        });
        heroStack.AddChild(bannerBox);

        var infoPad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        infoPad.AddThemeConstantOverride("margin_left", 34);
        infoPad.AddThemeConstantOverride("margin_right", 34);
        infoPad.AddThemeConstantOverride("margin_top", 28);
        infoPad.AddThemeConstantOverride("margin_bottom", 34);

        var infoCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        infoCol.AddThemeConstantOverride("separation", 26);

        var titleRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titleRow.AddThemeConstantOverride("separation", 26);

        var posterThumb = new PanelContainer
        {
            CustomMinimumSize = new Vector2(156, 234),
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        posterThumb.AddThemeStyleboxOverride("panel", Box(BgElevated, BorderSubtle, 2, 20, 0, 0));
        var posterTex = _launcher.HallArt.TryGetOrFetch(game.AppId, hero: false, Rebuild);
        if (posterTex != null)
        {
            posterThumb.AddChild(new TextureRect
            {
                Texture = posterTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            });
        }
        titleRow.AddChild(posterThumb);

        var metaCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        metaCol.AddThemeConstantOverride("separation", 10);
        metaCol.AddChild(MakeLabel(game.TitleZh, 50, InkPrimary, bold: true, wrap: true));
        metaCol.AddChild(MakeLabel(game.TitleEn + " · " + game.GenreSubtitle, 32, InkSecondary, wrap: true));

        var (saveStatus, _, _) = _launcher.HallReadLocalSaveInfo();
        string statusText = !isSts2
            ? (game.AppId == 322330 ? "● 安卓端完整支持（iOS 受系统沙盒限制暂不支持）" : "● iOS 引擎适配排期中")
            : downloading ? "↓ 下载完成后自动进入游戏"
            : installed ? $"● {saveStatus}"
            : hasPending ? $"↓ 上次下载已暂停 · 约 {game.SizeEstimate}"
            : $"↓ 尚未下载 · 约 {game.SizeEstimate}";
        Color statusColor = installed ? Emerald : (downloading ? Cyan : InkSecondary);
        metaCol.AddChild(MakeLabel(statusText, 30, statusColor, bold: installed || downloading, wrap: true));
        titleRow.AddChild(metaCol);
        infoCol.AddChild(titleRow);

        // Primary Button (03 Start / 04 First Download / 05 In-Place Progress Bar)
        if (!isSts2)
        {
            var disabledBtn = MakeFullPrimaryButton(
                game.AppId == 322330 ? "安卓端专享游戏" : "iOS 适配开发中 · 查看 Steam 商店",
                BgElevated, InkSecondary,
                () => SteaMuxExternalLinks.OpenSteamStore(game.AppId));
            infoCol.AddChild(disabledBtn);
        }
        else if (downloading)
        {
            infoCol.AddChild(BuildInlineDownloadProgressButton());
        }
        else
        {
            string mainLabel = installed ? "开始游戏" : (hasPending ? "继续下载游戏" : "开始游戏");
            var startBtn = MakeFullPrimaryButton(
                mainLabel,
                Emerald,
                EmeraldDarkInk,
                _launcher.HallPrimaryPlayOrDownload,
                installed ? SteaMuxIconKind.Play : SteaMuxIconKind.Download);
            infoCol.AddChild(startBtn);
        }

        infoPad.AddChild(infoCol);
        heroStack.AddChild(infoPad);
        heroCard.AddChild(heroStack);
        _pageBody.AddChild(heroCard);

        // Strictly Fixed 3 Rows: 1. Mod 配置  2. 导入与设置  3. 一键更新
        var (enabledMods, totalMods, _) = _launcher.HallReadMods();
        bool modsMaster = _launcher.HallModsMasterEnabled;
        string modRight = !isSts2 ? "即将开放"
            : (modsMaster && enabledMods > 0 ? $"已启用 {enabledMods} 个" : (totalMods > 0 ? $"共 {totalMods} 个" : "浏览 Mod"));

        var threeRowsCard = MakeCardGroup();
        var rowsStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rowsStack.AddThemeConstantOverride("separation", 0);

        rowsStack.AddChild(MakeDetailRow(
            SteaMuxIconKind.ModPuzzle, Cyan,
            "Mod 配置",
            modRight,
            modsMaster && enabledMods > 0 ? Emerald : InkSecondary,
            () =>
            {
                if (!isSts2) { ShowBannerToast("该游戏引擎适配完成后开放 Mod 配置", false); return; }
                _screen = HallScreen.ModConfig;
                Rebuild();
            }));
        rowsStack.AddChild(MakeHairline());

        rowsStack.AddChild(MakeDetailRow(
            SteaMuxIconKind.ImportBox, Emerald,
            "导入与设置",
            "游戏与存档",
            InkSecondary,
            () =>
            {
                if (!isSts2) { ShowBannerToast("当前优先支持《杀戮尖塔 2》游戏与存档导入", false); return; }
                _screen = HallScreen.ImportAndSettings;
                Rebuild();
            }));
        rowsStack.AddChild(MakeHairline());

        rowsStack.AddChild(MakeDetailRow(
            SteaMuxIconKind.UpdateSync, Cyan,
            "一键更新",
            installed ? "检查本体与 Mod" : "尚未安装",
            installed ? Cyan : InkMuted,
            () =>
            {
                if (!isSts2) return;
                _launcher.HallOpenOneTapUpdateSheetAsync().FireAndForget("Check updates");
            }));

        threeRowsCard.AddChild(rowsStack);
        _pageBody.AddChild(threeRowsCard);
    }

    private Control BuildInlineDownloadProgressButton()
    {
        var holder = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 140),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
        };
        holder.AddThemeStyleboxOverride("panel", Box(new Color("0d281f"), Emerald, 2, 28, 0, 0));

        _inlineDownloadBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = 1,
            Value = _launcher.HallDownloadFraction,
            ShowPercentage = false,
            AnchorRight = 1,
            AnchorBottom = 1,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _inlineDownloadBar.AddThemeStyleboxOverride("background", Box(new Color("0d281f"), Colors.Transparent, 0, 26, 0, 0));
        _inlineDownloadBar.AddThemeStyleboxOverride("fill", Box(new Color("1f7a56"), Colors.Transparent, 0, 26, 0, 0));

        var wrap = new Control { CustomMinimumSize = new Vector2(0, 140), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        wrap.AddChild(_inlineDownloadBar);

        var rowPad = new MarginContainer { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        rowPad.AddThemeConstantOverride("margin_left", 36);
        rowPad.AddThemeConstantOverride("margin_right", 36);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 18);
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Download, InkPrimary, 40));
        _inlineDownloadLabel = MakeLabel(_launcher.HallDownloadLabel, 40, InkPrimary, bold: true);
        _inlineDownloadLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_inlineDownloadLabel);
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Pause, InkPrimary, 38));
        rowPad.AddChild(row);
        wrap.AddChild(rowPad);
        wrap.AddChild(OverlayTap(_launcher.HallCancelActiveOperation));
        holder.AddChild(wrap);
        return holder;
    }

    // =========================================================================
    // 06: 导入与设置 (默认手机本地保存 + Steam 云仅手动上传/下载 + 备份恢复 + 本地导入)
    // =========================================================================
    private void BuildImportAndSettingsScreen()
    {
        _pageBody.AddChild(BuildSubNavBar("杀戮尖塔 2", "导入与设置", () =>
        {
            _screen = HallScreen.GameDetail;
            Rebuild();
        }));

        var (saveStatus, summary, backupCount) = _launcher.HallReadLocalSaveInfo();

        // Top Local Save Status Card
        var statusCard = MakeCardGroup();
        var statusPad = Pad(34, 28);
        var statusRow = new HBoxContainer();
        statusRow.AddThemeConstantOverride("separation", 22);
        statusRow.AddChild(MakeIconBadge(SteaMuxIconKind.Phone, new Color("0f2c22"), Emerald));
        var statusTextCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        statusTextCol.AddThemeConstantOverride("separation", 6);
        statusTextCol.AddChild(MakeLabel("进度默认保存在这台手机", 38, InkPrimary, bold: true));
        int stdFiles = summary?.Standard.Files ?? 0;
        int modFiles = summary?.Modded.Files ?? 0;
        statusTextCol.AddChild(MakeLabel($"{saveStatus}（原版 {stdFiles} 个文件 · Mod 独立 {modFiles} 个文件）", 30, InkSecondary, wrap: true));
        statusRow.AddChild(statusTextCol);
        statusPad.AddChild(statusRow);
        statusCard.AddChild(statusPad);
        _pageBody.AddChild(statusCard);

        // Group 1: Steam 云存档（仅手动传输）
        _pageBody.AddChild(MakeSectionHeader("Steam 云存档（仅手动传输）"));
        var cloudCard = MakeCardGroup();
        var cloudRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cloudRows.AddThemeConstantOverride("separation", 0);
        cloudRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.CloudUpload, Cyan,
            "上传到 Steam 云",
            "想换到电脑上接着玩时手动上传",
            "上传",
            () => _launcher.HallPrepareCloudSheetAsync(uploading: true).FireAndForget("Cloud upload sheet")));
        cloudRows.AddChild(MakeHairline());
        cloudRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.CloudDownload, Emerald,
            "从 Steam 云下载",
            "想把电脑上的最新进度接到手机时手动下载",
            "下载",
            () => _launcher.HallPrepareCloudSheetAsync(uploading: false).FireAndForget("Cloud download sheet")));
        cloudCard.AddChild(cloudRows);
        _pageBody.AddChild(cloudCard);
        _pageBody.AddChild(MakeLabel("只在这台手机上玩，可以完全跳过上面两项；旧进度被替换前都会先自动备份。", 29, InkMuted, wrap: true));

        // Group 2: 手机存档
        _pageBody.AddChild(MakeSectionHeader("手机存档"));
        var localCard = MakeCardGroup();
        var localRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        localRows.AddThemeConstantOverride("separation", 0);
        localRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.ClockHistory, Emerald,
            "备份与恢复",
            "随时手动存档快照，或恢复替换前的旧进度",
            backupCount > 0 ? $"{backupCount} 份历史" : "查看历史",
            () => OpenBackupsFlowAsync().FireAndForget("Open backups")));
        localRows.AddChild(MakeHairline());
        localRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.ExportShare, InkSecondary,
            "导出存档",
            "打包为 ZIP 保存到系统「文件」或隔空投送",
            "保存到文件",
            () => _launcher.HallExportSavesAsync().FireAndForget("Export saves")));
        localCard.AddChild(localRows);
        _pageBody.AddChild(localCard);

        // Group 3: 本地导入
        _pageBody.AddChild(MakeSectionHeader("本地导入"));
        var importCard = MakeCardGroup();
        var importRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        importRows.AddThemeConstantOverride("separation", 0);
        importRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.Folder, Cyan,
            "导入游戏文件",
            _launcher.HallIsGameInstalled ? "已安装《杀戮尖塔 2》(" + _launcher.HallInstalledVersionLabel() + ")，可重新导入替换" : "导入电脑上已有的 Steam 正版游戏压缩包",
            "选择文件",
            OpenGameFileImportSheet));
        importRows.AddChild(MakeHairline());
        importRows.AddChild(MakeSubtitleRow(
            SteaMuxIconKind.ZipArchive, Emerald,
            "导入存档文件",
            "从 ZIP 压缩包导入电脑或其他设备的存档",
            "选择 ZIP",
            () => _launcher.HallOpenFilePicker(SteaMuxPickMode.SaveZip)));
        importCard.AddChild(importRows);
        _pageBody.AddChild(importCard);
    }

    private async System.Threading.Tasks.Task OpenBackupsFlowAsync()
    {
        if (!_launcher.HallIsSignedIn)
        {
            OpenSteamLoginPromptSheet();
            return;
        }
        var list = await _launcher.HallLoadBackupsAsync();
        OpenBackupsSheet(list);
    }

    // =========================================================================
    // 09: Mod 配置
    // =========================================================================
    private void BuildModConfigScreen()
    {
        _pageBody.AddChild(BuildSubNavBar("杀戮尖塔 2", "Mod 配置", () =>
        {
            _screen = HallScreen.GameDetail;
            Rebuild();
        }));

        bool masterOn = _launcher.HallModsMasterEnabled;
        var (enabledCount, totalCount, modItems) = _launcher.HallReadMods();

        // Master Switch Card
        var masterCard = MakeCardGroup();
        masterCard.AddChild(MakeSwitchRow(
            SteaMuxIconKind.ModPuzzle,
            masterOn ? Emerald : InkMuted,
            "启用 Mod",
            "关闭后使用纯净原版存档，手机触控出牌依然可用",
            masterOn,
            _launcher.HallToggleModsMaster));
        _pageBody.AddChild(masterCard);

        // Two Side-by-Side Browse Cards: 创意工坊 ↗ | Nexus Mods ↗
        var browseGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        browseGrid.AddThemeConstantOverride("h_separation", 22);
        browseGrid.AddChild(BuildModSourceEntryCard("创意工坊", "Steam 订阅与一键直装", Cyan, () =>
        {
            _browseNexusTab = false;
            _screen = HallScreen.BrowseMods;
            Rebuild();
            if (_launcher.HallIsSignedIn && _workshopItems.Count == 0)
                _launcher.HallSearchWorkshopAsync("", subscribedOnly: false).FireAndForget("Initial workshop");
        }));
        browseGrid.AddChild(BuildModSourceEntryCard("Nexus Mods", "浏览 N 网与本地导入", Amber, () =>
        {
            _browseNexusTab = true;
            _screen = HallScreen.BrowseMods;
            Rebuild();
        }));
        _pageBody.AddChild(browseGrid);

        // My Mods Header + "+ 本地导入"
        var myHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var myTitle = MakeLabel($"我的 Mod  ({enabledCount} / {totalCount} 已启用)", 34, InkSecondary, bold: true);
        myTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        myHeader.AddChild(myTitle);
        myHeader.AddChild(MakePillButton("+ 本地导入", BgElevated, Cyan, () => _launcher.HallOpenFilePicker(SteaMuxPickMode.ModZip)));
        _pageBody.AddChild(myHeader);

        var myCard = MakeCardGroup();
        if (modItems.Count == 0)
        {
            var emptyPad = Pad(36, 42);
            var emptyCol = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            emptyCol.AddThemeConstantOverride("separation", 12);
            var t1 = MakeLabel("尚未导入任何第三方 Mod", 36, InkPrimary, bold: true);
            t1.HorizontalAlignment = HorizontalAlignment.Center;
            var t2 = MakeLabel("可从上方「创意工坊」直接搜索下载，或点「+ 本地导入」选择 Mod ZIP 包。", 30, InkSecondary, wrap: true);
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
                var item = modItems[i];
                listCol.AddChild(BuildInstalledModRow(item));
            }
            myCard.AddChild(listCol);
        }
        _pageBody.AddChild(myCard);

        // Built-in Dependencies Section
        _pageBody.AddChild(MakeSectionHeader("依赖与基础组件"));
        var depCard = MakeCardGroup();
        var depPad = Pad(34, 26);
        var depRow = new HBoxContainer();
        depRow.AddThemeConstantOverride("separation", 20);
        depRow.AddChild(MakeIconBadge(SteaMuxIconKind.Shield, new Color("10263a"), Cyan));
        var depCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        depCol.AddThemeConstantOverride("separation", 4);
        depCol.AddChild(MakeLabel("Harmony & 移动端横屏触控适配层", 35, InkPrimary, bold: true));
        depCol.AddChild(MakeLabel("内置组件 · 随游戏自动挂载，无需手动开关", 29, InkSecondary));
        depRow.AddChild(depCol);
        depRow.AddChild(MakeLabel("常驻就绪", 28, Emerald, bold: true));
        depPad.AddChild(depRow);
        depCard.AddChild(depPad);
        _pageBody.AddChild(depCard);
    }

    private Control BuildModSourceEntryCard(string title, string sub, Color accent, Action onTap)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 28, 30, 26));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 10);
        var top = new HBoxContainer();
        var lbl = MakeLabel(title, 38, InkPrimary, bold: true);
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(lbl);
        top.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ExternalLink, accent, 38));
        col.AddChild(top);
        col.AddChild(MakeLabel(sub, 28, InkSecondary, wrap: true));
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 152), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.SetAnchorsPreset(LayoutPreset.FullRect);
        wrap.AddChild(col);
        wrap.AddChild(OverlayTap(onTap));
        card.AddChild(wrap);
        return card;
    }

    private Control BuildInstalledModRow(ModLibraryItem item)
    {
        var pad = Pad(32, 24);
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 18);

        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 6);
        textCol.AddChild(MakeLabel(item.Name, 36, InkPrimary, bold: true));
        string sub = item.Issues.Count > 0 ? item.Issues[0].Message : $"{item.Id} · {(item.On ? "已启用" : "已停用")}";
        textCol.AddChild(MakeLabel(sub, 28, item.Issues.Count > 0 ? Amber : InkSecondary, wrap: true));
        row.AddChild(textCol);

        row.AddChild(MakeIconTap(SteaMuxIconKind.Trash, InkMuted, 56,
            () => _launcher.HallDeleteModAsync(item.Id).FireAndForget("Delete mod")));
        row.AddChild(MakeTogglePill(item.On,
            () => _launcher.HallToggleSingleModAsync(item.Id).FireAndForget("Toggle mod")));

        pad.AddChild(row);
        return pad;
    }

    // =========================================================================
    // 10 & 11: 逛 Mod (创意工坊实时搜索直装 + Nexus Mods 引导与本地导入)
    // =========================================================================
    private void BuildBrowseModsScreen()
    {
        _pageBody.AddChild(BuildSubNavBar("Mod 配置", "浏览 Mod", () =>
        {
            _screen = HallScreen.ModConfig;
            Rebuild();
        }));

        // Segmented Control: [ 创意工坊 | Nexus Mods ]
        var segCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        segCard.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 24, 8, 8));
        var segRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        segRow.AddThemeConstantOverride("separation", 8);
        segRow.AddChild(MakeSegmentTab("创意工坊", !_browseNexusTab, () =>
        {
            _browseNexusTab = false;
            Rebuild();
            if (_launcher.HallIsSignedIn && _workshopItems.Count == 0)
                _launcher.HallSearchWorkshopAsync(_workshopQuery, _workshopSubscribedOnly).FireAndForget("Workshop load");
        }));
        segRow.AddChild(MakeSegmentTab("Nexus Mods", _browseNexusTab, () =>
        {
            _browseNexusTab = true;
            Rebuild();
        }));
        segCard.AddChild(segRow);
        _pageBody.AddChild(segCard);

        if (!_browseNexusTab)
        {
            // Screen 10: Steam Workshop Search & Direct Download
            var searchRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            searchRow.AddThemeConstantOverride("separation", 16);
            var queryEdit = new LineEdit
            {
                Text = _workshopQuery,
                PlaceholderText = "搜索创意工坊 Mod 或粘贴 ID...",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 108),
            };
            queryEdit.TextChanged += t => _workshopQuery = t;
            queryEdit.TextSubmitted += t =>
            {
                _workshopQuery = t;
                _workshopSubscribedOnly = false;
                _launcher.HallSearchWorkshopAsync(_workshopQuery, false).FireAndForget("Workshop search");
            };
            searchRow.AddChild(queryEdit);
            searchRow.AddChild(MakePillButton("搜索", Emerald, EmeraldDarkInk, () =>
            {
                _workshopSubscribedOnly = false;
                _launcher.HallSearchWorkshopAsync(_workshopQuery, false).FireAndForget("Workshop search");
            }));
            _pageBody.AddChild(searchRow);

            var subFilter = new HBoxContainer();
            subFilter.AddThemeConstantOverride("separation", 14);
            subFilter.AddChild(MakeFilterChip("热门 Mod", !_workshopSubscribedOnly, () =>
            {
                _workshopSubscribedOnly = false;
                _launcher.HallSearchWorkshopAsync(_workshopQuery, false).FireAndForget("Popular workshop");
            }));
            subFilter.AddChild(MakeFilterChip("我已订阅", _workshopSubscribedOnly, () =>
            {
                _workshopSubscribedOnly = true;
                _launcher.HallSearchWorkshopAsync("", true).FireAndForget("Subscribed workshop");
            }));
            _pageBody.AddChild(subFilter);

            if (!_launcher.HallIsSignedIn)
            {
                var signCard = MakeCardGroup();
                var signPad = Pad(36, 40);
                var signCol = new VBoxContainer();
                signCol.AddThemeConstantOverride("separation", 18);
                signCol.AddChild(MakeLabel("登录 Steam 后即可直接搜索并一键下载《杀戮尖塔 2》创意工坊模组。", 34, InkSecondary, wrap: true));
                signCol.AddChild(MakePillButton("登录 Steam", Emerald, EmeraldDarkInk, OpenSteamLoginPromptSheet));
                signPad.AddChild(signCol);
                signCard.AddChild(signPad);
                _pageBody.AddChild(signCard);
            }
            else if (_workshopStatusNote != null)
            {
                _pageBody.AddChild(MakeLabel(_workshopStatusNote, 34, InkSecondary, wrap: true));
            }
            else
            {
                var listCard = MakeCardGroup();
                var listCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                listCol.AddThemeConstantOverride("separation", 0);
                for (int i = 0; i < _workshopItems.Count; i++)
                {
                    if (i > 0) listCol.AddChild(MakeHairline());
                    var item = _workshopItems[i];
                    bool here = _workshopInstalledIds.Contains(item.Id);
                    var rowPad = Pad(32, 26);
                    var r = new HBoxContainer();
                    r.AddThemeConstantOverride("separation", 18);
                    var tc = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    tc.AddThemeConstantOverride("separation", 6);
                    tc.AddChild(MakeLabel(item.Title, 36, InkPrimary, bold: true, wrap: true));
                    string desc = item.Summary.ReplaceLineEndings(" ");
                    if (desc.Length > 90) desc = desc[..88] + "...";
                    tc.AddChild(MakeLabel($"{AppStorage.FormatBytes((long)item.Bytes)} · {desc}", 28, InkSecondary, wrap: true));
                    r.AddChild(tc);
                    r.AddChild(MakePillButton(
                        here ? "更新" : "下载",
                        here ? BgElevated : Emerald,
                        here ? Cyan : EmeraldDarkInk,
                        () => _launcher.HallInstallWorkshopItemAsync(item.Id).FireAndForget("Install workshop")));
                    rowPad.AddChild(r);
                    listCol.AddChild(rowPad);
                }
                if (_workshopItems.Count == 0)
                {
                    var p = Pad(36, 40);
                    p.AddChild(MakeLabel("点上方「搜索」或「我已订阅」拉取最新创意工坊列表。", 32, InkSecondary, wrap: true));
                    listCol.AddChild(p);
                }
                listCard.AddChild(listCol);
                _pageBody.AddChild(listCard);
            }
        }
        else
        {
            // Screen 11: Nexus Mods Browser + Direct ZIP Import
            var nexusCard = MakeCardGroup();
            var nexusPad = Pad(36, 36);
            var col = new VBoxContainer();
            col.AddThemeConstantOverride("separation", 22);
            col.AddChild(MakeLabel("Nexus Mods 模组获取与导入", 40, InkPrimary, bold: true));
            col.AddChild(MakeLabel("在系统浏览器打开《杀戮尖塔 2》Nexus Mods 专区下载模组 ZIP 后，可直接通过「共享 → SteaMux」或下方按钮一键导入并自动完成依赖校验。", 32, InkSecondary, wrap: true));
            col.AddChild(MakeFullPrimaryButton("打开 Nexus Mods 专区", Cyan, EmeraldDarkInk,
                () => SteaMuxExternalLinks.OpenNexusMods(_selectedAppId), SteaMuxIconKind.ExternalLink));
            col.AddChild(MakeFullPrimaryButton("选择已下载的 Mod ZIP 压缩包", BgElevated, InkPrimary,
                () => _launcher.HallOpenFilePicker(SteaMuxPickMode.ModZip), SteaMuxIconKind.ZipArchive));
            nexusPad.AddChild(col);
            nexusCard.AddChild(nexusPad);
            _pageBody.AddChild(nexusCard);
        }
    }

    public void SetWorkshopLoading(string message)
    {
        _workshopStatusNote = message;
        if (_screen == HallScreen.BrowseMods && !_browseNexusTab) Rebuild();
    }

    public void SetWorkshopResults(IReadOnlyList<WorkshopItem> items, HashSet<ulong> installedIds)
    {
        _workshopStatusNote = items.Count == 0 ? "未找到匹配的创意工坊模组。" : null;
        _workshopItems = items;
        _workshopInstalledIds = installedIds;
        if (_screen == HallScreen.BrowseMods && !_browseNexusTab) Rebuild();
    }

    // =========================================================================
    // 16: 账号与设置 (Tab 2)
    // =========================================================================
    private void BuildAccountAndSettingsScreen()
    {
        _pageBody.AddChild(MakeLabel("账号与设置", 54, InkPrimary, bold: true));

        // Steam Account Card
        bool signedIn = _launcher.HallIsSignedIn;
        var acctCard = MakeCardGroup();
        var acctPad = Pad(34, 30);
        var acctRow = new HBoxContainer();
        acctRow.AddThemeConstantOverride("separation", 24);
        acctRow.AddChild(MakeIconBadge(SteaMuxIconKind.UserTab, signedIn ? new Color("0f2c22") : BgElevated, signedIn ? Emerald : InkSecondary));
        var acctCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        acctCol.AddThemeConstantOverride("separation", 6);
        acctCol.AddChild(MakeLabel(signedIn ? (_launcher.HallAccountName ?? "Steam 玩家") : "尚未登录 Steam", 40, InkPrimary, bold: true));
        acctCol.AddChild(MakeLabel(signedIn ? "已加密保存在本机系统钥匙串 · 不保存明文密码" : "登录后可验证正版入库、下载游戏与手动同步云存档", 29, InkSecondary, wrap: true));
        acctRow.AddChild(acctCol);
        acctRow.AddChild(MakePillButton(
            signedIn ? "管理账号" : "去登录",
            signedIn ? BgElevated : Emerald,
            signedIn ? InkPrimary : EmeraldDarkInk,
            () => { if (signedIn) OpenAccountManageSheet(); else OpenSteamLoginPromptSheet(); }));
        acctPad.AddChild(acctRow);
        acctCard.AddChild(acctPad);
        _pageBody.AddChild(acctCard);

        // 游戏库设置
        var prefs = _launcher.HallPrefs;
        var (usedBytes, freeBytes) = _launcher.HallReadStorageSummary();
        _pageBody.AddChild(MakeSectionHeader("游戏库"));
        var libCard = MakeCardGroup();
        var libRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        libRows.AddThemeConstantOverride("separation", 0);
        libRows.AddChild(MakeDetailRow(
            SteaMuxIconKind.LayoutPoster, Cyan,
            "默认排版",
            prefs.Layout == SteaMuxLibraryLayout.PosterWall ? "双列海报墙" : "精选横幅与三列图标",
            InkSecondary,
            () =>
            {
                prefs.Layout = prefs.Layout == SteaMuxLibraryLayout.PosterWall
                    ? SteaMuxLibraryLayout.BannerAndIcons
                    : SteaMuxLibraryLayout.PosterWall;
                prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            }));
        libRows.AddChild(MakeHairline());
        libRows.AddChild(MakeDetailRow(
            SteaMuxIconKind.Folder, Emerald,
            "存储空间",
            $"已用 {usedBytes} · 可用 {freeBytes}",
            InkSecondary,
            () => ShowBannerToast($"SteaMux 游戏与模组占用 {usedBytes}，手机剩余可用 {freeBytes}", false)));
        libCard.AddChild(libRows);
        _pageBody.AddChild(libCard);

        // 下载设置
        _pageBody.AddChild(MakeSectionHeader("下载"));
        var dlCard = MakeCardGroup();
        dlCard.AddChild(MakeSwitchRow(
            SteaMuxIconKind.Cellular, Cyan,
            "使用移动数据前询问",
            "避免在未连接 Wi-Fi 时意外消耗大额流量下载游戏本体",
            prefs.AskBeforeCellular,
            () =>
            {
                prefs.AskBeforeCellular = !prefs.AskBeforeCellular;
                prefs.Save(ProjectSettings.GlobalizePath("user://launcher"));
                Rebuild();
            }));
        _pageBody.AddChild(dlCard);

        // 关于
        _pageBody.AddChild(MakeSectionHeader("关于"));
        var aboutCard = MakeCardGroup();
        var aboutRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        aboutRows.AddThemeConstantOverride("separation", 0);
        aboutRows.AddChild(MakeDetailRow(
            SteaMuxIconKind.Shield, Emerald,
            "隐私说明",
            "仅直连 Steam 官方节点",
            InkSecondary,
            () => OpenSimpleInfoSheet("隐私与安全说明",
                "1. SteaMux 不包含任何商业游戏版权资产，所有游戏资源均由你登录自己的正版 Steam 账号直连 Valve 官方服务器下载或从本地正版目录导入。\n\n" +
                "2. 密码仅通过加密通道直发 Steam 换取刷新令牌，令牌存放在 iOS 系统硬件钥匙串，绝不上传任何第三方服务器。")));
        aboutRows.AddChild(MakeHairline());
        aboutRows.AddChild(MakeDetailRow(
            SteaMuxIconKind.Info, InkSecondary,
            "关于 SteaMux",
            "v1.0.0 (Godot 4.5.1 Mono)",
            InkSecondary,
            () => OpenSimpleInfoSheet("关于 SteaMux v1.0.0",
                "极简正版 Steam 独立游戏移动端启动器与隔离 Mod 平台。\n\n" +
                "内置 Godot 4.5.1 + Mono ARM64 运行时、ASTC 贴图转码器、0Harmony 模组编织器与《杀戮尖塔 2》横竖屏原生触控出牌适配。")));
        aboutCard.AddChild(aboutRows);
        _pageBody.AddChild(aboutCard);
    }

    // =========================================================================
    // Bottom Sheets: 07, 08, 12, 13, 14, 15, 17, 18
    // =========================================================================

    /// <summary>07 (Upload to Steam Cloud) & 08 (Download from Steam Cloud) Confirmation Sheet.</summary>
    public void OpenCloudConfirmSheet(SteaMuxCloudPreview preview)
    {
        ClearChildren(_sheetContent);
        bool up = preview.UploadingToCloud;
        _sheetContent.AddChild(MakeLabel(up ? "要替换云端进度吗？" : "要替换手机进度吗？", 44, InkPrimary, bold: true));

        var compareGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        compareGrid.AddThemeConstantOverride("h_separation", 20);

        string localTime = preview.Comparison.LocalNewest is { } lt ? lt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) : "刚刚";
        string cloudTime = preview.Comparison.CloudNewest is { } ct ? ct.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) : "暂无记录";
        string modeLabel = preview.SourceSet == SaveSetKind.Modded ? "Mod 存档" : "原版存档";

        if (up)
        {
            compareGrid.AddChild(MakeCompareBox("这台手机（将上传）", $"{preview.Comparison.LocalFiles} 个文件 · {modeLabel}", $"更新于 {localTime}", Emerald));
            compareGrid.AddChild(MakeCompareBox("Steam 云端（将被替换）", $"{preview.Comparison.CloudFiles} 个文件", $"更新于 {cloudTime}", InkSecondary));
        }
        else
        {
            compareGrid.AddChild(MakeCompareBox("Steam 云端（将下载）", $"{preview.Comparison.CloudFiles} 个文件", $"更新于 {cloudTime}", Emerald));
            compareGrid.AddChild(MakeCompareBox("这台手机（将被替换）", $"{preview.Comparison.LocalFiles} 个文件", $"更新于 {localTime}", InkSecondary));
        }
        _sheetContent.AddChild(compareGrid);

        _sheetContent.AddChild(MakeLabel("替换前会先把旧进度自动备份到这台手机，之后随时可在「备份与恢复」中找回。", 30, InkSecondary, wrap: true));

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 20);
        actions.AddChild(MakeSheetActionBtn("取消", BgElevated, InkPrimary, CloseSheet));
        actions.AddChild(MakeSheetActionBtn(up ? "备份并上传" : "备份并下载", Emerald, EmeraldDarkInk,
            () => _launcher.HallExecuteCloudTransferAsync(preview).FireAndForget("Execute cloud transfer")));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    private Control MakeCompareBox(string tag, string main, string sub, Color tagColor)
    {
        var box = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddThemeStyleboxOverride("panel", Box(BgInput, BorderSubtle, 2, 24, 24, 22));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(MakeLabel(tag, 27, tagColor, bold: true));
        col.AddChild(MakeLabel(main, 33, InkPrimary, bold: true, wrap: true));
        col.AddChild(MakeLabel(sub, 27, InkMuted));
        box.AddChild(col);
        return box;
    }

    /// <summary>12: 一键更新 Bottom Sheet.</summary>
    public void OpenUpdateSheet(SteaMuxUpdatePlan plan)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("一键更新", 44, InkPrimary, bold: true));

        bool updateGame = plan.GameHasUpdate;
        var selectedMods = plan.ModUpdates.Select(m => m.Item.Id).ToHashSet();

        if (!plan.GameHasUpdate && plan.ModUpdates.Count == 0)
        {
            _sheetContent.AddChild(MakeLabel("《杀戮尖塔 2》游戏本体与已安装的创意工坊 Mod 均已是最新版本，无需更新。", 33, InkSecondary, wrap: true));
            _sheetContent.AddChild(MakeSheetActionBtn("知道了", Emerald, EmeraldDarkInk, CloseSheet));
            _sheetLayer.Visible = true;
            return;
        }

        var listCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        listCol.AddThemeConstantOverride("separation", 14);

        if (plan.GameHasUpdate)
        {
            listCol.AddChild(MakeCheckboxCard(
                "《杀戮尖塔 2》游戏本体",
                $"当前 v{plan.CurrentGameVersion ?? "旧版"} → Steam 最新构建 #{plan.TargetGameBuild?.BuildId}",
                true,
                on => updateGame = on));
        }

        foreach (var m in plan.ModUpdates)
        {
            ulong id = m.Item.Id;
            listCol.AddChild(MakeCheckboxCard(
                m.Item.Title,
                $"创意工坊模组更新 · {AppStorage.FormatBytes((long)m.Item.Bytes)}",
                true,
                on => { if (on) selectedMods.Add(id); else selectedMods.Remove(id); }));
        }
        _sheetContent.AddChild(listCol);
        _sheetContent.AddChild(MakeLabel("只更新勾选的项目，不影响其他游戏。更新前会自动备份当前存档和 Mod 配置。", 29, InkMuted, wrap: true));

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 20);
        actions.AddChild(MakeSheetActionBtn("暂不更新", BgElevated, InkPrimary, CloseSheet));
        actions.AddChild(MakeSheetActionBtn("更新所选", Emerald, EmeraldDarkInk, () =>
        {
            if (!updateGame && selectedMods.Count == 0) { CloseSheet(); return; }
            _launcher.HallApplySelectedUpdatesAsync(plan, updateGame, selectedMods).FireAndForget("Apply updates");
        }));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    private Control MakeCheckboxCard(string title, string sub, bool initial, Action<bool> onChanged)
    {
        bool state = initial;
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", Box(BgInput, BorderSubtle, 2, 22, 26, 20));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 18);
        var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        textCol.AddThemeConstantOverride("separation", 4);
        textCol.AddChild(MakeLabel(title, 34, InkPrimary, bold: true));
        textCol.AddChild(MakeLabel(sub, 28, InkSecondary));
        row.AddChild(textCol);

        var checkBadge = new PanelContainer { CustomMinimumSize = new Vector2(56, 56) };
        void SyncVisual()
        {
            ClearChildren(checkBadge);
            checkBadge.AddThemeStyleboxOverride("panel", Box(state ? Emerald : BgElevated, BorderSubtle, 2, 16, 10, 10));
            if (state) checkBadge.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Check, EmeraldDarkInk, 34));
        }
        SyncVisual();
        row.AddChild(checkBadge);
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 108), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.SetAnchorsPreset(LayoutPreset.FullRect);
        wrap.AddChild(row);
        wrap.AddChild(OverlayTap(() =>
        {
            state = !state;
            onChanged(state);
            SyncVisual();
        }));
        card.AddChild(wrap);
        return card;
    }

    /// <summary>13: 备份与恢复 Bottom Sheet.</summary>
    public void OpenBackupsSheet(IReadOnlyList<SaveBackupEntry> backups)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("备份与恢复", 44, InkPrimary, bold: true));

        if (backups.Count == 0)
        {
            _sheetContent.AddChild(MakeLabel("当前还没有历史备份记录。每次云存档覆盖或导入前都会自动生成备份，你也可以随时手动备份。", 32, InkSecondary, wrap: true));
        }
        else
        {
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0, MathF.Min(540f, backups.Count * 145f)),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            };
            var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 14);
            foreach (var b in backups.Take(10))
            {
                var itemBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                itemBox.AddThemeStyleboxOverride("panel", Box(BgInput, BorderSubtle, 2, 22, 26, 20));
                var r = new HBoxContainer();
                r.AddThemeConstantOverride("separation", 16);
                var tc = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                tc.AddThemeConstantOverride("separation", 4);
                string kindZh = b.Kind == SaveBackupKind.Manual ? "手动备份" : "替换前自动备份";
                tc.AddChild(MakeLabel($"{kindZh} · {b.CreatedUtc.ToLocalTime():MM-dd HH:mm}", 33, InkPrimary, bold: true));
                tc.AddChild(MakeLabel($"{b.Files} 个文件 · {AppStorage.FormatBytes(b.TotalBytes)}", 27, InkSecondary));
                r.AddChild(tc);
                var entryCopy = b;
                r.AddChild(MakePillButton("恢复", BgElevated, Emerald,
                    () => _launcher.HallRestoreBackupAsync(entryCopy).FireAndForget("Restore backup")));
                itemBox.AddChild(r);
                list.AddChild(itemBox);
            }
            scroll.AddChild(list);
            _sheetContent.AddChild(scroll);
        }

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 20);
        actions.AddChild(MakeSheetActionBtn("关闭", BgElevated, InkPrimary, CloseSheet));
        actions.AddChild(MakeSheetActionBtn("备份当前进度", Emerald, EmeraldDarkInk,
            () => _launcher.HallCreateManualBackupAsync().FireAndForget("Create manual backup")));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    /// <summary>14: 导入游戏文件 Bottom Sheet.</summary>
    private void OpenGameFileImportSheet()
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("导入游戏文件", 44, InkPrimary, bold: true));
        _sheetContent.AddChild(MakeLabel("选择从电脑 Steam 目录打包的正版《杀戮尖塔 2》ZIP 压缩包（含 release_info.json、.pck 与程序集），校验通过后直接转码可用。", 31, InkSecondary, wrap: true));

        _sheetContent.AddChild(MakeFullPrimaryButton("选择游戏压缩包 ZIP", Emerald, EmeraldDarkInk,
            () => _launcher.HallOpenFilePicker(SteaMuxPickMode.GameZip), SteaMuxIconKind.ZipArchive));
        _sheetContent.AddChild(MakeSheetActionBtn("取消", BgElevated, InkSecondary, CloseSheet));
        _sheetLayer.Visible = true;
    }

    /// <summary>15: 导入这份存档？ Bottom Sheet.</summary>
    public void OpenSaveImportConfirmSheet(string archivePath, SaveArchiveInspection inspection)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("导入这份存档？", 44, InkPrimary, bold: true));

        var infoBox = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        infoBox.AddThemeStyleboxOverride("panel", Box(BgInput, BorderSubtle, 2, 22, 26, 22));
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(MakeLabel($"{System.IO.Path.GetFileName(archivePath)}", 34, InkPrimary, bold: true, wrap: true));
        col.AddChild(MakeLabel($"{inspection.Files} 个存档文件 · {inspection.Profiles} 个档位 · {AppStorage.FormatBytes(inspection.UncompressedBytes)}" +
            (inspection.HasModded ? "（含 Mod 存档）" : "（原版存档）"), 30, Emerald));
        infoBox.AddChild(col);
        _sheetContent.AddChild(infoBox);

        _sheetContent.AddChild(MakeLabel("当前手机上的进度会先自动备份，随后再导入这份存档，不会覆盖手机画面与触控设置。", 30, InkSecondary, wrap: true));

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 20);
        actions.AddChild(MakeSheetActionBtn("取消", BgElevated, InkPrimary, () =>
        {
            PickedModImport.Discard(archivePath);
            CloseSheet();
        }));
        actions.AddChild(MakeSheetActionBtn("备份并导入", Emerald, EmeraldDarkInk,
            () => _launcher.HallConfirmSaveZipImportAsync(archivePath).FireAndForget("Confirm save zip")));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    /// <summary>17: 登录 Steam Prompt + Interactive Password / QR / Guard Sheet.</summary>
    public void OpenSteamLoginPromptSheet()
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("登录 Steam", 44, InkPrimary, bold: true));
        _sheetContent.AddChild(MakeLabel("下载游戏、创意工坊和手动云存档需要先登录。登录令牌仅加密保存在本机系统钥匙串。", 31, InkSecondary, wrap: true));

        var userEdit = new LineEdit { PlaceholderText = "Steam 账号名称", CustomMinimumSize = new Vector2(0, 108) };
        var passEdit = new LineEdit { PlaceholderText = "Steam 密码（仅加密发往 Steam）", Secret = true, CustomMinimumSize = new Vector2(0, 108) };
        _sheetContent.AddChild(userEdit);
        _sheetContent.AddChild(passEdit);

        _authGuardBox = new VBoxContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _authGuardBox.AddThemeConstantOverride("separation", 14);
        _authGuardEdit = new LineEdit { PlaceholderText = "输入 5 位 Steam Guard 验证码", CustomMinimumSize = new Vector2(0, 108) };
        _authGuardBox.AddChild(_authGuardEdit);
        _authGuardBox.AddChild(MakeFullPrimaryButton("提交安全令验证码", Cyan, EmeraldDarkInk, () =>
        {
            if (_authGuardEdit != null && _authGuardEdit.Text.Trim().Length > 0)
                _launcher.HallSubmitGuardCode(_authGuardEdit.Text);
        }));
        _sheetContent.AddChild(_authGuardBox);

        var qrCenter = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _authQrTexture = new TextureRect
        {
            Visible = false,
            CustomMinimumSize = new Vector2(380, 380),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        qrCenter.AddChild(_authQrTexture);
        _sheetContent.AddChild(qrCenter);

        _authStatusLabel = MakeLabel("", 30, Cyan, wrap: true);
        _authStatusLabel.Visible = false;
        _sheetContent.AddChild(_authStatusLabel);

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 18);
        actions.AddChild(MakeSheetActionBtn("扫码登录", BgElevated, Cyan,
            () => _launcher.HallSignInQrAsync().FireAndForget("QR login")));
        actions.AddChild(MakeSheetActionBtn("账号登录", Emerald, EmeraldDarkInk, () =>
        {
            string u = userEdit.Text.Trim(), p = passEdit.Text;
            if (u.Length == 0 || p.Length == 0)
            {
                UpdateAuthSheetStatus("请输入 Steam 账号名称和密码", spinning: false, isError: true);
                return;
            }
            passEdit.Text = "";
            _launcher.HallSignInPasswordAsync(u, p).FireAndForget("Password login");
        }));
        _sheetContent.AddChild(actions);
        _sheetContent.AddChild(MakeSheetActionBtn("稍后再说", Colors.Transparent, InkMuted, () =>
        {
            _launcher.HallCancelActiveOperation();
            CloseSheet();
        }));
        _sheetLayer.Visible = true;
    }

    public void UpdateAuthSheetStatus(string text, bool spinning, bool isError = false)
    {
        if (_authStatusLabel == null || !GodotObject.IsInstanceValid(_authStatusLabel)) return;
        _authStatusLabel.Text = text;
        _authStatusLabel.AddThemeColorOverride("font_color", isError ? Danger : (spinning ? Cyan : InkSecondary));
        _authStatusLabel.Visible = text.Length > 0;
    }

    public void UpdateAuthSheetQr(Texture2D qr, string hint)
    {
        if (_authQrTexture != null && GodotObject.IsInstanceValid(_authQrTexture))
        {
            _authQrTexture.Texture = qr;
            _authQrTexture.Visible = true;
        }
        UpdateAuthSheetStatus(hint, spinning: false);
    }

    public void ShowAuthGuardInput(string hint)
    {
        if (_authGuardBox != null && GodotObject.IsInstanceValid(_authGuardBox))
            _authGuardBox.Visible = true;
        UpdateAuthSheetStatus(hint, spinning: false);
    }

    /// <summary>18: 当前账号未拥有这款游戏 Bottom Sheet.</summary>
    public void OpenNotOwnedSheet(uint appId)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel("当前账号未拥有这款游戏", 44, InkPrimary, bold: true));
        _sheetContent.AddChild(MakeLabel("Steam 返回当前登录账号尚未入库《杀戮尖塔 2》。请确认登录的是购买了该游戏的 Steam 账号，或在「导入与设置」中导入已有的正版游戏文件。", 31, InkSecondary, wrap: true));

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 18);
        actions.AddChild(MakeSheetActionBtn("查看 Steam 商店", BgElevated, Cyan, () =>
        {
            CloseSheet();
            SteaMuxExternalLinks.OpenSteamStore(appId);
        }));
        actions.AddChild(MakeSheetActionBtn("切换账号", Emerald, EmeraldDarkInk, OpenSteamLoginPromptSheet));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    private void OpenAccountManageSheet()
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel(_launcher.HallAccountName ?? "Steam 账号", 44, InkPrimary, bold: true));
        _sheetContent.AddChild(MakeLabel("切换账号不会删除已下载的游戏本体，每个账号的本地存档各自独立保存。", 30, InkSecondary, wrap: true));

        _sheetContent.AddChild(MakeSwitchRow(
            SteaMuxIconKind.Shield, Emerald,
            "使用面容 ID / 密码保护登录凭证",
            "连接 Steam 前需验证本机机主身份",
            _launcher.HallTokenLockEnabled,
            () =>
            {
                CloseSheet();
                _launcher.HallToggleTokenLockAsync().FireAndForget("Toggle lock");
            }));

        var actions = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actions.AddThemeConstantOverride("separation", 18);
        actions.AddChild(MakeSheetActionBtn("切换账号", BgElevated, Cyan, OpenSteamLoginPromptSheet));
        actions.AddChild(MakeSheetActionBtn("退出登录", new Color("2c1518"), Danger,
            () => _launcher.HallSignOutAsync().FireAndForget("Sign out")));
        _sheetContent.AddChild(actions);
        _sheetLayer.Visible = true;
    }

    private void OpenSimpleInfoSheet(string title, string body)
    {
        ClearChildren(_sheetContent);
        _sheetContent.AddChild(MakeLabel(title, 42, InkPrimary, bold: true));
        _sheetContent.AddChild(MakeLabel(body, 31, InkSecondary, wrap: true));
        _sheetContent.AddChild(MakeSheetActionBtn("关闭", BgElevated, InkPrimary, CloseSheet));
        _sheetLayer.Visible = true;
    }

    // =========================================================================
    // Shared UI Primitives
    // =========================================================================
    private Control BuildSubNavBar(string backLabel, string centerTitle, Action onBack)
    {
        var bar = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, 108),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        var backPill = new PanelContainer();
        backPill.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 22, 20, 14));
        var backRow = new HBoxContainer();
        backRow.AddThemeConstantOverride("separation", 8);
        backRow.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.Back, InkPrimary, 36));
        backRow.AddChild(MakeLabel(backLabel, 34, InkPrimary, bold: true));
        var wrap = new Control { CustomMinimumSize = new Vector2(210, 72) };
        backRow.SetAnchorsPreset(LayoutPreset.FullRect);
        wrap.AddChild(backRow);
        wrap.AddChild(OverlayTap(onBack));
        backPill.AddChild(wrap);
        bar.AddChild(backPill);

        var title = MakeLabel(centerTitle, 42, InkPrimary, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        bar.AddChild(title);

        bar.AddChild(new Control { CustomMinimumSize = new Vector2(210, 72) });
        return bar;
    }

    private static PanelContainer MakeCardGroup()
    {
        var p = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        p.AddThemeStyleboxOverride("panel", Box(BgCard, BorderSubtle, 2, 30, 0, 0));
        return p;
    }

    private static ColorRect MakeHairline() => new()
    {
        Color = BorderSubtle,
        CustomMinimumSize = new Vector2(0, 2),
        MouseFilter = MouseFilterEnum.Ignore,
    };

    private static Label MakeSectionHeader(string text) => MakeLabel(text, 32, InkSecondary, bold: true);

    private static MarginContainer Pad(int x, int y)
    {
        var m = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        m.AddThemeConstantOverride("margin_left", x);
        m.AddThemeConstantOverride("margin_right", x);
        m.AddThemeConstantOverride("margin_top", y);
        m.AddThemeConstantOverride("margin_bottom", y);
        return m;
    }

    private static PanelContainer MakeIconBadge(SteaMuxIconKind kind, Color wellBg, Color glyph)
    {
        var p = new PanelContainer
        {
            CustomMinimumSize = new Vector2(76, 76),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        p.AddThemeStyleboxOverride("panel", Box(wellBg, Colors.Transparent, 0, 20, 16, 16));
        p.AddChild(SteaMuxIconView.Create(kind, glyph, 42));
        return p;
    }

    private static Control MakeDetailRow(SteaMuxIconKind icon, Color iconTint, string title, string rightValue, Color rightColor, Action onTap)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 142), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(34, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 22);
        row.AddChild(MakeIconBadge(icon, BgElevated, iconTint));
        var lbl = MakeLabel(title, 38, InkPrimary, bold: true);
        lbl.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(lbl);
        if (rightValue.Length > 0)
            row.AddChild(MakeLabel(rightValue, 32, rightColor, bold: rightColor == Emerald || rightColor == Cyan));
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ChevronRight, InkMuted, 36));
        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(onTap));
        return wrap;
    }

    private static Control MakeSubtitleRow(SteaMuxIconKind icon, Color iconTint, string title, string subtitle, string rightTag, Action onTap)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 158), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(32, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 20);
        row.AddChild(MakeIconBadge(icon, BgElevated, iconTint));
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        col.AddThemeConstantOverride("separation", 4);
        col.AddChild(MakeLabel(title, 37, InkPrimary, bold: true));
        col.AddChild(MakeLabel(subtitle, 28, InkSecondary, wrap: true));
        row.AddChild(col);
        row.AddChild(MakeLabel(rightTag, 30, InkSecondary));
        row.AddChild(SteaMuxIconView.Create(SteaMuxIconKind.ChevronRight, InkMuted, 34));
        pad.AddChild(row);
        wrap.AddChild(pad);
        wrap.AddChild(OverlayTap(onTap));
        return wrap;
    }

    private static Control MakeSwitchRow(SteaMuxIconKind icon, Color iconTint, string title, string subtitle, bool on, Action onToggle)
    {
        var wrap = new Control { CustomMinimumSize = new Vector2(0, 156), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var pad = Pad(32, 24);
        pad.SetAnchorsPreset(LayoutPreset.FullRect);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 20);
        row.AddChild(MakeIconBadge(icon, BgElevated, iconTint));
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        col.AddThemeConstantOverride("separation", 4);
        col.AddChild(MakeLabel(title, 37, InkPrimary, bold: true));
        col.AddChild(MakeLabel(subtitle, 28, InkSecondary, wrap: true));
        row.AddChild(col);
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
            CustomMinimumSize = new Vector2(116, 68),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        track.AddThemeStyleboxOverride("panel", Box(on ? Emerald : new Color("243244"), Colors.Transparent, 0, 34, 8, 8));
        var align = new HBoxContainer
        {
            Alignment = on ? BoxContainer.AlignmentMode.End : BoxContainer.AlignmentMode.Begin,
        };
        var knob = new PanelContainer { CustomMinimumSize = new Vector2(52, 52) };
        knob.AddThemeStyleboxOverride("panel", Box(Colors.White, Colors.Transparent, 0, 26, 0, 0));
        align.AddChild(knob);
        track.AddChild(align);
        var host = new Control { CustomMinimumSize = new Vector2(116, 68), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        track.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(track);
        host.AddChild(OverlayTap(onToggle));
        return host;
    }

    private static Control MakeFullPrimaryButton(string text, Color bg, Color fg, Action onTap, SteaMuxIconKind? icon = null)
    {
        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 138),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        panel.AddThemeStyleboxOverride("panel", Box(bg, Colors.Transparent, 0, 28, 32, 20));
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 16);
        if (icon is { } ic) row.AddChild(SteaMuxIconView.Create(ic, fg, 40));
        row.AddChild(MakeLabel(text, 42, fg, bold: true));
        center.AddChild(row);
        var host = new Control { CustomMinimumSize = new Vector2(0, 138), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.SetAnchorsPreset(LayoutPreset.FullRect);
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        host.AddChild(panel);
        host.AddChild(center);
        host.AddChild(OverlayTap(() =>
        {
            DeviceHaptics.PrimaryTap();
            onTap();
        }));
        return host;
    }

    private static Control MakeSheetActionBtn(string text, Color bg, Color fg, Action onTap)
    {
        var btn = MakeFullPrimaryButton(text, bg, fg, onTap);
        btn.CustomMinimumSize = new Vector2(0, 124);
        btn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return btn;
    }

    private static Control MakePillButton(string text, Color bg, Color fg, Action onTap, SteaMuxIconKind? icon = null)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(bg, Colors.Transparent, 0, 22, 28, 16));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        if (icon is { } ic) row.AddChild(SteaMuxIconView.Create(ic, fg, 32));
        row.AddChild(MakeLabel(text, 32, fg, bold: true));
        p.AddChild(row);
        var b = OverlayTap(onTap);
        p.AddChild(b);
        return p;
    }

    private static Control MakeFilterChip(string text, bool selected, Action onTap)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(selected ? Emerald : BgCard, selected ? Emerald : BorderSubtle, 2, 99, 30, 14));
        p.AddChild(MakeLabel(text, 31, selected ? EmeraldDarkInk : InkSecondary, bold: true));
        p.AddChild(OverlayTap(onTap));
        return p;
    }

    private static Control MakeSegmentTab(string text, bool active, Action onTap)
    {
        var p = new PanelContainer { CustomMinimumSize = new Vector2(0, 88), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        p.AddThemeStyleboxOverride("panel", Box(active ? BgElevated : Colors.Transparent, Colors.Transparent, 0, 18, 20, 14));
        var lbl = MakeLabel(text, 34, active ? Emerald : InkSecondary, bold: true);
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        lbl.VerticalAlignment = VerticalAlignment.Center;
        p.AddChild(lbl);
        p.AddChild(OverlayTap(onTap));
        return p;
    }

    private static Control MakeIconTap(SteaMuxIconKind kind, Color tint, float boxSize, Action onTap)
    {
        var c = new CenterContainer { CustomMinimumSize = new Vector2(boxSize, boxSize) };
        c.AddChild(SteaMuxIconView.Create(kind, tint, boxSize * 0.65f));
        c.AddChild(OverlayTap(onTap));
        return c;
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
        b.Pressed += () =>
        {
            DeviceHaptics.LightTap();
            onTap();
        };
        return b;
    }

    private static Label MakeLabel(string text, int size, Color color, bool bold = false, bool wrap = false)
    {
        var l = LauncherTheme.Text(text, bold ? LauncherTheme.BodyStrong : LauncherTheme.Body, size, color);
        if (wrap)
        {
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            l.AddThemeConstantOverride("line_spacing", 6);
        }
        return l;
    }

    private static StyleBoxFlat Box(Color fill, Color border, int borderW, int radius, int padX, int padY) =>
        LauncherTheme.Box(fill, border, borderW, radius, padX, padY);

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}
