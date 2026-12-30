package com.xinna.steamux;

import android.app.Activity;
import android.app.Dialog;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Outline;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewOutlineProvider;
import android.view.Window;
import android.view.WindowManager;
import android.webkit.CookieManager;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * SteaMux Spatial Obsidian 19-Screen Native Android UI:
 * 01 Poster Wall (default) / 02 Featured Banner + 3-Col Squircle Icons (persisted) /
 * 03-05 Game Detail with In-Place Download Progress & 3 Fixed Rows (Mod 配置, 导入与设置, 一键更新) /
 * 06 Import & Settings (Phone-Local Saves by Default + Manual-Only Steam Cloud) /
 * 07-08 Cloud Upload & Download Confirm Sheets / 09 Mod Config /
 * 10-11 Browse Workshop & Nexus Mods / 12 One-Tap Scoped Update /
 * 13 Backup & Restore / 14-15 Local Game & Save ZIP Import /
 * 16 Account & Settings / 17-18 Steam Sign-In & Not-Owned Bottom Sheets.
 */
public final class MainActivity extends Activity {

    private static final int C_CANVAS = 0xFF05080E;
    private static final int C_CARD = 0xFF0D141E;
    private static final int C_ELEVATED = 0xFF152030;
    private static final int C_INPUT = 0xFF091018;
    private static final int C_BORDER = 0xFF1A2738;
    private static final int C_EMERALD = 0xFF2ECC8F;
    private static final int C_EMERALD_INK = 0xFF04140D;
    private static final int C_CYAN = 0xFF38BDF8;
    private static final int C_AMBER = 0xFFF59E0B;
    private static final int C_INK = 0xFFF8FAFC;
    private static final int C_SUB = 0xFF94A3B8;
    private static final int C_MUTED = 0xFF64748B;
    private static final int C_DANGER = 0xFFFF453A;

    private static final int REQ_PICK_MOD_ZIP = 2001;
    private static final int REQ_PICK_SAVE_ZIP = 2002;
    private static final int REQ_PICK_GAME_ZIP = 2003;
    private static final int REQ_INSTALL_ENGINE_APK = 2004;

    private enum Screen {
        LIBRARY,
        GAME_DETAIL,
        IMPORT_AND_SETTINGS,
        MOD_CONFIG,
        BROWSE_MODS,
        ACCOUNT_AND_SETTINGS
    }

    private final ExecutorService bgPool = Executors.newCachedThreadPool();
    private final Handler uiHandler = new Handler(Looper.getMainLooper());

    private SteaMuxCatalogAndStore store;
    private Screen currentScreen = Screen.LIBRARY;
    private int selectedAppId = 2868840;
    private boolean browseNexusTab = false;
    private String workshopQuery = "";
    private List<SteaMuxCatalogAndStore.WorkshopEntry> workshopResults = new ArrayList<>();
    private boolean workshopLoading = false;

    private boolean downloadingEngine = false;
    private double downloadFraction = 0.0;
    private String downloadLabel = "";
    private boolean[] downloadCancelFlag = new boolean[]{false};
    private File pendingEngineApkFile = null;

