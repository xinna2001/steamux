package com.xinna.steamux;

import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Outline;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewOutlineProvider;
import android.view.Window;
import android.view.WindowManager;
import android.webkit.CookieManager;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebStorage;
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
import java.lang.ref.WeakReference;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * SteaMux v1.0.1 Native Android UI (1:1 against approved design mockups 01..06):
 * - Zero haptics/vibration anywhere (setHapticFeedbackEnabled(false) across the entire View tree).
 * - Sculpted SteaMux 'S' launcher icon + ARMux-style inline translucent cyan update capsule
 *   ("发现 vX.Y.Z · 一键更新") backed by Ed25519 + SHA-256 SteaMuxSelfUpdater (CNB + jsDelivr + GitHub).
 * - Filter pills "已安装 X" | "全部 5" with dark-cyan #0E2439 fill + #38BDF8 border when selected.
 * - Clean 2:3 Steam posters with zero corner badge clutter & 3-column squircle grid switcher.
 * - Full-bleed top hero gradient on Game Detail, floating "< 游戏库" pill, overlapping 2:3 mini poster,
 *   in-place emerald download progress bar, and clean borderless-icon 3-row card.
 * - Stacked 2-row Cloud confirm sheet (07/08), green-checkbox scoped update sheet (12),
 *   and Account & Settings (16) with "SteaMux 版本更新" row.
 */
public final class MainActivity extends Activity {

    private static final int C_CANVAS = 0xFF070C13;
    private static final int C_CARD = 0xFF0D1520;
    private static final int C_ELEVATED = 0xFF142030;
    private static final int C_INPUT = 0xFF0A111A;
    private static final int C_BORDER = 0xFF1B293B;
    private static final int C_EMERALD = 0xFF23C48E;
    private static final int C_EMERALD_INK = 0xFF042016;
    private static final int C_CYAN = 0xFF38BDF8;
    private static final int C_CYAN_TEXT = 0xFF7DD3FC;
    private static final int C_CYAN_PILL_BG = 0xFF0E2439;
    private static final int C_AMBER = 0xFFF59E0B;
    private static final int C_INK = 0xFFF8FAFC;
    private static final int C_SUB = 0xFF94A3B8;
    private static final int C_MUTED = 0xFF64748B;
    private static final int C_DANGER = 0xFFFF453A;

    private static final int REQ_PICK_MOD_ZIP = 2001;
    private static final int REQ_PICK_SAVE_ZIP = 2002;
    private static final int REQ_PICK_GAME_ZIP = 2003;
    private static final int REQ_INSTALL_ENGINE_APK = 2004;
    private static final int REQ_PICK_BROTATO_DLC = 2005;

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
    private int selectedAppId = SteaMuxCatalogAndStore.APP_STS2;
    private int pendingPickAppId = SteaMuxCatalogAndStore.APP_STS2;
    private String pendingPickAccountKey = "local";
    private boolean browseNexusTab = false;
    private String workshopQuery = "";
    private List<SteaMuxCatalogAndStore.WorkshopEntry> workshopResults = new ArrayList<>();
    private boolean workshopLoading = false;

    // STS2 runtime download state
    private boolean downloadingEngine = false;
    private double downloadFraction = 0.0;
    private String downloadBytesLabel = "";
    private boolean[] downloadCancelFlag = new boolean[]{false};
    private File pendingEngineApkFile = null;

    // SteaMux ARMux-grade self-updater state
    private SteaMuxSelfUpdater.ReleaseInfo selfUpdateInfo = null;
    private boolean checkingSelfUpdate = false;
    private boolean downloadingSelfUpdate = false;
    private int selfUpdatePercent = 0;

    private FrameLayout pageHost;
    private LinearLayout bottomNav;
    private ProgressBar liveInlineBar;
    private TextView liveInlinePctText;
    private TextView liveInlineSubText;
    private static WeakReference<MainActivity> activeTourInstance = new WeakReference<>(null);

    static MainActivity getActiveInstanceForTour() {
        return activeTourInstance.get();
    }

    void refreshFromAdbTour() {
        if (!isFinishing() && !isDestroyed()) {
            rebuild();
        }
    }

    void openSaveImportPreviewFromAdbTour(int appId, Uri uri, SteaMuxCatalogAndStore.ZipSaveInspection info) {
        if (!isFinishing() && !isDestroyed()) {
            showSaveImportConfirmSheet(appId, store.currentAccountKey(), uri, info);
        }
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Window w = getWindow();
        if (w != null) {
            w.setStatusBarColor(C_CANVAS);
            w.setNavigationBarColor(C_CANVAS);
            if (w.getDecorView() != null) {
                w.getDecorView().setHapticFeedbackEnabled(false);
            }
        }
        store = new SteaMuxCatalogAndStore(this);
        if (savedInstanceState != null) {
            String savedScreen = savedInstanceState.getString("state_screen");
            if (savedScreen != null) {
                try {
                    currentScreen = Screen.valueOf(savedScreen);
                } catch (IllegalArgumentException ignored) {}
            }
            selectedAppId = savedInstanceState.getInt("state_selected_app_id", SteaMuxCatalogAndStore.APP_STS2);
            pendingPickAppId = savedInstanceState.getInt("state_pending_pick_app_id", selectedAppId);
            String savedAcct = savedInstanceState.getString("state_pending_pick_acct");
            pendingPickAccountKey = savedAcct != null ? savedAcct : store.currentAccountKey();
            browseNexusTab = savedInstanceState.getBoolean("state_browse_nexus", false);
            workshopQuery = savedInstanceState.getString("state_workshop_query", "");
        } else {
            pendingPickAccountKey = store.currentAccountKey();
        }
        buildShell();
        if (savedInstanceState == null) {
            handleDeepLink(getIntent());
        }
        triggerSilentSelfUpdateCheck(false);
    }

    @Override
    protected void onSaveInstanceState(Bundle outState) {
        super.onSaveInstanceState(outState);
        outState.putString("state_screen", currentScreen.name());
        outState.putInt("state_selected_app_id", selectedAppId);
        outState.putInt("state_pending_pick_app_id", pendingPickAppId);
        outState.putString("state_pending_pick_acct", pendingPickAccountKey);
        outState.putBoolean("state_browse_nexus", browseNexusTab);
        outState.putString("state_workshop_query", workshopQuery != null ? workshopQuery : "");
    }

    @Override
    protected void onResume() {
        super.onResume();
        activeTourInstance = new WeakReference<>(this);
        if (pendingEngineApkFile != null && store.isSts2EngineApkInstalled()) {
            pendingEngineApkFile = null;
            toast("《杀戮尖塔 2》Godot 4.5.1 运行时已安装就绪！");
        }
        SteaMuxSelfUpdater.resumePendingInstallIfPermitted(this);
        rebuild();
    }

    @Override
    protected void onPause() {
        if (activeTourInstance.get() == this) {
            activeTourInstance = new WeakReference<>(null);
        }
        super.onPause();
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
            toast("已接收 Nexus Mods 链接，可直接在下方导入已下载的 ZIP 模组");
        } else if ("steamux".equalsIgnoreCase(uri.getScheme()) && "import".equalsIgnoreCase(uri.getHost())) {
            String appParam = uri.getQueryParameter("app_id");
            if (appParam != null) {
                try { selectedAppId = Integer.parseInt(appParam); } catch (NumberFormatException ignored) {}
            }
            currentScreen = Screen.IMPORT_AND_SETTINGS;
            rebuild();
        }
    }

    private boolean isActiveNetworkCellular() {
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return false;
            Network active = cm.getActiveNetwork();
            if (active == null) return false;
            NetworkCapabilities caps = cm.getNetworkCapabilities(active);
            return caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)
                    && !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                    && !caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET);
        } catch (Throwable ignored) {
            return false;
        }
    }

    private void checkCellularGateThenRun(String itemLabel, Runnable onProceed) {
        if (!store.isAskBeforeCellular() || !isActiveNetworkCellular()) {
            onProceed.run();
            return;
        }
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("当前正在使用移动数据", d));
        spacer(c, 8);
        c.addView(label("你已开启「使用移动数据前询问」。确定使用手机流量继续下载" + itemLabel + "吗？", 13.5f, C_SUB, false));
        spacer(c, 16);
        c.addView(makeFullCtaButton("使用移动数据下载", C_EMERALD, C_EMERALD_INK, null, () -> {
            d.dismiss();
            onProceed.run();
        }));
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    private void triggerSilentSelfUpdateCheck(final boolean userInitiated) {
        if (checkingSelfUpdate) return;
        checkingSelfUpdate = true;
        if (userInitiated) rebuild();

        SteaMuxSelfUpdater.checkForUpdates(this, (info, error) -> {
            checkingSelfUpdate = false;
            if (info != null) {
                selfUpdateInfo = info;
                rebuild();
                if (userInitiated) {
                    showSelfUpdateSheet(info);
                }
            } else {
                rebuild();
                if (userInitiated) {
                    toast("版本检查未完成：" + (error != null ? error : "请检查网络连接"));
                }
            }
        });
    }

    private void buildShell() {
        LinearLayout root = new LinearLayout(this);
        root.setHapticFeedbackEnabled(false);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(C_CANVAS);

        pageHost = new FrameLayout(this);
        pageHost.setHapticFeedbackEnabled(false);
        root.addView(pageHost, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        bottomNav = new LinearLayout(this);
        bottomNav.setHapticFeedbackEnabled(false);
        bottomNav.setOrientation(LinearLayout.VERTICAL);
        bottomNav.setBackgroundColor(0xFF080D15);
        root.addView(bottomNav, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        setContentView(root);
        disableHapticsTree(root);
        rebuild();
    }

    private void rebuild() {
        liveInlineBar = null;
        liveInlinePctText = null;
        liveInlineSubText = null;
        pageHost.removeAllViews();

        boolean showTabs = currentScreen == Screen.LIBRARY || currentScreen == Screen.ACCOUNT_AND_SETTINGS;
        bottomNav.setVisibility(showTabs ? View.VISIBLE : View.GONE);
        if (showTabs) {
            buildBottomTabs();
        }

        ScrollView scroll = new ScrollView(this);
        scroll.setHapticFeedbackEnabled(false);
        scroll.setFillViewport(true);
        scroll.setVerticalScrollBarEnabled(false);

        if (currentScreen == Screen.GAME_DETAIL) {
            LinearLayout fullBleedBody = new LinearLayout(this);
            fullBleedBody.setOrientation(LinearLayout.VERTICAL);
            buildGameDetailScreen(fullBleedBody);
            scroll.addView(fullBleedBody);
        } else {
            LinearLayout body = new LinearLayout(this);
            body.setOrientation(LinearLayout.VERTICAL);
            if (currentScreen == Screen.LIBRARY) {
                body.setPadding(dp(18), dp(10), dp(18), dp(16));
            } else {
                body.setPadding(dp(18), dp(14), dp(18), dp(28));
            }
            switch (currentScreen) {
                case LIBRARY:
                    buildLibraryScreen(body);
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
                default:
                    break;
            }
            scroll.addView(body);
        }

        pageHost.addView(scroll);
        disableHapticsTree(pageHost);
        disableHapticsTree(bottomNav);
    }

    private void buildBottomTabs() {
        bottomNav.removeAllViews();
        View topBorder = new View(this);
        topBorder.setBackgroundColor(0xFF162232);
        bottomNav.addView(topBorder, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        boolean onShelf = currentScreen == Screen.LIBRARY;
        row.addView(makeBottomTab("游戏库", SteaMuxIcons.Kind.TAB_DIAMOND_GRID, onShelf, () -> {
            currentScreen = Screen.LIBRARY;
            rebuild();
        }), new LinearLayout.LayoutParams(0, dp(62), 1f));
        row.addView(makeBottomTab("账号与设置", SteaMuxIcons.Kind.TAB_USER, !onShelf, () -> {
            currentScreen = Screen.ACCOUNT_AND_SETTINGS;
            rebuild();
        }), new LinearLayout.LayoutParams(0, dp(62), 1f));
        bottomNav.addView(row);
    }

    private View makeBottomTab(String title, SteaMuxIcons.Kind icon, boolean active, Runnable onTap) {
        LinearLayout col = new LinearLayout(this);
        col.setHapticFeedbackEnabled(false);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.CENTER);
        int tint = active ? C_CYAN : C_SUB;
        LinearLayout.LayoutParams iconLp = new LinearLayout.LayoutParams(dp(20), dp(20));
        iconLp.gravity = Gravity.CENTER_HORIZONTAL;
        col.addView(SteaMuxIcons.create(this, icon, tint, 20), iconLp);
        TextView tv = label(title, 11f, tint, active);
        tv.setGravity(Gravity.CENTER);
        tv.setPadding(0, dp(3), 0, 0);
        LinearLayout.LayoutParams tvLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tvLp.gravity = Gravity.CENTER_HORIZONTAL;
        col.addView(tv, tvLp);
        col.setOnClickListener(v -> onTap.run());
        return col;
    }

    // =========================================================================
    // 01: 游戏库 (双列海报墙 / 精选横幅和三列图标 + 顶部内联版本更新胶囊)
    // =========================================================================
    private void buildLibraryScreen(LinearLayout body) {
        int layoutMode = store.getLayoutMode();
        boolean filterInstalled = store.isFilterInstalledOnly();

        // Top Bar: Sculpted S icon (R.mipmap.ic_launcher) + SteaMux + inline cyan update capsule + [双列 | 网格]
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);

        FrameLayout logoWrap = new FrameLayout(this);
        logoWrap.setBackground(box(0xFF0A1320, 9, 0xFF1B3048, 1));
        clipRounded(logoWrap, 9);
        ImageView launcherIcon = new ImageView(this);
        launcherIcon.setImageResource(R.mipmap.ic_launcher);
        launcherIcon.setScaleType(ImageView.ScaleType.FIT_XY);
        logoWrap.addView(launcherIcon, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        header.addView(logoWrap, new LinearLayout.LayoutParams(dp(30), dp(30)));

        TextView brand = label("SteaMux", 21.5f, C_INK, true);
        brand.setPadding(dp(10), 0, dp(8), 0);
        header.addView(brand);

        if (downloadingSelfUpdate) {
            View dlPill = makeHeaderUpdateCapsule("正在更新 " + selfUpdatePercent + "%", () -> {});
            header.addView(dlPill);
        } else if (selfUpdateInfo != null && selfUpdateInfo.hasUpdate) {
            View updPill = makeHeaderUpdateCapsule(
                    "发现 v" + selfUpdateInfo.latestVersion + " · 一键更新",
                    () -> showSelfUpdateSheet(selfUpdateInfo));
            header.addView(updPill);
        }

        header.addView(new View(this), new LinearLayout.LayoutParams(0, dp(1), 1f));
        header.addView(buildLayoutToggle(layoutMode));
        body.addView(header);
        spacer(body, 11);

        // Featured Hero Banner Card
        SteaMuxCatalogAndStore.GameSpec heroGame = store.getHeroFeaturedGame();
        body.addView(buildHeroCard(heroGame, layoutMode == SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS));
        spacer(body, 11);

        // Filter Pills: 已安装 X | 全部 5 (dark-cyan #0E2439 fill + #38BDF8 border when selected)
        LinearLayout chips = new LinearLayout(this);
        chips.setOrientation(LinearLayout.HORIZONTAL);

        chips.addView(makeChip("已安装 " + store.countInstalledGames(), filterInstalled, () -> {
            store.setFilterInstalledOnly(true);
            rebuild();
        }));

        View chipAll = makeChip("全部 " + store.getAllGames().size(), !filterInstalled, () -> {
            store.setFilterInstalledOnly(false);
            rebuild();
        });
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        clp.leftMargin = dp(10);
        chips.addView(chipAll, clp);
        body.addView(chips);
        spacer(body, 11);

        List<SteaMuxCatalogAndStore.GameSpec> games = store.getGamesFiltered(filterInstalled);
        if (games.isEmpty()) {
            LinearLayout empty = cardColumn(20, 26);
            empty.setGravity(Gravity.CENTER);
            empty.addView(label("还没有已安装的游戏", 16.5f, C_INK, true));
            TextView hint = label("切换到「全部 5」即可查看全部 5 款支持游戏，点进详情可一键安装运行引擎或本地导入正版文件。", 13f, C_SUB, false);
            hint.setGravity(Gravity.CENTER);
            hint.setPadding(0, dp(6), 0, dp(14));
            empty.addView(hint);
            empty.addView(makePillBtn("查看全部 5 款游戏", C_EMERALD, C_EMERALD_INK, () -> {
                store.setFilterInstalledOnly(false);
                rebuild();
            }));
            body.addView(empty);
            return;
        }

        if (layoutMode == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL) {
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
                spacer(body, 11);
            }
        } else {
            for (int i = 0; i < games.size(); i += 3) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                for (int colIdx = 0; colIdx < 3; colIdx++) {
                    View cell = (i + colIdx < games.size()) ? buildSquareIconCell(games.get(i + colIdx)) : new View(this);
                    LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                    if (colIdx > 0) lp.leftMargin = dp(12);
                    row.addView(cell, lp);
                }
                body.addView(row);
                spacer(body, 16);
            }
        }
    }

    private View makeHeaderUpdateCapsule(String text, Runnable onTap) {
        TextView tv = label(text, 11f, C_CYAN_TEXT, true);
        tv.setSingleLine(true);
        tv.setEllipsize(TextUtils.TruncateAt.END);
        tv.setPadding(dp(10), dp(4), dp(10), dp(4));
        tv.setBackground(box(0x280EA5E9, 99, 0x8038BDF8, 1));
        tv.setHapticFeedbackEnabled(false);
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View buildLayoutToggle(int activeMode) {
        LinearLayout wrap = new LinearLayout(this);
        wrap.setOrientation(LinearLayout.HORIZONTAL);
        wrap.setPadding(dp(3), dp(3), dp(3), dp(3));
        wrap.setBackground(box(0xFF0A131E, 12, 0xFF1D2F44, 1));

        View posterBtn = makeModeIconBtn(SteaMuxIcons.Kind.LAYOUT_POSTER,
                activeMode == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL, () -> {
                    store.setLayoutMode(SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL);
                    rebuild();
                });
        posterBtn.setContentDescription("切换海报墙视图");
        wrap.addView(posterBtn);

        View gridBtn = makeModeIconBtn(SteaMuxIcons.Kind.LAYOUT_GRID_4,
                activeMode == SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS, () -> {
                    store.setLayoutMode(SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS);
                    rebuild();
                });
        gridBtn.setContentDescription("切换网格图标视图");
        wrap.addView(gridBtn);
        return wrap;
    }

    private View makeModeIconBtn(SteaMuxIcons.Kind kind, boolean selected, Runnable onTap) {
        FrameLayout f = new FrameLayout(this);
        f.setHapticFeedbackEnabled(false);
        f.setBackground(box(selected ? 0xFF122B44 : Color.TRANSPARENT, 9, selected ? 0xFF2B679B : 0, selected ? 1 : 0));
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(17), dp(17), Gravity.CENTER);
        f.addView(new SteaMuxIcons(this, kind, selected ? C_CYAN : C_SUB, 1.75f), lp);
        f.setOnClickListener(v -> onTap.run());
        return withSize(f, 36, 30);
    }

    private View buildHeroCard(SteaMuxCatalogAndStore.GameSpec game, boolean tall) {
        boolean installed = store.isInstalled(game.appId);
        int heroH = tall ? 192 : 132;

        FrameLayout frame = new FrameLayout(this);
        frame.setHapticFeedbackEnabled(false);
        frame.setBackground(box(C_CARD, 18, C_BORDER, 1));
        clipRounded(frame, 18);

        ImageView heroImg = new ImageView(this);
        heroImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        heroImg.setAlpha(0.76f);
        SteaMuxArtworkLoader.bind(this, game.appId, true, heroImg);
        frame.addView(heroImg, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(heroH)));

        View scrim = new View(this);
        scrim.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x4D070C13, 0x80070C13, 0xEC070C13}));
        frame.addView(scrim, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(heroH)));

        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(dp(16), dp(14), dp(16), dp(15));

        LinearLayout topBadgeRow = new LinearLayout(this);
        topBadgeRow.setOrientation(LinearLayout.HORIZONTAL);
        topBadgeRow.setGravity(Gravity.CENTER_VERTICAL);
        topBadgeRow.setPadding(dp(10), dp(4), dp(11), dp(4));
        topBadgeRow.setBackground(box(0xBF070C13, 99, 0xFF1E3D35, 1));
        View dot = new View(this);
        dot.setBackground(box(C_EMERALD, 99, 0, 0));
        topBadgeRow.addView(dot, new LinearLayout.LayoutParams(dp(6), dp(6)));
        TextView topTag = label(installed ? "最近游玩  ·  已保存到手机" : "正版直连  ·  手机独立存档", 11.5f, 0xFF6EE7B7, true);
        topTag.setPadding(dp(7), 0, 0, 0);
        topBadgeRow.addView(topTag);
        LinearLayout.LayoutParams badgeLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        content.addView(topBadgeRow, badgeLp);

        content.addView(new View(this), new LinearLayout.LayoutParams(dp(1), 0, 1f));

        LinearLayout bottomRow = new LinearLayout(this);
        bottomRow.setOrientation(LinearLayout.HORIZONTAL);
        bottomRow.setGravity(Gravity.BOTTOM);

        LinearLayout titles = new LinearLayout(this);
        titles.setOrientation(LinearLayout.VERTICAL);
        titles.addView(label(game.titleZh, 21.5f, C_INK, true));
        String heroSub = installed
                ? store.formatDetailedSaveSubtitle(game.appId)
                : (game.genreSubtitle + "  ·  " + game.sizeEstimate);
        TextView subTv = label(heroSub, 12f, 0xFFCBD5E1, false);
        subTv.setSingleLine(true);
        subTv.setEllipsize(TextUtils.TruncateAt.END);
        subTv.setPadding(0, dp(2), dp(8), 0);
        titles.addView(subTv);
        bottomRow.addView(titles, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        bottomRow.addView(makePlayPillBtn(installed ? "继续玩" : "开始游戏", () -> openDetail(game.appId)));
        content.addView(bottomRow);

        frame.addView(content, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(heroH)));
        frame.setOnClickListener(v -> openDetail(game.appId));
        return frame;
    }

    private View makePlayPillBtn(String text, Runnable onTap) {
        LinearLayout b = new LinearLayout(this);
        b.setHapticFeedbackEnabled(false);
        b.setOrientation(LinearLayout.HORIZONTAL);
        b.setGravity(Gravity.CENTER);
        b.setPadding(dp(14), dp(8), dp(16), dp(8));
        b.setBackground(box(C_EMERALD, 99, 0, 0));
        b.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.PLAY, C_EMERALD_INK, 13));
        TextView tv = label(text, 13.5f, C_EMERALD_INK, true);
        tv.setPadding(dp(5), 0, 0, 0);
        b.addView(tv);
        b.setOnClickListener(v -> onTap.run());
        return b;
    }

    /** Clean 2:3 Steam poster card with ZERO corner badge clutter (Mockup 01 left) */
    private View buildPosterCard(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout card = new LinearLayout(this);
        card.setHapticFeedbackEnabled(false);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(box(C_CARD, 15, C_BORDER, 1));
        clipRounded(card, 15);

        FrameLayout art = new FrameLayout(this);
        art.setBackgroundColor(0xFF0A111B);
        ImageView img = new ImageView(this);
        img.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bindPosterCard(this, game.appId, img);
        art.addView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(189)));
        card.addView(art);

        LinearLayout meta = new LinearLayout(this);
        meta.setOrientation(LinearLayout.VERTICAL);
        meta.setPadding(dp(11), dp(8), dp(11), dp(9));
        TextView titleTv = label(game.titleZh, 14f, C_INK, true);
        titleTv.setSingleLine(true);
        titleTv.setEllipsize(TextUtils.TruncateAt.END);
        meta.addView(titleTv);

        TextView subTv = label(store.buildPosterCardSubtitle(game), 11.5f, C_SUB, false);
        subTv.setSingleLine(true);
        subTv.setEllipsize(TextUtils.TruncateAt.END);
        subTv.setPadding(0, dp(2), 0, 0);
        meta.addView(subTv);
        card.addView(meta);

        card.setOnClickListener(v -> openDetail(game.appId));
        return card;
    }

    /** Clean 3-column squircle icon cell (Mockup 01 right) */
    private View buildSquareIconCell(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout col = new LinearLayout(this);
        col.setHapticFeedbackEnabled(false);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.CENTER_HORIZONTAL);

        FrameLayout sq = new FrameLayout(this);
        sq.setBackground(box(C_CARD, 22, C_BORDER, 1));
        clipRounded(sq, 22);
        ImageView img = new ImageView(this);
        img.setScaleType(ImageView.ScaleType.CENTER_CROP);
        float topCrop = (game.appId == SteaMuxCatalogAndStore.APP_STS2) ? 0f : 0.16f;
        SteaMuxArtworkLoader.bind(this, game.appId, false, topCrop, img);
        sq.addView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(102)));
        col.addView(sq, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(102)));

        TextView t = label(game.shortGridTitleZh, 13f, C_INK, true);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.END);
        t.setGravity(Gravity.CENTER);
        t.setPadding(0, dp(7), 0, dp(1));
        col.addView(t);

        if (game.androidExclusiveBadgeInGrid) {
            TextView ex = label("安卓专享", 10.5f, C_MUTED, false);
            ex.setGravity(Gravity.CENTER);
            col.addView(ex);
        }
        col.setOnClickListener(v -> openDetail(game.appId));
        return col;
    }

    private void openDetail(int appId) {
        if (selectedAppId != appId) {
            workshopResults.clear();
            workshopQuery = "";
            workshopLoading = false;
        }
        selectedAppId = appId;
        currentScreen = Screen.GAME_DETAIL;
        rebuild();
    }

    // =========================================================================
    // 02 & 03: 游戏详情 (全出血顶部横幅渐变 + 悬浮「< 游戏库」+ 叠层 2:3 小海报 + 无边框图标三行卡片)
    // =========================================================================
    private void buildGameDetailScreen(LinearLayout fullBleedBody) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        boolean isSts2 = game.appId == SteaMuxCatalogAndStore.APP_STS2;
        boolean installed = store.isInstalled(game.appId);
        boolean sts2RunnerOnly = isSts2 && !installed && store.isSts2EngineApkInstalled();
        boolean activeDl = isSts2 && downloadingEngine;

        // 1. Full-bleed Hero Artwork + Gradient Scrim + Floating "< 游戏库" + Overlapping 2:3 Mini Poster
        FrameLayout heroStage = new FrameLayout(this);
        int screenHeightDp = Math.round(getResources().getDisplayMetrics().heightPixels
                / Math.max(1f, getResources().getDisplayMetrics().density));
        int stageHeightDp = Math.max(308, Math.min(436, Math.round(screenHeightDp * 0.455f)));

        ImageView heroImg = new ImageView(this);
        heroImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, true, heroImg);
        heroStage.addView(heroImg, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(stageHeightDp)));

        View gradientOverlay = new View(this);
        gradientOverlay.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x22070C13, 0x66070C13, 0xD8070C13, C_CANVAS}));
        heroStage.addView(gradientOverlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(stageHeightDp)));

        // Floating "< 游戏库" pill at top-left
        LinearLayout backPill = new LinearLayout(this);
        backPill.setHapticFeedbackEnabled(false);
        backPill.setOrientation(LinearLayout.HORIZONTAL);
        backPill.setGravity(Gravity.CENTER_VERTICAL);
        backPill.setPadding(dp(11), dp(7), dp(14), dp(7));
        backPill.setBackground(box(0xB30B121C, 99, 0x4D94A3B8, 1));
        backPill.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.BACK, C_INK, 15));
        TextView backTv = label("游戏库", 13f, C_INK, true);
        backTv.setPadding(dp(3), 0, 0, 0);
        backPill.addView(backTv);
        backPill.setOnClickListener(v -> {
            currentScreen = Screen.LIBRARY;
            rebuild();
        });
        FrameLayout.LayoutParams backLp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START);
        backLp.leftMargin = dp(16);
        backLp.topMargin = dp(14);
        heroStage.addView(backPill, backLp);

        // Overlapping 2:3 mini poster + Title & Status anchored at bottom of hero stage
        LinearLayout posterRow = new LinearLayout(this);
        posterRow.setOrientation(LinearLayout.HORIZONTAL);
        posterRow.setGravity(Gravity.BOTTOM);
        posterRow.setPadding(dp(18), 0, dp(18), dp(6));

        FrameLayout miniPoster = new FrameLayout(this);
        miniPoster.setBackground(box(C_ELEVATED, 10, 0xFF28394E, 1));
        clipRounded(miniPoster, 10);
        ImageView posterImg = new ImageView(this);
        posterImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, false, posterImg);
        miniPoster.addView(posterImg, new FrameLayout.LayoutParams(dp(78), dp(116)));
        posterRow.addView(miniPoster);

        LinearLayout metaCol = new LinearLayout(this);
        metaCol.setOrientation(LinearLayout.VERTICAL);
        metaCol.setPadding(dp(14), 0, 0, dp(4));
        metaCol.addView(label(game.titleZh, 23f, C_INK, true));

        String subLine = installed
                ? store.inspectGameDepotAndRuntime(game.appId).headline
                : game.titleEn;
        TextView subTv = label(subLine, 13f, C_SUB, false);
        subTv.setSingleLine(true);
        subTv.setEllipsize(TextUtils.TruncateAt.END);
        subTv.setPadding(0, dp(3), 0, dp(6));
        metaCol.addView(subTv);

        LinearLayout statusRow = new LinearLayout(this);
        statusRow.setOrientation(LinearLayout.HORIZONTAL);
        statusRow.setGravity(Gravity.CENTER_VERTICAL);
        if (activeDl) {
            statusRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.DOWNLOAD, C_CYAN, 14));
            TextView st = label("下载完成后自动进入游戏", 12.5f, C_CYAN_TEXT, true);
            st.setPadding(dp(5), 0, 0, 0);
            statusRow.addView(st);
        } else if (installed) {
            statusRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.PHONE, C_EMERALD, 14));
            TextView st = label(store.formatLocalSaveStatus(game.appId), 12.5f, C_EMERALD, true);
            st.setPadding(dp(5), 0, 0, 0);
            statusRow.addView(st);
        } else if (sts2RunnerOnly) {
            statusRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.FOLDER_IMPORT, C_CYAN, 14));
            TextView st = label("运行器已安装 · 待导入正版游戏本体", 12.5f, C_CYAN_TEXT, true);
            st.setPadding(dp(5), 0, 0, 0);
            statusRow.addView(st);
        } else {
            statusRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.DOWNLOAD, C_CYAN, 14));
            TextView st = label("尚未下载 · " + game.sizeEstimate, 12.5f, C_CYAN_TEXT, true);
            st.setPadding(dp(5), 0, 0, 0);
            statusRow.addView(st);
        }
        metaCol.addView(statusRow);
        posterRow.addView(metaCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        FrameLayout.LayoutParams prLp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM);
        heroStage.addView(posterRow, prLp);
        fullBleedBody.addView(heroStage);

        // 2. Content below hero stage
        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(dp(18), dp(14), dp(18), dp(28));

        if (activeDl) {
            content.addView(buildInlineProgressBox());
        } else {
            String primaryLabel = sts2RunnerOnly ? "导入正版游戏文件" : "开始游戏";
            SteaMuxIcons.Kind primaryIcon = sts2RunnerOnly ? SteaMuxIcons.Kind.FOLDER_IMPORT : SteaMuxIcons.Kind.PLAY;
            content.addView(makeFullCtaButton(primaryLabel, C_EMERALD, C_EMERALD_INK, primaryIcon,
                    () -> handlePrimaryPlayOrDownload(game)));
            if (!installed) {
                TextView cloudTip = label(
                        sts2RunnerOnly
                                ? "运行器已安装，导入正版 sts2.pck 与 sts2.dll 后即可标记为已安装"
                                : "支持在「导入与设置」导入正版游戏目录或存档压缩包",
                        12f, C_SUB, false);
                cloudTip.setGravity(Gravity.CENTER);
                cloudTip.setPadding(0, dp(10), 0, 0);
                content.addView(cloudTip);
            }
        }
        spacer(content, 16);

        // 3. Clean Borderless-Icon 3-Row Card: Mod 配置 / 导入与设置 / 一键更新
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        int enabledMods = 0;
        for (SteaMuxCatalogAndStore.ModItem m : mods) if (m.enabled) enabledMods++;
        boolean masterMods = store.isModsMasterEnabled(game.appId);
        String modRight = (masterMods && enabledMods > 0)
                ? ("已启用 " + enabledMods + " 个")
                : (mods.isEmpty() ? "浏览 Mod" : ("共 " + mods.size() + " 个"));

        LinearLayout threeCard = cardGroup();
        threeCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.PUZZLE, "Mod 配置", modRight, false, true, () -> {
            currentScreen = Screen.MOD_CONFIG;
            rebuild();
        }));
        threeCard.addView(hairline());
        threeCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.FOLDER_IMPORT, "导入与设置", "游戏与存档", false, true, () -> {
            currentScreen = Screen.IMPORT_AND_SETTINGS;
            rebuild();
        }));
        threeCard.addView(hairline());

        int updateItemCount = (installed ? 1 : 0) + mods.size();
        if (installed) {
            String pillLabel = updateItemCount + " 项可检查";
            threeCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.UPDATE_SYNC, "一键更新", pillLabel, true, true,
                    () -> showOneTapUpdateSheet(game)));
        } else {
            threeCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.UPDATE_SYNC, "一键更新", "尚未安装", false, false,
                    () -> toast("请先安装游戏后再检查更新")));
        }

        content.addView(threeCard);

        if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO) {
            spacer(content, 14);
            List<SteaMuxCatalogAndStore.MergedDlcEntry> dlcs = store.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO);
            LinearLayout dlcCard = cardColumn(15, 13);
            LinearLayout dlcRow = new LinearLayout(this);
            dlcRow.setOrientation(LinearLayout.HORIZONTAL);
            dlcRow.setGravity(Gravity.CENTER_VERTICAL);
            dlcRow.addView(iconWell(SteaMuxIcons.Kind.LAYERS, 0xFF1A1530, 0xFFA78BFA, 0xFF312659));
            LinearLayout dlcCol = new LinearLayout(this);
            dlcCol.setOrientation(LinearLayout.VERTICAL);
            dlcCol.setPadding(dp(12), 0, 0, 0);
            dlcCol.addView(label("多 DLC 自动合包器", 14.5f, C_INK, true));
            dlcCol.addView(label(dlcs.isEmpty()
                    ? "支持深海魔怪 (Abyssal Terrors)、新黎明 (New Dawn) 等 .pck 自动合入主体目录"
                    : ("已合并 " + dlcs.size() + " 个 DLC · 启动时自动随主体挂载"), 12f, C_SUB, false));
            dlcRow.addView(dlcCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            dlcCard.addView(dlcRow);
            content.addView(dlcCard);
        }

        fullBleedBody.addView(content);
    }

    /** Mockup 03 right: In-place dark-emerald progress container + live byte subtitle below */
    private View buildInlineProgressBox() {
        LinearLayout outer = new LinearLayout(this);
        outer.setOrientation(LinearLayout.VERTICAL);

        LinearLayout box = new LinearLayout(this);
        box.setHapticFeedbackEnabled(false);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(16), dp(12), dp(16), dp(12));
        box.setBackground(box(0xFF0A241E, 14, 0xFF1A5E4B, 1));

        LinearLayout topRow = new LinearLayout(this);
        topRow.setOrientation(LinearLayout.HORIZONTAL);
        topRow.setGravity(Gravity.CENTER_VERTICAL);
        topRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.DOWNLOAD, C_EMERALD, 16));

        TextView dlTitle = label("正在下载游戏运行库", 14.5f, C_INK, true);
        dlTitle.setPadding(dp(8), 0, dp(8), 0);
        topRow.addView(dlTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        int pct = (int) Math.round(downloadFraction * 100.0);
        liveInlinePctText = label(pct + "%", 13.5f, C_INK, true);
        liveInlinePctText.setPadding(0, 0, dp(10), 0);
        topRow.addView(liveInlinePctText);
        topRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.PAUSE, C_INK, 15));
        box.addView(topRow);

        spacer(box, 10);

        liveInlineBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        liveInlineBar.setMax(1000);
        liveInlineBar.setProgress((int) Math.round(downloadFraction * 1000));
        box.addView(liveInlineBar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(5)));

        box.setOnClickListener(v -> {
            downloadCancelFlag[0] = true;
            downloadingEngine = false;
            rebuild();
            toast("已暂停下载");
        });
        outer.addView(box);

        liveInlineSubText = label(
                downloadBytesLabel.isEmpty() ? "正在连接高速镜像源 · 点按上方卡片可随时暂停" : (downloadBytesLabel + " · 点按可暂停"),
                12f, C_SUB, false);
        liveInlineSubText.setGravity(Gravity.CENTER);
        liveInlineSubText.setPadding(0, dp(9), 0, 0);
        outer.addView(liveInlineSubText);
        return outer;
    }

    private View makeBorderlessDetailRow(
            SteaMuxIcons.Kind icon,
            String title,
            String rightText,
            boolean rightAsCyanPill,
            boolean showChevron,
            Runnable onTap
    ) {
        LinearLayout row = new LinearLayout(this);
        row.setHapticFeedbackEnabled(false);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), dp(16), dp(16), dp(16));

        row.addView(SteaMuxIcons.create(this, icon, 0xFFCBD5E1, 20));

        TextView t = label(title, 15.5f, C_INK, true);
        t.setPadding(dp(13), 0, dp(8), 0);
        row.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        if (rightText != null && !rightText.isEmpty()) {
            if (rightAsCyanPill) {
                TextView pill = label(rightText, 11.5f, C_CYAN_TEXT, true);
                pill.setPadding(dp(10), dp(4), dp(10), dp(4));
                pill.setBackground(box(C_CYAN_PILL_BG, 99, 0xFF1E4E79, 1));
                LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (showChevron) plp.rightMargin = dp(6);
                row.addView(pill, plp);
            } else {
                TextView rv = label(rightText, 13f, showChevron ? C_SUB : C_MUTED, false);
                if (showChevron) rv.setPadding(0, 0, dp(6), 0);
                row.addView(rv);
            }
        }
        if (showChevron) {
            row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 15));
        }
        row.setOnClickListener(v -> onTap.run());
        return row;
    }

    private void handlePrimaryPlayOrDownload(SteaMuxCatalogAndStore.GameSpec game) {
        if (game.appId == SteaMuxCatalogAndStore.APP_STS2) {
            if (store.isInstalled(game.appId)) {
                if (store.isSts2EngineApkInstalled()) {
                    launchSts2Engine(game);
                    return;
                }
                startSts2EngineDownloadAndInstall(game);
                return;
            }
            if (store.isSts2EngineApkInstalled()) {
                showGameFileImportSheet(game);
                return;
            }
            if (!store.isSteamSignedIn()) {
                showSteamLoginPromptSheet(game);
                return;
            }
            startSts2EngineDownloadAndInstall(game);
            return;
        }

        if (!store.isInstalled(game.appId)) {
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

    private void launchSts2Engine(SteaMuxCatalogAndStore.GameSpec game) {
        store.recordGameLaunched(game.appId);
        Intent launch = store.getSts2EngineLaunchIntent();
        if (launch != null) {
            launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(launch);
        } else {
            toast("未找到已安装的运行器入口，请重新安装运行器");
        }
    }

    private void startSts2EngineDownloadAndInstall(SteaMuxCatalogAndStore.GameSpec game) {
        if (downloadingEngine) return;
        checkCellularGateThenRun("《" + game.titleZh + "》原生运行库", () -> doStartSts2EngineDownload(game));
    }

    private void doStartSts2EngineDownload(SteaMuxCatalogAndStore.GameSpec game) {
        if (downloadingEngine) return;
        downloadingEngine = true;
        downloadFraction = 0.02;
        downloadBytesLabel = "正在核对正版入库与引擎镜像...";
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
                    downloadBytesLabel = lbl;
                    int pct = (int) Math.round(frac * 100.0);
                    if (liveInlineBar != null) liveInlineBar.setProgress((int) Math.round(frac * 1000));
                    if (liveInlinePctText != null) liveInlinePctText.setText(pct + "%");
                    if (liveInlineSubText != null) liveInlineSubText.setText(lbl + " · 点按上方卡片可暂停");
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
    // 02 Right: 导入与设置 (手机本地保存 + Steam 云仅手动传输 + 备份恢复 + 本地导入/DLC合包)
    // =========================================================================
    private void buildImportAndSettingsScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildTopPageHeader(game.titleZh, "导入与设置", () -> {
            currentScreen = Screen.GAME_DETAIL;
            rebuild();
        }));
        spacer(body, 14);

        SteaMuxCatalogAndStore.DepotInspection dep = store.inspectGameDepotAndRuntime(game.appId);
        SteaMuxCatalogAndStore.SaveSummary sum = store.readSaveSummary(game.appId);
        boolean hasSaves = (sum.standardFiles + sum.moddedFiles) > 0;

        LinearLayout statusCard = new LinearLayout(this);
        statusCard.setOrientation(LinearLayout.HORIZONTAL);
        statusCard.setGravity(Gravity.CENTER_VERTICAL);
        statusCard.setPadding(dp(16), dp(14), dp(16), dp(14));
        statusCard.setBackground(box(hasSaves ? 0xFF0A211C : C_CARD, 16, hasSaves ? 0xFF174A3E : C_BORDER, 1));
        statusCard.addView(iconWell(SteaMuxIcons.Kind.PHONE,
                hasSaves ? 0xFF10372E : 0xFF121E2D,
                hasSaves ? C_EMERALD : C_SUB,
                hasSaves ? 0xFF1D6150 : 0xFF223349));

        LinearLayout sc = new LinearLayout(this);
        sc.setOrientation(LinearLayout.VERTICAL);
        sc.setPadding(dp(13), 0, 0, 0);
        sc.addView(label(store.formatLocalSaveStatus(game.appId), 15.5f, C_INK, true));
        sc.addView(label(store.formatDetailedSaveSubtitle(game.appId), 12f, C_SUB, false));
        String extraLine = null;
        if (dep.valid) {
            extraLine = (game.appId == SteaMuxCatalogAndStore.APP_BROTATO && !dep.mergedDlcs.isEmpty())
                    ? ("游戏本体已就绪 · 已合并 " + dep.mergedDlcs.size() + " 个 DLC")
                    : "游戏本体文件已就绪";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_STS2 && store.isSts2EngineApkInstalled()) {
            extraLine = "运行器已安装 · 待导入正版游戏本体";
        }
        if (extraLine != null) {
            TextView techTv = label(extraLine, 11.5f, hasSaves ? 0xFF6EE7B7 : C_CYAN_TEXT, false);
            techTv.setPadding(0, dp(3), 0, 0);
            sc.addView(techTv);
        }
        statusCard.addView(sc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        body.addView(statusCard);
        spacer(body, 18);

        // Section 1: 手机存档与跨设备迁移（100% 诚实本地存储与 ZIP/JSON 互传，零虚假本地伪云目录）
        body.addView(sectionTitle("手机存档"));
        spacer(body, 8);
        LinearLayout phoneCard = cardGroup();
        phoneCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.CLOCK_HISTORY, "备份与恢复",
                sum.backupCount > 0 ? (sum.backupCount + " 份历史") : "最近 10 份槽位", false, true, () -> showBackupsSheet(game)));
        phoneCard.addView(hairline());
        phoneCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.DOC_DOWN, "导出存档",
                hasSaves ? "打包为 ZIP" : "暂无可导出存档", false, true, () -> exportSavesFlow(game)));
        if (store.isSteamSignedIn() && store.hasUnassignedLocalSaves(game.appId)) {
            phoneCard.addView(hairline());
            phoneCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.TRAY_IMPORT, "认领未登录本机存档",
                    "并入当前账号", true, true, () -> showClaimUnassignedSavesSheet(game)));
        }
        if (store.isSteamSignedIn() && store.hasUnassignedLegacyBackups(game.appId)) {
            phoneCard.addView(hairline());
            phoneCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.DOC_DOWN, "导出旧版未绑定备份",
                    "打包检查", false, true, () -> exportLegacyBackupsFlow(game)));
        }
        body.addView(phoneCard);
        spacer(body, 7);
        body.addView(label("安卓端存档按 Steam 账号隔离保存在本机（原版与 Mod 存档互不覆盖）；与电脑端互传进度请使用「导出存档 / 导入存档文件」。", 11.5f, C_MUTED, false));
        spacer(body, 18);

        // Section 3: 本地导入
        body.addView(sectionTitle("本地导入"));
        spacer(body, 8);
        LinearLayout importCard = cardGroup();
        importCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.FOLDER_IMPORT, "导入游戏文件",
                "", false, true, () -> showGameFileImportSheet(game)));
        if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO) {
            importCard.addView(hairline());
            List<SteaMuxCatalogAndStore.MergedDlcEntry> dlcs = store.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO);
            importCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.LAYERS, "合并 DLC 扩展包",
                    dlcs.isEmpty() ? "深海魔怪等 .pck" : ("已合并 " + dlcs.size() + " 个"), false, true,
                    () -> openSystemArchivePicker(REQ_PICK_BROTATO_DLC)));
        }
        importCard.addView(hairline());
        importCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.TRAY_IMPORT, "导入存档文件",
                game.appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL ? "支持 .json / .zip" : "",
                false, true, () -> openSystemArchivePicker(REQ_PICK_SAVE_ZIP)));
        body.addView(importCard);
    }

    // =========================================================================
    // 04 Left: Mod 配置
    // =========================================================================
    private void buildModConfigScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildTopPageHeader(game.titleZh, "Mod 配置", () -> {
            currentScreen = Screen.GAME_DETAIL;
            rebuild();
        }));
        spacer(body, 14);

        boolean masterOn = store.isModsMasterEnabled(game.appId);
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        int enabledCount = 0;
        for (SteaMuxCatalogAndStore.ModItem m : mods) if (m.enabled) enabledCount++;

        LinearLayout masterCard = new LinearLayout(this);
        masterCard.setHapticFeedbackEnabled(false);
        masterCard.setOrientation(LinearLayout.HORIZONTAL);
        masterCard.setGravity(Gravity.CENTER_VERTICAL);
        masterCard.setPadding(dp(16), dp(14), dp(16), dp(14));
        masterCard.setBackground(box(masterOn ? 0xFF0A221E : C_CARD, 16, masterOn ? 0xFF174A3E : C_BORDER, 1));
        LinearLayout mcText = new LinearLayout(this);
        mcText.setOrientation(LinearLayout.VERTICAL);
        mcText.addView(label("启用 Mod", 15.5f, C_INK, true));
        mcText.addView(label("关闭后使用原版存档，触控仍可用", 12f, C_SUB, false));
        masterCard.addView(mcText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        masterCard.addView(makeSwitchWidget(masterOn, () -> {
            store.setModsMasterEnabled(game.appId, !masterOn);
            rebuild();
        }));
        masterCard.setOnClickListener(v -> {
            store.setModsMasterEnabled(game.appId, !masterOn);
            rebuild();
        });
        body.addView(masterCard);
        spacer(body, 14);

        // Two Portal Cards matching Mockup 04: 创意工坊 (blue-tinted) | Nexus Mods (amber-tinted)
        LinearLayout twoCols = new LinearLayout(this);
        twoCols.setOrientation(LinearLayout.HORIZONTAL);
        twoCols.addView(makeModPortalCard("创意工坊", SteaMuxIcons.Kind.WORKSHOP_CUBES,
                0xFF0D1D2F, 0xFF1D3B5E, C_CYAN, () -> {
                    browseNexusTab = false;
                    currentScreen = Screen.BROWSE_MODS;
                    rebuild();
                    triggerWorkshopSearch();
                }), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        View nexusCard = makeModPortalCard("Nexus Mods", SteaMuxIcons.Kind.COMPASS,
                0xFF1E1612, 0xFF3E2C1E, C_AMBER, () -> {
                    browseNexusTab = true;
                    currentScreen = Screen.BROWSE_MODS;
                    rebuild();
                });
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        nlp.leftMargin = dp(12);
        twoCols.addView(nexusCard, nlp);
        body.addView(twoCols);
        spacer(body, 18);

        // Section: 我的 Mod X / Y 已启用   + 本地导入
        LinearLayout myHdr = new LinearLayout(this);
        myHdr.setOrientation(LinearLayout.HORIZONTAL);
        myHdr.setGravity(Gravity.CENTER_VERTICAL);
        myHdr.addView(sectionTitle("我的 Mod  " + enabledCount + " / " + mods.size() + " 已启用"),
                new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        TextView importLink = label("+ 本地导入", 13f, C_CYAN_TEXT, true);
        importLink.setHapticFeedbackEnabled(false);
        importLink.setPadding(dp(8), dp(4), dp(4), dp(4));
        importLink.setOnClickListener(v -> openSystemArchivePicker(REQ_PICK_MOD_ZIP));
        myHdr.addView(importLink);
        body.addView(myHdr);
        spacer(body, 8);

        LinearLayout myCard = cardGroup();
        if (mods.isEmpty()) {
            LinearLayout emp = new LinearLayout(this);
            emp.setOrientation(LinearLayout.VERTICAL);
            emp.setGravity(Gravity.CENTER);
            emp.setPadding(dp(18), dp(22), dp(18), dp(22));
            emp.addView(label("尚未安装第三方 Mod", 15f, C_INK, true));
            TextView sub = label("点上方「创意工坊 / Nexus Mods」浏览，或点「+ 本地导入」选择 Mod ZIP（自动识别 manifest.json / BepInEx / modinfo.lua）。", 12.5f, C_SUB, false);
            sub.setGravity(Gravity.CENTER);
            sub.setPadding(0, dp(6), 0, 0);
            emp.addView(sub);
            myCard.addView(emp);
        } else {
            int[] badgeTints = new int[]{C_CYAN, C_AMBER, 0xFFA78BFA};
            int[] badgeBgs = new int[]{0xFF0E2336, 0xFF241B14, 0xFF1D1730};
            for (int i = 0; i < mods.size(); i++) {
                if (i > 0) myCard.addView(hairline());
                SteaMuxCatalogAndStore.ModItem m = mods.get(i);
                LinearLayout row = new LinearLayout(this);
                row.setHapticFeedbackEnabled(false);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setPadding(dp(14), dp(13), dp(14), dp(13));

                row.addView(iconWell(SteaMuxIcons.Kind.PUZZLE, badgeBgs[i % 3], badgeTints[i % 3], 0));

                LinearLayout tc = new LinearLayout(this);
                tc.setOrientation(LinearLayout.VERTICAL);
                tc.setPadding(dp(12), 0, dp(8), 0);
                tc.addView(label(m.name, 15f, C_INK, true));
                tc.addView(label(m.source + "  ·  v" + m.version, 12f, C_SUB, false));
                row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                FrameLayout delBtn = new FrameLayout(this);
                delBtn.setHapticFeedbackEnabled(false);
                delBtn.setPadding(dp(8), dp(8), dp(10), dp(8));
                delBtn.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.TRASH, C_MUTED, 17));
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
        spacer(body, 18);

        // Section: 依赖组件
        body.addView(sectionTitle("依赖组件"));
        spacer(body, 8);
        LinearLayout depCard = cardColumn(14, 13);
        LinearLayout dr = new LinearLayout(this);
        dr.setOrientation(LinearLayout.HORIZONTAL);
        dr.setGravity(Gravity.CENTER_VERTICAL);
        dr.addView(iconWell(SteaMuxIcons.Kind.LAYERS, 0xFF121E2D, C_SUB, 0xFF223349));
        LinearLayout dc = new LinearLayout(this);
        dc.setOrientation(LinearLayout.VERTICAL);
        dc.setPadding(dp(12), 0, dp(8), 0);
        dc.addView(label(game.dependencyTitleZh, 14.5f, C_INK, true));
        dc.addView(label(game.dependencyDescZh, 12f, C_SUB, false));
        dr.addView(dc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        dr.addView(label("随 Mod 启用", 12f, C_EMERALD, true));
        depCard.addView(dr);
        body.addView(depCard);
        spacer(body, 8);
        body.addView(label("更改在下次开始游戏时生效。", 11.5f, C_MUTED, false));
    }

    private View makeModPortalCard(String title, SteaMuxIcons.Kind icon, int bg, int border, int accent, Runnable onTap) {
        LinearLayout c = new LinearLayout(this);
        c.setHapticFeedbackEnabled(false);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(dp(15), dp(14), dp(15), dp(15));
        c.setBackground(box(bg, 16, border, 1));

        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.addView(SteaMuxIcons.create(this, icon, accent, 22));
        top.addView(new View(this), new LinearLayout.LayoutParams(0, dp(1), 1f));
        top.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.EXTERNAL_LINK, accent, 15));
        c.addView(top);

        spacer(c, 16);
        c.addView(label(title, 15f, C_INK, true));
        c.setOnClickListener(v -> onTap.run());
        return c;
    }

    // =========================================================================
    // 06 Left: 逛 Mod (创意工坊实时搜索 + Nexus Mods 内置浏览导入)
    // =========================================================================
    private void buildBrowseModsScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildTopPageHeader("Mod 配置", "逛 Mod", () -> {
            currentScreen = Screen.MOD_CONFIG;
            rebuild();
        }));
        spacer(body, 14);

        if (!browseNexusTab) {
            LinearLayout searchBox = new LinearLayout(this);
            searchBox.setOrientation(LinearLayout.HORIZONTAL);
            searchBox.setGravity(Gravity.CENTER_VERTICAL);
            searchBox.setPadding(dp(14), dp(4), dp(8), dp(4));
            searchBox.setBackground(box(C_CARD, 14, C_BORDER, 1));
            searchBox.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.SEARCH, C_MUTED, 17));

            EditText input = new EditText(this);
            input.setHapticFeedbackEnabled(false);
            input.setText(workshopQuery);
            input.setHint("搜索《" + game.titleZh + "》的 Mod");
            input.setHintTextColor(C_MUTED);
            input.setTextColor(C_INK);
            input.setTextSize(14f);
            input.setSingleLine(true);
            input.setBackgroundColor(Color.TRANSPARENT);
            input.setPadding(dp(10), dp(8), dp(10), dp(8));
            searchBox.addView(input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            searchBox.addView(makeCyanOutlinePill("搜索", () -> {
                workshopQuery = input.getText().toString();
                triggerWorkshopSearch();
            }));
            body.addView(searchBox);
            spacer(body, 12);
        }

        // 2-Segment Switcher: 创意工坊 | Nexus Mods
        LinearLayout seg = new LinearLayout(this);
        seg.setOrientation(LinearLayout.HORIZONTAL);
        seg.setPadding(dp(4), dp(4), dp(4), dp(4));
        seg.setBackground(box(C_CARD, 13, C_BORDER, 1));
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
        spacer(body, 16);

        if (!browseNexusTab) {
            LinearLayout hdr = new LinearLayout(this);
            hdr.setOrientation(LinearLayout.HORIZONTAL);
            hdr.addView(sectionTitle("热门 Mod"), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            hdr.addView(label("按热度", 12f, C_SUB, false));
            body.addView(hdr);
            spacer(body, 8);

            if (workshopLoading) {
                body.addView(label("正在从 Steam 创意工坊拉取实时列表...", 13.5f, C_CYAN_TEXT, false));
            } else if (workshopResults.isEmpty()) {
                LinearLayout card = cardColumn(16, 18);
                card.addView(label("点上方「搜索」拉取《" + game.titleZh + "》实时创意工坊热门模组，或直接在内置浏览器打开工坊。", 13f, C_SUB, false));
                spacer(card, 12);
                card.addView(makeFullCtaButton("打开 Steam 创意工坊页面", C_ELEVATED, C_CYAN_TEXT, SteaMuxIcons.Kind.EXTERNAL_LINK,
                        () -> showInAppWebSheet("Steam 创意工坊", "https://steamcommunity.com/app/" + game.appId + "/workshop/")));
                body.addView(card);
            } else {
                LinearLayout listCard = cardGroup();
                for (int i = 0; i < workshopResults.size(); i++) {
                    if (i > 0) listCard.addView(hairline());
                    SteaMuxCatalogAndStore.WorkshopEntry w = workshopResults.get(i);
                    LinearLayout row = new LinearLayout(this);
                    row.setHapticFeedbackEnabled(false);
                    row.setOrientation(LinearLayout.HORIZONTAL);
                    row.setGravity(Gravity.CENTER_VERTICAL);
                    row.setPadding(dp(14), dp(13), dp(14), dp(13));
                    row.addView(iconWell(SteaMuxIcons.Kind.WORKSHOP_CUBES, 0xFF0E2235, C_CYAN, 0));

                    LinearLayout tc = new LinearLayout(this);
                    tc.setOrientation(LinearLayout.VERTICAL);
                    tc.setPadding(dp(12), 0, dp(8), 0);
                    tc.addView(label(w.title, 14.5f, C_INK, true));
                    tc.addView(label(w.summary, 12f, C_SUB, false));
                    row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                    row.addView(makeCyanOutlinePill("查看", () -> showInAppWebSheet(w.title, w.url)));
                    listCard.addView(row);
                }
                body.addView(listCard);
                spacer(body, 10);
                body.addView(label("点开条目查看版本和依赖。下载后，回到「Mod 配置」选择是否启用。", 11.5f, C_MUTED, false));
            }
        } else {
            LinearLayout nxCard = cardColumn(16, 18);
            nxCard.addView(label("Nexus Mods 专区与模组导入", 16f, C_INK, true));
            TextView desc = label("内置浏览器会保持你的 Nexus Mods 登录态。下载《" + game.titleZh + "》模组 ZIP 后，点下方按钮直接导入独立模组目录。", 13f, C_SUB, false);
            desc.setPadding(0, dp(6), 0, dp(14));
            nxCard.addView(desc);

            String nxUrl;
            if (game.appId == SteaMuxCatalogAndStore.APP_STARDEW) {
                nxUrl = "https://www.nexusmods.com/stardewvalley/mods";
            } else if (game.appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL) {
                nxUrl = "https://www.nexusmods.com/cardsurvivalfantasyforest/mods";
            } else if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO) {
                nxUrl = "https://www.nexusmods.com/brotato/mods";
            } else if (game.appId == SteaMuxCatalogAndStore.APP_DST) {
                nxUrl = "https://www.nexusmods.com/dontstarvetogether/mods";
            } else {
                nxUrl = "https://www.nexusmods.com/games/slaythespire2/mods";
            }

            nxCard.addView(makeFullCtaButton("打开 Nexus Mods 专区", C_EMERALD, C_EMERALD_INK, SteaMuxIcons.Kind.EXTERNAL_LINK,
                    () -> showInAppWebSheet("Nexus Mods", nxUrl)));
            spacer(nxCard, 10);
            nxCard.addView(makeFullCtaButton("导入已下载的 Mod ZIP 压缩包", C_ELEVATED, C_INK, SteaMuxIcons.Kind.ZIP_ARCHIVE,
                    () -> openSystemArchivePicker(REQ_PICK_MOD_ZIP)));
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
    // 06 Right (16): 账号与设置 (含 SteaMux 版本更新行)
    // =========================================================================
    private void buildAccountAndSettingsScreen(LinearLayout body) {
        TextView pageTitle = label("账号与设置", 26f, C_INK, true);
        pageTitle.setPadding(0, dp(4), 0, dp(16));
        body.addView(pageTitle);

        boolean signedIn = store.isSteamSignedIn();
        LinearLayout acctCard = new LinearLayout(this);
        acctCard.setHapticFeedbackEnabled(false);
        acctCard.setOrientation(LinearLayout.HORIZONTAL);
        acctCard.setGravity(Gravity.CENTER_VERTICAL);
        acctCard.setPadding(dp(16), dp(15), dp(16), dp(15));
        acctCard.setBackground(box(C_CARD, 16, C_BORDER, 1));
        acctCard.addView(iconWell(SteaMuxIcons.Kind.TAB_USER, C_CYAN_PILL_BG, C_CYAN, 0xFF1F4B73));

        LinearLayout ac = new LinearLayout(this);
        ac.setOrientation(LinearLayout.VERTICAL);
        ac.setPadding(dp(13), 0, dp(8), 0);
        ac.addView(label(signedIn ? store.getSteamAccountLabel() : "Steam 账号", 16f, C_INK, true));
        LinearLayout stateRow = new LinearLayout(this);
        stateRow.setOrientation(LinearLayout.HORIZONTAL);
        stateRow.setGravity(Gravity.CENTER_VERTICAL);
        stateRow.setPadding(0, dp(3), 0, 0);
        View dot = new View(this);
        dot.setBackground(box(signedIn ? C_EMERALD : C_MUTED, 99, 0, 0));
        stateRow.addView(dot, new LinearLayout.LayoutParams(dp(6), dp(6)));
        TextView stText = label(signedIn ? "已登录" : "未登录 · 本地导入仍可直接玩", 12f, signedIn ? C_EMERALD : C_SUB, true);
        stText.setPadding(dp(6), 0, 0, 0);
        stateRow.addView(stText);
        ac.addView(stateRow);
        acctCard.addView(ac, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView actionLabel = label(signedIn ? "切换账号" : "去登录", 13f, C_SUB, false);
        actionLabel.setPadding(0, 0, dp(5), 0);
        acctCard.addView(actionLabel);
        acctCard.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 15));
        acctCard.setOnClickListener(v -> {
            if (signedIn) showAccountManageSheet();
            else showSteamLoginPromptSheet(store.findGame(selectedAppId));
        });
        body.addView(acctCard);
        spacer(body, 18);

        // Section: 游戏库
        body.addView(sectionTitle("游戏库"));
        spacer(body, 8);
        LinearLayout libCard = cardGroup();
        boolean isPoster = store.getLayoutMode() == SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL;
        libCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.LAYOUT_POSTER, "排版模式",
                isPoster ? "海报墙" : "三列图标", false, true, () -> {
                    store.setLayoutMode(isPoster ? SteaMuxCatalogAndStore.LAYOUT_BANNER_ICONS : SteaMuxCatalogAndStore.LAYOUT_POSTER_WALL);
                    rebuild();
                }));
        libCard.addView(hairline());
        libCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.STORAGE_DRIVE, "存储空间",
                "已安装 " + store.countInstalledGames() + " 款", false, true,
                this::showStorageInfoSheetAsync));
        body.addView(libCard);
        spacer(body, 18);

        // Section: 下载
        body.addView(sectionTitle("下载"));
        spacer(body, 8);
        LinearLayout dlCard = cardGroup();
        boolean askCell = store.isAskBeforeCellular();
        LinearLayout cellRow = new LinearLayout(this);
        cellRow.setHapticFeedbackEnabled(false);
        cellRow.setOrientation(LinearLayout.HORIZONTAL);
        cellRow.setGravity(Gravity.CENTER_VERTICAL);
        cellRow.setPadding(dp(16), dp(14), dp(16), dp(14));
        cellRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.WIFI_ARC, 0xFFCBD5E1, 20));
        TextView cellTitle = label("使用移动数据前询问", 15.5f, C_INK, true);
        cellTitle.setPadding(dp(13), 0, dp(8), 0);
        cellRow.addView(cellTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cellRow.addView(makeSwitchWidget(askCell, () -> {
            store.setAskBeforeCellular(!askCell);
            rebuild();
        }));
        cellRow.setOnClickListener(v -> {
            store.setAskBeforeCellular(!askCell);
            rebuild();
        });
        dlCard.addView(cellRow);
        body.addView(dlCard);
        spacer(body, 7);
        body.addView(label("下载游戏和更新时生效。", 11.5f, C_MUTED, false));
        spacer(body, 18);

        // Section: 关于 (with SteaMux 版本更新 row!)
        body.addView(sectionTitle("关于"));
        spacer(body, 8);
        LinearLayout aboutCard = cardGroup();

        String installedVer = SteaMuxSelfUpdater.getInstalledVersionName(this);
        String updateRight;
        boolean highlightPill = false;
        if (downloadingSelfUpdate) {
            updateRight = "正在下载 " + selfUpdatePercent + "%";
            highlightPill = true;
        } else if (checkingSelfUpdate) {
            updateRight = "正在检查...";
        } else if (selfUpdateInfo != null && selfUpdateInfo.hasUpdate) {
            updateRight = "发现 v" + selfUpdateInfo.latestVersion + " · 一键更新";
            highlightPill = true;
        } else {
            updateRight = "v" + installedVer + " · 检查更新";
        }

        aboutCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.UPDATE_SYNC, "SteaMux 版本更新",
                updateRight, highlightPill, true, () -> {
                    if (selfUpdateInfo != null && selfUpdateInfo.hasUpdate) {
                        showSelfUpdateSheet(selfUpdateInfo);
                    } else {
                        triggerSilentSelfUpdateCheck(true);
                    }
                }));
        aboutCard.addView(hairline());

        aboutCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.SHIELD, "隐私说明", "", false, true,
                () -> showInfoSheet("隐私说明",
                        "1. SteaMux 安装包不含任何商业游戏版权资产，所有游戏均由你使用本人正版 Steam 账号验证或从本地正版目录导入。\n\n"
                                + "2. Steam 会话仅使用 Android Keystore AES-256-GCM 硬件密钥加密存放于本机沙盒，不向任何第三方服务器上传凭证。\n\n"
                                + "3. 应用内更新采用固定 Ed25519 公钥签名清单 + APK SHA-256 双重强校验（CNB 国内源与 GitHub 官方源自动测速优选）。")));
        aboutCard.addView(hairline());

        String sts2Ver = store.getSts2EngineVersionName();
        aboutCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.INFO, "关于 SteaMux",
                "", false, true,
                () -> showInfoSheet("关于 SteaMux v" + installedVer,
                        "极简正版 Steam 独立游戏移动端启动器与隔离 Mod 平台。\n\n"
                                + "安卓端完整支持 5 款旗舰独立游戏（《杀戮尖塔 2》《星露谷物语》《卡牌生存：奇幻森林》《土豆兄弟》多 DLC 合包、《饥荒联机版》），每款游戏均运行于独立进程与独立存档目录。"
                                + (sts2Ver != null ? ("\n\n已就绪 STS2 原生引擎版本：" + sts2Ver) : ""))));
        body.addView(aboutCard);
    }

    // =========================================================================
    // Bottom Sheets: Self-Updater, 07/08 Cloud Confirm, 12 Scoped Update, 13..18
    // =========================================================================
    private Dialog createBottomSheet(LinearLayout outContent) {
        Dialog d = new Dialog(this);
        d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout sheet = new LinearLayout(this);
        sheet.setHapticFeedbackEnabled(false);
        sheet.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(0xFF0E1621);
        float r = dp(24);
        bg.setCornerRadii(new float[]{r, r, r, r, 0, 0, 0, 0});
        bg.setStroke(dp(1), 0xFF1F2F44);
        sheet.setBackground(bg);
        sheet.setPadding(dp(20), dp(12), dp(20), dp(26));

        View grabber = new View(this);
        grabber.setBackground(box(0xFF334155, 99, 0, 0));
        LinearLayout.LayoutParams glp = new LinearLayout.LayoutParams(dp(40), dp(4));
        glp.gravity = Gravity.CENTER_HORIZONTAL;
        glp.bottomMargin = dp(14);
        sheet.addView(grabber, glp);
        sheet.addView(outContent);

        disableHapticsTree(sheet);
        d.setContentView(sheet);
        Window w = d.getWindow();
        if (w != null) {
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
            w.setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            w.setGravity(Gravity.BOTTOM);
            WindowManager.LayoutParams lp = w.getAttributes();
            lp.dimAmount = 0.82f;
            w.setAttributes(lp);
            if (w.getDecorView() != null) {
                w.getDecorView().setHapticFeedbackEnabled(false);
            }
        }
        return d;
    }

    private void showStorageInfoSheetAsync() {
        bgPool.execute(() -> {
            final String used = store.getUsedStorageLabel();
            final String free = store.getFreeStorageLabel();
            uiHandler.post(() -> {
                if (isFinishing() || isDestroyed()) return;
                showInfoSheet("本机存储空间",
                        "已安装游戏与存档占用：" + used + "\n"
                                + "手机剩余可用空间：" + free + "\n\n"
                                + "所有游戏文件、Mod 与按账号隔离的 10 槽快照均独立存放。");
            });
        });
    }

    private View buildSheetHeaderWithClose(String title, Dialog d) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(label(title, 20f, C_INK, true),
                new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        FrameLayout closeCircle = new FrameLayout(this);
        closeCircle.setHapticFeedbackEnabled(false);
        closeCircle.setContentDescription("关闭弹层");
        closeCircle.setBackground(box(0xFF172334, 99, 0xFF243449, 1));
        FrameLayout.LayoutParams clp = new FrameLayout.LayoutParams(dp(14), dp(14), Gravity.CENTER);
        closeCircle.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.CLOSE, C_SUB, 1.75f), clp);
        closeCircle.setLayoutParams(new LinearLayout.LayoutParams(dp(30), dp(30)));
        closeCircle.setOnClickListener(v -> d.dismiss());
        row.addView(closeCircle);
        return row;
    }

    /** SteaMux ARMux-Grade Ed25519 + SHA-256 Self-Updater Sheet */
    private void showSelfUpdateSheet(SteaMuxSelfUpdater.ReleaseInfo info) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(
                info.hasUpdate ? ("发现新版本 v" + info.latestVersion) : "SteaMux 版本已是最新", d));
        spacer(c, 8);
        c.addView(label(info.routeSummary, 12.5f, info.hasUpdate ? C_CYAN_TEXT : C_EMERALD, true));
        spacer(c, 12);

        LinearLayout metaCard = cardGroup();
        metaCard.setBackground(box(0xFF111B28, 14, 0xFF213247, 1));
        metaCard.addView(makeStackedCompareRow(SteaMuxIcons.Kind.PHONE, "当前本机版本",
                "固定签名证书 · 原地无损覆盖安装", "v" + info.installedVersion));
        metaCard.addView(hairline());
        metaCard.addView(makeStackedCompareRow(SteaMuxIcons.Kind.UPDATE_SYNC, "云端签名清单版本",
                "APK 体积 " + SteaMuxCatalogAndStore.formatBytes(info.apkSizeBytes),
                "v" + info.latestVersion));
        c.addView(metaCard);
        spacer(c, 12);

        c.addView(makeShieldSafetyNote("已通过固定公钥 Ed25519 数字签名验签，安装前强制核对 APK SHA-256，保留全部已装游戏与存档。"));
        spacer(c, 16);

        if (info.hasUpdate) {
            final TextView actionBtn = new TextView(this);
            actionBtn.setHapticFeedbackEnabled(false);
            boolean readyCached = SteaMuxSelfUpdater.hasVerifiedReadyApk();
            actionBtn.setText(downloadingSelfUpdate
                    ? ("正在下载更新 " + selfUpdatePercent + "%...")
                    : (readyCached ? ("立即安装已校验的 v" + info.latestVersion) : ("一键下载并安装 v" + info.latestVersion)));
            actionBtn.setTextSize(16f);
            actionBtn.setTypeface(Typeface.DEFAULT_BOLD);
            actionBtn.setTextColor(C_EMERALD_INK);
            actionBtn.setGravity(Gravity.CENTER);
            actionBtn.setMinimumHeight(dp(50));
            actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));

            final TextView secondaryCancel = label(
                    downloadingSelfUpdate ? "后台继续下载（稍后安装）" : "稍后更新", 14.5f, C_SUB, true);
            secondaryCancel.setHapticFeedbackEnabled(false);
            secondaryCancel.setGravity(Gravity.CENTER);
            secondaryCancel.setPadding(0, dp(8), 0, dp(4));

            final TextView abortDownloadLink = label("取消本次下载", 13.5f, C_DANGER, true);
            abortDownloadLink.setHapticFeedbackEnabled(false);
            abortDownloadLink.setGravity(Gravity.CENTER);
            abortDownloadLink.setPadding(0, dp(6), 0, dp(2));
            abortDownloadLink.setVisibility(downloadingSelfUpdate ? View.VISIBLE : View.GONE);
            abortDownloadLink.setOnClickListener(v -> {
                SteaMuxSelfUpdater.cancelActiveDownload();
                downloadingSelfUpdate = false;
                d.dismiss();
                rebuild();
                toast("已取消更新包下载");
            });

            secondaryCancel.setOnClickListener(v -> {
                if (downloadingSelfUpdate) {
                    SteaMuxSelfUpdater.deferAutoInstallForActiveDownload();
                    toast("将在后台完成下载与验签，不会打断当前操作");
                }
                d.dismiss();
            });

            actionBtn.setOnClickListener(v -> {
                if (downloadingSelfUpdate) return;
                Runnable startSelfDl = () -> {
                    downloadingSelfUpdate = true;
                    selfUpdatePercent = 1;
                    actionBtn.setText("正在下载更新 1%...");
                    secondaryCancel.setText("后台继续下载（稍后安装）");
                    abortDownloadLink.setVisibility(View.VISIBLE);
                    rebuild();

                    SteaMuxSelfUpdater.downloadAndInstall(this, info, new SteaMuxSelfUpdater.DownloadCallback() {
                        @Override
                        public void onProgress(int percent, long downloadedBytes, long totalBytes) {
                            selfUpdatePercent = percent;
                            actionBtn.setText("正在下载并校验 " + percent + "% ("
                                    + SteaMuxCatalogAndStore.formatBytes(downloadedBytes) + ")");
                            if (currentScreen == Screen.LIBRARY || currentScreen == Screen.ACCOUNT_AND_SETTINGS) {
                                rebuild();
                            }
                        }

                        @Override
                        public void onFinished(boolean launchedInstaller, String message) {
                            downloadingSelfUpdate = false;
                            if (d.isShowing()) d.dismiss();
                            rebuild();
                            toast(message);
                        }
                    });
                };
                if (SteaMuxSelfUpdater.hasVerifiedReadyApk()) {
                    startSelfDl.run();
                } else {
                    checkCellularGateThenRun(" SteaMux v" + info.latestVersion + " 更新包", startSelfDl);
                }
            });
            c.addView(actionBtn);
            spacer(c, 10);
            c.addView(secondaryCancel);
            c.addView(abortDownloadLink);
        } else {
            c.addView(makeFullCtaButton("重新检查更新", C_ELEVATED, C_CYAN_TEXT, SteaMuxIcons.Kind.UPDATE_SYNC, () -> {
                d.dismiss();
                triggerSilentSelfUpdateCheck(true);
            }));
            spacer(c, 10);
            c.addView(makeCenteredTextCancel("关闭", d::dismiss));
        }
        disableHapticsTree(c);
        d.show();
    }

    private View makeStackedCompareRow(SteaMuxIcons.Kind icon, String title, String sub, String rightMetric) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(15), dp(13), dp(15), dp(13));
        row.addView(SteaMuxIcons.create(this, icon, C_SUB, 19));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        tc.addView(label(title, 14.5f, C_INK, true));
        tc.addView(label(sub, 12f, C_MUTED, false));
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        row.addView(label(rightMetric, 13f, 0xFFCBD5E1, true));
        return row;
    }

    private View makeShieldSafetyNote(String text) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.SHIELD_CHECK, C_EMERALD, 16));
        TextView tv = label(text, 12f, C_SUB, false);
        tv.setPadding(dp(7), 0, 0, 0);
        row.addView(tv, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        return row;
    }

    private View makeCenteredTextCancel(String text, Runnable onTap) {
        TextView tv = label(text, 14.5f, C_SUB, true);
        tv.setHapticFeedbackEnabled(false);
        tv.setGravity(Gravity.CENTER);
        tv.setPadding(0, dp(8), 0, dp(4));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    /** 12 (Mockup 04 Right): Green-Checkbox Scoped One-Tap Update Sheet */
    private void showOneTapUpdateSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        final boolean isSts2OnlineEngine = (game.appId == SteaMuxCatalogAndStore.APP_STS2);
        c.addView(buildSheetHeaderWithClose(isSts2OnlineEngine ? "一键更新与核验" : "本机文件与 Mod 核验", d));
        spacer(c, 6);
        c.addView(label(isSts2OnlineEngine
                ? "下载《杀戮尖塔 2》最新运行层并核验勾选的 Mod，不影响其他游戏。"
                : "核验本机已导入的游戏文件、DLC 合包与勾选 Mod 的挂载配置（游戏本体升级请重新导入新版正版包）。",
                13f, C_SUB, false));
        spacer(c, 14);

        final boolean[] updBase = new boolean[]{true};
        final Set<String> updModIds = new HashSet<>();
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        for (SteaMuxCatalogAndStore.ModItem m : mods) updModIds.add(m.id);

        final TextView submitBtn = new TextView(this);
        submitBtn.setHapticFeedbackEnabled(false);
        submitBtn.setTextSize(16f);
        submitBtn.setTypeface(Typeface.DEFAULT_BOLD);
        submitBtn.setTextColor(C_EMERALD_INK);
        submitBtn.setGravity(Gravity.CENTER);
        submitBtn.setMinimumHeight(dp(50));
        submitBtn.setBackground(box(C_EMERALD, 14, 0, 0));

        Runnable refreshBtnText = () -> {
            int count = (updBase[0] ? 1 : 0) + updModIds.size();
            String actionVerb = (isSts2OnlineEngine && updBase[0]) ? "更新与核验 " : "开始核验 ";
            submitBtn.setText(count > 0 ? (actionVerb + count + " 项") : "请至少勾选 1 项");
            submitBtn.setEnabled(count > 0);
            submitBtn.setAlpha(count > 0 ? 1.0f : 0.45f);
        };

        LinearLayout listCard = cardGroup();
        listCard.setBackground(box(0xFF111B28, 15, 0xFF213247, 1));

        String baseSub;
        String baseRight;
        if (game.appId == SteaMuxCatalogAndStore.APP_STS2) {
            String curVer = store.getSts2EngineVersionName();
            baseSub = curVer != null ? (curVer + "  →  最新构建") : "拉取 Godot 4.5.1 Mono 原生引擎";
            baseRight = "预计 96 MB";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO) {
            int dlcCount = store.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO).size();
            baseSub = "校验 GDPC v1 主包与已合并 DLC (" + dlcCount + " 个)";
            baseRight = "本地核验";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL) {
            baseSub = "重刷 Unity 2019.4 Android 头缓存与插件索引";
            baseRight = "本地核验";
        } else {
            baseSub = "核对《" + game.titleZh + "》本体与启动桥接配置";
            baseRight = "本地核验";
        }

        listCard.addView(makeGreenCheckboxRow("游戏本体与运行层", baseSub, baseRight, true, on -> {
            updBase[0] = on;
            refreshBtnText.run();
        }));

        for (SteaMuxCatalogAndStore.ModItem m : mods) {
            listCard.addView(hairline());
            final String mid = m.id;
            listCard.addView(makeGreenCheckboxRow(m.name, "v" + m.version + "  ·  " + m.source, "完整性与挂载核验", true, on -> {
                if (on) updModIds.add(mid);
                else updModIds.remove(mid);
                refreshBtnText.run();
            }));
        }

        c.addView(listCard);
        spacer(c, 12);
        c.addView(makeShieldSafetyNote("更新前会强制自动备份当前存档；若备份或校验失败将立即中止。"));
        spacer(c, 16);

        refreshBtnText.run();
        submitBtn.setOnClickListener(v -> {
            final boolean doBase = updBase[0];
            final Set<String> selectedMods = new HashSet<>(updModIds);
            final int count = (doBase ? 1 : 0) + selectedMods.size();
            if (count == 0) return;
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    if (store.hasAnySaves(game.appId)) {
                        SteaMuxCatalogAndStore.BackupEntry bk = store.createBackup(game.appId, false);
                        if (bk == null || bk.fileCount <= 0) {
                            throw new java.io.IOException("无法写入自动备份槽位");
                        }
                    }
                    if (doBase) {
                        SteaMuxCatalogAndStore.DepotInspection dep = store.prepareAndInspectDepotForLaunch(game.appId);
                        if (game.appId != SteaMuxCatalogAndStore.APP_STS2 && !dep.valid) {
                            throw new java.io.IOException(dep.headline);
                        }
                    }
                    final int verifiedMods = !selectedMods.isEmpty()
                            ? store.verifyAndSyncSelectedMods(game.appId, selectedMods)
                            : 0;
                    uiHandler.post(() -> {
                        if (game.appId == SteaMuxCatalogAndStore.APP_STS2 && doBase) {
                            startSts2EngineDownloadAndInstall(game);
                        } else {
                            rebuild();
                            String doneMsg = (doBase && verifiedMods > 0)
                                    ? ("已完成存档备份、游戏本体与 " + verifiedMods + " 个勾选 Mod 挂载核验")
                                    : (verifiedMods > 0
                                            ? ("已完成存档备份与 " + verifiedMods + " 个勾选 Mod 完整性及挂载核验")
                                            : ("已完成存档备份与《" + game.titleZh + "》本体核验"));
                            toast(doneMsg);
                        }
                    });
                } catch (Exception backupErr) {
                    uiHandler.post(() -> toast("更新核验未完成，已中止以保护当前数据：" + backupErr.getMessage()));
                }
            });
        });
        c.addView(submitBtn);
        disableHapticsTree(c);
        d.show();
    }

    private interface BoolConsumer {
        void accept(boolean v);
    }

    /** Mockup 04 right: Left-aligned emerald green rounded checkbox + title/ver + right size */
    private View makeGreenCheckboxRow(String title, String sub, String rightSize, boolean initial, BoolConsumer onChanged) {
        final boolean[] state = new boolean[]{initial};
        LinearLayout row = new LinearLayout(this);
        row.setHapticFeedbackEnabled(false);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(15), dp(13), dp(15), dp(13));

        FrameLayout check = new FrameLayout(this);
        Runnable sync = () -> {
            check.removeAllViews();
            check.setBackground(box(state[0] ? C_EMERALD : 0xFF182536, 7, state[0] ? C_EMERALD : 0xFF2D4057, 1));
            if (state[0]) {
                FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(14), dp(14), Gravity.CENTER);
                check.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.CHECK, C_EMERALD_INK, 2.2f), lp);
            }
        };
        sync.run();
        row.addView(check, new LinearLayout.LayoutParams(dp(22), dp(22)));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        tc.addView(label(title, 14.5f, C_INK, true));
        tc.addView(label(sub, 12f, C_SUB, false));
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        row.addView(label(rightSize, 12.5f, C_SUB, false));
        row.setOnClickListener(v -> {
            state[0] = !state[0];
            onChanged.accept(state[0]);
            sync.run();
        });
        return row;
    }

    /** 13: 备份与恢复 Bottom Sheet */
    private void showBackupsSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("备份与恢复", d));
        spacer(c, 12);

        List<SteaMuxCatalogAndStore.BackupEntry> backups = store.listBackups(game.appId);
        if (backups.isEmpty()) {
            c.addView(label("当前还没有历史备份。每次导入或恢复替换前都会自动保留最近 10 份本机快照，也可点下方立即备份。", 13f, C_SUB, false));
        } else {
            ScrollView sv = new ScrollView(this);
            sv.setHapticFeedbackEnabled(false);
            LinearLayout list = new LinearLayout(this);
            list.setOrientation(LinearLayout.VERTICAL);
            int shown = Math.min(10, backups.size());
            for (int i = 0; i < shown; i++) {
                SteaMuxCatalogAndStore.BackupEntry b = backups.get(i);
                LinearLayout item = new LinearLayout(this);
                item.setOrientation(LinearLayout.HORIZONTAL);
                item.setGravity(Gravity.CENTER_VERTICAL);
                item.setPadding(dp(13), dp(11), dp(13), dp(11));
                item.setBackground(box(C_INPUT, 12, C_BORDER, 1));
                LinearLayout tc = new LinearLayout(this);
                tc.setOrientation(LinearLayout.VERTICAL);
                tc.addView(label(b.kindLabel + " · " + b.timeLabel, 13.5f, C_INK, true));
                tc.addView(label(b.fileCount + " 个文件 · " + SteaMuxCatalogAndStore.formatBytes(b.totalBytes), 11.5f, C_SUB, false));
                item.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
                item.addView(makeCyanOutlinePill("恢复", () -> {
                    final String lockedAcct = store.currentAccountKey();
                    d.dismiss();
                    showRestoreConfirmSheet(game, b, lockedAcct);
                }));
                LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                ilp.bottomMargin = dp(8);
                list.addView(item, ilp);
            }
            sv.addView(list);
            c.addView(sv, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, Math.min(dp(240), dp(64 * shown))));
        }
        spacer(c, 16);

        c.addView(makeFullCtaButton("备份当前进度", C_EMERALD, C_EMERALD_INK, null, () -> {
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
        }));
        disableHapticsTree(c);
        d.show();
    }

    /** 13b: 恢复备份二次确认弹层（明确展示游戏、账号、档位与时间，并保留现档自动备份与原快照） */
    private void showRestoreConfirmSheet(
            SteaMuxCatalogAndStore.GameSpec game,
            SteaMuxCatalogAndStore.BackupEntry b,
            final String lockedAcct
    ) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("确认恢复这份备份？", d));
        spacer(c, 8);
        c.addView(label("即将把《" + game.titleZh + "》恢复到所选时间点的存档状态。", 13f, C_SUB, false));
        spacer(c, 12);

        String acctLabel = store.isSteamSignedIn() ? store.getSteamAccountLabel() : "本机未登录存档";
        LinearLayout metaCard = cardGroup();
        metaCard.setBackground(box(0xFF111B28, 14, 0xFF213247, 1));
        metaCard.addView(makeStackedCompareRow(SteaMuxIcons.Kind.TAB_USER, "所属游戏与账号",
                acctLabel, game.titleZh));
        metaCard.addView(hairline());
        metaCard.addView(makeStackedCompareRow(SteaMuxIcons.Kind.CLOCK_HISTORY, b.kindLabel,
                "覆盖范围：原版存档 + Mod 存档（共 " + b.fileCount + " 个文件）",
                b.timeLabel));
        c.addView(metaCard);
        spacer(c, 12);

        c.addView(makeShieldSafetyNote("恢复前会先自动备份当前手机进度，且本次选中的原快照也会保留；满 10 份历史时自动轮转最旧的其他快照。"));
        spacer(c, 16);

        c.addView(makeFullCtaButton("确认恢复进度", C_EMERALD, C_EMERALD_INK, null, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    if (!lockedAcct.equals(store.currentAccountKey())) {
                        throw new java.io.IOException("确认期间 Steam 账号已切换，已取消恢复");
                    }
                    store.restoreBackup(game.appId, b);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已恢复 " + b.timeLabel + " 的进度（恢复前现档与原快照均已保留）");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("恢复失败：" + e.getMessage()));
                }
            });
        }));
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    private void showClaimUnassignedSavesSheet(SteaMuxCatalogAndStore.GameSpec game) {
        final String lockedAcct = store.currentAccountKey();
        final String acctLabel = store.getSteamAccountLabel();
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("认领未登录本机存档？", d));
        spacer(c, 8);
        c.addView(label("检测到你在未登录状态下保存过《" + game.titleZh + "》本机进度。确认后将其复制到当前账号（"
                + acctLabel + "），退出账号后原有的未登录存档仍保留不动。", 13f, C_SUB, false));
        spacer(c, 12);
        c.addView(makeShieldSafetyNote("若当前账号已有本机进度，认领前会先自动创建安全备份。"));
        spacer(c, 16);

        c.addView(makeFullCtaButton("确认认领到当前账号", C_EMERALD, C_EMERALD_INK, null, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    if (!lockedAcct.equals(store.currentAccountKey())) {
                        throw new java.io.IOException("确认期间 Steam 账号已切换，已取消认领");
                    }
                    int count = store.claimUnassignedLocalSavesToCurrentAccount(game.appId);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已将 " + count + " 个未绑定存档文件认领到当前账号");
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("认领失败：" + e.getMessage()));
                }
            });
        }));
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    /** 14: 导入游戏文件 Bottom Sheet (per-game tailored instructions) */
    private void showGameFileImportSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("导入游戏文件", d));
        spacer(c, 8);

        String guide;
        if (game.appId == SteaMuxCatalogAndStore.APP_STARDEW) {
            guide = "选择电脑 Steam 正版《星露谷物语》目录打包的 ZIP（含 Stardew Valley.dll 与 Content/ 目录），自动校验 PE 头并对接本机运行器。";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL) {
            guide = "选择正版《卡牌生存：奇幻森林》目录打包的 ZIP（含 Managed/Assembly-CSharp.dll 与 globalgamemanagers），导入后自动在隔离缓存重定向 Unity 2019.4 Android 头。";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO) {
            guide = "选择正版《土豆兄弟》ZIP 或 Brotato.pck（含深海魔怪 Abyssal Terrors 等任意数量 DLC .pck 会自动合并并写入 steamux-merged-dlcs.json）。";
        } else if (game.appId == SteaMuxCatalogAndStore.APP_DST) {
            guide = "选择正版《饥荒联机版》目录打包的 ZIP（含 data/version.txt 与 bin64/dontstarve_steam_x64.exe）。";
        } else {
            guide = "选择电脑上的《" + game.titleZh + "》Steam 正版游戏压缩包 ZIP，校验通过后只读挂载至独立仓库。";
        }

        c.addView(label(guide, 13f, C_SUB, false));
        spacer(c, 16);

        c.addView(makeFullCtaButton("选择正版游戏压缩包", C_EMERALD, C_EMERALD_INK, SteaMuxIcons.Kind.FOLDER_IMPORT, () -> {
            d.dismiss();
            openSystemArchivePicker(REQ_PICK_GAME_ZIP);
        }));
        if (game.appId == SteaMuxCatalogAndStore.APP_STS2 && store.isSts2EngineApkInstalled()) {
            spacer(c, 10);
            c.addView(makeFullCtaButton("直接打开已安装的独立运行器", C_ELEVATED, C_CYAN_TEXT, SteaMuxIcons.Kind.PLAY, () -> {
                d.dismiss();
                launchSts2Engine(game);
            }));
        }
        if (game.appId == SteaMuxCatalogAndStore.APP_BROTATO && store.hasLocalGamePayload(SteaMuxCatalogAndStore.APP_BROTATO)) {
            spacer(c, 10);
            c.addView(makeFullCtaButton("仅追加合并 DLC 扩展包 (.pck / .zip)", C_ELEVATED, C_CYAN_TEXT, SteaMuxIcons.Kind.LAYERS, () -> {
                d.dismiss();
                openSystemArchivePicker(REQ_PICK_BROTATO_DLC);
            }));
        }
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    /** 15: 导入这份存档？ Bottom Sheet（明确列出原版与 Mod 处理范围并固定所属游戏与账号） */
    private void showSaveImportConfirmSheet(
            final int targetAppId,
            final String expectedAccountKey,
            Uri uri,
            SteaMuxCatalogAndStore.ZipSaveInspection info
    ) {
        SteaMuxCatalogAndStore.GameSpec targetGame = store.findGame(targetAppId);
        boolean modsOn = store.isModsMasterEnabled(targetAppId);
        boolean replaceStd = info.singleJsonFile ? !modsOn : info.hasStandard;
        boolean replaceMod = info.singleJsonFile ? modsOn : info.hasModded;

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("导入这份存档？", d));
        spacer(c, 8);
        String acctLabel = store.isSteamSignedIn() ? store.getSteamAccountLabel() : "本机未登录存档";
        c.addView(label("目标游戏：《" + targetGame.titleZh + "》 · " + acctLabel, 12.5f, C_SUB, false));
        spacer(c, 10);

        LinearLayout box = cardGroup();
        box.setBackground(box(0xFF111B28, 14, 0xFF213247, 1));
        box.addView(makeStackedCompareRow(SteaMuxIcons.Kind.ZIP_ARCHIVE,
                info.singleJsonFile ? "单文件 JSON 存档" : "存档压缩包校验通过",
                "共 " + info.fileCount + " 个有效文件",
                SteaMuxCatalogAndStore.formatBytes(info.totalBytes)));
        box.addView(hairline());
        box.addView(makeStackedCompareRow(SteaMuxIcons.Kind.PHONE,
                "原版存档",
                replaceStd ? "将写入并更新对应原版存档文件" : "未包含 · 现有原版存档保留不动",
                replaceStd ? "本次更新" : "保留不变"));
        box.addView(hairline());
        String modSubText = replaceMod
                ? "将写入并更新对应 Mod 存档进度"
                : (info.hasModConfigOnly ? "仅合并附属配置文件 · 现有 Mod 存档进度保留不动" : "未包含 · 现有 Mod 存档保留不动");
        String modRightTag = replaceMod ? "本次更新" : (info.hasModConfigOnly ? "仅合配置" : "保留不变");
        box.addView(makeStackedCompareRow(SteaMuxIcons.Kind.PUZZLE,
                "Mod 存档",
                modSubText,
                modRightTag));
        c.addView(box);
        spacer(c, 10);
        c.addView(makeShieldSafetyNote("预览校验副本已固定：导入前自动备份当前手机进度，未选中的存档档位保持不变；期间若切换账号或存档变更会自动中止。"));
        spacer(c, 16);

        final boolean[] committedOrCancelled = new boolean[]{false};
        d.setOnDismissListener(dlg -> {
            if (!committedOrCancelled[0]) {
                info.discardSnapshot();
            }
        });

        c.addView(makeFullCtaButton("备份并导入", C_EMERALD, C_EMERALD_INK, null, () -> {
            committedOrCancelled[0] = true;
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    if (!expectedAccountKey.equals(store.currentAccountKey())) {
                        info.discardSnapshot();
                        throw new java.io.IOException("确认期间 Steam 账号已切换，已取消导入以保护各账号存档");
                    }
                    int n = (info.snapshotFile != null && info.snapshotFile.isFile())
                            ? store.importInspectedSaveZip(targetAppId, expectedAccountKey, uri, info)
                            : store.importSaveZip(targetAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已自动备份原进度，并导入 " + n + " 个存档文件");
                    });
                } catch (Exception e) {
                    info.discardSnapshot();
                    uiHandler.post(() -> toast("导入存档失败：" + e.getMessage()));
                }
            });
        }));
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", () -> {
            committedOrCancelled[0] = true;
            info.discardSnapshot();
            d.dismiss();
        }));
        disableHapticsTree(c);
        d.show();
    }

    /** 17: 登录 Steam Prompt Bottom Sheet */
    private void showSteamLoginPromptSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("登录 Steam", d));
        spacer(c, 8);
        c.addView(label("验证正版入库与浏览创意工坊需要先登录 Steam（各账号本机存档自动独立隔离）。你也可以直接从本地导入已有的正版游戏文件。", 13f, C_SUB, false));
        spacer(c, 16);

        c.addView(makeFullCtaButton("去登录 Steam", C_EMERALD, C_EMERALD_INK, null, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet(false);
        }));
        spacer(c, 10);
        c.addView(makeSheetBtn("从本地导入正版游戏文件", C_ELEVATED, C_CYAN_TEXT, () -> {
            d.dismiss();
            showGameFileImportSheet(game);
        }));
        disableHapticsTree(c);
        d.show();
    }

    private void showRealSteamLoginWebSheet(final boolean clearExistingSession) {
        final String previousSteamId = store.getSteamId64();
        CookieManager cm = CookieManager.getInstance();
        if (clearExistingSession) {
            store.signOutSteam();
            workshopResults.clear();
            cm.removeAllCookies(null);
            cm.flush();
            try { WebStorage.getInstance().deleteAllData(); } catch (Throwable ignored) {}
            rebuild();
        }

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("Steam 官方安全登录", d));
        spacer(c, 10);

        WebView wv = new WebView(this);
        wv.setHapticFeedbackEnabled(false);
        if (clearExistingSession) {
            wv.clearCache(true);
            wv.clearHistory();
        }
        WebSettings ws = wv.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        cm.setAcceptCookie(true);
        cm.setAcceptThirdPartyCookies(wv, true);

        wv.setWebViewClient(new WebViewClient() {
            @Override
            public void onPageFinished(WebView view, String url) {
                String cookies = cm.getCookie("https://steamcommunity.com");
                if (cookies != null && cookies.contains("steamLoginSecure=")) {
                    store.saveSteamSessionFromCookies(cookies, view.getTitle());
                    String newSid = store.getSteamId64();
                    if (store.isSteamSignedIn() && newSid != null) {
                        if (previousSteamId != null && !previousSteamId.equals(newSid)) {
                            workshopResults.clear();
                        }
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
        disableHapticsTree(c);
        d.show();
    }

    /** 18: 当前账号未拥有这款游戏 Bottom Sheet */
    private void showNotOwnedSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("当前账号未拥有这款游戏", d));
        spacer(c, 8);
        c.addView(label("请确认登录的是购买了《" + game.titleZh + "》的 Steam 账号，或在「导入与设置」中从本地导入正版游戏文件。", 13f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("查看 Steam 商店", C_ELEVATED, C_CYAN_TEXT, () -> {
            d.dismiss();
            openSteamStore(game.appId);
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View sw = makeSheetBtn("切换账号", C_EMERALD, C_EMERALD_INK, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet(true);
        });
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        slp.leftMargin = dp(10);
        btns.addView(sw, slp);
        c.addView(btns);
        disableHapticsTree(c);
        d.show();
    }

    private void showAccountManageSheet() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(store.getSteamAccountLabel(), d));
        spacer(c, 6);
        c.addView(label("切换或退出账号不会删除手机上已安装的游戏与各账号独立本地存档。", 12.5f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("切换账号", C_ELEVATED, C_CYAN_TEXT, () -> {
            d.dismiss();
            showRealSteamLoginWebSheet(true);
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View out = makeSheetBtn("退出登录", 0xFF2C1518, C_DANGER, () -> {
            store.signOutSteam();
            workshopResults.clear();
            CookieManager.getInstance().removeAllCookies(null);
            CookieManager.getInstance().flush();
            try { WebStorage.getInstance().deleteAllData(); } catch (Throwable ignored) {}
            d.dismiss();
            rebuild();
            toast("已退出当前 Steam 账号");
        });
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(0, dp(46), 1f);
        olp.leftMargin = dp(10);
        btns.addView(out, olp);
        c.addView(btns);
        disableHapticsTree(c);
        d.show();
    }

    private void showInAppWebSheet(String title, String url) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(title, d));
        spacer(c, 8);

        WebView wv = new WebView(this);
        wv.setHapticFeedbackEnabled(false);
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
        disableHapticsTree(c);
        d.show();
    }

    private void showInfoSheet(String title, String text) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose(title, d));
        spacer(c, 10);
        c.addView(label(text, 13.5f, C_SUB, false));
        spacer(c, 18);
        c.addView(makeSheetBtn("关闭", C_ELEVATED, C_INK, d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    // =========================================================================
    // SAF File Pickers & Export Share
    // =========================================================================
    private void openSystemArchivePicker(int reqCode) {
        pendingPickAppId = selectedAppId;
        pendingPickAccountKey = store.currentAccountKey();
        Intent pick = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        pick.addCategory(Intent.CATEGORY_OPENABLE);
        pick.setType("*/*");
        pick.putExtra(Intent.EXTRA_MIME_TYPES, new String[]{
                "application/zip",
                "application/x-zip-compressed",
                "application/json",
                "application/octet-stream",
                "*/*"
        });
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

    private void exportLegacyBackupsFlow(SteaMuxCatalogAndStore.GameSpec game) {
        bgPool.execute(() -> {
            try {
                File zip = store.exportUnassignedLegacyBackupsToZip(game.appId);
                uiHandler.post(() -> {
                    if (zip == null) {
                        toast("未发现可导出的旧版未绑定备份");
                        return;
                    }
                    Uri uri = SteaMuxApkFileProvider.uriForFile(this, zip);
                    Intent share = new Intent(Intent.ACTION_SEND);
                    share.setType("application/zip");
                    share.putExtra(Intent.EXTRA_STREAM, uri);
                    share.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                    startActivity(Intent.createChooser(share, "导出旧版未绑定备份"));
                });
            } catch (Exception e) {
                uiHandler.post(() -> toast("导出旧版备份失败：" + e.getMessage()));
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
        final int targetAppId = pendingPickAppId;
        final String expectedAcct = pendingPickAccountKey != null ? pendingPickAccountKey : store.currentAccountKey();

        if (requestCode == REQ_PICK_MOD_ZIP) {
            bgPool.execute(() -> {
                try {
                    String name = store.importModZip(targetAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast("已导入 Mod：" + name);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("导入 Mod 失败：" + e.getMessage()));
                }
            });
        } else if (requestCode == REQ_PICK_SAVE_ZIP) {
            if (!expectedAcct.equals(store.currentAccountKey())) {
                toast("选择文件期间 Steam 账号已切换，请重新选择存档文件");
                return;
            }
            bgPool.execute(() -> {
                try {
                    SteaMuxCatalogAndStore.ZipSaveInspection info = store.inspectSaveZipForAccount(targetAppId, expectedAcct, uri);
                    uiHandler.post(() -> {
                        if (!expectedAcct.equals(store.currentAccountKey())) {
                            info.discardSnapshot();
                            toast("校验期间 Steam 账号已切换，已取消导入");
                            return;
                        }
                        showSaveImportConfirmSheet(targetAppId, expectedAcct, uri, info);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("存档校验未通过：" + e.getMessage()));
                }
            });
        } else if (requestCode == REQ_PICK_GAME_ZIP) {
            bgPool.execute(() -> {
                try {
                    String summary = store.importGameZip(targetAppId, uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast(summary);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("导入游戏文件失败：" + e.getMessage()));
                }
            });
        } else if (requestCode == REQ_PICK_BROTATO_DLC) {
            bgPool.execute(() -> {
                try {
                    String summary = store.importBrotatoDlcArchive(uri);
                    uiHandler.post(() -> {
                        rebuild();
                        toast(summary);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast("合并 DLC 失败：" + e.getMessage()));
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
    // Zero-Haptics UI Building Blocks
    // =========================================================================
    private static void disableHapticsTree(View v) {
        if (v == null) return;
        v.setHapticFeedbackEnabled(false);
        if (v instanceof ViewGroup) {
            ViewGroup vg = (ViewGroup) v;
            int n = vg.getChildCount();
            for (int i = 0; i < n; i++) {
                disableHapticsTree(vg.getChildAt(i));
            }
        }
    }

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
        tv.setHapticFeedbackEnabled(false);
        tv.setText(text);
        tv.setTextSize(sp);
        tv.setTextColor(color);
        if (bold) tv.setTypeface(Typeface.DEFAULT_BOLD);
        return tv;
    }

    private TextView sectionTitle(String text) {
        return label(text, 12.5f, C_SUB, true);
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
        l.setHapticFeedbackEnabled(false);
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

    private View iconWell(SteaMuxIcons.Kind kind, int wellBg, int tint, int borderColor) {
        FrameLayout f = new FrameLayout(this);
        f.setBackground(box(wellBg, 11, borderColor, borderColor != 0 ? 1 : 0));
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(19), dp(19), Gravity.CENTER);
        f.addView(new SteaMuxIcons(this, kind, tint, 1.75f), lp);
        f.setLayoutParams(new LinearLayout.LayoutParams(dp(38), dp(38)));
        return f;
    }

    /** Mockups 02 right, 04 left, 06 left: "< BackText" link above large bold page title */
    private View buildTopPageHeader(String backText, String bigTitle, Runnable onBack) {
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);

        LinearLayout backRow = new LinearLayout(this);
        backRow.setHapticFeedbackEnabled(false);
        backRow.setOrientation(LinearLayout.HORIZONTAL);
        backRow.setGravity(Gravity.CENTER_VERTICAL);
        backRow.setPadding(0, dp(2), dp(12), dp(8));
        backRow.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.BACK, C_INK, 16));
        TextView bt = label(backText, 14f, C_INK, true);
        bt.setPadding(dp(4), 0, 0, 0);
        backRow.addView(bt);
        backRow.setOnClickListener(v -> onBack.run());
        col.addView(backRow, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        col.addView(label(bigTitle, 25.5f, C_INK, true));
        return col;
    }

    private View makeBorderlessSubRow(SteaMuxIcons.Kind icon, String title, String sub, String rightVal, Runnable onTap) {
        LinearLayout row = new LinearLayout(this);
        row.setHapticFeedbackEnabled(false);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(16), dp(14), dp(16), dp(14));
        row.addView(SteaMuxIcons.create(this, icon, 0xFFCBD5E1, 20));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(13), 0, dp(8), 0);
        tc.addView(label(title, 15f, C_INK, true));
        tc.addView(label(sub, 12f, C_SUB, false));
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        if (rightVal != null && !rightVal.isEmpty()) {
            TextView rv = label(rightVal, 12.5f, C_SUB, false);
            rv.setPadding(0, 0, dp(5), 0);
            row.addView(rv);
        }
        row.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 15));
        row.setOnClickListener(v -> onTap.run());
        return row;
    }

    private View makeSwitchWidget(boolean on, Runnable onToggle) {
        FrameLayout track = new FrameLayout(this);
        track.setHapticFeedbackEnabled(false);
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
        b.setHapticFeedbackEnabled(false);
        b.setOrientation(LinearLayout.HORIZONTAL);
        b.setGravity(Gravity.CENTER);
        b.setBackground(box(bg, 14, 0, 0));
        b.setMinimumHeight(dp(52));
        if (icon != null) {
            b.addView(SteaMuxIcons.create(this, icon, fg, 17));
        }
        TextView tv = label(text, 16.5f, fg, true);
        if (icon != null) tv.setPadding(dp(8), 0, 0, 0);
        b.addView(tv);
        b.setOnClickListener(v -> onTap.run());
        return b;
    }

    private View makeSheetBtn(String text, int bg, int fg, Runnable onTap) {
        TextView tv = label(text, 15f, fg, true);
        tv.setHapticFeedbackEnabled(false);
        tv.setGravity(Gravity.CENTER);
        tv.setBackground(box(bg, 12, 0, 0));
        tv.setMinimumHeight(dp(46));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makePillBtn(String text, int bg, int fg, Runnable onTap) {
        TextView tv = label(text, 13f, fg, true);
        tv.setHapticFeedbackEnabled(false);
        tv.setPadding(dp(14), dp(8), dp(14), dp(8));
        tv.setBackground(box(bg, 11, 0, 0));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makeCyanOutlinePill(String text, Runnable onTap) {
        TextView tv = label(text, 12.5f, C_CYAN_TEXT, true);
        tv.setHapticFeedbackEnabled(false);
        tv.setPadding(dp(13), dp(6), dp(13), dp(6));
        tv.setBackground(box(C_CYAN_PILL_BG, 99, 0xFF285F8E, 1));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    /** Mockup 01: Filter pill with dark-cyan #0E2439 fill + #38BDF8 border when selected */
    private View makeChip(String text, boolean selected, Runnable onTap) {
        TextView tv = label(text, 13f, selected ? C_CYAN_TEXT : C_SUB, selected);
        tv.setHapticFeedbackEnabled(false);
        tv.setPadding(dp(15), dp(7), dp(15), dp(7));
        tv.setBackground(box(
                selected ? C_CYAN_PILL_BG : 0xFF0B121B,
                99,
                selected ? C_CYAN : C_BORDER,
                1));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View makeSegBtn(String text, boolean active, Runnable onTap) {
        TextView tv = label(text, 13.5f, active ? C_CYAN_TEXT : C_SUB, true);
        tv.setHapticFeedbackEnabled(false);
        tv.setGravity(Gravity.CENTER);
        tv.setBackground(box(active ? 0xFF102A42 : Color.TRANSPARENT, 9, active ? 0xFF2B5B84 : 0, active ? 1 : 0));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private void toast(String msg) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show();
    }
}