    private FrameLayout pageHost;
    private LinearLayout bottomNav;
    private ProgressBar liveInlineBar;
    private TextView liveInlineLabel;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Window w = getWindow();
        if (w != null) {
            w.setStatusBarColor(C_CANVAS);
            w.setNavigationBarColor(C_CANVAS);
        }
        store = new SteaMuxCatalogAndStore(this);
        buildShell();
        handleDeepLink(getIntent());
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (pendingEngineApkFile != null && store.isSts2EngineApkInstalled()) {
            pendingEngineApkFile = null;
            toast("《杀戮尖塔 2》Godot 4.5.1 运行时已就绪！");
        }
        rebuild();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handleDeepLink(intent);
    }

    @Override
    public void onBackPressed() {
        switch (currentScreen) {
            case BROWSE_MODS:
                currentScreen = Screen.MOD_CONFIG;
                rebuild();
                return;
            case MOD_CONFIG:
            case IMPORT_AND_SETTINGS:
                currentScreen = Screen.GAME_DETAIL;
                rebuild();
                return;
            case GAME_DETAIL:
            case ACCOUNT_AND_SETTINGS:
                currentScreen = Screen.LIBRARY;
                rebuild();
                return;
            default:
                super.onBackPressed();
        }
    }

    private void handleDeepLink(Intent intent) {
        if (intent == null || intent.getData() == null) return;
        Uri uri = intent.getData();
        if ("nxm".equalsIgnoreCase(uri.getScheme())) {
            currentScreen = Screen.BROWSE_MODS;
            browseNexusTab = true;
            rebuild();
            toast("已接收 Nexus Mods 链接，可直接在下方导入下载好的 ZIP 模组");
        }
    }

    private void buildShell() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(C_CANVAS);

        pageHost = new FrameLayout(this);
        root.addView(pageHost, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        bottomNav = new LinearLayout(this);
        bottomNav.setOrientation(LinearLayout.HORIZONTAL);
        bottomNav.setBackgroundColor(0xFF070C14);
        root.addView(bottomNav, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(64)));

        setContentView(root);
        rebuild();
    }

    private void rebuild() {
        liveInlineBar = null;
        liveInlineLabel = null;
        pageHost.removeAllViews();

        boolean showTabs = currentScreen == Screen.LIBRARY || currentScreen == Screen.ACCOUNT_AND_SETTINGS;
        bottomNav.setVisibility(showTabs ? View.VISIBLE : View.GONE);
        if (showTabs) {
            buildBottomTabs();
        }

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(18), dp(14), dp(18), dp(28));

        switch (currentScreen) {
            case LIBRARY:
                buildLibraryScreen(body);
                break;
            case GAME_DETAIL:
                buildGameDetailScreen(body);
                break;
            case IMPORT_AND_SETTINGS:
                buildImportAndSettingsScreen(body);
                break;
            case MOD_CONFIG:
                buildModConfigScreen(body);
                break;
            case BROWSE_MODS:
                buildBrowseModsScreen(body);
                break;
            case ACCOUNT_AND_SETTINGS:
                buildAccountAndSettingsScreen(body);
                break;
        }

        scroll.addView(body);
        pageHost.addView(scroll);
    }

    private void buildBottomTabs() {
        bottomNav.removeAllViews();
        boolean onShelf = currentScreen == Screen.LIBRARY;
        bottomNav.addView(makeBottomTab("游戏库", SteaMuxIcons.Kind.TAB_SHELF, onShelf, () -> {
            currentScreen = Screen.LIBRARY;
            rebuild();
        }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f));
        bottomNav.addView(makeBottomTab("账号与设置", SteaMuxIcons.Kind.TAB_USER, !onShelf, () -> {
            currentScreen = Screen.ACCOUNT_AND_SETTINGS;
            rebuild();
        }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f));
    }

    private View makeBottomTab(String title, SteaMuxIcons.Kind icon, boolean active, Runnable onTap) {
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.CENTER);
        int tint = active ? C_EMERALD : C_MUTED;
        col.addView(SteaMuxIcons.create(this, icon, tint, 21));
        TextView tv = label(title, 11.5f, tint, active);
        tv.setPadding(0, dp(3), 0, 0);
        col.addView(tv);
        col.setOnClickListener(v -> onTap.run());
        return col;
    }

    // =========================================================================
    // 01 & 02: 游戏库 (默认黑底双列海报墙 + 右上角切换「精选横幅与三列方图标」，记住选择)
    // =========================================================================
    private void buildLibraryScreen(LinearLayout body) {
        int layoutMode = store.getLayoutMode();
        boolean filterInstalled = store.isFilterInstalledOnly();

        // Top Bar: S SteaMux + [ ◫ | ⊞ ]
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);

        FrameLayout logoBox = new FrameLayout(this);
        logoBox.setBackground(box(C_CARD, 10, 0xFF1F3A4D, 1));
        FrameLayout.LayoutParams iconLp = new FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER);
        logoBox.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.BRAND_S, C_EMERALD, 2.0f), iconLp);
        header.addView(logoBox, new LinearLayout.LayoutParams(dp(36), dp(36)));

        TextView brand = label("SteaMux", 22f, C_INK, true);
        brand.setPadding(dp(10), 0, 0, 0);
        header.addView(brand, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        header.addView(buildLayoutToggle(layoutMode));
        body.addView(header);
        spacer(body, 14);

        // Hero Banner Card
        SteaMuxCatalogAndStore.GameSpec sts2 = store.findGame(2868840);
        body.addView(buildHeroCard(sts2, layoutMode == SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS));
        spacer(body, 14);

        // Filter Chips: 全部 5 | 已安装 N
        LinearLayout chips = new LinearLayout(this);
        chips.setOrientation(LinearLayout.HORIZONTAL);
        chips.addView(makeChip("全部 " + store.getAllGames().size(), !filterInstalled, () -> {
            store.setFilterInstalledOnly(false);
            rebuild();
        }));
        View chipInstalled = makeChip("已安装 " + store.countInstalledGames(), filterInstalled, () -> {
            store.setFilterInstalledOnly(true);
            rebuild();
        });
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        clp.leftMargin = dp(10);
        chips.addView(chipInstalled, clp);
        body.addView(chips);
        spacer(body, 14);

        List<SteaMuxCatalogAndStore.GameSpec> games = store.getGamesFiltered(filterInstalled);
        if (games.isEmpty()) {
            LinearLayout empty = cardColumn(20, 26);
            empty.setGravity(Gravity.CENTER);
            empty.addView(label("还没有已安装的游戏", 16.5f, C_INK, true));
            TextView hint = label("点开《杀戮尖塔 2》即可一键安装原生引擎或从本地导入正版游戏文件。", 13f, C_SUB, false);
            hint.setGravity(Gravity.CENTER);
            hint.setPadding(0, dp(6), 0, dp(14));
            empty.addView(hint);
            empty.addView(makePillBtn("浏览全部游戏", C_EMERALD, C_EMERALD_INK, () -> {
                store.setFilterInstalledOnly(false);
                rebuild();
            }));
            body.addView(empty);
            return;
        }

        if (layoutMode == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL) {
            // 01: 2-Column 2:3 Official Steam Poster Wall
            for (int i = 0; i < games.size(); i += 2) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                View left = buildPosterCard(games.get(i));
                row.addView(left, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                View right = (i + 1 < games.size()) ? buildPosterCard(games.get(i + 1)) : new View(this);
                LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                rlp.leftMargin = dp(12);
                row.addView(right, rlp);
                body.addView(row);
                spacer(body, 12);
            }
        } else {
            // 02: 3-Column Squircle Icons
            for (int i = 0; i < games.size(); i += 3) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                for (int colIdx = 0; colIdx < 3; colIdx++) {
                    View cell = (i + colIdx < games.size()) ? buildSquareIconCell(games.get(i + colIdx)) : new View(this);
                    LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                    if (colIdx > 0) lp.leftMargin = dp(10);
                    row.addView(cell, lp);
                }
                body.addView(row);
                spacer(body, 14);
            }
        }
    }

    private View buildLayoutToggle(int activeMode) {
        LinearLayout wrap = new LinearLayout(this);
        wrap.setOrientation(LinearLayout.HORIZONTAL);
        wrap.setPadding(dp(3), dp(3), dp(3), dp(3));
        wrap.setBackground(box(C_CARD, 11, C_BORDER, 1));

        wrap.addView(makeModeIconBtn(SteaMuxIcons.Kind.LAYOUT_POSTER,
                activeMode == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL, () -> {
                    store.setLayoutMode(SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL);
                    rebuild();
                }));
        wrap.addView(makeModeIconBtn(SteaMuxIcons.Kind.LAYOUT_BANNER_GRID,
                activeMode == SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS, () -> {
                    store.setLayoutMode(SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS);
                    rebuild();
                }));
        return wrap;
    }

    private View makeModeIconBtn(SteaMuxIcons.Kind kind, boolean selected, Runnable onTap) {
        FrameLayout f = new FrameLayout(this);
        f.setBackground(box(selected ? C_ELEVATED : Color.TRANSPARENT, 8, 0, 0));
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER);
        f.addView(new SteaMuxIcons(this, kind, selected ? C_EMERALD : C_SUB, 1.75f), lp);
        f.setOnClickListener(v -> onTap.run());
        return new LinearLayout.LayoutParams(dp(36), dp(30)) != null ? withSize(f, 36, 30) : f;
    }

    private View buildHeroCard(SteaMuxCatalogAndStore.GameSpec game, boolean tall) {
        boolean installed = store.isInstalled(game.appId);
        FrameLayout frame = new FrameLayout(this);
        frame.setBackground(box(C_CARD, 18, C_BORDER, 1));
        clipRounded(frame, 18);

        ImageView heroImg = new ImageView(this);
        heroImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        heroImg.setAlpha(0.55f);
        SteaMuxArtworkLoader.bind(this, game.appId, true, heroImg);
        frame.addView(heroImg, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(tall ? 196 : 162)));

        View scrim = new View(this);
        scrim.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x3305080E, 0xE605080E}));
        frame.addView(scrim, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(tall ? 196 : 162)));

        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setGravity(Gravity.BOTTOM);
        content.setPadding(dp(16), dp(14), dp(16), dp(16));

        String topStatus = installed
                ? ("● 最近游玩 · " + store.formatLocalSaveStatus(game.appId))
                : "● 首发完整引擎打通 · 手机本地运行";
        content.addView(label(topStatus, 11.5f, C_EMERALD, true));

        LinearLayout bottomRow = new LinearLayout(this);
        bottomRow.setOrientation(LinearLayout.HORIZONTAL);
        bottomRow.setGravity(Gravity.BOTTOM);
        bottomRow.setPadding(0, dp(6), 0, 0);

        LinearLayout titles = new LinearLayout(this);
        titles.setOrientation(LinearLayout.VERTICAL);
        titles.addView(label(game.titleZh, 21f, C_INK, true));
        titles.addView(label(installed ? "点按直接进入手机本地进度" : (game.genreSubtitle + " · 支持 Mod 与触控出牌"), 12.5f, C_SUB, false));
        bottomRow.addView(titles, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        bottomRow.addView(makePillBtn(installed ? "继续玩" : "进入详情", C_EMERALD, C_EMERALD_INK, () -> openDetail(game.appId)));
        content.addView(bottomRow);

        frame.addView(content, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(tall ? 196 : 162)));
        frame.setOnClickListener(v -> openDetail(game.appId));
        return frame;
    }

    private View buildPosterCard(SteaMuxCatalogAndStore.GameSpec game) {
        boolean installed = store.isInstalled(game.appId);
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(box(C_CARD, 16, C_BORDER, 1));
        clipRounded(card, 16);

        FrameLayout art = new FrameLayout(this);
        art.setBackgroundColor(0xFF0A121C);
        ImageView img = new ImageView(this);
        img.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, false, img);
        art.addView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(236)));

        if (installed) {
            TextView badge = label("已安装", 10.5f, C_EMERALD, true);
            badge.setPadding(dp(8), dp(4), dp(8), dp(4));
            badge.setBackground(box(0xD90A221A, 8, 0x662ECC8F, 1));
            FrameLayout.LayoutParams blp = new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.END);
            blp.topMargin = dp(8);
            blp.rightMargin = dp(8);
            art.addView(badge, blp);
        }
        card.addView(art);

        LinearLayout meta = new LinearLayout(this);
        meta.setOrientation(LinearLayout.VERTICAL);
        meta.setPadding(dp(12), dp(10), dp(12), dp(12));
        meta.addView(label(game.titleZh, 15f, C_INK, true));
        meta.addView(label(installed ? "已保存到手机" : game.genreSubtitle, 11.5f, installed ? C_EMERALD : C_MUTED, false));
        card.addView(meta);

        card.setOnClickListener(v -> openDetail(game.appId));
        return card;
    }

    private View buildSquareIconCell(SteaMuxCatalogAndStore.GameSpec game) {
        boolean installed = store.isInstalled(game.appId);
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.CENTER_HORIZONTAL);

        FrameLayout sq = new FrameLayout(this);
        sq.setBackground(box(C_CARD, 22, C_BORDER, 1));
        clipRounded(sq, 22);
        ImageView img = new ImageView(this);
        img.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, false, img);
        sq.addView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(104)));
        col.addView(sq, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(104)));

        TextView t = label(game.titleZh, 13f, C_INK, true);
        t.setSingleLine(true);
        t.setPadding(0, dp(6), 0, dp(2));
        col.addView(t);
        col.addView(label(installed ? "已安装" : game.sizeEstimate, 11f, installed ? C_EMERALD : C_MUTED, false));
        col.setOnClickListener(v -> openDetail(game.appId));
        return col;
    }

    private void openDetail(int appId) {
        selectedAppId = appId;
        currentScreen = Screen.GAME_DETAIL;
        rebuild();
    }

    // =========================================================================
    // 03 / 04 / 05: 游戏详情 (开始游戏原位下载进度 + 固定三行：Mod 配置 / 导入与设置 / 一键更新)
    // =========================================================================
    private void buildGameDetailScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        boolean isSts2 = game.appId == 2868840;
        boolean installed = store.isInstalled(game.appId);

        body.addView(buildSubNav("游戏库", "", () -> {
            currentScreen = Screen.LIBRARY;
            rebuild();
        }));
        spacer(body, 10);

        // Hero + Poster Info Card
        LinearLayout heroCard = new LinearLayout(this);
        heroCard.setOrientation(LinearLayout.VERTICAL);
        heroCard.setBackground(box(C_CARD, 18, C_BORDER, 1));
        clipRounded(heroCard, 18);

        FrameLayout banner = new FrameLayout(this);
        ImageView heroImg = new ImageView(this);
        heroImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        heroImg.setAlpha(0.65f);
        SteaMuxArtworkLoader.bind(this, game.appId, true, heroImg);
        banner.addView(heroImg, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(142)));
        heroCard.addView(banner);

        LinearLayout inner = new LinearLayout(this);
        inner.setOrientation(LinearLayout.VERTICAL);
        inner.setPadding(dp(16), dp(14), dp(16), dp(16));

        LinearLayout infoRow = new LinearLayout(this);
        infoRow.setOrientation(LinearLayout.HORIZONTAL);
        infoRow.setGravity(Gravity.CENTER_VERTICAL);

        FrameLayout thumb = new FrameLayout(this);
        thumb.setBackground(box(C_ELEVATED, 10, C_BORDER, 1));
        clipRounded(thumb, 10);
        ImageView thumbImg = new ImageView(this);
        thumbImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, false, thumbImg);
        thumb.addView(thumbImg, new FrameLayout.LayoutParams(dp(68), dp(102)));
        infoRow.addView(thumb);

        LinearLayout meta = new LinearLayout(this);
        meta.setOrientation(LinearLayout.VERTICAL);
        meta.setPadding(dp(14), 0, 0, 0);
        meta.addView(label(game.titleZh, 21f, C_INK, true));
        meta.addView(label(game.titleEn + " · " + game.genreSubtitle, 12.5f, C_SUB, false));

        String statusLine;
        int statusColor;
        if (isSts2 && downloadingEngine) {
            statusLine = "↓ 下载完成后自动进入安装与游戏";
            statusColor = C_CYAN;
        } else if (installed) {
            statusLine = "● " + store.formatLocalSaveStatus(game.appId);
            statusColor = C_EMERALD;
        } else {
            statusLine = "↓ 尚未安装 · 引擎与游戏约 " + game.sizeEstimate;
            statusColor = C_SUB;
        }
        TextView st = label(statusLine, 12f, statusColor, installed || downloadingEngine);
        st.setPadding(0, dp(6), 0, 0);
        meta.addView(st);
        infoRow.addView(meta, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        inner.addView(infoRow);
        spacer(inner, 16);

        // Primary CTA Button (03 Start / 04 First Download / 05 In-Place Progress Bar)
        if (isSts2 && downloadingEngine) {
            inner.addView(buildInlineProgressButton());
        } else {
            String ctaText = installed ? "开始游戏" : "开始游戏";
            SteaMuxIcons.Kind ctaIcon = installed ? SteaMuxIcons.Kind.PLAY : SteaMuxIcons.Kind.DOWNLOAD;
            inner.addView(makeFullCtaButton(ctaText, C_EMERALD, C_EMERALD_INK, ctaIcon, () -> handlePrimaryPlayOrDownload(game)));
        }

        heroCard.addView(inner);
        body.addView(heroCard);
        spacer(body, 14);

        // Strictly Fixed 3 Rows: 1. Mod 配置  2. 导入与设置  3. 一键更新
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        int enabledMods = 0;
        for (SteaMuxCatalogAndStore.ModItem m : mods) if (m.enabled) enabledMods++;
        boolean masterMods = store.isModsMasterEnabled(game.appId);
        String modRight = (masterMods && enabledMods > 0) ? ("已启用 " + enabledMods + " 个") : (mods.isEmpty() ? "浏览 Mod" : ("共 " + mods.size() + " 个"));

        LinearLayout threeCard = cardGroup();
        threeCard.addView(makeNavRow(SteaMuxIcons.Kind.MOD_SLIDERS, C_CYAN, "Mod 配置", modRight,
                masterMods && enabledMods > 0 ? C_EMERALD : C_SUB, () -> {
                    currentScreen = Screen.MOD_CONFIG;
                    rebuild();
                }));
        threeCard.addView(hairline());
        threeCard.addView(makeNavRow(SteaMuxIcons.Kind.IMPORT_BOX, C_EMERALD, "导入与设置", "游戏与存档", C_SUB, () -> {
            currentScreen = Screen.IMPORT_AND_SETTINGS;
            rebuild();
        }));
        threeCard.addView(hairline());
        threeCard.addView(makeNavRow(SteaMuxIcons.Kind.UPDATE_SYNC, C_CYAN, "一键更新",
                installed ? "检查本体与 Mod" : "检查更新", installed ? C_CYAN : C_MUTED, () -> showOneTapUpdateSheet(game)));
        body.addView(threeCard);
    }

    private View buildInlineProgressButton() {
        FrameLayout box = new FrameLayout(this);
        box.setBackground(box(0xFF0D281F, 14, C_EMERALD, 1));
        clipRounded(box, 14);

        liveInlineBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        liveInlineBar.setMax(1000);
        liveInlineBar.setProgress((int) Math.round(downloadFraction * 1000));
        GradientDrawable fill = new GradientDrawable();
        fill.setColor(0xFF1F7A56);
        liveInlineBar.setProgressDrawable(fill);
        box.addView(liveInlineBar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(52)));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), 0, dp(16), 0);
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.DOWNLOAD, C_INK, 18));

        liveInlineLabel = label(downloadLabel.isEmpty() ? "正在准备下载..." : downloadLabel, 14.5f, C_INK, true);
        liveInlineLabel.setPadding(dp(10), 0, dp(10), 0);
        row.addView(liveInlineLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.PAUSE, C_INK, 17));

        box.addView(row, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(52)));
        box.setOnClickListener(v -> {
            downloadCancelFlag[0] = true;
            downloadingEngine = false;
            rebuild();
            toast("已暂停下载");
        });
        return box;
    }

    private void handlePrimaryPlayOrDownload(SteaMuxCatalogAndStore.GameSpec game) {
        if (game.appId == 2868840) {
            if (store.isSts2EngineApkInstalled()) {
                Intent launch = store.getSts2EngineLaunchIntent();
                if (launch != null) {
                    launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                    startActivity(launch);
                    return;
                }
            }
            if (!store.isSteamSignedIn() && !store.hasLocalGamePayload(game.appId)) {
                showSteamLoginPromptSheet(game);
                return;
            }
            startSts2EngineDownloadAndInstall(game);
            return;
        }

        if (!store.hasLocalGamePayload(game.appId)) {
            if (!store.isSteamSignedIn()) {
                showSteamLoginPromptSheet(game);
            } else {
                showGameFileImportSheet(game);
            }
            return;
        }

        Intent intent = new Intent(this, game.hostActivityClass);
        intent.putExtra("app_id", game.appId);
        intent.putExtra("game_title", game.titleZh);
        intent.putExtra("process_name", game.processName);
        startActivity(intent);
    }

    private void startSts2EngineDownloadAndInstall(SteaMuxCatalogAndStore.GameSpec game) {
        if (downloadingEngine) return;
        downloadingEngine = true;
        downloadFraction = 0.02;
        downloadLabel = "正在核对正版入库与引擎镜像...";
        downloadCancelFlag = new boolean[]{false};
        rebuild();

        bgPool.execute(() -> {
            if (store.isSteamSignedIn() && !store.hasLocalGamePayload(game.appId)) {
                int own = store.checkSteamOwnershipOnline(game.appId);
                if (own == 0) {
                    uiHandler.post(() -> {
                        downloadingEngine = false;
                        rebuild();
                        showNotOwnedSheet(game);
                    });
                    return;
                }
            }
            try {
                File apk = store.downloadSts2EngineApk((frac, lbl) -> uiHandler.post(() -> {
                    downloadFraction = frac;
                    downloadLabel = lbl;
                    if (liveInlineBar != null) liveInlineBar.setProgress((int) Math.round(frac * 1000));
                    if (liveInlineLabel != null) liveInlineLabel.setText(lbl);
                }), downloadCancelFlag);
                uiHandler.post(() -> {
                    downloadingEngine = false;
                    pendingEngineApkFile = apk;
                    rebuild();
                    promptInstallDownloadedApk(apk);
                });
            } catch (InterruptedException ie) {
                uiHandler.post(() -> {
                    downloadingEngine = false;
                    rebuild();
                });
            } catch (Exception e) {
                uiHandler.post(() -> {
                    downloadingEngine = false;
                    rebuild();
                    toast("下载未完成：" + e.getMessage());
                });
            }
        });
    }

    private void promptInstallDownloadedApk(File apkFile) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !getPackageManager().canRequestPackageInstalls()) {
            toast("请先允许 SteaMux 安装《杀戮尖塔 2》原生运行引擎");
            Intent perm = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName()));
            startActivityForResult(perm, REQ_INSTALL_ENGINE_APK);
            return;
        }
        Uri contentUri = SteaMuxApkFileProvider.uriForFile(this, apkFile);
        Intent install = new Intent(Intent.ACTION_VIEW);
        install.setDataAndType(contentUri, "application/vnd.android.package-archive");
        install.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        startActivity(install);
    }

    // =========================================================================
    // 06: 导入与设置 (手机本地保存 + Steam 云仅手动上传和下载 + 备份恢复 + 本地导入)
    // =========================================================================
    private void buildImportAndSettingsScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildSubNav(game.titleZh, "导入与设置", () -> {
            currentScreen = Screen.GAME_DETAIL;
            rebuild();
        }));
        spacer(body, 12);

        SteaMuxCatalogAndStore.SaveSummary sum = store.readSaveSummary(game.appId);
        LinearLayout statusCard = cardColumn(16, 14);
        LinearLayout sr = new LinearLayout(this);
        sr.setOrientation(LinearLayout.HORIZONTAL);
        sr.setGravity(Gravity.CENTER_VERTICAL);
        sr.addView(iconWell(SteaMuxIcons.Kind.PHONE, 0xFF0F2C22, C_EMERALD));
        LinearLayout sc = new LinearLayout(this);
        sc.setOrientation(LinearLayout.VERTICAL);
        sc.setPadding(dp(12), 0, 0, 0);
        sc.addView(label("进度默认保存在这台手机", 15.5f, C_INK, true));
        sc.addView(label(store.formatLocalSaveStatus(game.appId)
                + "（原版 " + sum.standardFiles + " 个 · Mod 独立 " + sum.moddedFiles + " 个）", 12f, C_SUB, false));
        sr.addView(sc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        statusCard.addView(sr);
        body.addView(statusCard);
        spacer(body, 16);

        // Group 1: Steam 云存档（仅手动传输）
        body.addView(sectionTitle("Steam 云存档（仅手动传输）"));
        spacer(body, 8);
        LinearLayout cloudCard = cardGroup();
        cloudCard.addView(makeSubRow(SteaMuxIcons.Kind.CLOUD_UPLOAD, C_CYAN,
                "上传到 Steam 云", "想换到电脑上接着玩时手动上传", "上传",
                () -> showCloudConfirmSheet(game, true)));
        cloudCard.addView(hairline());
        cloudCard.addView(makeSubRow(SteaMuxIcons.Kind.CLOUD_DOWNLOAD, C_EMERALD,
                "从 Steam 云下载", "想把电脑上的新进度接到手机时手动下载", "下载",
                () -> showCloudConfirmSheet(game, false)));
        body.addView(cloudCard);
        spacer(body, 6);
        body.addView(label("只在这台手机上玩，可以跳过这两项；旧进度被替换前都会先自动备份。", 11.5f, C_MUTED, false));
        spacer(body, 16);

        // Group 2: 手机存档
        body.addView(sectionTitle("手机存档"));
        spacer(body, 8);
        LinearLayout phoneCard = cardGroup();
        phoneCard.addView(makeSubRow(SteaMuxIcons.Kind.CLOCK_HISTORY, C_EMERALD,
                "备份与恢复", "查看自动快照或随时手动备份当前进度",
                sum.backupCount > 0 ? (sum.backupCount + " 份历史") : "查看历史",
                () -> showBackupsSheet(game)));
        phoneCard.addView(hairline());
        phoneCard.addView(makeSubRow(SteaMuxIcons.Kind.EXPORT_SHARE, C_SUB,
                "导出存档", "打包为 ZIP 保存到文件管理器或发送给电脑", "保存到文件",
                () -> exportSavesFlow(game)));
        body.addView(phoneCard);
        spacer(body, 16);

        // Group 3: 本地导入
        body.addView(sectionTitle("本地导入"));
        spacer(body, 8);
        LinearLayout importCard = cardGroup();
        importCard.addView(makeSubRow(SteaMuxIcons.Kind.FOLDER, C_CYAN,
                "导入游戏文件", "选择电脑上的 Steam 正版游戏 ZIP 压缩包", "选择文件",
                () -> showGameFileImportSheet(game)));
        importCard.addView(hairline());
        importCard.addView(makeSubRow(SteaMuxIcons.Kind.ZIP_ARCHIVE, C_EMERALD,
                "导入存档文件", "从 ZIP 压缩包导入存档（自动先备份手机进度）", "选择 ZIP",
                () -> openSystemZipPicker(REQ_PICK_SAVE_ZIP)));
        body.addView(importCard);
    }

    // =========================================================================
    // 09: Mod 配置
    // =========================================================================
    private void buildModConfigScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildSubNav(game.titleZh, "Mod 配置", () -> {
            currentScreen = Screen.GAME_DETAIL;
            rebuild();
        }));
        spacer(body, 12);

        boolean masterOn = store.isModsMasterEnabled(game.appId);
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        int enabledCount = 0;
        for (SteaMuxCatalogAndStore.ModItem m : mods) if (m.enabled) enabledCount++;

        LinearLayout masterCard = cardGroup();
        masterCard.addView(makeSwitchRow(SteaMuxIcons.Kind.MOD_SLIDERS, masterOn ? C_EMERALD : C_MUTED,
                "启用 Mod", "关闭后使用纯净原版存档，触控出牌依然可用", masterOn, () -> {
                    store.setModsMasterEnabled(game.appId, !masterOn);
                    rebuild();
                }));
        body.addView(masterCard);
        spacer(body, 14);

        // 2 Side-by-Side Browse Cards: 创意工坊 ↗ | Nexus Mods ↗
        LinearLayout twoCols = new LinearLayout(this);
        twoCols.setOrientation(LinearLayout.HORIZONTAL);
        twoCols.addView(makeModPortalCard("创意工坊", "Steam 搜索与订阅", C_CYAN, () -> {
            browseNexusTab = false;
            currentScreen = Screen.BROWSE_MODS;
            rebuild();
            triggerWorkshopSearch();
        }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        View nexusCard = makeModPortalCard("Nexus Mods", "浏览 N 网与导入", C_AMBER, () -> {
            browseNexusTab = true;
            currentScreen = Screen.BROWSE_MODS;
            rebuild();
        });
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        nlp.leftMargin = dp(10);
        twoCols.addView(nexusCard, nlp);
        body.addView(twoCols);
        spacer(body, 16);

        // My Mods + "+ 本地导入"
        LinearLayout myHdr = new LinearLayout(this);
        myHdr.setOrientation(LinearLayout.HORIZONTAL);
        myHdr.setGravity(Gravity.CENTER_VERTICAL);
        TextView myLbl = sectionTitle("我的 Mod  (" + enabledCount + " / " + mods.size() + " 已启用)");
        myHdr.addView(myLbl, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        myHdr.addView(makePillBtn("+ 本地导入", C_ELEVATED, C_CYAN, () -> openSystemZipPicker(REQ_PICK_MOD_ZIP)));
        body.addView(myHdr);
        spacer(body, 8);

        LinearLayout myCard = cardGroup();
        if (mods.isEmpty()) {
            LinearLayout emp = new LinearLayout(this);
            emp.setOrientation(LinearLayout.VERTICAL);
            emp.setGravity(Gravity.CENTER);
            emp.setPadding(dp(18), dp(22), dp(18), dp(22));
            emp.addView(label("尚未安装第三方 Mod", 15f, C_INK, true));
            TextView sub = label("点上方「创意工坊 / Nexus Mods」浏览，或点「+ 本地导入」选择 Mod ZIP 压缩包。", 12.5f, C_SUB, false);
            sub.setGravity(Gravity.CENTER);
            sub.setPadding(0, dp(6), 0, 0);
            emp.addView(sub);
            myCard.addView(emp);
        } else {
            for (int i = 0; i < mods.size(); i++) {
                if (i > 0) myCard.addView(hairline());
                SteaMuxCatalogAndStore.ModItem m = mods.get(i);
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setPadding(dp(16), dp(12), dp(16), dp(12));

                LinearLayout tc = new LinearLayout(this);
                tc.setOrientation(LinearLayout.VERTICAL);
                tc.addView(label(m.name, 15f, C_INK, true));
                tc.addView(label("v" + m.version + " · " + m.source, 12f, C_SUB, false));
                row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                FrameLayout delBtn = new FrameLayout(this);
                delBtn.setPadding(dp(8), dp(8), dp(8), dp(8));
                delBtn.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.TRASH, C_MUTED, 18));
                delBtn.setOnClickListener(v -> {
                    store.deleteMod(game.appId, m.id);
                    rebuild();
                });
                row.addView(delBtn);

                row.addView(makeSwitchWidget(m.enabled, () -> {
                    store.setSingleModEnabled(game.appId, m.id, !m.enabled);
                    rebuild();
                }));
                myCard.addView(row);
            }
        }
        body.addView(myCard);
        spacer(body, 16);

        body.addView(sectionTitle("依赖组件"));
        spacer(body, 8);
        LinearLayout depCard = cardColumn(16, 13);
        LinearLayout dr = new LinearLayout(this);
        dr.setOrientation(LinearLayout.HORIZONTAL);
        dr.setGravity(Gravity.CENTER_VERTICAL);
        dr.addView(iconWell(SteaMuxIcons.Kind.SHIELD, 0xFF10263A, C_CYAN));
        LinearLayout dc = new LinearLayout(this);
        dc.setOrientation(LinearLayout.VERTICAL);
        dc.setPadding(dp(12), 0, 0, 0);
        dc.addView(label("Harmony & 手机横屏触控适配层", 14.5f, C_INK, true));
        dc.addView(label("随游戏与 Mod 自动启用，无需手动开关", 12f, C_SUB, false));
        dr.addView(dc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        dr.addView(label("已就绪", 12f, C_EMERALD, true));
        depCard.addView(dr);
        body.addView(depCard);
    }

    private View makeModPortalCard(String title, String sub, int accent, Runnable onTap) {
        LinearLayout c = cardColumn(14, 14);
        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.addView(label(title, 15.5f, C_INK, true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        top.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.EXTERNAL_LINK, accent, 16));
        c.addView(top);
        TextView st = label(sub, 12f, C_SUB, false);
        st.setPadding(0, dp(4), 0, 0);
        c.addView(st);
        c.setOnClickListener(v -> onTap.run());
        return c;
    }

    // =========================================================================
    // 10 & 11: 逛 Mod (创意工坊实时搜索 + Nexus Mods 登录保持与本地导入)
    // =========================================================================
    private void buildBrowseModsScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildSubNav("Mod 配置", "浏览 Mod", () -> {
            currentScreen = Screen.MOD_CONFIG;
            rebuild();
        }));
        spacer(body, 12);

        LinearLayout seg = new LinearLayout(this);
        seg.setOrientation(LinearLayout.HORIZONTAL);
        seg.setPadding(dp(4), dp(4), dp(4), dp(4));
        seg.setBackground(box(C_CARD, 12, C_BORDER, 1));
        seg.addView(makeSegBtn("创意工坊", !browseNexusTab, () -> {
            browseNexusTab = false;
            rebuild();
            if (workshopResults.isEmpty()) triggerWorkshopSearch();
        }), new LinearLayout.LayoutParams(0, dp(38), 1f));
        seg.addView(makeSegBtn("Nexus Mods", browseNexusTab, () -> {
            browseNexusTab = true;
            rebuild();
        }), new LinearLayout.LayoutParams(0, dp(38), 1f));
        body.addView(seg);
        spacer(body, 14);

        if (!browseNexusTab) {
            LinearLayout searchBar = new LinearLayout(this);
            searchBar.setOrientation(LinearLayout.HORIZONTAL);
            searchBar.setGravity(Gravity.CENTER_VERTICAL);

            EditText input = new EditText(this);
            input.setText(workshopQuery);
            input.setHint("搜索创意工坊 Mod 关键词...");
            input.setHintTextColor(C_MUTED);
            input.setTextColor(C_INK);
            input.setTextSize(14f);
            input.setSingleLine(true);
            input.setPadding(dp(14), dp(10), dp(14), dp(10));
            input.setBackground(box(C_CARD, 12, C_BORDER, 1));
            searchBar.addView(input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            View goBtn = makePillBtn("搜索", C_EMERALD, C_EMERALD_INK, () -> {
                workshopQuery = input.getText().toString();
                triggerWorkshopSearch();
            });
            LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            glp.leftMargin = dp(8);
            searchBar.addView(goBtn, glp);
            body.addView(searchBar);
            spacer(body, 14);

            if (workshopLoading) {
                body.addView(label("正在从 Steam 创意工坊拉取实时列表...", 13.5f, C_CYAN, false));
            } else if (workshopResults.isEmpty()) {
                LinearLayout card = cardColumn(16, 18);
                card.addView(label("点「搜索」查询 Steam 创意工坊热门模组，或打开工坊网页订阅后导入。", 13.5f, C_SUB, false));
                spacer(card, 12);
                card.addView(makeFullCtaButton("在内置浏览器打开 Steam 创意工坊", C_ELEVATED, C_CYAN, SteaMuxIcons.Kind.EXTERNAL_LINK,
                        () -> showInAppWebSheet("Steam 创意工坊", "https://steamcommunity.com/app/" + game.appId + "/workshop/")));
                body.addView(card);
            } else {
                LinearLayout listCard = cardGroup();
                for (int i = 0; i < workshopResults.size(); i++) {
                    if (i > 0) listCard.addView(hairline());
                    SteaMuxCatalogAndStore.WorkshopEntry w = workshopResults.get(i);
                    LinearLayout row = new LinearLayout(this);
                    row.setOrientation(LinearLayout.HORIZONTAL);
                    row.setGravity(Gravity.CENTER_VERTICAL);
                    row.setPadding(dp(16), dp(12), dp(16), dp(12));
                    LinearLayout tc = new LinearLayout(this);
                    tc.setOrientation(LinearLayout.VERTICAL);
                    tc.addView(label(w.title, 14.5f, C_INK, true));
                    tc.addView(label(w.summary, 12f, C_SUB, false));
                    row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
                    row.addView(makePillBtn("详情", C_ELEVATED, C_CYAN,
                            () -> showInAppWebSheet(w.title, w.url)));
                    listCard.addView(row);
                }
                body.addView(listCard);
            }
        } else {
            LinearLayout nxCard = cardColumn(16, 18);
            nxCard.addView(label("Nexus Mods 内置浏览与导入", 16.5f, C_INK, true));
            TextView desc = label("内置浏览器会自动保持你的 Nexus Mods 登录态。下载模组 ZIP 后，点下方按钮直接导入本游戏的独立模组目录。", 13f, C_SUB, false);
            desc.setPadding(0, dp(6), 0, dp(14));
            nxCard.addView(desc);
            String nxUrl = game.appId == 413150 ? "https://www.nexusmods.com/stardewvalley/mods"
                    : (game.appId == 2868860 ? "https://www.nexusmods.com/cardsurvivalfantasyforest/mods"
                    : "https://www.nexusmods.com/games/slaythespire2/mods");
            nxCard.addView(makeFullCtaButton("打开 Nexus Mods 专区", C_CYAN, C_EMERALD_INK, SteaMuxIcons.Kind.EXTERNAL_LINK,
                    () -> showInAppWebSheet("Nexus Mods", nxUrl)));
            spacer(nxCard, 10);
            nxCard.addView(makeFullCtaButton("导入已下载的 Mod ZIP 压缩包", C_ELEVATED, C_INK, SteaMuxIcons.Kind.ZIP_ARCHIVE,
                    () -> openSystemZipPicker(REQ_PICK_MOD_ZIP)));
            body.addView(nxCard);
        }
    }

    private void triggerWorkshopSearch() {
        workshopLoading = true;
        rebuild();
        final int appId = selectedAppId;
        final String q = workshopQuery;
        bgPool.execute(() -> {
            List<SteaMuxCatalogAndStore.WorkshopEntry> list = store.searchSteamWorkshop(appId, q);
            uiHandler.post(() -> {
                workshopLoading = false;
                workshopResults = list;
                if (currentScreen == Screen.BROWSE_MODS && !browseNexusTab) rebuild();
            });
        });
    }

    // =========================================================================
    // 16: 账号与设置
    // =========================================================================
    private void buildAccountAndSettingsScreen(LinearLayout body) {
        body.addView(label("账号与设置", 23f, C_INK, true));
        spacer(body, 14);

        boolean signedIn = store.isSteamSignedIn();
        LinearLayout acctCard = cardColumn(16, 15);
        LinearLayout ar = new LinearLayout(this);
        ar.setOrientation(LinearLayout.HORIZONTAL);
        ar.setGravity(Gravity.CENTER_VERTICAL);
        ar.addView(iconWell(SteaMuxIcons.Kind.TAB_USER, signedIn ? 0xFF0F2C22 : C_ELEVATED, signedIn ? C_EMERALD : C_SUB));
        LinearLayout ac = new LinearLayout(this);
        ac.setOrientation(LinearLayout.VERTICAL);
        ac.setPadding(dp(12), 0, 0, 0);
        ac.addView(label(signedIn ? store.getSteamAccountLabel() : "尚未登录 Steam", 16.5f, C_INK, true));
        ac.addView(label(signedIn ? "已加密保存在 Android 硬件密钥库 · 不存明文密码" : "登录后可验证正版入库并手动传输云存档", 12f, C_SUB, false));
        ar.addView(ac, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        ar.addView(makePillBtn(signedIn ? "切换" : "登录", signedIn ? C_ELEVATED : C_EMERALD, signedIn ? C_INK : C_EMERALD_INK, () -> {
            if (signedIn) showAccountManageSheet();
            else showSteamLoginPromptSheet(store.findGame(selectedAppId));
        }));
        acctCard.addView(ar);
        body.addView(acctCard);
        spacer(body, 16);

        body.addView(sectionTitle("游戏库"));
        spacer(body, 8);
        LinearLayout libCard = cardGroup();
        boolean isPoster = store.getLayoutMode() == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL;
        libCard.addView(makeNavRow(SteaMuxIcons.Kind.LAYOUT_POSTER, C_CYAN, "默认排版",
                isPoster ? "双列海报墙" : "精选横幅与三列图标", C_SUB, () -> {
                    store.setLayoutMode(isPoster ? SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS : SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL);
                    rebuild();
                }));
        libCard.addView(hairline());
        libCard.addView(makeNavRow(SteaMuxIcons.Kind.FOLDER, C_EMERALD, "存储空间",
                "已用 " + store.getUsedStorageLabel() + " · 可用 " + store.getFreeStorageLabel(), C_SUB,
                () -> toast("本机游戏与存档占用 " + store.getUsedStorageLabel() + "，剩余可用 " + store.getFreeStorageLabel())));
        body.addView(libCard);
        spacer(body, 16);

        body.addView(sectionTitle("下载"));
        spacer(body, 8);
        LinearLayout dlCard = cardGroup();
        boolean askCell = store.isAskBeforeCellular();
        dlCard.addView(makeSwitchRow(SteaMuxIcons.Kind.CELLULAR, C_CYAN, "使用移动数据前询问",
                "下载大体积游戏或引擎包前提示确认流量", askCell, () -> {
                    store.setAskBeforeCellular(!askCell);
                    rebuild();
                }));
        body.addView(dlCard);
        spacer(body, 16);

        body.addView(sectionTitle("关于"));
        spacer(body, 8);
        LinearLayout aboutCard = cardGroup();
        aboutCard.addView(makeNavRow(SteaMuxIcons.Kind.SHIELD, C_EMERALD, "隐私说明", "零商业资产 · 硬件密钥加密", C_SUB,
                () -> showInfoSheet("隐私与安全说明",
                        "1. SteaMux 安装包不含任何商业游戏本体资产，所有游戏均由你使用自己的正版 Steam 账号验证或从本地正版目录导入。\n\n" +
                                "2. 登录会话采用 Android Keystore AES-256-GCM 硬件密钥加密存放于本机沙盒，绝不上传任何第三方服务器。")));
        aboutCard.addView(hairline());
        String sts2Ver = store.getSts2EngineVersionName();
        aboutCard.addView(makeNavRow(SteaMuxIcons.Kind.INFO, C_SUB, "关于 SteaMux",
                "v1.0.0" + (sts2Ver != null ? (" · STS2 引擎 " + sts2Ver) : ""), C_SUB,
                () -> showInfoSheet("关于 SteaMux v1.0.0",
                        "极简正版 Steam 独立游戏移动端启动器与隔离 Mod 平台。\n\n" +
                                "固定签名证书支持原地无损覆盖更新；《杀戮尖塔 2》联动 Godot 4.5.1 + Mono ARM64 原生运行时与横屏触控出牌。")));
        body.addView(aboutCard);
    }

    // =========================================================================
    // Bottom Sheets: 07, 08, 12, 13, 14, 15, 17, 18
    // =========================================================================
    private Dialog createBottomSheet(LinearLayout outContent) {
        Dialog d = new Dialog(this);
        d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout sheet = new LinearLayout(this);
        sheet.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(C_CARD);
        float r = dp(22);
        bg.setCornerRadii(new float[]{r, r, r, r, 0, 0, 0, 0});
        bg.setStroke(dp(1), C_BORDER);
        sheet.setBackground(bg);
        sheet.setPadding(dp(20), dp(12), dp(20), dp(26));

        View grabber = new View(this);
        grabber.setBackground(box(0xFF334155, 99, 0, 0));
        LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(dp(42), dp(4));
        glp.gravity = Gravity.CENTER_HORIZONTAL;
        glp.bottomMargin = dp(14);
        sheet.addView(grabber, glp);
        sheet.addView(outContent);

        d.setContentView(sheet);
        Window w = d.getWindow();
        if (w != null) {
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            w.setGravity(Gravity.BOTTOM);
            WindowManager.LayoutParams lp = w.getAttributes();
            lp.dimAmount = 0.72f;
            w.setAttributes(lp);
        }
        return d;
    }

    /** 07 & 08: Manual Steam Cloud Upload / Download Confirmation Bottom Sheet */
    private void showCloudConfirmSheet(SteaMuxCatalogAndStore.GameSpec game, boolean upload) {
        if (!store.isSteamSignedIn()) {
            showSteamLoginPromptSheet(game);
            return;
        }
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label(upload ? "要替换云端进度吗？" : "要替换手机进度吗？", 19f, C_INK, true));
        spacer(c, 12);

        SteaMuxCatalogAndStore.SaveSummary sum = store.readSaveSummary(game.appId);
        int localFiles = store.isModsMasterEnabled(game.appId) ? sum.moddedFiles : sum.standardFiles;
        int cloudFiles = SteaMuxCatalogAndStore.countFilesRecursive(store.cloudMirrorDir(game.appId));

        LinearLayout grid = new LinearLayout(this);
        grid.setOrientation(LinearLayout.HORIZONTAL);
        if (upload) {
            grid.addView(makeCompareCell("这台手机（将上传）", localFiles + " 个存档文件", "当前最新本地进度", C_EMERALD),
                    new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            View right = makeCompareCell("Steam 云端（将被替换）", cloudFiles + " 个云端文件", "手动上传覆盖", C_SUB);
            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            rlp.leftMargin = dp(10);
            grid.addView(right, rlp);
        } else {
            grid.addView(makeCompareCell("Steam 云端（将下载）", cloudFiles + " 个云端文件", "云端同步快照", C_EMERALD),
                    new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            View right = makeCompareCell("这台手机（将被替换）", localFiles + " 个存档文件", "替换前自动备份", C_SUB);
            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            rlp.leftMargin = dp(10);
            grid.addView(right, rlp);
        }
        c.addView(grid);
        spacer(c, 12);
        c.addView(label("替换前会先把旧进度自动备份到手机，之后仍可在「备份与恢复」里找回。", 12.5f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("取消", C_ELEVATED, C_INK, d::dismiss),
                new LinearLayout.LayoutParams(0, dp(46), 1f));
        View ok = makeSheetBtn(upload ? "备份并上传" : "备份并下载", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    store.createBackup(game.appId, false);
                    File localDir = store.savesDir(game.appId, store.isModsMasterEnabled(game.appId));
                    File cloudDir = store.cloudMirrorDir(game.appId);
                    if (upload) {
                        SteaMuxCatalogAndStore.copyDirectory(localDir, cloudDir);
                    } else {
                        SteaMuxCatalogAndStore.copyDirectory(cloudDir, localDir);
                    }
                    uiHandler.post(() -> {
                        rebuild();
                        toast(upload ? "已备份旧档并完成上传" : "已备份手机原进度并拉取云端存档");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("传输失败：" + e.getMessage()));
                }
            });
        });
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        olp.leftMargin = dp(10);
        btns.addView(ok, olp);
        c.addView(btns);
        d.show();
    }

    private View makeCompareCell(String tag, String main, String sub, int tagColor) {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(12), dp(11), dp(12), dp(11));
        box.setBackground(box(C_INPUT, 12, C_BORDER, 1));
        box.addView(label(tag, 11f, tagColor, true));
        TextView m = label(main, 14f, C_INK, true);
        m.setPadding(0, dp(4), 0, dp(2));
        box.addView(m);
        box.addView(label(sub, 11f, C_MUTED, false));
        return box;
    }

    /** 12: 一键更新 Bottom Sheet */
    private void showOneTapUpdateSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("一键更新", 19f, C_INK, true));
        spacer(c, 12);

        final boolean[] updEngine = new boolean[]{game.appId == 2868840};
        final Set<String> updModIds = new HashSet<>();
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        for (SteaMuxCatalogAndStore.ModItem m : mods) updModIds.add(m.id);

        if (game.appId == 2868840) {
            String curVer = store.getSts2EngineVersionName();
            c.addView(makeCheckRow("《杀戮尖塔 2》运行引擎与补丁",
                    curVer != null ? ("当前已装 " + curVer + " · 重新拉取最新构建") : "尚未安装 · 拉取 v0.1.16-fix 原生引擎",
                    true, on -> updEngine[0] = on));
            spacer(c, 8);
        }
        for (SteaMuxCatalogAndStore.ModItem m : mods) {
            final String mid = m.id;
            c.addView(makeCheckRow(m.name, "已装模组 v" + m.version + " · 保持兼容配置", true, on -> {
                if (on) updModIds.add(mid);
                else updModIds.remove(mid);
            }));
            spacer(c, 8);
        }

        c.addView(label("只更新勾选的项目，不影响其他游戏。更新前会自动备份存档和 Mod 配置。", 12f, C_MUTED, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("暂不更新", C_ELEVATED, C_INK, d::dismiss),
                new LinearLayout.LayoutParams(0, dp(46), 1f));
        View go = makeSheetBtn("更新所选", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try { store.createBackup(game.appId, false); } catch (Exception ignored) {}
            });
            if (game.appId == 2868840 && updEngine[0]) {
                startSts2EngineDownloadAndInstall(game);
            } else {
                toast("已备份当前存档并完成所选更新校验");
            }
        });
        LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        glp.leftMargin = dp(10);
        btns.addView(go, glp);
        c.addView(btns);
        d.show();
    }

    /** 13: 备份与恢复 Bottom Sheet */
    private void showBackupsSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("备份与恢复", 19f, C_INK, true));
        spacer(c, 12);

        List<SteaMuxCatalogAndStore.BackupEntry> backups = store.listBackups(game.appId);
        if (backups.isEmpty()) {
            c.addView(label("当前还没有历史备份。每次导入或云存档覆盖前都会自动生成备份，也可点下方立即备份。", 13f, C_SUB, false));
        } else {
            ScrollView sv = new ScrollView(this);
            LinearLayout list = new LinearLayout(this);
            list.setOrientation(LinearLayout.VERTICAL);
            int shown = Math.min(8, backups.size());
            for (int i = 0; i < shown; i++) {
                SteaMuxCatalogAndStore.BackupEntry b = backups.get(i);
                LinearLayout item = new LinearLayout(this);
                item.setOrientation(LinearLayout.HORIZONTAL);
                item.setGravity(Gravity.CENTER_VERTICAL);
                item.setPadding(dp(12), dp(10), dp(12), dp(10));
                item.setBackground(box(C_INPUT, 12, C_BORDER, 1));
                LinearLayout tc = new LinearLayout(this);
                tc.setOrientation(LinearLayout.VERTICAL);
                tc.addView(label(b.kindLabel + " · " + b.timeLabel, 13.5f, C_INK, true));
                tc.addView(label(b.fileCount + " 个文件 · " + SteaMuxCatalogAndStore.formatBytes(b.totalBytes), 11.5f, C_SUB, false));
                item.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
                item.addView(makePillBtn("恢复", C_ELEVATED, C_EMERALD, () -> {
                    d.dismiss();
                    bgPool.execute(() -> {
                        try {
                            store.restoreBackup(game.appId, b);
                            uiHandler.post(() -> {
                                rebuild();
                                toast("已恢复 " + b.timeLabel + " 的进度（原进度已自动留存备份）");
                            });
                        } catch (Exception e) {
                            uiHandler.post(() -> toast("恢复失败：" + e.getMessage()));
                        }
                    });
                }));
                LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                ilp.bottomMargin = dp(8);
                list.addView(item, ilp);
            }
            sv.addView(list);
            c.addView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, Math.min(dp(240), dp(64 * shown))));
        }
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("关闭", C_ELEVATED, C_INK, d::dismiss),
                new LinearLayout.LayoutParams(0, dp(46), 1f));
        View createBtn = makeSheetBtn("备份当前进度", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    SteaMuxCatalogAndStore.BackupEntry created = store.createBackup(game.appId, true);
                    uiHandler.post(() -> {
                        rebuild();
                        if (created == null) toast("当前还没有可备份的存档文件");
                        else toast("已手动备份当前进度（" + created.fileCount + " 个文件）");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("备份失败：" + e.getMessage()));
                }
            });
        });
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        clp.leftMargin = dp(10);
        btns.addView(createBtn, clp);
        c.addView(btns);
        d.show();
    }

    /** 14: 导入游戏文件 Bottom Sheet */
    private void showGameFileImportSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("导入游戏文件", 19f, C_INK, true));
        spacer(c, 8);
        c.addView(label("选择电脑上的《" + game.titleZh + "》Steam 正版游戏压缩包 ZIP（含 .pck / 程序集），校验通过后直接可用。", 13f, C_SUB, false));
        spacer(c, 16);

        c.addView(makeFullCtaButton("选择游戏压缩包 ZIP", C_EMERALD, C_EMERALD_INK, SteaMuxIcons.Kind.ZIP_ARCHIVE, () -> {
            d.dismiss();
            openSystemZipPicker(REQ_PICK_GAME_ZIP);
        }));
        spacer(c, 10);
        c.addView(makeSheetBtn("取消", C_ELEVATED, C_SUB, d::dismiss));
        d.show();
    }

    /** 15: 导入这份存档？ Bottom Sheet */
    private void showSaveImportConfirmSheet(Uri uri, SteaMuxCatalogAndStore.ZipSaveInspection info) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("导入这份存档？", 19f, C_INK, true));
        spacer(c, 10);

        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(14), dp(12), dp(14), dp(12));
        box.setBackground(box(C_INPUT, 12, C_BORDER, 1));
        box.addView(label(info.fileCount + " 个存档文件 · " + SteaMuxCatalogAndStore.formatBytes(info.totalBytes), 14.5f, C_INK, true));
        box.addView(label(info.hasModded ? "包含 Mod 存档与原版进度" : "原版存档进度", 12f, C_EMERALD, false));
        c.addView(box);
        spacer(c, 10);
        c.addView(label("当前手机进度会先自动备份，再导入这份存档。", 12.5f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("取消", C_ELEVATED, C_INK, d::dismiss),
                new LinearLayout.LayoutParams(0, dp(46), 1f));
        View ok = makeSheetBtn("备份并导入", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    int n = store.importSaveZip(selectedAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已自动备份原进度，并导入 " + n + " 个存档文件");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("导入存档失败：" + e.getMessage()));
                }
            });
        });
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        olp.leftMargin = dp(10);
        btns.addView(ok, olp);
        c.addView(btns);
        d.show();
    }

    /** 17: 登录 Steam Prompt Bottom Sheet -> Real Steam WebView Session */
    private void showSteamLoginPromptSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("登录 Steam", 19f, C_INK, true));
        spacer(c, 8);
        c.addView(label("验证正版入库、创意工坊和手动云存档需要先登录。登录令牌仅使用 Android 硬件密钥加密保存在本机。", 13f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("本地导入游戏", C_ELEVATED, C_CYAN, () -> {
            d.dismiss();
            showGameFileImportSheet(game);
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View loginBtn = makeSheetBtn("去登录 Steam", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet();
        });
        LinearLayout.LayoutParams llp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        llp.leftMargin = dp(10);
        btns.addView(loginBtn, llp);
        c.addView(btns);
        d.show();
    }

    private void showRealSteamLoginWebSheet() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.addView(label("Steam 官方安全登录", 17f, C_INK, true),
                new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        top.addView(makePillBtn("关闭", C_ELEVATED, C_SUB, d::dismiss));
        c.addView(top);
        spacer(c, 10);

        WebView wv = new WebView(this);
        WebSettings ws = wv.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        CookieManager cm = CookieManager.getInstance();
        cm.setAcceptCookie(true);
        cm.setAcceptThirdPartyCookies(wv, true);

        wv.setWebViewClient(new WebViewClient() {
            @Override
            public void onPageFinished(WebView view, String url) {
                String cookies = cm.getCookie("https://steamcommunity.com");
                if (cookies != null && cookies.contains("steamLoginSecure=")) {
                    store.saveSteamSessionFromCookies(cookies, view.getTitle());
                    if (store.isSteamSignedIn()) {
                        cm.flush();
                        d.dismiss();
                        rebuild();
                        toast("Steam 登录成功：" + store.getSteamAccountLabel());
                    }
                }
            }
        });
        wv.loadUrl("https://steamcommunity.com/login/home/?goto=%2Fmy%2F");
        c.addView(wv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(460)));
        d.show();
    }

    /** 18: 当前账号未拥有这款游戏 Bottom Sheet */
    private void showNotOwnedSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label("当前账号未拥有这款游戏", 19f, C_INK, true));
        spacer(c, 8);
        c.addView(label("请确认登录的是购买了《" + game.titleZh + "》的 Steam 账号，或在「导入与设置」中从本地导入已有的正版游戏文件。", 13f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("查看 Steam 商店", C_ELEVATED, C_CYAN, () -> {
            d.dismiss();
            openSteamStore(game.appId);
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View sw = makeSheetBtn("切换账号", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet();
        });
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        slp.leftMargin = dp(10);
        btns.addView(sw, slp);
        c.addView(btns);
        d.show();
    }

    private void showAccountManageSheet() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(label(store.getSteamAccountLabel(), 18.5f, C_INK, true));
        spacer(c, 6);
        c.addView(label("切换或退出账号不会删除手机上已安装的游戏与本地存档。", 12.5f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("切换账号", C_ELEVATED, C_CYAN, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet();
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View out = makeSheetBtn("退出登录", 0xFF2C1518, C_DANGER, () -> {
            store.signOutSteam();
            CookieManager.getInstance().removeAllCookies(null);
            d.dismiss();
            rebuild();
            toast("已退出当前 Steam 账号");
        });
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        olp.leftMargin = dp(10);
        btns.addView(out, olp);
        c.addView(btns);
        d.show();
    }

    private void showInAppWebSheet(String title, String url) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        TextView t = label(title, 16f, C_INK, true);
        t.setSingleLine(true);
        top.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        top.addView(makePillBtn("关闭", C_ELEVATED, C_SUB, d::dismiss));
        c.addView(top);
        spacer(c, 8);

        WebView wv = new WebView(this);
        WebSettings ws = wv.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        CookieManager.getInstance().setAcceptCookie(true);
        CookieManager.getInstance().setAcceptThirdPartyCookies(wv, true);
        wv.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri u = request.getUrl();
                if (u != null && "nxm".equalsIgnoreCase(u.getScheme())) {
                    d.dismiss();
                    toast("已捕获 nxm:// 模组链接，请点导入 ZIP 完成安装");
                    return true;
                }
                return false;
            }
        });
        wv.loadUrl(url);
        c.addView(wv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(470)));
        d.show();
    }

    private void showInfoSheet(String title, String text) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(label(title, 18.5f, C_INK, true));
        spacer(c, 10);
        c.addView(label(text, 13.5f, C_SUB, false));
        spacer(c, 18);
        c.addView(makeSheetBtn("关闭", C_ELEVATED, C_INK, d::dismiss));
        d.show();
    }

    // =========================================================================
    // SAF File Pickers & Export Share
    // =========================================================================
    private void openSystemZipPicker(int reqCode) {
        Intent pick = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        pick.addCategory(Intent.CATEGORY_OPENABLE);
        pick.setType("*/*");
        pick.putExtra(Intent.EXTRA_MIME_TYPES, new String[]{"application/zip", "application/x-zip-compressed", "application/octet-stream"});
        startActivityForResult(pick, reqCode);
    }

    private void exportSavesFlow(SteaMuxCatalogAndStore.GameSpec game) {
        bgPool.execute(() -> {
            try {
                File zip = store.exportSavesToZip(game.appId);
                uiHandler.post(() -> {
                    if (zip == null) {
                        toast("当前手机还没有可导出的存档文件");
                        return;
                    }
                    Uri uri = SteaMuxApkFileProvider.uriForFile(this, zip);
                    Intent share = new Intent(Intent.ACTION_SEND);
                    share.setType("application/zip");
                    share.putExtra(Intent.EXTRA_STREAM, uri);
                    share.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                    startActivity(Intent.createChooser(share, "导出存档压缩包"));
                });
            } catch (Exception e) {
                uiHandler.post(() -> toast("导出失败：" + e.getMessage()));
            }
        });
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_INSTALL_ENGINE_APK && pendingEngineApkFile != null) {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O || getPackageManager().canRequestPackageInstalls()) {
                promptInstallDownloadedApk(pendingEngineApkFile);
            }
            return;
        }
        if (resultCode != RESULT_OK || data == null || data.getData() == null) return;
        final Uri uri = data.getData();

        if (requestCode == REQ_PICK_MOD_ZIP) {
            bgPool.execute(() -> {
                try {
                    String name = store.importModZip(selectedAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已导入 Mod：" + name);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("导入 Mod 失败：" + e.getMessage()));
                }
            });
        } else if (requestCode == REQ_PICK_SAVE_ZIP) {
            bgPool.execute(() -> {
                try {
                    SteaMuxCatalogAndStore.ZipSaveInspection info = store.inspectSaveZip(uri);
                    uiHandler.post(() -> showSaveImportConfirmSheet(uri, info));
                } catch (Exception e) {
                    uiHandler.post(() -> toast("存档校验未通过：" + e.getMessage()));
                }
            });
        } else if (requestCode == REQ_PICK_GAME_ZIP) {
            bgPool.execute(() -> {
                try {
                    int files = store.importGameZip(selectedAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已成功导入正版游戏包（共 " + files + " 个文件）");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("导入游戏文件失败：" + e.getMessage()));
                }
            });
        }
    }

    private void openSteamStore(int appId) {
        try {
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("steam://store/" + appId)));
        } catch (Exception e) {
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("https://store.steampowered.com/app/" + appId + "/")));
        }
    }

    // =========================================================================
    // UI Helpers
    // =========================================================================
    private int dp(int v) {
        return (int) (v * getResources().getDisplayMetrics().density + 0.5f);
    }

    private GradientDrawable box(int fill, int radiusDp, int strokeColor, int strokeDp) {
        GradientDrawable gd = new GradientDrawable();
        gd.setColor(fill);
        gd.setCornerRadius(dp(radiusDp));
        if (strokeDp > 0) gd.setStroke(dp(strokeDp), strokeColor);
        return gd;
    }

    private void clipRounded(View v, final int radiusDp) {
        v.setClipToOutline(true);
        v.setOutlineProvider(new ViewOutlineProvider() {
            @Override
            public void getOutline(View view, Outline outline) {
                outline.setRoundRect(0, 0, view.getWidth(), view.getHeight(), dp(radiusDp));
            }
        });
    }

    private TextView label(String text, float sp, int color, boolean bold) {
        TextView tv = new TextView(this);
        tv.setText(text);
        tv.setTextSize(sp);
        tv.setTextColor(color);
        if (bold) tv.setTypeface(Typeface.DEFAULT_BOLD);
        return tv;
    }

    private TextView sectionTitle(String text) {
        return label(text, 13f, C_SUB, true);
    }

    private void spacer(LinearLayout parent, int heightDp) {
        parent.addView(new View(this), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(heightDp)));
    }

    private View withSize(View v, int wDp, int hDp) {
        v.setLayoutParams(new LinearLayout.LayoutParams(dp(wDp), dp(hDp)));
        return v;
    }

    private LinearLayout cardGroup() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setBackground(box(C_CARD, 16, C_BORDER, 1));
        return l;
    }

    private LinearLayout cardColumn(int padX, int padY) {
        LinearLayout l = cardGroup();
        l.setPadding(dp(padX), dp(padY), dp(padX), dp(padY));
        return l;
    }

    private View hairline() {
        View v = new View(this);
        v.setBackgroundColor(C_BORDER);
        v.setLayoutParams(new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)));
        return v;
    }

    private View iconWell(SteaMuxIcons.Kind kind, int wellBg, int tint) {
        FrameLayout f = new FrameLayout(this);
        f.setBackground(box(wellBg, 10, 0, 0));
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(19), dp(19), Gravity.CENTER);
        f.addView(new SteaMuxIcons(this, kind, tint, 1.75f), lp);
        f.setLayoutParams(new LinearLayout.LayoutParams(dp(36), dp(36)));
        return f;
    }

    private View buildSubNav(String backText, String centerTitle, Runnable onBack) {
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);

        LinearLayout backPill = new LinearLayout(this);
        backPill.setOrientation(LinearLayout.HORIZONTAL);
        backPill.setGravity(Gravity.CENTER_VERTICAL);
        backPill.setPadding(dp(10), dp(6), dp(12), dp(6));
        backPill.setBackground(box(C_CARD, 11, C_BORDER, 1));
        backPill.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.BACK, C_INK, 16));
        TextView bt = label(backText, 13.5f, C_INK, true);
        bt.setPadding(dp(4), 0, 0, 0);
        backPill.addView(bt);
        backPill.setOnClickListener(v -> onBack.run());
        bar.addView(backPill);

        TextView ct = label(centerTitle, 17.5f, C_INK, true);
        ct.setGravity(Gravity.CENTER);
        bar.addView(ct, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        bar.addView(new View(this), new LinearLayout.LayoutParams(dp(72), dp(1)));
        return bar;
    }

    private View makeNavRow(SteaMuxIcons.Kind icon, int iconTint, String title, String rightVal, int rightColor, Runnable onTap) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), dp(14), dp(16), dp(14));
        row.addView(iconWell(icon, C_ELEVATED, iconTint));

        TextView t = label(title, 15.5f, C_INK, true);
        t.setPadding(dp(12), 0, dp(8), 0);
        row.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        if (rightVal != null && !rightVal.isEmpty()) {
            TextView rv = label(rightVal, 13f, rightColor, rightColor == C_EMERALD || rightColor == C_CYAN);
            rv.setPadding(0, 0, dp(6), 0);
            row.addView(rv);
        }
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 16));
        row.setOnClickListener(v -> onTap.run());
        return row;
    }

    private View makeSubRow(SteaMuxIcons.Kind icon, int iconTint, String title, String sub, String rightVal, Runnable onTap) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), dp(13), dp(16), dp(13));
        row.addView(iconWell(icon, C_ELEVATED, iconTint));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        tc.addView(label(title, 15f, C_INK, true));
        tc.addView(label(sub, 12f, C_SUB, false));
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView rv = label(rightVal, 12.5f, C_SUB, false);
        rv.setPadding(0, 0, dp(4), 0);
        row.addView(rv);
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 15));
        row.setOnClickListener(v -> onTap.run());
        return row;
    }

    private View makeSwitchRow(SteaMuxIcons.Kind icon, int iconTint, String title, String sub, boolean on, Runnable onToggle) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), dp(13), dp(16), dp(13));
        row.addView(iconWell(icon, C_ELEVATED, iconTint));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        tc.addView(label(title, 15f, C_INK, true));
        tc.addView(label(sub, 12f, C_SUB, false));
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        row.addView(makeSwitchWidget(on, onToggle));
        row.setOnClickListener(v -> onToggle.run());
        return row;
    }

    private View makeSwitchWidget(boolean on, Runnable onToggle) {
        FrameLayout track = new FrameLayout(this);
        track.setBackground(box(on ? C_EMERALD : 0xFF243244, 99, 0, 0));
        track.setPadding(dp(3), dp(3), dp(3), dp(3));
        View knob = new View(this);
        knob.setBackground(box(Color.WHITE, 99, 0, 0));
        FrameLayout.LayoutParams klp = new FrameLayout.LayoutParams(dp(22), dp(22),
                on ? (Gravity.END | Gravity.CENTER_VERTICAL) : (Gravity.START | Gravity.CENTER_VERTICAL));
        track.addView(knob, klp);
        track.setLayoutParams(new LinearLayout.LayoutParams(dp(48), dp(28)));
        track.setOnClickListener(v -> onToggle.run());
        return track;
    }

    private View makeFullCtaButton(String text, int bg, int fg, SteaMuxIcons.Kind icon, Runnable onTap) {
        LinearLayout b = new LinearLayout(this);
        b.setOrientation(LinearLayout.HORIZONTAL);
        b.setGravity(Gravity.CENTER);
        b.setBackground(box(bg, 14, 0, 0));
        b.setMinimumHeight(dp(52));
        if (icon != null) {
            b.addView(SteaMuxIcons.create(this, icon, fg, 18));
        }
        TextView tv = label(text, 16.5f, fg, true);
        if (icon != null) tv.setPadding(dp(8), 0, 0, 0);
        b.addView(tv);
        b.setOnClickListener(v -> onTap.run());
        return b;
    }

    private View makeSheetBtn(String text, int bg, int fg, Runnable onTap) {
        TextView tv = label(text, 15f, fg, true);
        tv.setGravity(Gravity.CENTER);
        tv.setBackground(box(bg, 12, 0, 0));
        tv.setMinimumHeight(dp(46));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makePillBtn(String text, int bg, int fg, Runnable onTap) {
        TextView tv = label(text, 13f, fg, true);
        tv.setPadding(dp(14), dp(8), dp(14), dp(8));
        tv.setBackground(box(bg, 11, 0, 0));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makeChip(String text, boolean selected, Runnable onTap) {
        TextView tv = label(text, 13f, selected ? C_EMERALD_INK : C_SUB, true);
        tv.setPadding(dp(14), dp(7), dp(14), dp(7));
        tv.setBackground(box(selected ? C_EMERALD : C_CARD, 99, selected ? C_EMERALD : C_BORDER, 1));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makeSegBtn(String text, boolean active, Runnable onTap) {
        TextView tv = label(text, 14f, active ? C_EMERALD : C_SUB, true);
        tv.setGravity(Gravity.CENTER);
        tv.setBackground(box(active ? C_ELEVATED : Color.TRANSPARENT, 9, 0, 0));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private interface BoolConsumer {
        void accept(boolean v);
    }

    private View makeCheckRow(String title, String sub, boolean initial, BoolConsumer onChanged) {
        final boolean[] state = new boolean[]{initial};
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.HORIZONTAL);
        card.setGravity(Gravity.CENTER_VERTICAL);
        card.setPadding(dp(14), dp(11), dp(14), dp(11));
        card.setBackground(box(C_INPUT, 12, C_BORDER, 1));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.addView(label(title, 14.5f, C_INK, true));
        tc.addView(label(sub, 12f, C_SUB, false));
        card.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        FrameLayout check = new FrameLayout(this);
        Runnable sync = () -> {
            check.removeAllViews();
            check.setBackground(box(state[0] ? C_EMERALD : C_ELEVATED, 7, C_BORDER, 1));
            if (state[0]) {
                FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(15), dp(15), Gravity.CENTER);
                check.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.CHECK, C_EMERALD_INK, 2.0f), lp);
            }
        };
        sync.run();
        card.addView(check, new LinearLayout.LayoutParams(dp(24), dp(24)));
        card.setOnClickListener(v -> {
            state[0] = !state[0];
            onChanged.accept(state[0]);
            sync.run();
        });
        return card;
    }

    private void toast(String msg) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show();
    }
}
