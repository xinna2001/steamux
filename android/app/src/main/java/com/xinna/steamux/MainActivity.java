package com.xinna.steamux;

import android.animation.Animator;
import android.animation.AnimatorListenerAdapter;
import android.animation.ValueAnimator;
import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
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
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.ViewOutlineProvider;
import android.view.ViewTreeObserver;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.view.animation.PathInterpolator;
import android.webkit.CookieManager;
import android.webkit.DownloadListener;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebStorage;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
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
    private SteaMuxNexusClient nexusClient;
    private Screen currentScreen = Screen.LIBRARY;
    private int selectedAppId = SteaMuxCatalogAndStore.APP_STS2;
    private int pendingPickAppId = SteaMuxCatalogAndStore.APP_STS2;
    private String pendingPickAccountKey = "local";
    private boolean browseNexusTab = false;
    private String workshopQuery = "";
    private int workshopSortMode = SteaMuxCatalogAndStore.WS_SORT_TREND;
    private int workshopPage = 1;
    private int workshopTotalCount = 0;
    private List<SteaMuxCatalogAndStore.WorkshopEntry> workshopResults = new ArrayList<>();
    private boolean workshopLoading = false;
    private boolean workshopLoadingMore = false;
    private boolean workshopNeedsSteamLogin = false;
    private boolean workshopLoadMoreFailed = false;
    private String workshopLoadMoreErrorReason = null;
    private int workshopSortScrollX = 0;
    private String nexusQuery = "";
    private int nexusSortMode = SteaMuxNexusClient.SORT_ENDORSEMENTS;
    private int nexusOffset = 0;
    private int nexusTotalCount = 0;
    private List<SteaMuxNexusClient.NexusModEntry> nexusResults = new ArrayList<>();
    private boolean nexusLoading = false;
    private boolean nexusLoadingMore = false;
    private boolean nexusLoadMoreFailed = false;
    private String nexusLoadMoreErrorReason = null;
    private int nexusSortScrollX = 0;
    private String nexusError = null;
    private LinearLayout activeBrowseListCard = null;
    private TextView activeBrowseLoadMoreBtn = null;

    // Shared-element card <-> fullscreen hero transition & exact scroll restoration
    private FrameLayout rootOverlayHost;
    private ScrollView activePageScrollView;
    private Screen lastRenderedScreen = Screen.LIBRARY;
    private int savedLibraryScrollY = 0;
    private int savedBrowseModsScrollY = 0;
    private final java.util.Map<Integer, WeakReference<View>> libraryCardViews = new java.util.HashMap<>();
    private final java.util.Map<Integer, Integer> libraryCardRadiiDp = new java.util.HashMap<>();
    private WeakReference<View> libraryFeaturedBannerView = new WeakReference<>(null);
    private boolean openedFromFeaturedBanner = false;
    private boolean heroTransitionInFlight = false;
    private long transitionTouchGuardUntilUptimeMs = 0L;
    private ValueAnimator activeHeroAnimator = null;
    private final Set<Integer> failedDownloadApps = new HashSet<>();

    // STS2 runtime download state
    private boolean downloadingEngine = false;
    private double downloadFraction = 0.0;
    private String downloadBytesLabel = "";
    private boolean[] downloadCancelFlag = new boolean[]{false};
    private File pendingEngineApkFile = null;
    private long engineStampBeforeInstall = -1L;

    // SteaMux ARMux-grade self-updater state
    private SteaMuxSelfUpdater.ReleaseInfo selfUpdateInfo = null;
    private String selfUpdateError = null;
    private boolean selfUpdateCheckedOnce = false;
    private boolean checkingSelfUpdate = false;
    private boolean downloadingSelfUpdate = false;
    private int selfUpdatePercent = 0;
    private final java.util.Map<Integer, Boolean> verifiedUpToDateApps = new java.util.HashMap<>();

    // Android 15 (API 35) edge-to-edge system bar insets & gesture-safe single-step back navigation
    private int topSystemInsetPx = 0;
    private int bottomSystemInsetPx = 0;
    private int leftSystemInsetPx = 0;
    private int rightSystemInsetPx = 0;
    private int leftSystemGestureInsetPx = 0;
    private int rightSystemGestureInsetPx = 0;
    private float edgeSwipeStartX = -1f;
    private float edgeSwipeStartY = 0f;
    private boolean edgeSwipeTracking = false;
    private long lastInAppBackUptimeMs = 0L;
    private Dialog activeModalDialog = null;
    private Object registeredBackCallback = null;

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

    void openSteamLoginCardFromAdbTour(boolean offlinePreview) {
        if (!isFinishing() && !isDestroyed()) {
            showSteamLoginCardSheet(false, offlinePreview);
        }
    }

    void openSelfUpdateCardFromAdbTour() {
        if (!isFinishing() && !isDestroyed()) {
            showSelfUpdateSheet(selfUpdateInfo);
        }
    }

    void openWorkshopPreviewFromAdbTour() {
        if (isFinishing() || isDestroyed() || store.isSteamSignedIn()) return;
        selectedAppId = SteaMuxCatalogAndStore.APP_STS2;
        browseNexusTab = false;
        workshopSortMode = SteaMuxCatalogAndStore.WS_SORT_TREND;
        workshopPage = 1;
        workshopNeedsSteamLogin = false;
        workshopLoading = false;
        workshopLoadingMore = false;
        workshopLoadMoreFailed = false;
        List<SteaMuxCatalogAndStore.WorkshopEntry> sample = new ArrayList<>();
        sample.add(new SteaMuxCatalogAndStore.WorkshopEntry(
                "3428910011",
                "BaseLib · 尖塔 2 模组核心前置",
                "提供自定义卡牌、遗物、药水与人物注册接口，几乎所有《杀戮尖塔 2》模组的必备依赖框架。",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3428910011",
                "",
                "提供自定义卡牌、遗物、药水与人物注册接口，支持 Godot 4.5.1 Mono 移动端直连挂载。",
                4_820_000L,
                128_400L,
                0.98f,
                1772000000L,
                java.util.Arrays.asList("前置框架", "代码模组"),
                java.util.Collections.<String>emptyList()));
        sample.add(new SteaMuxCatalogAndStore.WorkshopEntry(
                "3429150220",
                "Minty Spire 2 · 战斗数值与速通增强",
                "实时汇总回合总伤害、敌人意图合计、遗物触发计数与快捷重开，零遮挡适配触控手势。",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3429150220",
                "",
                "实时汇总回合总伤害、敌人意图合计、遗物触发计数与快捷重开。",
                2_150_000L,
                86_900L,
                0.97f,
                1772100000L,
                java.util.Arrays.asList("界面增强", "辅助信息"),
                java.util.Collections.singletonList("3428910011")));
        sample.add(new SteaMuxCatalogAndStore.WorkshopEntry(
                "3429880412",
                "Relic Stats · 遗物收益统计面板",
                "记录整局每件遗物累计回复、格挡、额外伤害与金币收益，悬停或轻点即可查看明细。",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3429880412",
                "",
                "记录整局每件遗物累计回复、格挡、额外伤害与金币收益。",
                1_460_000L,
                54_200L,
                0.96f,
                1772200000L,
                java.util.Arrays.asList("数据统计", "遗物"),
                java.util.Collections.singletonList("3428910011")));
        workshopResults = sample;
        workshopTotalCount = 48;
        currentScreen = Screen.BROWSE_MODS;
        rebuild();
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
        SteaMuxArtworkLoader.warmBundledArtwork(this);
        store = new SteaMuxCatalogAndStore(this);
        nexusClient = new SteaMuxNexusClient(this);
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
            workshopSortMode = savedInstanceState.getInt("state_workshop_sort", SteaMuxCatalogAndStore.WS_SORT_TREND);
            nexusQuery = savedInstanceState.getString("state_nexus_query", "");
            nexusSortMode = savedInstanceState.getInt("state_nexus_sort", SteaMuxNexusClient.SORT_ENDORSEMENTS);
            savedLibraryScrollY = savedInstanceState.getInt("state_library_scroll_y", 0);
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
        if (currentScreen == Screen.LIBRARY && activePageScrollView != null) {
            savedLibraryScrollY = activePageScrollView.getScrollY();
        }
        outState.putString("state_screen", currentScreen.name());
        outState.putInt("state_selected_app_id", selectedAppId);
        outState.putInt("state_pending_pick_app_id", pendingPickAppId);
        outState.putString("state_pending_pick_acct", pendingPickAccountKey);
        outState.putBoolean("state_browse_nexus", browseNexusTab);
        outState.putString("state_workshop_query", workshopQuery != null ? workshopQuery : "");
        outState.putInt("state_workshop_sort", workshopSortMode);
        outState.putString("state_nexus_query", nexusQuery != null ? nexusQuery : "");
        outState.putInt("state_nexus_sort", nexusSortMode);
        outState.putInt("state_library_scroll_y", savedLibraryScrollY);
    }

    @Override
    protected void onResume() {
        super.onResume();
        activeTourInstance = new WeakReference<>(this);
        // Returning from the installer is not proof of an update to the game or its mods.
        if (engineStampBeforeInstall >= 0L) {
            long before = engineStampBeforeInstall;
            engineStampBeforeInstall = -1L;
            if (engineInstallStamp() > before) {
                toast("《杀戮尖塔 2》运行器已安装就绪");
            }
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

    private boolean canNavigateBackInApp() {
        return currentScreen != Screen.LIBRARY;
    }

    private void syncPredictiveBackRegistration() {
        if (Build.VERSION.SDK_INT >= 33) {
            boolean needInAppBack = canNavigateBackInApp();
            if (needInAppBack && registeredBackCallback == null) {
                android.window.OnBackInvokedCallback cb = () -> navigateBackOneLevel(false);
                getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                        android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT, cb);
                registeredBackCallback = cb;
            } else if (!needInAppBack && registeredBackCallback != null) {
                getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback(
                        (android.window.OnBackInvokedCallback) registeredBackCallback);
                registeredBackCallback = null;
            }
        }
    }

    private boolean isSystemGestureNavigationActive() {
        if (leftSystemGestureInsetPx > 0 || rightSystemGestureInsetPx > 0) {
            return true;
        }
        try {
            return Settings.Secure.getInt(getContentResolver(), "navigation_mode", 0) == 2;
        } catch (Throwable ignored) {
            return false;
        }
    }

    private void navigateBackOneLevel(boolean fromCustomSwipe) {
        long now = android.os.SystemClock.uptimeMillis();
        if (now - lastInAppBackUptimeMs < 240L) {
            return;
        }
        switch (currentScreen) {
            case BROWSE_MODS:
                lastInAppBackUptimeMs = now;
                currentScreen = Screen.MOD_CONFIG;
                rebuild();
                return;
            case MOD_CONFIG:
            case IMPORT_AND_SETTINGS:
                lastInAppBackUptimeMs = now;
                currentScreen = Screen.GAME_DETAIL;
                rebuild();
                return;
            case GAME_DETAIL:
                if (heroTransitionInFlight) return;
                lastInAppBackUptimeMs = now;
                closeDetailToLibrary();
                return;
            case ACCOUNT_AND_SETTINGS:
                lastInAppBackUptimeMs = now;
                currentScreen = Screen.LIBRARY;
                rebuild();
                return;
            default:
                if (!fromCustomSwipe) {
                    super.onBackPressed();
                }
        }
    }

    @Override
    public void onBackPressed() {
        navigateBackOneLevel(false);
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        // Block rapid second-tap bleed-through onto newly swapped detail/library action rows while card morph settles!
        if (heroTransitionInFlight || android.os.SystemClock.uptimeMillis() < transitionTouchGuardUntilUptimeMs) {
            edgeSwipeTracking = false;
            return true;
        }
        // When Android System Gesture Navigation (navigation_mode == 2) is active, Android's own left/right
        // edge back gesture already dispatches onBackPressed / OnBackInvokedCallback once! Running a second
        // custom left-edge swipe detector simultaneously caused 1 swipe to pop 2 levels (e.g. Detail -> Desktop).
        if (ev != null
                && !isSystemGestureNavigationActive()
                && (activeModalDialog == null || !activeModalDialog.isShowing())
                && currentScreen != Screen.LIBRARY
                && currentScreen != Screen.ACCOUNT_AND_SETTINGS) {
            int action = ev.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN) {
                if (ev.getX() <= dp(28)) {
                    edgeSwipeTracking = true;
                    edgeSwipeStartX = ev.getX();
                    edgeSwipeStartY = ev.getY();
                } else {
                    edgeSwipeTracking = false;
                }
            } else if (action == MotionEvent.ACTION_MOVE && edgeSwipeTracking) {
                float dx = ev.getX() - edgeSwipeStartX;
                float dy = Math.abs(ev.getY() - edgeSwipeStartY);
                if (dy > dp(44) && dy > dx) {
                    edgeSwipeTracking = false;
                } else if (dx >= dp(64) && dy <= dx * 0.65f) {
                    edgeSwipeTracking = false;
                    MotionEvent cancel = MotionEvent.obtain(ev);
                    cancel.setAction(MotionEvent.ACTION_CANCEL);
                    super.dispatchTouchEvent(cancel);
                    cancel.recycle();
                    navigateBackOneLevel(true);
                    return true;
                }
            } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                edgeSwipeTracking = false;
            }
        } else {
            edgeSwipeTracking = false;
        }
        return super.dispatchTouchEvent(ev);
    }

    private void handleDeepLink(Intent intent) {
        if (intent == null || intent.getData() == null) return;
        final Uri uri = intent.getData();
        if ("nxm".equalsIgnoreCase(uri.getScheme())) {
            String host = uri.getHost();
            if ("cardsurvivalfantasyforest".equalsIgnoreCase(host)) {
                selectedAppId = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;
            } else {
                selectedAppId = SteaMuxCatalogAndStore.APP_STARDEW;
            }
            currentScreen = Screen.BROWSE_MODS;
            browseNexusTab = true;
            rebuild();
            handleIncomingNxmUri(selectedAppId, uri);
        } else if ("steamux".equalsIgnoreCase(uri.getScheme()) && "import".equalsIgnoreCase(uri.getHost())) {
            String appParam = uri.getQueryParameter("app_id");
            if (appParam != null) {
                try { selectedAppId = Integer.parseInt(appParam); } catch (NumberFormatException ignored) {}
            }
            currentScreen = Screen.IMPORT_AND_SETTINGS;
            rebuild();
        }
    }

    private void handleIncomingNxmUri(final int appId, final Uri nxmUri) {
        int parsedModId = 0;
        List<String> segs = nxmUri.getPathSegments();
        if (segs != null && segs.size() >= 2 && "mods".equalsIgnoreCase(segs.get(0))) {
            try { parsedModId = Integer.parseInt(segs.get(1)); } catch (NumberFormatException ignored) {}
        }
        final int modId = parsedModId;
        if (!nexusClient.getAccountStatus().authorized) {
            toast("已收到 Nexus 模组链接，请先绑定账号以自动接收安装");
            showNexusAuthSheet();
            return;
        }
        toast("正在自动接收并安装 Nexus 模组...");
        bgPool.execute(() -> {
            try {
                File zip = nexusClient.downloadViaNexusApiIfPossible(appId, modId, nxmUri);
                if (zip == null) {
                    throw new java.io.IOException("无法获取 Nexus 下载地址，请检查网络或重新点击下载");
                }
                final String installedName = store.importModZipFile(appId, zip, "Nexus Mods", modId);
                zip.delete();
                final String msg = formatModInstalledToast(appId, installedName);
                uiHandler.post(() -> {
                    rebuild();
                    toast(msg);
                });
            } catch (Exception e) {
                uiHandler.post(() -> toast(formatModActionFailure("模组安装未完成：", e)));
            }
        });
    }

    private static String formatModActionFailure(String prefix, Exception e) {
        String msg = e != null && e.getMessage() != null ? e.getMessage() : "未知错误";
        if (SteaMuxCatalogAndStore.MOD_RECOVERY_PENDING_MESSAGE.equals(msg)) {
            return msg;
        }
        return prefix + msg;
    }

    private String formatModInstalledToast(int appId, String displayName) {
        boolean masterOn = store.isModsMasterEnabled(appId);
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(appId);
        String warn = null;
        boolean foundAny = false;
        boolean anyEnabled = false;
        for (SteaMuxCatalogAndStore.ModItem m : mods) {
            if (m.name.equals(displayName)) {
                foundAny = true;
                if (m.enabled) anyEnabled = true;
                if (warn == null && m.issueWarning != null) warn = m.issueWarning;
            }
        }
        if (!masterOn) {
            return "已安装 Mod：" + displayName + "（当前总开关已关闭，开启后生效）";
        }
        if (warn != null) {
            return "已安装 Mod：" + displayName + "（" + warn + "）";
        }
        if (foundAny && !anyEnabled) {
            return "已更新 Mod：" + displayName + "（保持未启用状态）";
        }
        return "已安装并启用：" + displayName;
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

    private Runnable activeSelfUpdateCardRefresh = null;
    private Runnable pendingSelfUpdateCallback = null;

    private void triggerSilentSelfUpdateCheck(final boolean userInitiated) {
        triggerSelfUpdateCheckInternal(userInitiated, null);
    }

    private void triggerSelfUpdateCheckInternal(final boolean userInitiated, final Runnable onCompleteUi) {
        if (checkingSelfUpdate) {
            if (onCompleteUi != null) {
                pendingSelfUpdateCallback = onCompleteUi;
            }
            return;
        }
        checkingSelfUpdate = true;
        pendingSelfUpdateCallback = onCompleteUi;
        if (userInitiated) {
            selfUpdateError = null;
            rebuild();
        }

        SteaMuxSelfUpdater.checkForUpdates(this, (info, error) -> {
            checkingSelfUpdate = false;
            if (info != null) {
                selfUpdateInfo = info;
                selfUpdateError = null;
                selfUpdateCheckedOnce = true;
            } else if (userInitiated) {
                selfUpdateError = "连不上更新源，请检查网络后重试。";
            }
            rebuild();
            if (activeSelfUpdateCardRefresh != null) {
                activeSelfUpdateCardRefresh.run();
            }
            Runnable cb = pendingSelfUpdateCallback;
            pendingSelfUpdateCallback = null;
            if (cb != null) {
                cb.run();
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

        // Android 15 (API 35) forces edge-to-edge on targetSdk 35: apply status bar + nav bar + cutout + systemGesture insets!
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            int top, bottom, left, right;
            int gestLeft = 0, gestRight = 0;
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets sys = insets.getInsets(
                        WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                android.graphics.Insets gest = insets.getInsets(WindowInsets.Type.systemGestures());
                top = sys.top;
                bottom = sys.bottom;
                left = sys.left;
                right = sys.right;
                gestLeft = gest.left;
                gestRight = gest.right;
            } else {
                top = insets.getSystemWindowInsetTop();
                bottom = insets.getSystemWindowInsetBottom();
                left = insets.getSystemWindowInsetLeft();
                right = insets.getSystemWindowInsetRight();
                if (Build.VERSION.SDK_INT >= 29) {
                    android.graphics.Insets gest = insets.getSystemGestureInsets();
                    gestLeft = gest.left;
                    gestRight = gest.right;
                }
            }
            leftSystemGestureInsetPx = gestLeft;
            rightSystemGestureInsetPx = gestRight;
            if (top != topSystemInsetPx || bottom != bottomSystemInsetPx
                    || left != leftSystemInsetPx || right != rightSystemInsetPx) {
                topSystemInsetPx = top;
                bottomSystemInsetPx = bottom;
                leftSystemInsetPx = left;
                rightSystemInsetPx = right;
                applySystemInsetsToShell();
                if (currentScreen == Screen.GAME_DETAIL) {
                    rebuild();
                }
            }
            return insets;
        });

        rootOverlayHost = new FrameLayout(this);
        rootOverlayHost.setHapticFeedbackEnabled(false);
        rootOverlayHost.setBackgroundColor(C_CANVAS);
        rootOverlayHost.addView(root, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        setContentView(rootOverlayHost);
        disableHapticsTree(rootOverlayHost);
        rebuild();
    }

    private void applySystemInsetsToShell() {
        if (pageHost == null || bottomNav == null) return;
        boolean showTabs = currentScreen == Screen.LIBRARY || currentScreen == Screen.ACCOUNT_AND_SETTINGS;
        int topPad = (currentScreen == Screen.GAME_DETAIL) ? 0 : topSystemInsetPx;
        int bottomPad = showTabs ? 0 : bottomSystemInsetPx;
        pageHost.setPadding(leftSystemInsetPx, topPad, rightSystemInsetPx, bottomPad);
        bottomNav.setPadding(leftSystemInsetPx, 0, rightSystemInsetPx, bottomSystemInsetPx);
    }

    private void rebuild() {
        if (activePageScrollView != null) {
            if (lastRenderedScreen == Screen.LIBRARY) {
                savedLibraryScrollY = Math.max(0, activePageScrollView.getScrollY());
            } else if (lastRenderedScreen == Screen.BROWSE_MODS && currentScreen == Screen.BROWSE_MODS) {
                savedBrowseModsScrollY = Math.max(0, activePageScrollView.getScrollY());
            }
            // Detach scroll listener before removing old ScrollView so detached views never fire zombie callbacks!
            activePageScrollView.setOnScrollChangeListener(null);
        }
        if (currentScreen != Screen.BROWSE_MODS) {
            savedBrowseModsScrollY = 0;
        }

        syncPredictiveBackRegistration();
        liveInlineBar = null;
        liveInlinePctText = null;
        liveInlineSubText = null;
        activeBrowseListCard = null;
        activeBrowseLoadMoreBtn = null;
        pageHost.removeAllViews();

        boolean showTabs = currentScreen == Screen.LIBRARY || currentScreen == Screen.ACCOUNT_AND_SETTINGS;
        bottomNav.setVisibility(showTabs ? View.VISIBLE : View.GONE);
        applySystemInsetsToShell();
        if (showTabs) {
            buildBottomTabs();
        }

        final ScrollView scroll = new ScrollView(this);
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

        activePageScrollView = scroll;
        lastRenderedScreen = currentScreen;
        pageHost.addView(scroll);

        if (currentScreen == Screen.LIBRARY && savedLibraryScrollY > 0) {
            final int targetY = savedLibraryScrollY;
            scroll.getViewTreeObserver().addOnPreDrawListener(new ViewTreeObserver.OnPreDrawListener() {
                @Override
                public boolean onPreDraw() {
                    if (scroll.getViewTreeObserver().isAlive()) {
                        scroll.getViewTreeObserver().removeOnPreDrawListener(this);
                    }
                    scroll.scrollTo(0, targetY);
                    return true;
                }
            });
        } else if (currentScreen == Screen.BROWSE_MODS) {
            if (savedBrowseModsScrollY > 0) {
                final int targetModY = savedBrowseModsScrollY;
                scroll.getViewTreeObserver().addOnPreDrawListener(new ViewTreeObserver.OnPreDrawListener() {
                    @Override
                    public boolean onPreDraw() {
                        if (scroll.getViewTreeObserver().isAlive()) {
                            scroll.getViewTreeObserver().removeOnPreDrawListener(this);
                        }
                        scroll.scrollTo(0, targetModY);
                        return true;
                    }
                });
            }
            scroll.setOnScrollChangeListener((v, scrollX, scrollY, oldScrollX, oldScrollY) -> {
                if (v != activePageScrollView || !v.isAttachedToWindow()) return;
                if (currentScreen != Screen.BROWSE_MODS || scrollY <= oldScrollY || scroll.getChildCount() == 0) return;
                View child = scroll.getChildAt(0);
                int maxScroll = child.getHeight() - scroll.getHeight();
                if (maxScroll > dp(80) && scrollY >= maxScroll - dp(160)) {
                    if (!browseNexusTab) {
                        if (!workshopLoading && !workshopLoadingMore && !workshopLoadMoreFailed
                                && workshopResults.size() < workshopTotalCount) {
                            loadMoreWorkshopMods();
                        }
                    } else {
                        if (!nexusLoading && !nexusLoadingMore && !nexusLoadMoreFailed
                                && nexusResults.size() < nexusTotalCount) {
                            loadMoreNexusMods();
                        }
                    }
                }
            });
        }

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
        libraryCardViews.clear();
        libraryCardRadiiDp.clear();
        libraryFeaturedBannerView = new WeakReference<>(null);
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

        bottomRow.addView(makePlayPillBtn(
                installed ? "继续玩" : "下载游戏",
                installed ? SteaMuxIcons.Kind.PLAY : SteaMuxIcons.Kind.DOWNLOAD,
                () -> openDetail(game.appId, frame, 18, true)));
        content.addView(bottomRow);

        frame.addView(content, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(heroH)));
        libraryFeaturedBannerView = new WeakReference<View>(frame);
        frame.setOnClickListener(v -> openDetail(game.appId, frame, 18, true));
        return frame;
    }

    private View makePlayPillBtn(String text, SteaMuxIcons.Kind iconKind, Runnable onTap) {
        LinearLayout b = new LinearLayout(this);
        b.setHapticFeedbackEnabled(false);
        b.setOrientation(LinearLayout.HORIZONTAL);
        b.setGravity(Gravity.CENTER);
        b.setPadding(dp(14), dp(8), dp(16), dp(8));
        b.setBackground(box(C_EMERALD, 99, 0, 0));
        b.addView(SteaMuxIcons.create(this, iconKind, C_EMERALD_INK, 13));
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

        libraryCardViews.put(game.appId, new WeakReference<View>(card));
        libraryCardRadiiDp.put(game.appId, 15);
        card.setOnClickListener(v -> openDetail(game.appId, card, 15));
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
        libraryCardViews.put(game.appId, new WeakReference<View>(sq));
        libraryCardRadiiDp.put(game.appId, 22);
        col.setOnClickListener(v -> openDetail(game.appId, sq, 22));
        return col;
    }

    private int computeDetailHeroStageHeightPx() {
        int screenHeightDp = Math.round(getResources().getDisplayMetrics().heightPixels
                / Math.max(1f, getResources().getDisplayMetrics().density));
        int stageHeightDp = Math.max(308, Math.min(436, Math.round(screenHeightDp * 0.455f)));
        return dp(stageHeightDp) + topSystemInsetPx;
    }

    private void openDetail(int appId, View sourceCard, int sourceRadiusDp) {
        openDetail(appId, sourceCard, sourceRadiusDp, false);
    }

    private void openDetail(int appId, View sourceCard, int sourceRadiusDp, boolean fromFeaturedBanner) {
        if (heroTransitionInFlight) return;
        openedFromFeaturedBanner = fromFeaturedBanner;
        if (currentScreen == Screen.LIBRARY && activePageScrollView != null) {
            savedLibraryScrollY = Math.max(0, activePageScrollView.getScrollY());
        }
        if (selectedAppId != appId) {
            workshopResults.clear();
            workshopQuery = "";
            workshopPage = 1;
            workshopTotalCount = 0;
            workshopLoading = false;
            workshopLoadingMore = false;
            workshopNeedsSteamLogin = false;
            workshopLoadMoreFailed = false;
            workshopSortScrollX = 0;
            nexusResults.clear();
            nexusQuery = "";
            nexusOffset = 0;
            nexusTotalCount = 0;
            nexusLoading = false;
            nexusLoadingMore = false;
            nexusLoadMoreFailed = false;
            nexusSortScrollX = 0;
            nexusError = null;
        }

        boolean canAnimate = ValueAnimator.areAnimatorsEnabled()
                && sourceCard != null
                && rootOverlayHost != null
                && rootOverlayHost.getWidth() > 0
                && sourceCard.getWidth() > 0
                && sourceCard.getHeight() > 0;

        float startX = 0f, startY = 0f, startW = 0f, startH = 0f;
        if (canAnimate) {
            int[] hostLoc = new int[2];
            int[] cardLoc = new int[2];
            rootOverlayHost.getLocationInWindow(hostLoc);
            sourceCard.getLocationInWindow(cardLoc);
            startX = cardLoc[0] - hostLoc[0];
            startY = cardLoc[1] - hostLoc[1];
            startW = sourceCard.getWidth();
            startH = sourceCard.getHeight();
        }

        transitionTouchGuardUntilUptimeMs = android.os.SystemClock.uptimeMillis() + (canAnimate ? 360L : 240L);
        selectedAppId = appId;
        currentScreen = Screen.GAME_DETAIL;
        rebuild();

        if (canAnimate) {
            runHeroMorphAnimation(
                    appId,
                    startX,
                    startY,
                    startW,
                    startH,
                    dp(sourceRadiusDp),
                    0f,
                    0f,
                    rootOverlayHost.getWidth(),
                    computeDetailHeroStageHeightPx(),
                    0f,
                    true,
                    300L,
                    null);
        }
    }

    private void closeDetailToLibrary() {
        if (heroTransitionInFlight) return;
        final int closingAppId = selectedAppId;
        final boolean returnToBanner = openedFromFeaturedBanner;
        openedFromFeaturedBanner = false;
        final int heroStageH = computeDetailHeroStageHeightPx();
        final boolean canAnimate = ValueAnimator.areAnimatorsEnabled()
                && rootOverlayHost != null
                && rootOverlayHost.getWidth() > 0;

        transitionTouchGuardUntilUptimeMs = android.os.SystemClock.uptimeMillis() + (canAnimate ? 300L : 200L);
        currentScreen = Screen.LIBRARY;
        rebuild();

        if (!canAnimate) return;
        heroTransitionInFlight = true;
        pageHost.getViewTreeObserver().addOnPreDrawListener(new ViewTreeObserver.OnPreDrawListener() {
            @Override
            public boolean onPreDraw() {
                if (pageHost.getViewTreeObserver().isAlive()) {
                    pageHost.getViewTreeObserver().removeOnPreDrawListener(this);
                }
                View resolvedTarget = null;
                int targetRadDp = 15;
                if (returnToBanner && libraryFeaturedBannerView != null) {
                    resolvedTarget = libraryFeaturedBannerView.get();
                    if (resolvedTarget != null) {
                        targetRadDp = 18;
                    }
                }
                if (resolvedTarget == null) {
                    WeakReference<View> ref = libraryCardViews.get(closingAppId);
                    resolvedTarget = ref != null ? ref.get() : null;
                    Integer targetRadObj = libraryCardRadiiDp.get(closingAppId);
                    if (targetRadObj != null) targetRadDp = targetRadObj;
                }
                final View targetCard = resolvedTarget;

                float endX, endY, endW, endH;
                if (targetCard != null && targetCard.getWidth() > 0 && targetCard.getHeight() > 0) {
                    int[] hostLoc = new int[2];
                    int[] cardLoc = new int[2];
                    rootOverlayHost.getLocationInWindow(hostLoc);
                    targetCard.getLocationInWindow(cardLoc);
                    endX = cardLoc[0] - hostLoc[0];
                    endY = cardLoc[1] - hostLoc[1];
                    endW = targetCard.getWidth();
                    endH = targetCard.getHeight();
                    targetCard.setAlpha(0f);
                } else {
                    endW = rootOverlayHost.getWidth() * 0.44f;
                    endH = endW * 1.45f;
                    endX = (rootOverlayHost.getWidth() - endW) * 0.5f;
                    endY = rootOverlayHost.getHeight() * 0.35f;
                }

                runHeroMorphAnimation(
                        closingAppId,
                        0f,
                        0f,
                        rootOverlayHost.getWidth(),
                        heroStageH,
                        0f,
                        endX,
                        endY,
                        endW,
                        endH,
                        dp(targetRadDp),
                        false,
                        240L,
                        () -> {
                            if (targetCard != null) {
                                targetCard.setAlpha(1f);
                            }
                        });
                return true;
            }
        });
    }

    private void runHeroMorphAnimation(
            final int appId,
            final float startX,
            final float startY,
            final float startW,
            final float startH,
            final float startRadiusPx,
            final float endX,
            final float endY,
            final float endW,
            final float endH,
            final float endRadiusPx,
            final boolean expanding,
            final long durationMs,
            final Runnable onFinishedOptional
    ) {
        if (rootOverlayHost == null) {
            heroTransitionInFlight = false;
            if (onFinishedOptional != null) onFinishedOptional.run();
            return;
        }
        if (activeHeroAnimator != null) {
            activeHeroAnimator.cancel();
            activeHeroAnimator = null;
        }
        heroTransitionInFlight = true;

        final float[] currentRadiusPx = new float[]{startRadiusPx};
        final FrameLayout morphLayer = new FrameLayout(this);
        morphLayer.setHapticFeedbackEnabled(false);
        morphLayer.setClickable(true);
        morphLayer.setBackgroundColor(C_CARD);
        morphLayer.setClipToOutline(true);
        morphLayer.setOutlineProvider(new ViewOutlineProvider() {
            @Override
            public void getOutline(View view, Outline outline) {
                outline.setRoundRect(0, 0, Math.max(1, view.getWidth()), Math.max(1, view.getHeight()), currentRadiusPx[0]);
            }
        });

        final ImageView posterIv = new ImageView(this);
        posterIv.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bindPosterCard(this, appId, posterIv);
        morphLayer.addView(posterIv, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        final ImageView heroIv = new ImageView(this);
        heroIv.setScaleType(ImageView.ScaleType.CENTER_CROP);
        heroIv.setAlpha(expanding ? 0f : 1f);
        SteaMuxArtworkLoader.bind(this, appId, true, heroIv);
        morphLayer.addView(heroIv, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        final FrameLayout.LayoutParams mlp = new FrameLayout.LayoutParams(
                Math.max(1, Math.round(startW)), Math.max(1, Math.round(startH)));
        mlp.leftMargin = Math.round(startX);
        mlp.topMargin = Math.round(startY);
        rootOverlayHost.addView(morphLayer, mlp);

        if (expanding && pageHost != null) {
            pageHost.setAlpha(0.18f);
        }

        ValueAnimator anim = ValueAnimator.ofFloat(0f, 1f);
        anim.setDuration(durationMs);
        anim.setInterpolator(expanding
                ? new PathInterpolator(0.22f, 1f, 0.36f, 1f)
                : new PathInterpolator(0.32f, 0f, 0.2f, 1f));
        anim.addUpdateListener(va -> {
            float t = (Float) va.getAnimatedValue();
            float curX = startX + (endX - startX) * t;
            float curY = startY + (endY - startY) * t;
            float curW = startW + (endW - startW) * t;
            float curH = startH + (endH - startH) * t;
            currentRadiusPx[0] = startRadiusPx + (endRadiusPx - startRadiusPx) * t;
            mlp.width = Math.max(1, Math.round(curW));
            mlp.height = Math.max(1, Math.round(curH));
            mlp.leftMargin = Math.round(curX);
            mlp.topMargin = Math.round(curY);
            morphLayer.setLayoutParams(mlp);
            morphLayer.invalidateOutline();
            heroIv.setAlpha(expanding ? t : (1f - t));
            if (expanding && pageHost != null) {
                pageHost.setAlpha(Math.min(1f, 0.18f + t * 0.82f));
            }
        });
        anim.addListener(new AnimatorListenerAdapter() {
            private boolean cleaned = false;
            private void finishOnce() {
                if (cleaned) return;
                cleaned = true;
                if (pageHost != null) pageHost.setAlpha(1f);
                if (morphLayer.getParent() instanceof ViewGroup) {
                    ((ViewGroup) morphLayer.getParent()).removeView(morphLayer);
                }
                activeHeroAnimator = null;
                heroTransitionInFlight = false;
                if (onFinishedOptional != null) onFinishedOptional.run();
            }
            @Override
            public void onAnimationEnd(Animator animation) {
                finishOnce();
            }
            @Override
            public void onAnimationCancel(Animator animation) {
                finishOnce();
            }
        });
        activeHeroAnimator = anim;
        anim.start();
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
        int stageHeightPx = dp(stageHeightDp) + topSystemInsetPx;

        ImageView heroImg = new ImageView(this);
        heroImg.setScaleType(ImageView.ScaleType.CENTER_CROP);
        SteaMuxArtworkLoader.bind(this, game.appId, true, heroImg);
        heroStage.addView(heroImg, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, stageHeightPx));

        View gradientOverlay = new View(this);
        gradientOverlay.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x22070C13, 0x66070C13, 0xD8070C13, C_CANVAS}));
        heroStage.addView(gradientOverlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, stageHeightPx));

        // Floating "< 游戏库" pill at top-left (>= 44dp hit target, dynamically offset below status bar on API 35!)
        LinearLayout backPill = new LinearLayout(this);
        backPill.setHapticFeedbackEnabled(false);
        backPill.setOrientation(LinearLayout.HORIZONTAL);
        backPill.setGravity(Gravity.CENTER_VERTICAL);
        backPill.setMinimumWidth(dp(88));
        backPill.setMinimumHeight(dp(44));
        backPill.setPadding(dp(14), dp(9), dp(16), dp(9));
        backPill.setBackground(box(0xBF0B121C, 99, 0x4D94A3B8, 1));
        backPill.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.BACK, C_INK, 15));
        TextView backTv = label("游戏库", 13f, C_INK, true);
        backTv.setPadding(dp(3), 0, 0, 0);
        backPill.addView(backTv);
        backPill.setOnClickListener(v -> closeDetailToLibrary());
        FrameLayout.LayoutParams backLp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START);
        backLp.leftMargin = dp(16);
        backLp.topMargin = dp(12) + topSystemInsetPx;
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
            String primaryLabel;
            SteaMuxIcons.Kind primaryIcon;
            if (installed) {
                primaryLabel = "开始游戏";
                primaryIcon = SteaMuxIcons.Kind.PLAY;
            } else if (sts2RunnerOnly) {
                primaryLabel = "导入正版游戏文件";
                primaryIcon = SteaMuxIcons.Kind.FOLDER_IMPORT;
            } else if (failedDownloadApps.contains(game.appId)) {
                primaryLabel = "重试下载";
                primaryIcon = SteaMuxIcons.Kind.UPDATE_SYNC;
            } else {
                primaryLabel = "下载游戏";
                primaryIcon = SteaMuxIcons.Kind.DOWNLOAD;
            }
            content.addView(makeFullCtaButton(primaryLabel, C_EMERALD, C_EMERALD_INK, primaryIcon,
                    () -> handlePrimaryPlayOrDownload(game)));
            if (!installed) {
                TextView cloudTip = label(
                        sts2RunnerOnly
                                ? "运行器已安装，导入正版 sts2.pck 与 sts2.dll 后即可直接开始游玩"
                                : "验证 Steam 入库或从「导入与设置」选择正版游戏压缩包即可安装",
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

        if (installed) {
            threeCard.addView(hairline());
            String verifiedText = store.describeVerifiedRightLabel(
                    game.appId, mods, Boolean.TRUE.equals(verifiedUpToDateApps.get(game.appId)));
            boolean alreadyCheckedUpToDate = verifiedText != null;
            if (!alreadyCheckedUpToDate) {
                verifiedUpToDateApps.remove(game.appId);
            }
            int updateItemCount = 1 + mods.size();
            String rightLabel = alreadyCheckedUpToDate ? verifiedText : (updateItemCount + " 项可检查");
            threeCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.UPDATE_SYNC, "一键更新", rightLabel, !alreadyCheckedUpToDate, true,
                    () -> showOneTapUpdateSheet(game)));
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
        failedDownloadApps.remove(game.appId);
        downloadingEngine = true;
        downloadFraction = 0.02;
        downloadBytesLabel = "正在核对正版入库与引擎镜像...";
        downloadCancelFlag = new boolean[]{false};
        rebuild();

        bgPool.execute(() -> {
            if (store.isSteamSignedIn() && !store.hasLocalGamePayload(game.appId)) {
                int own = store.checkSteamOwnershipOnline(game.appId);
                if (store.consumeSteamTokenExpiredFlag()) {
                    uiHandler.post(() -> {
                        downloadingEngine = false;
                        rebuild();
                        toast("Steam 登录凭证已过期，请重新登录");
                        showSteamLoginCardSheet(false, false);
                    });
                    return;
                }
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
                    failedDownloadApps.remove(game.appId);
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
                    failedDownloadApps.add(game.appId);
                    rebuild();
                    toast("下载未完成：" + e.getMessage());
                });
            }
        });
    }

    private long engineInstallStamp() {
        try {
            return getPackageManager().getPackageInfo(SteaMuxCatalogAndStore.STS2_ENGINE_PACKAGE, 0).lastUpdateTime;
        } catch (PackageManager.NameNotFoundException absent) {
            return 0L;
        } catch (RuntimeException unavailable) {
            return -1L;
        }
    }

    private void promptInstallDownloadedApk(File apkFile) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !getPackageManager().canRequestPackageInstalls()) {
            pendingEngineApkFile = apkFile;
            toast("请先允许 SteaMux 安装《杀戮尖塔 2》原生运行引擎");
            Intent perm = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName()));
            startActivityForResult(perm, REQ_INSTALL_ENGINE_APK);
            return;
        }
        Uri contentUri = SteaMuxApkFileProvider.uriForFile(this, apkFile);
        Intent install = new Intent(Intent.ACTION_VIEW);
        install.setDataAndType(contentUri, "application/vnd.android.package-archive");
        install.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        engineStampBeforeInstall = engineInstallStamp();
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
        phoneCard.addView(hairline());
        phoneCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.FOLDER_IMPORT, "导出游戏与模组目录",
                store.describeExportableGameAndMods(game.appId), false, true, () -> exportGameAndModsFlow(game)));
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
        spacer(body, 18);

        // Section 4: 空间与卸载管理（支持一键清空 Mod / 卸载游戏本体，默认保留本机存档）
        List<SteaMuxCatalogAndStore.ModItem> installedMods = store.listInstalledMods(game.appId);
        boolean hasGamePayload = store.isInstalled(game.appId) || store.measureGameFilesBytes(game.appId) > 0;
        body.addView(sectionTitle("空间与卸载管理（默认保留存档）"));
        spacer(body, 8);
        LinearLayout cleanCard = cardGroup();
        cleanCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.PUZZLE, "一键清空全部 Mod",
                installedMods.isEmpty() ? "暂无已装 Mod" : ("共 " + installedMods.size() + " 个"),
                false, !installedMods.isEmpty(), () -> {
                    if (installedMods.isEmpty()) {
                        toast("当前尚未安装任何 Mod");
                        return;
                    }
                    showClearAllModsSheet(game);
                }));
        cleanCard.addView(hairline());
        cleanCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.TRASH, "卸载游戏本体",
                hasGamePayload ? "释放空间 · 保留存档" : "尚未安装",
                false, hasGamePayload, () -> {
                    if (!hasGamePayload) {
                        toast("当前游戏本体尚未安装");
                        return;
                    }
                    showUninstallGameSheet(game);
                }));
        body.addView(cleanCard);
        spacer(body, 7);
        body.addView(label("提示：若从手机系统桌面直接卸载 SteaMux 应用，系统会一并删除应用内的游戏、Mod 与本机存档（卸载应用前请先导出存档备份）。", 11.5f, C_MUTED, false));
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

        // Single unified Mod store card (direct in-app Workshop or Nexus Mods list!)
        boolean usesNexus = (game.appId == SteaMuxCatalogAndStore.APP_STARDEW
                || game.appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL);
        LinearLayout portalCard = cardGroup();
        portalCard.addView(makeBorderlessSubRow(
                usesNexus ? SteaMuxIcons.Kind.COMPASS : SteaMuxIcons.Kind.WORKSHOP_CUBES,
                usesNexus ? "浏览 Nexus 模组" : "浏览创意工坊",
                usesNexus
                        ? "在线搜索热门模组，点按即可自动下载启用"
                        : (store.isSteamSignedIn()
                                ? "已登录 Steam，支持按热度筛选并应用内直接安装"
                                : "可按编号查询预览，登录 Steam 后支持应用内直接安装"),
                "",
                () -> {
                    browseNexusTab = usesNexus;
                    currentScreen = Screen.BROWSE_MODS;
                    rebuild();
                    if (usesNexus) {
                        if (nexusResults.isEmpty()) triggerNexusSearch();
                    } else {
                        if (workshopResults.isEmpty()) triggerWorkshopSearch();
                    }
                }));
        body.addView(portalCard);
        spacer(body, 18);

        // Section: 我的 Mod X / Y 已启用   + 本地导入 (>= 44dp hit target)
        LinearLayout myHdr = new LinearLayout(this);
        myHdr.setOrientation(LinearLayout.HORIZONTAL);
        myHdr.setGravity(Gravity.CENTER_VERTICAL);
        myHdr.addView(sectionTitle("我的 Mod  " + enabledCount + " / " + mods.size() + " 已启用"),
                new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        TextView importLink = label("+ 本地导入", 13f, C_CYAN_TEXT, true);
        importLink.setHapticFeedbackEnabled(false);
        importLink.setGravity(Gravity.CENTER_VERTICAL);
        importLink.setMinimumHeight(dp(44));
        importLink.setPadding(dp(12), dp(6), dp(4), dp(6));
        importLink.setOnClickListener(v -> openSystemArchivePicker(REQ_PICK_MOD_ZIP));
        myHdr.addView(importLink);
        body.addView(myHdr);
        spacer(body, 8);

        LinearLayout myCard = cardGroup();
        if (mods.isEmpty()) {
            boolean recoveryPending = store.isModRecoveryPending(game.appId);
            LinearLayout emp = new LinearLayout(this);
            emp.setOrientation(LinearLayout.VERTICAL);
            emp.setGravity(Gravity.CENTER);
            emp.setPadding(dp(18), dp(22), dp(18), dp(22));
            emp.addView(label(recoveryPending ? "正在恢复模组" : "尚未安装模组", 15f, recoveryPending ? C_CYAN_TEXT : C_INK, true));
            String guide = recoveryPending
                    ? "正在完成上次中断的模组目录保护恢复，原有模组与配置均不会丢失，请稍后刷新。"
                    : (usesNexus
                            ? "点按上方「浏览 Nexus 模组」在线一键安装，或点「+ 本地导入」选择 ZIP。"
                            : "点按上方「浏览创意工坊」浏览热门模组，或点「+ 本地导入」选择 ZIP。");
            TextView sub = label(guide, 12.5f, C_SUB, false);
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
                String subLine = (m.issueWarning != null)
                        ? m.issueWarning
                        : (m.source + "  ·  v" + m.version);
                tc.addView(label(subLine, 12f, m.issueWarning != null ? C_AMBER : C_SUB, m.issueWarning != null));
                row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                FrameLayout delBtn = new FrameLayout(this);
                delBtn.setHapticFeedbackEnabled(false);
                delBtn.setMinimumWidth(dp(44));
                delBtn.setMinimumHeight(dp(44));
                FrameLayout.LayoutParams delIconLp = new FrameLayout.LayoutParams(dp(17), dp(17), Gravity.CENTER);
                delBtn.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.TRASH, C_MUTED, 1.75f), delIconLp);
                delBtn.setOnClickListener(v -> {
                    try {
                        store.deleteMod(game.appId, m.id);
                        rebuild();
                    } catch (Exception e) {
                        toast(formatModActionFailure("移除 Mod 失败：", e));
                    }
                });
                row.addView(delBtn);

                boolean userSelected = store.isSingleModSelected(game.appId, m.id);
                row.addView(makeSwitchWidget(m.enabled, () -> {
                    boolean nextSel = !userSelected;
                    store.setSingleModEnabled(game.appId, m.id, nextSel);
                    rebuild();
                    if (nextSel && !masterOn) {
                        toast("已记录启用选择，开启上方「启用 Mod」总开关后生效");
                    } else if (nextSel && m.issueWarning != null) {
                        toast("已记录启用选择（" + m.issueWarning + "）");
                    }
                }));
                myCard.addView(row);
            }
        }
        body.addView(myCard);
        spacer(body, 18);

        // Section: 运行环境与前置说明 (honest SMAPI loader detection, zero fake Content Patcher claim!)
        body.addView(sectionTitle("运行环境与前置说明"));
        spacer(body, 8);
        LinearLayout depCard = cardColumn(14, 13);
        LinearLayout dr = new LinearLayout(this);
        dr.setOrientation(LinearLayout.HORIZONTAL);
        dr.setGravity(Gravity.CENTER_VERTICAL);
        dr.addView(iconWell(SteaMuxIcons.Kind.LAYERS, 0xFF121E2D, C_SUB, 0xFF223349));
        LinearLayout dc = new LinearLayout(this);
        dc.setOrientation(LinearLayout.VERTICAL);
        dc.setPadding(dp(12), 0, dp(8), 0);
        if (game.appId == SteaMuxCatalogAndStore.APP_STARDEW) {
            String smapiPkg = store.detectStardewSmapiRunnerPackage();
            dc.addView(label("SMAPI 4.5.2 清单与依赖校验", 14.5f, C_INK, true));
            dc.addView(label(smapiPkg != null
                    ? ("已检测到本机 SMAPI 运行器 (" + smapiPkg + ") · Content Patcher 等前置需在上方单独安装")
                    : "自动校验 manifest.json 与前置版本；本机尚未安装外部安卓 SMAPI 运行器，前置模组需在上方单独安装", 12f, C_SUB, false));
            dr.addView(dc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            dr.addView(label(smapiPkg != null ? "已就绪" : "未装运行器", 12f, smapiPkg != null ? C_EMERALD : C_AMBER, true));
        } else {
            dc.addView(label(game.dependencyTitleZh, 14.5f, C_INK, true));
            dc.addView(label(game.dependencyDescZh, 12f, C_SUB, false));
            dr.addView(dc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            dr.addView(label(masterOn ? "随开关生效" : "已关闭", 12f, masterOn ? C_EMERALD : C_MUTED, true));
        }
        depCard.addView(dr);
        body.addView(depCard);
        spacer(body, 8);
        body.addView(label("更改在下次开始游戏时生效。", 11.5f, C_MUTED, false));
    }

    private static String formatCountZh(long count) {
        if (count >= 10000L) {
            return String.format(Locale.US, "%.1f万", count / 10000.0);
        }
        return String.format(Locale.US, "%,d", count);
    }

    private View buildModAvatarThumb(String previewUrl, SteaMuxIcons.Kind fallbackIcon, int bgFill, int iconTint, int sizeDp) {
        FrameLayout box = new FrameLayout(this);
        int radDp = sizeDp >= 64 ? 14 : 12;
        box.setBackground(box(bgFill, radDp, 0xFF223348, 1));
        clipRounded(box, radDp);

        FrameLayout.LayoutParams iconLp = new FrameLayout.LayoutParams(
                dp(Math.max(18, sizeDp * 2 / 5)), dp(Math.max(18, sizeDp * 2 / 5)), Gravity.CENTER);
        box.addView(new SteaMuxIcons(this, fallbackIcon, iconTint, 1.75f), iconLp);

        ImageView previewIv = new ImageView(this);
        previewIv.setScaleType(ImageView.ScaleType.CENTER_CROP);
        previewIv.setVisibility(View.GONE);
        box.addView(previewIv, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        if (previewUrl != null && !previewUrl.isEmpty()) {
            SteaMuxArtworkLoader.bindRemotePreviewUrl(this, previewUrl, previewIv);
        }
        box.setLayoutParams(new LinearLayout.LayoutParams(dp(sizeDp), dp(sizeDp)));
        return box;
    }

    private void restoreHorizontalSortStripScroll(
            final HorizontalScrollView strip,
            final View activeChip,
            final boolean isNexusStrip
    ) {
        strip.setOnScrollChangeListener((v, sx, sy, osx, osy) -> {
            if (isNexusStrip) nexusSortScrollX = Math.max(0, sx);
            else workshopSortScrollX = Math.max(0, sx);
        });
        final int initialScrollX = isNexusStrip ? nexusSortScrollX : workshopSortScrollX;
        strip.getViewTreeObserver().addOnPreDrawListener(new ViewTreeObserver.OnPreDrawListener() {
            @Override
            public boolean onPreDraw() {
                if (strip.getViewTreeObserver().isAlive()) {
                    strip.getViewTreeObserver().removeOnPreDrawListener(this);
                }
                int targetX = Math.max(0, initialScrollX);
                int stripW = strip.getWidth();
                if (activeChip != null && stripW > 0 && activeChip.getWidth() > 0) {
                    int chipLeft = activeChip.getLeft();
                    int chipRight = activeChip.getRight();
                    int pad = dp(12);
                    if (chipRight + pad > targetX + stripW) {
                        targetX = Math.max(0, chipRight + pad - stripW);
                    } else if (chipLeft - pad < targetX) {
                        targetX = Math.max(0, chipLeft - pad);
                    }
                }
                strip.scrollTo(targetX, 0);
                if (isNexusStrip) nexusSortScrollX = strip.getScrollX();
                else workshopSortScrollX = strip.getScrollX();
                return true;
            }
        });
    }

    private View buildSingleWorkshopRow(
            final SteaMuxCatalogAndStore.GameSpec game,
            final SteaMuxCatalogAndStore.WorkshopEntry w,
            final int index,
            final java.util.Map<String, Integer> wsStateMap,
            final boolean steamSignedIn
    ) {
        int[] tints = new int[]{C_CYAN, C_EMERALD, C_AMBER, 0xFFA78BFA};
        int[] bgs = new int[]{0xFF0E2235, 0xFF0D261F, 0xFF241B11, 0xFF1B1630};
        LinearLayout row = new LinearLayout(this);
        row.setHapticFeedbackEnabled(false);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(14), dp(13), dp(14), dp(13));
        row.addView(buildModAvatarThumb(w.previewUrl, SteaMuxIcons.Kind.WORKSHOP_CUBES, bgs[index % 4], tints[index % 4], 52));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        TextView titleTv = label(w.title, 14.5f, C_INK, true);
        titleTv.setMaxLines(1);
        titleTv.setEllipsize(TextUtils.TruncateAt.END);
        tc.addView(titleTv);

        StringBuilder metaSb = new StringBuilder();
        if (w.subscriptions > 0) {
            metaSb.append(formatCountZh(w.subscriptions)).append(" 订阅");
        }
        if (w.voteScore > 0f) {
            if (metaSb.length() > 0) metaSb.append("  ·  ");
            metaSb.append(Math.round(w.voteScore * 100f)).append("% 好评");
        }
        if (w.fileSizeBytes > 0L) {
            if (metaSb.length() > 0) metaSb.append("  ·  ");
            metaSb.append(SteaMuxCatalogAndStore.formatBytes(w.fileSizeBytes));
        }
        if (metaSb.length() == 0 && !w.tags.isEmpty()) {
            metaSb.append(TextUtils.join(" · ", w.tags));
        }
        if (metaSb.length() > 0) {
            TextView metaTv = label(metaSb.toString(), 11.5f, C_CYAN_TEXT, true);
            metaTv.setSingleLine(true);
            metaTv.setEllipsize(TextUtils.TruncateAt.END);
            metaTv.setPadding(0, dp(2), 0, dp(2));
            tc.addView(metaTv);
        }

        TextView sumTv = label(w.summary, 12f, C_SUB, false);
        sumTv.setMaxLines(2);
        sumTv.setEllipsize(TextUtils.TruncateAt.END);
        tc.addView(sumTv);
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        Integer wsStateObj = wsStateMap != null ? wsStateMap.get(w.id) : null;
        int wsState = wsStateObj != null ? wsStateObj : 0;
        if (wsState == 1) {
            TextView en = label("已启用", 13f, C_EMERALD, true);
            en.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(en);
        } else if (wsState == 2) {
            TextView wn = label("缺前置", 12.5f, C_AMBER, true);
            wn.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(wn);
        } else if (wsState == 3) {
            TextView off = label("未启用", 12.5f, C_SUB, true);
            off.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(off);
        } else if (steamSignedIn) {
            TextView installBtn = label("安装", 13f, C_EMERALD_INK, true);
            installBtn.setHapticFeedbackEnabled(false);
            installBtn.setGravity(Gravity.CENTER);
            installBtn.setMinimumWidth(dp(58));
            installBtn.setMinimumHeight(dp(34));
            installBtn.setPadding(dp(14), dp(6), dp(14), dp(6));
            installBtn.setBackground(box(C_EMERALD, 99, 0, 0));
            installBtn.setOnClickListener(v -> installWorkshopModFlow(game, w));
            row.addView(installBtn);
        } else {
            row.addView(makeCyanOutlinePill("详情", () -> showWorkshopModDetailSheet(game, w)));
        }
        row.setOnClickListener(v -> showWorkshopModDetailSheet(game, w));
        return row;
    }

    private View buildSingleNexusRow(
            final SteaMuxCatalogAndStore.GameSpec game,
            final SteaMuxNexusClient.NexusModEntry item,
            final int index,
            final java.util.Map<Integer, Integer> nxStateMap
    ) {
        int[] tints = new int[]{C_AMBER, C_EMERALD, C_CYAN, 0xFFA78BFA};
        int[] bgs = new int[]{0xFF241B11, 0xFF0D261F, 0xFF0E2235, 0xFF1B1630};
        LinearLayout row = new LinearLayout(this);
        row.setHapticFeedbackEnabled(false);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(14), dp(13), dp(14), dp(13));
        row.addView(buildModAvatarThumb(item.pictureUrl, SteaMuxIcons.Kind.COMPASS, bgs[index % 4], tints[index % 4], 52));

        LinearLayout tc = new LinearLayout(this);
        tc.setOrientation(LinearLayout.VERTICAL);
        tc.setPadding(dp(12), 0, dp(8), 0);
        TextView nmTv = label(item.name, 14.5f, C_INK, true);
        nmTv.setMaxLines(1);
        nmTv.setEllipsize(TextUtils.TruncateAt.END);
        tc.addView(nmTv);

        StringBuilder metaSb = new StringBuilder();
        if (!item.author.isEmpty()) metaSb.append(item.author).append("  ·  ");
        metaSb.append("v").append(item.version);
        if (item.downloads > 0L) metaSb.append("  ·  ").append(formatCountZh(item.downloads)).append(" 下载");
        if (item.endorsements > 0L) metaSb.append("  ·  ").append(formatCountZh(item.endorsements)).append(" 推荐");
        TextView metaTv = label(metaSb.toString(), 11.5f, C_CYAN_TEXT, true);
        metaTv.setSingleLine(true);
        metaTv.setEllipsize(TextUtils.TruncateAt.END);
        metaTv.setPadding(0, dp(2), 0, dp(2));
        tc.addView(metaTv);

        if (!item.summary.isEmpty()) {
            TextView subTv = label(item.summary, 12f, C_SUB, false);
            subTv.setMaxLines(2);
            subTv.setEllipsize(TextUtils.TruncateAt.END);
            tc.addView(subTv);
        }
        row.addView(tc, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        Integer nxStateObj = nxStateMap != null ? nxStateMap.get(item.modId) : null;
        int nxState = nxStateObj != null ? nxStateObj : 0;
        if (nxState == 1) {
            TextView en = label("已启用", 13f, C_EMERALD, true);
            en.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(en);
        } else if (nxState == 2) {
            TextView wn = label("缺前置", 12.5f, C_AMBER, true);
            wn.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(wn);
        } else if (nxState == 3) {
            TextView off = label("未启用", 12.5f, C_SUB, true);
            off.setPadding(dp(6), dp(4), dp(4), dp(4));
            row.addView(off);
        } else {
            TextView installBtn = label("安装", 13f, C_EMERALD_INK, true);
            installBtn.setHapticFeedbackEnabled(false);
            installBtn.setGravity(Gravity.CENTER);
            installBtn.setMinimumWidth(dp(58));
            installBtn.setMinimumHeight(dp(34));
            installBtn.setPadding(dp(14), dp(6), dp(14), dp(6));
            installBtn.setBackground(box(C_EMERALD, 99, 0, 0));
            installBtn.setOnClickListener(v -> installNexusModFlow(game, item));
            row.addView(installBtn);
        }
        row.setOnClickListener(v -> showNexusModDetailSheet(game, item));
        return row;
    }

    private String formatBrowseLoadMoreLabel(int loadedCount, int totalCount, boolean loading, boolean failed) {
        return formatBrowseLoadMoreLabel(loadedCount, totalCount, loading, failed, null);
    }

    private String formatBrowseLoadMoreLabel(int loadedCount, int totalCount, boolean loading, boolean failed, String failReason) {
        if (loading) return "正在加载更多模组...";
        if (failed) {
            String prefix = (failReason != null && !failReason.trim().isEmpty())
                    ? failReason.trim()
                    : "连不上网络";
            return prefix + "，点此重试（已显示 " + loadedCount + " / " + formatCountZh(totalCount) + "）";
        }
        return "加载更多模组（已显示 " + loadedCount + " / " + formatCountZh(totalCount) + "）";
    }

    // =========================================================================
    // 06 Left: 逛 Mod (创意工坊多维筛选+头像+详情+直装+分页 & Nexus Mods GraphQL v2 一键安装)
    // =========================================================================
    private void buildBrowseModsScreen(LinearLayout body) {
        SteaMuxCatalogAndStore.GameSpec game = store.findGame(selectedAppId);
        body.addView(buildTopPageHeader("Mod 配置", browseNexusTab ? "Nexus 模组" : "创意工坊", () -> {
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
            input.setHint("搜索《" + game.titleZh + "》模组或粘贴工坊编号");
            input.setHintTextColor(C_MUTED);
            input.setTextColor(C_INK);
            input.setTextSize(14f);
            input.setSingleLine(true);
            input.setBackgroundColor(Color.TRANSPARENT);
            input.setPadding(dp(10), dp(8), dp(10), dp(8));
            searchBox.addView(input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            searchBox.addView(makeCyanOutlinePill("搜索", () -> {
                workshopQuery = input.getText().toString();
                savedBrowseModsScrollY = 0;
                triggerWorkshopSearch();
            }));
            body.addView(searchBox);
            spacer(body, 11);

            // Multi-dimensional Workshop sort filter strip (persists horizontal scroll & keeps active chip visible!)
            HorizontalScrollView sortStrip = new HorizontalScrollView(this);
            sortStrip.setHapticFeedbackEnabled(false);
            sortStrip.setHorizontalScrollBarEnabled(false);
            LinearLayout sortRow = new LinearLayout(this);
            sortRow.setOrientation(LinearLayout.HORIZONTAL);
            final String[] wsSortLabels = new String[]{
                    "近期热门", "最多订阅", "最新发布", "最近更新", "最高评分", "我已订阅"
            };
            final int[] wsSortValues = new int[]{
                    SteaMuxCatalogAndStore.WS_SORT_TREND,
                    SteaMuxCatalogAndStore.WS_SORT_MOST_SUBSCRIBED,
                    SteaMuxCatalogAndStore.WS_SORT_MOST_RECENT,
                    SteaMuxCatalogAndStore.WS_SORT_LAST_UPDATED,
                    SteaMuxCatalogAndStore.WS_SORT_TOP_RATED,
                    SteaMuxCatalogAndStore.WS_SORT_SUBSCRIBED
            };
            View activeWsChip = null;
            for (int idx = 0; idx < wsSortLabels.length; idx++) {
                final int targetSort = wsSortValues[idx];
                boolean isSelected = workshopSortMode == targetSort;
                View chip = makeChip(wsSortLabels[idx], isSelected, () -> {
                    workshopSortScrollX = Math.max(0, sortStrip.getScrollX());
                    if (workshopSortMode == targetSort && !workshopResults.isEmpty()) return;
                    workshopSortMode = targetSort;
                    savedBrowseModsScrollY = 0;
                    triggerWorkshopSearch();
                });
                if (isSelected) activeWsChip = chip;
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (idx > 0) clp.leftMargin = dp(8);
                sortRow.addView(chip, clp);
            }
            sortStrip.addView(sortRow);
            restoreHorizontalSortStripScroll(sortStrip, activeWsChip, false);
            body.addView(sortStrip);
            spacer(body, 14);

            LinearLayout hdr = new LinearLayout(this);
            hdr.setOrientation(LinearLayout.HORIZONTAL);
            hdr.setGravity(Gravity.CENTER_VERTICAL);
            String activeSortTitle = wsSortLabels[Math.max(0, Math.min(wsSortLabels.length - 1, workshopSortMode))];
            hdr.addView(sectionTitle(workshopQuery.trim().isEmpty() ? activeSortTitle : "搜索结果"),
                    new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            if (workshopTotalCount > 0) {
                hdr.addView(label("共 " + formatCountZh(workshopTotalCount) + " 项", 12f, C_SUB, false));
            }
            body.addView(hdr);
            spacer(body, 8);

            if (workshopLoading) {
                body.addView(label("正在加载创意工坊模组列表...", 13.5f, C_CYAN_TEXT, false));
            } else if (workshopResults.isEmpty()) {
                LinearLayout card = cardColumn(16, 18);
                if (workshopNeedsSteamLogin && !store.isSteamSignedIn()) {
                    card.addView(label("登录 Steam 后即可直连浏览完整创意工坊目录（支持模组预览头像、热度评分筛选与应用内直接安装）。", 13.5f, C_INK, true));
                    spacer(card, 6);
                    card.addView(label("你也可以直接在上方粘贴任意创意工坊编号查询预览，或从本机导入已下载的模组压缩包。", 12f, C_SUB, false));
                    spacer(card, 14);
                    card.addView(makeFullCtaButton("登录 Steam 浏览创意工坊", C_EMERALD, C_EMERALD_INK, null,
                            () -> showSteamLoginCardSheet(false, false)));
                    spacer(card, 10);
                    card.addView(makeSheetBtn("从本机导入 Mod ZIP", C_ELEVATED, C_CYAN_TEXT,
                            () -> openSystemArchivePicker(REQ_PICK_MOD_ZIP)));
                } else {
                    card.addView(label(
                            workshopSortMode == SteaMuxCatalogAndStore.WS_SORT_SUBSCRIBED
                                    ? "当前账号暂未订阅该游戏的创意工坊模组，可切换到「近期热门」或「最多订阅」浏览。"
                                    : "暂未获取到匹配的创意工坊模组，请检查网络或更换筛选条件重试。",
                            13.5f, C_AMBER, true));
                    spacer(card, 12);
                    card.addView(makeFullCtaButton("重试", C_EMERALD, C_EMERALD_INK, null, this::triggerWorkshopSearch));
                }
                body.addView(card);
            } else {
                java.util.Map<String, Integer> wsStateMap = store.getAllWorkshopModStates(game.appId);
                boolean steamSignedIn = store.isSteamSignedIn();
                LinearLayout listCard = cardGroup();
                for (int i = 0; i < workshopResults.size(); i++) {
                    if (i > 0) listCard.addView(hairline());
                    listCard.addView(buildSingleWorkshopRow(game, workshopResults.get(i), i, wsStateMap, steamSignedIn));
                }
                activeBrowseListCard = listCard;
                body.addView(listCard);

                if (workshopResults.size() < workshopTotalCount) {
                    spacer(body, 12);
                    TextView loadMoreBtn = (TextView) makeSheetBtn(
                            formatBrowseLoadMoreLabel(workshopResults.size(), workshopTotalCount, workshopLoadingMore, workshopLoadMoreFailed, workshopLoadMoreErrorReason),
                            C_ELEVATED,
                            workshopLoadMoreFailed ? C_AMBER : C_CYAN_TEXT,
                            this::loadMoreWorkshopMods);
                    activeBrowseLoadMoreBtn = loadMoreBtn;
                    body.addView(loadMoreBtn);
                }
            }
        } else {
            // Direct In-App Nexus Mods Search + Sort Filter Strip + Avatars + Detail Sheet + In-Place Pagination
            LinearLayout searchBox = new LinearLayout(this);
            searchBox.setOrientation(LinearLayout.HORIZONTAL);
            searchBox.setGravity(Gravity.CENTER_VERTICAL);
            searchBox.setPadding(dp(14), dp(4), dp(8), dp(4));
            searchBox.setBackground(box(C_CARD, 14, C_BORDER, 1));
            searchBox.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.SEARCH, C_MUTED, 17));

            EditText nxInput = new EditText(this);
            nxInput.setHapticFeedbackEnabled(false);
            nxInput.setText(nexusQuery);
            nxInput.setHint("搜索《" + game.titleZh + "》模组");
            nxInput.setHintTextColor(C_MUTED);
            nxInput.setTextColor(C_INK);
            nxInput.setTextSize(14f);
            nxInput.setSingleLine(true);
            nxInput.setBackgroundColor(Color.TRANSPARENT);
            nxInput.setPadding(dp(10), dp(8), dp(10), dp(8));
            searchBox.addView(nxInput, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            searchBox.addView(makeCyanOutlinePill("搜索", () -> {
                nexusQuery = nxInput.getText().toString();
                savedBrowseModsScrollY = 0;
                triggerNexusSearch();
            }));
            body.addView(searchBox);
            spacer(body, 11);

            HorizontalScrollView nxSortStrip = new HorizontalScrollView(this);
            nxSortStrip.setHapticFeedbackEnabled(false);
            nxSortStrip.setHorizontalScrollBarEnabled(false);
            LinearLayout nxSortRow = new LinearLayout(this);
            nxSortRow.setOrientation(LinearLayout.HORIZONTAL);
            final String[] nxSortLabels = new String[]{"最多推荐", "热门下载", "最新发布", "最近更新"};
            final int[] nxSortValues = new int[]{
                    SteaMuxNexusClient.SORT_ENDORSEMENTS,
                    SteaMuxNexusClient.SORT_DOWNLOADS,
                    SteaMuxNexusClient.SORT_NEWEST,
                    SteaMuxNexusClient.SORT_LAST_UPDATED
            };
            View activeNxChip = null;
            for (int idx = 0; idx < nxSortLabels.length; idx++) {
                final int targetSort = nxSortValues[idx];
                boolean isSelected = nexusSortMode == targetSort;
                View chip = makeChip(nxSortLabels[idx], isSelected, () -> {
                    nexusSortScrollX = Math.max(0, nxSortStrip.getScrollX());
                    if (nexusSortMode == targetSort && !nexusResults.isEmpty()) return;
                    nexusSortMode = targetSort;
                    savedBrowseModsScrollY = 0;
                    triggerNexusSearch();
                });
                if (isSelected) activeNxChip = chip;
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                if (idx > 0) clp.leftMargin = dp(8);
                nxSortRow.addView(chip, clp);
            }
            nxSortStrip.addView(nxSortRow);
            restoreHorizontalSortStripScroll(nxSortStrip, activeNxChip, true);
            body.addView(nxSortStrip);
            spacer(body, 14);

            SteaMuxNexusClient.AccountStatus acctStatus = nexusClient.getAccountStatus();
            LinearLayout hdr = new LinearLayout(this);
            hdr.setOrientation(LinearLayout.HORIZONTAL);
            hdr.setGravity(Gravity.CENTER_VERTICAL);
            String activeNxTitle = nxSortLabels[Math.max(0, Math.min(nxSortLabels.length - 1, nexusSortMode))];
            hdr.addView(sectionTitle(nexusQuery.trim().isEmpty() ? activeNxTitle : "搜索结果"),
                    new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            String nxAuthLabel;
            if (acctStatus.authState == SteaMuxNexusClient.AUTH_TEMPORARILY_LOCKED) {
                nxAuthLabel = "钥匙串待解锁";
            } else if (acctStatus.authorized) {
                nxAuthLabel = (acctStatus.authState == SteaMuxNexusClient.AUTH_SESSION_ONLY ? "● 本次有效 · " : "● 已保存 · ")
                        + acctStatus.userName;
            } else {
                nxAuthLabel = "绑定账号";
            }
            TextView authPill = label(
                    nxAuthLabel,
                    12f,
                    acctStatus.authorized ? C_EMERALD : (acctStatus.authState == SteaMuxNexusClient.AUTH_TEMPORARILY_LOCKED ? C_AMBER : C_CYAN_TEXT),
                    true);
            authPill.setHapticFeedbackEnabled(false);
            authPill.setPadding(dp(12), dp(5), dp(12), dp(5));
            authPill.setBackground(box(
                    acctStatus.authorized ? 0xFF0A241E : C_CYAN_PILL_BG,
                    99,
                    acctStatus.authorized ? 0xFF1A5E4B : 0xFF285F8E,
                    1));
            authPill.setOnClickListener(v -> showNexusAuthSheet());
            hdr.addView(authPill);
            body.addView(hdr);
            spacer(body, 10);

            if (nexusLoading) {
                body.addView(label("正在加载 Nexus 模组列表...", 13.5f, C_CYAN_TEXT, false));
            } else if (nexusError != null) {
                LinearLayout errCard = cardColumn(16, 18);
                errCard.addView(label(nexusError, 14f, C_AMBER, true));
                spacer(errCard, 14);
                errCard.addView(makeFullCtaButton("重试", C_EMERALD, C_EMERALD_INK, null, this::triggerNexusSearch));
                spacer(errCard, 10);
                errCard.addView(makeSheetBtn("从本机导入已下载的 Mod ZIP", C_ELEVATED, C_INK,
                        () -> openSystemArchivePicker(REQ_PICK_MOD_ZIP)));
                body.addView(errCard);
            } else if (nexusResults.isEmpty()) {
                LinearLayout empCard = cardColumn(16, 18);
                empCard.addView(label("未找到匹配的模组，请更换关键词重试。", 13.5f, C_SUB, false));
                body.addView(empCard);
            } else {
                java.util.Map<Integer, Integer> nxStateMap = store.getAllNexusModStates(game.appId);
                LinearLayout listCard = cardGroup();
                for (int i = 0; i < nexusResults.size(); i++) {
                    if (i > 0) listCard.addView(hairline());
                    listCard.addView(buildSingleNexusRow(game, nexusResults.get(i), i, nxStateMap));
                }
                activeBrowseListCard = listCard;
                body.addView(listCard);

                if (nexusResults.size() < nexusTotalCount) {
                    spacer(body, 12);
                    TextView loadMoreBtn = (TextView) makeSheetBtn(
                            formatBrowseLoadMoreLabel(nexusResults.size(), nexusTotalCount, nexusLoadingMore, nexusLoadMoreFailed, nexusLoadMoreErrorReason),
                            C_ELEVATED,
                            nexusLoadMoreFailed ? C_AMBER : C_CYAN_TEXT,
                            this::loadMoreNexusMods);
                    activeBrowseLoadMoreBtn = loadMoreBtn;
                    body.addView(loadMoreBtn);
                }
            }
        }
    }

    private void showWorkshopModDetailSheet(
            final SteaMuxCatalogAndStore.GameSpec game,
            final SteaMuxCatalogAndStore.WorkshopEntry w
    ) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("模组详情", d));
        spacer(c, 10);

        LinearLayout topRow = new LinearLayout(this);
        topRow.setOrientation(LinearLayout.HORIZONTAL);
        topRow.setGravity(Gravity.CENTER_VERTICAL);
        topRow.addView(buildModAvatarThumb(w.previewUrl, SteaMuxIcons.Kind.WORKSHOP_CUBES, 0xFF0E2235, C_CYAN, 68));
        LinearLayout metaCol = new LinearLayout(this);
        metaCol.setOrientation(LinearLayout.VERTICAL);
        metaCol.setPadding(dp(13), 0, 0, 0);
        metaCol.addView(label(w.title, 16.5f, C_INK, true));
        StringBuilder subSb = new StringBuilder("工坊 #" + w.id);
        if (w.subscriptions > 0L) subSb.append("  ·  ").append(formatCountZh(w.subscriptions)).append(" 订阅");
        if (w.voteScore > 0f) subSb.append("  ·  ").append(Math.round(w.voteScore * 100f)).append("% 好评");
        if (w.fileSizeBytes > 0L) subSb.append("  ·  ").append(SteaMuxCatalogAndStore.formatBytes(w.fileSizeBytes));
        TextView subTv = label(subSb.toString(), 12f, C_CYAN_TEXT, true);
        subTv.setPadding(0, dp(4), 0, 0);
        metaCol.addView(subTv);
        if (!w.tags.isEmpty()) {
            TextView tagTv = label("标签：" + TextUtils.join(" · ", w.tags), 11.5f, C_SUB, false);
            tagTv.setPadding(0, dp(3), 0, 0);
            metaCol.addView(tagTv);
        }
        topRow.addView(metaCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        c.addView(topRow);

        if (!w.requiredChildIds.isEmpty()) {
            spacer(c, 10);
            c.addView(makeShieldSafetyNote("包含 " + w.requiredChildIds.size() + " 项前置依赖（工坊编号：" + TextUtils.join(", ", w.requiredChildIds) + "），安装时将自动补齐"));
        }

        spacer(c, 12);
        String desc = (w.fullDescription != null && !w.fullDescription.isEmpty()) ? w.fullDescription : w.summary;
        TextView descTv = label(desc.length() > 700 ? (desc.substring(0, 700) + "…") : desc, 13f, C_SUB, false);
        c.addView(descTv);
        spacer(c, 16);

        if (store.isSteamSignedIn()) {
            c.addView(makeFullCtaButton("下载并安装此模组", C_EMERALD, C_EMERALD_INK, SteaMuxIcons.Kind.DOWNLOAD, () -> {
                d.dismiss();
                installWorkshopModFlow(game, w);
            }));
        } else {
            c.addView(makeFullCtaButton("登录 Steam 后直接安装", C_EMERALD, C_EMERALD_INK, null, () -> {
                d.dismiss();
                showSteamLoginCardSheet(false, false);
            }));
        }
        spacer(c, 10);
        c.addView(makeSheetBtn("打开创意工坊页面", C_ELEVATED, C_CYAN_TEXT, () -> {
            d.dismiss();
            showInAppWebSheet(w.title, w.url);
        }));
        spacer(c, 10);
        c.addView(makeSheetBtn("从本机导入已下载的 Mod ZIP", C_ELEVATED, C_SUB, () -> {
            d.dismiss();
            openSystemArchivePicker(REQ_PICK_MOD_ZIP);
        }));
        disableHapticsTree(c);
        d.show();
    }

    private void installWorkshopModFlow(
            final SteaMuxCatalogAndStore.GameSpec game,
            final SteaMuxCatalogAndStore.WorkshopEntry w
    ) {
        if (!store.isSteamSignedIn()) {
            showSteamLoginCardSheet(false, false);
            return;
        }
        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
            toast("连不上 Steam 创意工坊，请检查网络");
            return;
        }

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        final Dialog d = createBottomSheet(c);
        d.setCanceledOnTouchOutside(false);

        c.addView(buildSheetHeaderWithClose("安装创意工坊模组", d));
        spacer(c, 8);
        c.addView(label(w.title, 15.5f, C_INK, true));
        spacer(c, 6);
        final TextView statusTv = label("正在连接 Steam 创意工坊...", 12.5f, C_CYAN_TEXT, false);
        c.addView(statusTv);
        spacer(c, 12);

        final ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(4);
        bar.setProgressTintList(android.content.res.ColorStateList.valueOf(C_EMERALD));
        bar.setProgressBackgroundTintList(android.content.res.ColorStateList.valueOf(0xFF1A283A));
        c.addView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(8)));

        final LinearLayout retryWrap = new LinearLayout(this);
        retryWrap.setOrientation(LinearLayout.VERTICAL);
        retryWrap.setVisibility(View.GONE);
        spacer(retryWrap, 14);

        final Runnable[] startInstall = new Runnable[1];
        retryWrap.addView(makeFullCtaButton("重试下载", C_EMERALD, C_EMERALD_INK, null, () -> {
            if (startInstall[0] != null) startInstall[0].run();
        }));
        c.addView(retryWrap);

        final boolean[] inFlight = new boolean[]{false};
        startInstall[0] = () -> {
            if (inFlight[0]) return;
            inFlight[0] = true;
            retryWrap.setVisibility(View.GONE);
            statusTv.setTextColor(C_CYAN_TEXT);
            statusTv.setText("正在连接 Steam 创意工坊...");
            bar.setProgress(5);
            bgPool.execute(() -> {
                try {
                    final List<String> installed = SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(
                            this,
                            store,
                            game.appId,
                            w.id,
                            (pct, text) -> uiHandler.post(() -> {
                                if (!d.isShowing()) return;
                                bar.setProgress(Math.max(5, Math.min(100, pct)));
                                if (text != null && !text.isEmpty()) statusTv.setText(text);
                            }));
                    uiHandler.post(() -> {
                        inFlight[0] = false;
                        if (d.isShowing()) d.dismiss();
                        rebuild();
                        boolean masterOn = store.isModsMasterEnabled(game.appId);
                        Integer rootState = store.getAllWorkshopModStates(game.appId).get(w.id);
                        String joinedNames = TextUtils.join("、", installed);
                        if (!masterOn) {
                            toast("已安装模组：" + joinedNames + "（当前 Mod 总开关已关闭，开启后生效）");
                        } else if (Integer.valueOf(2).equals(rootState)) {
                            toast("已安装模组：" + joinedNames + "（存在未启用或缺失的前置依赖）");
                        } else if (Integer.valueOf(3).equals(rootState)) {
                            toast("已更新模组：" + joinedNames + "（保持未启用状态）");
                        } else {
                            toast("已安装并启用：" + joinedNames);
                        }
                    });
                } catch (final SteaMuxAndroidWorkshopDownloader.WorkshopOwnershipException ownErr) {
                    uiHandler.post(() -> {
                        inFlight[0] = false;
                        if (d.isShowing()) d.dismiss();
                        showNotOwnedSheet(game);
                    });
                } catch (final Exception err) {
                    final boolean expired = store.consumeSteamTokenExpiredFlag();
                    final String msg = (err.getMessage() != null && !err.getMessage().isEmpty())
                            ? err.getMessage()
                            : "下载创意工坊模组失败，请检查网络后重试";
                    uiHandler.post(() -> {
                        inFlight[0] = false;
                        if (expired) {
                            if (d.isShowing()) d.dismiss();
                            toast("Steam 登录凭证已过期，请重新登录");
                            showSteamLoginCardSheet(false, false);
                            return;
                        }
                        if (!d.isShowing()) return;
                        statusTv.setTextColor(C_AMBER);
                        statusTv.setText(msg);
                        retryWrap.setVisibility(View.VISIBLE);
                    });
                }
            });
        };

        disableHapticsTree(c);
        d.show();
        startInstall[0].run();
    }

    private void showNexusModDetailSheet(
            final SteaMuxCatalogAndStore.GameSpec game,
            final SteaMuxNexusClient.NexusModEntry item
    ) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("模组详情", d));
        spacer(c, 10);

        LinearLayout topRow = new LinearLayout(this);
        topRow.setOrientation(LinearLayout.HORIZONTAL);
        topRow.setGravity(Gravity.CENTER_VERTICAL);
        topRow.addView(buildModAvatarThumb(item.pictureUrl, SteaMuxIcons.Kind.COMPASS, 0xFF0D261F, C_EMERALD, 68));
        LinearLayout metaCol = new LinearLayout(this);
        metaCol.setOrientation(LinearLayout.VERTICAL);
        metaCol.setPadding(dp(13), 0, 0, 0);
        metaCol.addView(label(item.name, 16.5f, C_INK, true));
        StringBuilder subSb = new StringBuilder();
        if (!item.author.isEmpty()) subSb.append("作者 ").append(item.author).append("  ·  ");
        subSb.append("v").append(item.version);
        if (item.downloads > 0L) subSb.append("  ·  ").append(formatCountZh(item.downloads)).append(" 下载");
        if (item.endorsements > 0L) subSb.append("  ·  ").append(formatCountZh(item.endorsements)).append(" 推荐");
        TextView subTv = label(subSb.toString(), 12f, C_CYAN_TEXT, true);
        subTv.setPadding(0, dp(4), 0, 0);
        metaCol.addView(subTv);
        topRow.addView(metaCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        c.addView(topRow);

        spacer(c, 12);
        c.addView(label(!item.summary.isEmpty() ? item.summary : "支持一键自动校验 manifest.json 与前置依赖并挂载到隔离模组目录。", 13f, C_SUB, false));
        spacer(c, 16);

        c.addView(makeFullCtaButton("下载并安装此模组", C_EMERALD, C_EMERALD_INK, SteaMuxIcons.Kind.DOWNLOAD, () -> {
            d.dismiss();
            installNexusModFlow(game, item);
        }));
        disableHapticsTree(c);
        d.show();
    }

    private void triggerNexusSearch() {
        if (nexusLoading) return;
        nexusLoading = true;
        nexusLoadingMore = false;
        nexusLoadMoreFailed = false;
        nexusOffset = 0;
        nexusError = null;
        rebuild();
        final int appId = selectedAppId;
        final String q = nexusQuery;
        final int sort = nexusSortMode;
        bgPool.execute(() -> {
            try {
                final SteaMuxNexusClient.NexusSearchPage page = nexusClient.searchModsPage(appId, q, sort, 0, 24);
                uiHandler.post(() -> {
                    nexusLoading = false;
                    nexusLoadMoreFailed = false;
                    nexusError = null;
                    nexusResults = new ArrayList<>(page.items);
                    nexusOffset = nexusResults.size();
                    nexusTotalCount = page.totalCount;
                    if (currentScreen == Screen.BROWSE_MODS && browseNexusTab) rebuild();
                });
            } catch (Exception e) {
                final String msg = (e.getMessage() != null && !e.getMessage().isEmpty())
                        ? e.getMessage()
                        : "连不上 Nexus Mods，请检查网络";
                uiHandler.post(() -> {
                    nexusLoading = false;
                    nexusError = msg;
                    if (currentScreen == Screen.BROWSE_MODS && browseNexusTab) rebuild();
                });
            }
        });
    }

    private void loadMoreNexusMods() {
        if (nexusLoading || nexusLoadingMore || nexusResults.size() >= nexusTotalCount) return;
        nexusLoadingMore = true;
        nexusLoadMoreFailed = false;
        nexusLoadMoreErrorReason = null;
        if (activeBrowseLoadMoreBtn != null) {
            activeBrowseLoadMoreBtn.setTextColor(C_CYAN_TEXT);
            activeBrowseLoadMoreBtn.setText(formatBrowseLoadMoreLabel(nexusResults.size(), nexusTotalCount, true, false, null));
        }
        final int appId = selectedAppId;
        final String q = nexusQuery;
        final int sort = nexusSortMode;
        final int nextOffset = nexusOffset;
        bgPool.execute(() -> {
            try {
                final SteaMuxNexusClient.NexusSearchPage page = nexusClient.searchModsPage(appId, q, sort, nextOffset, 24);
                uiHandler.post(() -> {
                    nexusLoadingMore = false;
                    if (selectedAppId != appId || !nexusQuery.equals(q) || nexusSortMode != sort) return;
                    Set<Integer> existing = new HashSet<>();
                    for (SteaMuxNexusClient.NexusModEntry m : nexusResults) existing.add(m.modId);
                    List<SteaMuxNexusClient.NexusModEntry> added = new ArrayList<>();
                    for (SteaMuxNexusClient.NexusModEntry m : page.items) {
                        if (!existing.contains(m.modId)) {
                            existing.add(m.modId);
                            nexusResults.add(m);
                            added.add(m);
                        }
                    }
                    nexusOffset = nextOffset + page.items.size();
                    nexusTotalCount = page.items.isEmpty() ? nexusResults.size() : Math.max(page.totalCount, nexusResults.size());
                    if (currentScreen == Screen.BROWSE_MODS && browseNexusTab) {
                        if (activeBrowseListCard != null && activeBrowseListCard.isAttachedToWindow()) {
                            SteaMuxCatalogAndStore.GameSpec game = store.findGame(appId);
                            java.util.Map<Integer, Integer> nxStateMap = store.getAllNexusModStates(appId);
                            int startIdx = nexusResults.size() - added.size();
                            for (int i = 0; i < added.size(); i++) {
                                if (startIdx + i > 0) activeBrowseListCard.addView(hairline());
                                View rowView = buildSingleNexusRow(game, added.get(i), startIdx + i, nxStateMap);
                                disableHapticsTree(rowView);
                                activeBrowseListCard.addView(rowView);
                            }
                            if (activeBrowseLoadMoreBtn != null) {
                                if (nexusResults.size() >= nexusTotalCount) {
                                    activeBrowseLoadMoreBtn.setVisibility(View.GONE);
                                } else {
                                    activeBrowseLoadMoreBtn.setVisibility(View.VISIBLE);
                                    activeBrowseLoadMoreBtn.setTextColor(C_CYAN_TEXT);
                                    activeBrowseLoadMoreBtn.setText(
                                            formatBrowseLoadMoreLabel(nexusResults.size(), nexusTotalCount, false, false, null));
                                }
                            }
                        } else {
                            rebuild();
                        }
                    }
                });
            } catch (Exception e) {
                final String errHint = !SteaMuxAndroidSteamAuth.hasActiveNetwork(this)
                        ? "当前未连接网络"
                        : "连接 Nexus Mods 超时";
                uiHandler.post(() -> {
                    nexusLoadingMore = false;
                    nexusLoadMoreFailed = true;
                    nexusLoadMoreErrorReason = errHint;
                    toast(errHint + "，恢复网络后可点此重试");
                    if (currentScreen == Screen.BROWSE_MODS && browseNexusTab && activeBrowseLoadMoreBtn != null) {
                        activeBrowseLoadMoreBtn.setTextColor(C_AMBER);
                        activeBrowseLoadMoreBtn.setText(
                                formatBrowseLoadMoreLabel(nexusResults.size(), nexusTotalCount, false, true, nexusLoadMoreErrorReason));
                    }
                });
            }
        });
    }

    private void triggerWorkshopSearch() {
        if (workshopLoading) return;
        workshopLoading = true;
        workshopLoadingMore = false;
        workshopLoadMoreFailed = false;
        workshopPage = 1;
        workshopNeedsSteamLogin = false;
        rebuild();
        final int appId = selectedAppId;
        final String q = workshopQuery;
        final int sort = workshopSortMode;
        bgPool.execute(() -> {
            final SteaMuxCatalogAndStore.WorkshopSearchPage page =
                    store.searchSteamWorkshopPage(appId, q, sort, 1);
            final boolean tokenExpired = store.consumeSteamTokenExpiredFlag();
            uiHandler.post(() -> {
                workshopLoading = false;
                workshopLoadMoreFailed = false;
                workshopResults = new ArrayList<>(page.items);
                workshopTotalCount = page.totalCount;
                workshopNeedsSteamLogin = page.requiresSignIn;
                if (currentScreen == Screen.BROWSE_MODS && !browseNexusTab) rebuild();
                if (tokenExpired) {
                    toast("Steam 登录凭证已过期，请重新登录");
                    showSteamLoginCardSheet(false, false);
                }
            });
        });
    }

    private void loadMoreWorkshopMods() {
        if (workshopLoading || workshopLoadingMore || workshopResults.size() >= workshopTotalCount) return;
        workshopLoadingMore = true;
        workshopLoadMoreFailed = false;
        if (activeBrowseLoadMoreBtn != null) {
            activeBrowseLoadMoreBtn.setTextColor(C_CYAN_TEXT);
            activeBrowseLoadMoreBtn.setText(
                    formatBrowseLoadMoreLabel(workshopResults.size(), workshopTotalCount, true, false));
        }
        final int appId = selectedAppId;
        final String q = workshopQuery;
        final int sort = workshopSortMode;
        final int nextPage = workshopPage + 1;
        bgPool.execute(() -> {
            final SteaMuxCatalogAndStore.WorkshopSearchPage page =
                    store.searchSteamWorkshopPage(appId, q, sort, nextPage);
            final boolean tokenExpired = store.consumeSteamTokenExpiredFlag();
            uiHandler.post(() -> {
                workshopLoadingMore = false;
                if (selectedAppId != appId || !workshopQuery.equals(q) || workshopSortMode != sort) return;

                // Preserve existing items, page & totalCount when offline or unauthenticated instead of truncating to 3/3!
                if (page.errorMessage != null || (page.items.isEmpty() && page.requiresSignIn)) {
                    workshopLoadMoreFailed = true;
                    workshopLoadMoreErrorReason = !SteaMuxAndroidSteamAuth.hasActiveNetwork(this)
                            ? "当前未连接网络"
                            : (page.requiresSignIn ? "需先登录 Steam" : "连接创意工坊超时");
                    toast(page.errorMessage != null ? page.errorMessage : "请先登录 Steam 或检查网络后重试");
                    if (currentScreen == Screen.BROWSE_MODS && !browseNexusTab && activeBrowseLoadMoreBtn != null) {
                        activeBrowseLoadMoreBtn.setTextColor(C_AMBER);
                        activeBrowseLoadMoreBtn.setText(
                                formatBrowseLoadMoreLabel(workshopResults.size(), workshopTotalCount, false, true, workshopLoadMoreErrorReason));
                    }
                    if (tokenExpired) {
                        showSteamLoginCardSheet(false, false);
                    }
                    return;
                }
                workshopLoadMoreErrorReason = null;

                List<SteaMuxCatalogAndStore.WorkshopEntry> added = new ArrayList<>();
                if (!page.items.isEmpty()) {
                    workshopPage = nextPage;
                    Set<String> existing = new HashSet<>();
                    for (SteaMuxCatalogAndStore.WorkshopEntry w : workshopResults) existing.add(w.id);
                    for (SteaMuxCatalogAndStore.WorkshopEntry w : page.items) {
                        if (!existing.contains(w.id)) {
                            existing.add(w.id);
                            workshopResults.add(w);
                            added.add(w);
                        }
                    }
                    workshopTotalCount = Math.max(page.totalCount, workshopResults.size());
                } else {
                    workshopTotalCount = workshopResults.size();
                }

                if (currentScreen == Screen.BROWSE_MODS && !browseNexusTab) {
                    if (activeBrowseListCard != null && activeBrowseListCard.isAttachedToWindow()) {
                        SteaMuxCatalogAndStore.GameSpec game = store.findGame(appId);
                        java.util.Map<String, Integer> wsStateMap = store.getAllWorkshopModStates(appId);
                        boolean steamSignedIn = store.isSteamSignedIn();
                        int startIdx = workshopResults.size() - added.size();
                        for (int i = 0; i < added.size(); i++) {
                            if (startIdx + i > 0) activeBrowseListCard.addView(hairline());
                            View rowView = buildSingleWorkshopRow(game, added.get(i), startIdx + i, wsStateMap, steamSignedIn);
                            disableHapticsTree(rowView);
                            activeBrowseListCard.addView(rowView);
                        }
                        if (activeBrowseLoadMoreBtn != null) {
                            if (workshopResults.size() >= workshopTotalCount) {
                                activeBrowseLoadMoreBtn.setVisibility(View.GONE);
                            } else {
                                activeBrowseLoadMoreBtn.setVisibility(View.VISIBLE);
                                activeBrowseLoadMoreBtn.setTextColor(C_CYAN_TEXT);
                                activeBrowseLoadMoreBtn.setText(
                                        formatBrowseLoadMoreLabel(workshopResults.size(), workshopTotalCount, false, false));
                            }
                        }
                    } else {
                        rebuild();
                    }
                }
                if (tokenExpired) {
                    toast("Steam 登录凭证已过期，请重新登录");
                    showSteamLoginCardSheet(false, false);
                }
            });
        });
    }

    // =========================================================================
    // 06 Right (16): 账号与设置 (含 Steam & Nexus 独立保持登录状态 + SteaMux 版本更新行)
    // =========================================================================
    private void buildAccountAndSettingsScreen(LinearLayout body) {
        TextView pageTitle = label("账号与设置", 26f, C_INK, true);
        pageTitle.setPadding(0, dp(4), 0, dp(16));
        body.addView(pageTitle);

        int steamState = store.getSteamAuthState();
        boolean signedIn = steamState == SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT
                || steamState == SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY;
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
        int dotColor = signedIn
                ? C_EMERALD
                : (steamState == SteaMuxCatalogAndStore.STEAM_AUTH_TEMPORARILY_LOCKED ? C_AMBER : C_MUTED);
        View dot = new View(this);
        dot.setBackground(box(dotColor, 99, 0, 0));
        stateRow.addView(dot, new LinearLayout.LayoutParams(dp(6), dp(6)));
        String steamStateText;
        if (steamState == SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT) {
            steamStateText = "已登录 · 已保存（覆盖更新免重登）";
        } else if (steamState == SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY) {
            steamStateText = "已登录 · 仅本次打开有效";
        } else if (steamState == SteaMuxCatalogAndStore.STEAM_AUTH_TEMPORARILY_LOCKED) {
            steamStateText = "系统密钥库已锁定 · 解锁手机后自动恢复";
        } else {
            steamStateText = "未登录";
        }
        TextView stText = label(steamStateText, 12f, signedIn ? C_EMERALD : (steamState == SteaMuxCatalogAndStore.STEAM_AUTH_TEMPORARILY_LOCKED ? C_AMBER : C_SUB), true);
        stText.setPadding(dp(6), 0, 0, 0);
        stateRow.addView(stText);
        ac.addView(stateRow);
        acctCard.addView(ac, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView actionLabel = label(signedIn ? "管理" : "去登录", 13f, C_SUB, false);
        actionLabel.setPadding(0, 0, dp(5), 0);
        acctCard.addView(actionLabel);
        acctCard.addView(SteaMuxIcons.create(this, SteaMuxIcons.Kind.CHEVRON_RIGHT, C_MUTED, 15));
        acctCard.setOnClickListener(v -> {
            if (signedIn) showAccountManageSheet();
            else showSteamLoginCardSheet(false, false);
        });
        body.addView(acctCard);
        spacer(body, 10);

        // Separate Nexus Mods Account Persistence Card (independent from Steam sign-out!)
        SteaMuxNexusClient.AccountStatus nxStatus = nexusClient.getAccountStatus();
        String nxSub;
        if (nxStatus.authState == SteaMuxNexusClient.AUTH_SAVED_PERSISTENT) {
            nxSub = "已绑定 " + nxStatus.userName + " · 已保存（更新免重绑）";
        } else if (nxStatus.authState == SteaMuxNexusClient.AUTH_SESSION_ONLY) {
            nxSub = "已绑定 " + nxStatus.userName + " · 仅本次打开有效";
        } else if (nxStatus.authState == SteaMuxNexusClient.AUTH_TEMPORARILY_LOCKED) {
            nxSub = "系统密钥库已锁定 · 解锁手机后自动恢复";
        } else {
            nxSub = "用于《星露谷物语》等模组在线一键下载安装";
        }
        LinearLayout nxCard = cardGroup();
        nxCard.addView(makeBorderlessSubRow(
                SteaMuxIcons.Kind.COMPASS,
                "Nexus Mods 模组账号",
                nxSub,
                nxStatus.authorized ? "管理" : "绑定",
                this::showNexusAuthSheet));
        body.addView(nxCard);
        spacer(body, 14);

        // Card 2: 存储空间 + 使用移动数据前询问 (1:1 with 16-account-settings.png)
        LinearLayout sysCard = cardGroup();
        sysCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.STORAGE_DRIVE, "存储空间",
                "已安装 " + store.countInstalledGames() + " 款", false, true,
                this::showStorageInfoSheetAsync));
        sysCard.addView(hairline());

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
        sysCard.addView(cellRow);
        body.addView(sysCard);
        spacer(body, 14);

        // Card 3: 版本更新 + 隐私说明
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
            updateRight = "发现 v" + selfUpdateInfo.latestVersion;
            highlightPill = true;
        } else if (selfUpdateCheckedOnce && selfUpdateError == null) {
            updateRight = "已是最新版 · v" + installedVer;
        } else {
            updateRight = "v" + installedVer;
        }

        aboutCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.UPDATE_SYNC, "版本更新",
                updateRight, highlightPill, true, () -> showSelfUpdateSheet(selfUpdateInfo)));
        aboutCard.addView(hairline());

        aboutCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.SHIELD, "隐私说明", "", false, true,
                () -> showPrivacyCardSheet()));
        body.addView(aboutCard);
    }

    // =========================================================================
    // Centered Floating Obsidian Cards (88% width, 4 rounded corners, keyboard-aware)
    // =========================================================================
    private Dialog createBottomSheet(LinearLayout outContent) {
        Dialog d = new Dialog(this);
        d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout sheet = new LinearLayout(this);
        sheet.setHapticFeedbackEnabled(false);
        sheet.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(0xFF0F1723);
        bg.setCornerRadius(dp(22));
        bg.setStroke(dp(1), 0xFF223247);
        sheet.setBackground(bg);
        sheet.setPadding(dp(20), dp(18), dp(20), dp(22));

        ScrollView scrollWrap = new ScrollView(this);
        scrollWrap.setHapticFeedbackEnabled(false);
        scrollWrap.setVerticalScrollBarEnabled(false);
        scrollWrap.addView(outContent);
        sheet.addView(scrollWrap);

        disableHapticsTree(sheet);
        d.setContentView(sheet);
        activeModalDialog = d;
        d.setOnDismissListener(dlg -> {
            if (activeModalDialog == dlg) {
                activeModalDialog = null;
            }
            activeSelfUpdateCardRefresh = null;
        });
        Window w = d.getWindow();
        if (w != null) {
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
            int screenW = getResources().getDisplayMetrics().widthPixels;
            int cardW = Math.min(Math.round(screenW * 0.88f), dp(460));
            w.setLayout(cardW, ViewGroup.LayoutParams.WRAP_CONTENT);
            w.setGravity(Gravity.CENTER);
            w.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
            WindowManager.LayoutParams lp = w.getAttributes();
            lp.dimAmount = 0.78f;
            w.setAttributes(lp);
            if (w.getDecorView() != null) {
                w.getDecorView().setHapticFeedbackEnabled(false);
            }
        }
        return d;
    }

    private void showPrivacyCardSheet() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("隐私说明", d));
        spacer(c, 12);
        c.addView(label("密码只加密发给 Steam，登录凭证保存在本机系统硬件密钥库。", 14f, C_INK, false));
        spacer(c, 10);
        c.addView(label("存档默认留在本机，仅在你手动操作导入或导出时才会传输。", 14f, C_SUB, false));
        disableHapticsTree(c);
        d.show();
    }

    private void showStorageInfoSheetAsync() {
        bgPool.execute(() -> {
            final int instCount = store.countInstalledGames();
            final String usedGames = store.getUsedGameAndModsStorageLabel();
            final String usedSaves = store.getUsedSavesStorageLabel();
            final String free = store.getFreeStorageLabel();
            uiHandler.post(() -> {
                if (isFinishing() || isDestroyed()) return;
                LinearLayout c = new LinearLayout(this);
                c.setOrientation(LinearLayout.VERTICAL);
                Dialog d = createBottomSheet(c);
                c.addView(buildSheetHeaderWithClose("手机存储空间", d));
                spacer(c, 8);
                c.addView(label(
                        "已安装游戏：" + instCount + " / " + store.getAllGames().size() + " 款\n"
                                + "游戏本体与 Mod 占用：" + usedGames + "\n"
                                + "本地存档与快照占用：" + usedSaves + "\n"
                                + "手机剩余可用空间：" + free,
                        13.5f, C_SUB, false));

                List<SteaMuxCatalogAndStore.GameSpec> removable = new ArrayList<>();
                for (SteaMuxCatalogAndStore.GameSpec g : store.getAllGames()) {
                    if (store.isInstalled(g.appId) || store.measureGameFilesBytes(g.appId) > 0 || !store.listInstalledMods(g.appId).isEmpty()) {
                        removable.add(g);
                    }
                }
                if (!removable.isEmpty()) {
                    spacer(c, 14);
                    LinearLayout listCard = cardGroup();
                    listCard.setBackground(box(0xFF111B28, 14, 0xFF213247, 1));
                    for (int i = 0; i < removable.size(); i++) {
                        if (i > 0) listCard.addView(hairline());
                        final SteaMuxCatalogAndStore.GameSpec g = removable.get(i);
                        final boolean hasGame = store.isInstalled(g.appId) || store.measureGameFilesBytes(g.appId) > 0;
                        int modCnt = store.listInstalledMods(g.appId).size();
                        String tag = hasGame
                                ? (modCnt > 0 ? ("本体 + " + modCnt + " 个 Mod") : "已安装本体")
                                : ("仅 " + modCnt + " 个 Mod");
                        listCard.addView(makeBorderlessDetailRow(SteaMuxIcons.Kind.TRASH, "清理《" + g.titleZh + "》", tag, false, true, () -> {
                            d.dismiss();
                            if (hasGame) showUninstallGameSheet(g);
                            else showClearAllModsSheet(g);
                        }));
                    }
                    c.addView(listCard);
                }

                spacer(c, 16);
                c.addView(makeFullCtaButton("知道了", C_EMERALD, C_EMERALD_INK, null, d::dismiss));
                disableHapticsTree(c);
                d.show();
            });
        });
    }

    private void showClearAllModsSheet(final SteaMuxCatalogAndStore.GameSpec game) {
        final List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(game.appId);
        final long modBytes = store.measureModsBytes(game.appId);
        String sizePart = modBytes > 0 ? ("（约 " + SteaMuxCatalogAndStore.formatBytes(modBytes) + "）") : "";

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("清空《" + game.titleZh + "》全部 Mod？", d));
        spacer(c, 8);
        c.addView(label("将一键移除已安装的 " + mods.size() + " 个模组文件" + sizePart + "，并切回纯净原版模式。", 13.5f, C_SUB, false));
        spacer(c, 12);
        c.addView(makeShieldSafetyNote("游戏本体、原版存档与 Mod 历史存档均完整保留，不会被删除。"));
        spacer(c, 16);

        c.addView(makeFullCtaButton("确认清空全部 Mod" + sizePart, 0xFF2C1518, C_DANGER, SteaMuxIcons.Kind.TRASH, () -> {
            d.dismiss();
            bgPool.execute(() -> {
                try {
                    final long freed = store.clearAllMods(game.appId);
                    uiHandler.post(() -> {
                        verifiedUpToDateApps.remove(game.appId);
                        rebuild();
                        toast("已清空《" + game.titleZh + "》全部 Mod，释放 " + SteaMuxCatalogAndStore.formatBytes(freed));
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast(formatModActionFailure("清空 Mod 失败：", e)));
                }
            });
        }));
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    private void showUninstallGameSheet(final SteaMuxCatalogAndStore.GameSpec game) {
        final SteaMuxCatalogAndStore.SaveDeleteTarget pinnedTarget = store.resolveVerifiedSaveDeleteTarget();
        final long gameBytes = store.measureGameFilesBytes(game.appId);
        final long modBytes = store.measureModsBytes(game.appId);
        final long saveBytes = pinnedTarget.verified
                ? store.measureSavesBytesForAccount(game.appId, pinnedTarget.accountKey)
                : 0L;
        final int modCount = store.listInstalledMods(game.appId).size();
        final boolean[] alsoMods = new boolean[]{modCount > 0};
        final boolean[] alsoSaves = new boolean[]{false};

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);
        c.addView(buildSheetHeaderWithClose("卸载《" + game.titleZh + "》", d));
        spacer(c, 8);
        c.addView(label("游戏本体占用 " + SteaMuxCatalogAndStore.formatBytes(gameBytes) + " · 默认完整保留本机存档与备份快照。", 13f, C_SUB, false));
        spacer(c, 12);

        final TextView confirmBtn = new TextView(this);
        confirmBtn.setHapticFeedbackEnabled(false);
        confirmBtn.setTextSize(15.5f);
        confirmBtn.setTypeface(Typeface.DEFAULT_BOLD);
        confirmBtn.setTextColor(C_DANGER);
        confirmBtn.setGravity(Gravity.CENTER);
        confirmBtn.setMinimumHeight(dp(50));
        confirmBtn.setBackground(box(0xFF2C1518, 14, 0xFF5C2329, 1));

        final Runnable refreshUninstallBtn = () -> {
            long total = gameBytes + (alsoMods[0] ? modBytes : 0L) + (alsoSaves[0] ? saveBytes : 0L);
            String sz = total > 0 ? (" · 释放 " + SteaMuxCatalogAndStore.formatBytes(total)) : "";
            String scope = alsoSaves[0]
                    ? "卸载并删除存档"
                    : (alsoMods[0] && modCount > 0 ? "卸载本体与 Mod（保留存档）" : "仅卸载本体（保留 Mod 与存档）");
            confirmBtn.setText(scope + sz);
        };

        LinearLayout optCard = cardGroup();
        optCard.setBackground(box(0xFF111B28, 14, 0xFF213247, 1));
        if (modCount > 0) {
            optCard.addView(makeGreenCheckboxRow(
                    "同时清空全部 Mod（" + modCount + " 个）",
                    "关闭此项可仅卸载游戏本体，保留已安装的模组文件",
                    modBytes > 0 ? SteaMuxCatalogAndStore.formatBytes(modBytes) : "",
                    true,
                    on -> {
                        alsoMods[0] = on;
                        refreshUninstallBtn.run();
                    }));
            optCard.addView(hairline());
        }
        if (pinnedTarget.verified && pinnedTarget.accountKey != null) {
            optCard.addView(makeGreenCheckboxRow(
                    "同时删除当前账号的本机存档与快照",
                    "目标账号：" + pinnedTarget.displayLabel + "（默认不勾选）",
                    saveBytes > 0 ? SteaMuxCatalogAndStore.formatBytes(saveBytes) : "谨慎勾选",
                    false,
                    on -> {
                        alsoSaves[0] = on;
                        refreshUninstallBtn.run();
                    }));
        } else {
            TextView lockWarn = label(
                    pinnedTarget.blockReason != null
                            ? pinnedTarget.blockReason
                            : "当前账号身份待核实，已禁用连带删除存档（游戏本体仍可正常卸载，存档将保留）。",
                    12.5f, C_AMBER, false);
            lockWarn.setPadding(dp(14), dp(12), dp(14), dp(12));
            optCard.addView(lockWarn);
        }
        c.addView(optCard);
        spacer(c, 12);
        c.addView(makeShieldSafetyNote("应用内卸载不会退出 Steam 账号；若从桌面直接卸载 SteaMux App，系统会清除应用内的全部游戏与本机存档。"));
        spacer(c, 16);

        refreshUninstallBtn.run();
        final String confirmedAccountKey = pinnedTarget.verified ? pinnedTarget.accountKey : null;
        confirmBtn.setOnClickListener(v -> {
            final boolean clearModsNow = alsoMods[0];
            final boolean clearSavesNow = alsoSaves[0];
            d.dismiss();
            bgPool.execute(() -> {
                final List<String> completedParts = new ArrayList<>();
                try {
                    store.preflightCleanupSelection(game.appId, clearModsNow, clearSavesNow, confirmedAccountKey);
                    long freed = store.uninstallGameFilesKeepSaves(game.appId);
                    completedParts.add("游戏本体");
                    if (clearModsNow) {
                        freed += store.clearModsVerifiedForUninstall(game.appId, clearSavesNow, confirmedAccountKey);
                        completedParts.add("全部 Mod");
                    }
                    if (clearSavesNow) {
                        freed += store.clearAccountSavesVerified(game.appId, confirmedAccountKey);
                        completedParts.add("当前账号本机存档与快照");
                    }
                    final long finalFreed = freed;
                    uiHandler.post(() -> {
                        failedDownloadApps.remove(game.appId);
                        verifiedUpToDateApps.remove(game.appId);
                        rebuild();
                        toast("已卸载《" + game.titleZh + "》，释放 "
                                + SteaMuxCatalogAndStore.formatBytes(finalFreed)
                                + (clearSavesNow ? "（指定账号本机存档已清理）" : "（本机存档已完整保留）"));
                    });
                } catch (Exception e) {
                    final String partialPrefix = completedParts.isEmpty()
                            ? "卸载清理未完成："
                            : ("已完成" + String.join("、", completedParts) + "清理，其余项目已中止保留：");
                    uiHandler.post(() -> {
                        if (!completedParts.isEmpty()) {
                            failedDownloadApps.remove(game.appId);
                            verifiedUpToDateApps.remove(game.appId);
                        }
                        rebuild();
                        toast(partialPrefix + e.getMessage());
                    });
                }
            });
        });
        c.addView(confirmBtn);
        spacer(c, 10);
        c.addView(makeCenteredTextCancel("取消", d::dismiss));
        disableHapticsTree(c);
        d.show();
    }

    private View buildSheetHeaderWithClose(String title, Dialog d) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(label(title, 20f, C_INK, true),
                new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        // 44dp x 44dp real touch target wrapping 32dp visual close circle
        FrameLayout closeHitHost = new FrameLayout(this);
        closeHitHost.setHapticFeedbackEnabled(false);
        closeHitHost.setContentDescription("关闭弹层");
        FrameLayout closeCircle = new FrameLayout(this);
        closeCircle.setBackground(box(0xFF172334, 99, 0xFF243449, 1));
        FrameLayout.LayoutParams iconLp = new FrameLayout.LayoutParams(dp(14), dp(14), Gravity.CENTER);
        closeCircle.addView(new SteaMuxIcons(this, SteaMuxIcons.Kind.CLOSE, C_INK, 1.75f), iconLp);
        FrameLayout.LayoutParams circleLp = new FrameLayout.LayoutParams(dp(32), dp(32), Gravity.END | Gravity.CENTER_VERTICAL);
        closeHitHost.addView(closeCircle, circleLp);
        closeHitHost.setLayoutParams(new LinearLayout.LayoutParams(dp(44), dp(44)));
        closeHitHost.setOnClickListener(v -> d.dismiss());
        row.addView(closeHitHost);
        return row;
    }

    /** 19: Minimalist Centered Version Update Card (1:1 with 19-self-update-sheet.png, clean Chinese retry state) */
    private void showSelfUpdateSheet(SteaMuxSelfUpdater.ReleaseInfo initialInfo) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("版本更新", d));
        spacer(c, 10);

        String installedVer = SteaMuxSelfUpdater.getInstalledVersionName(this);
        SteaMuxSelfUpdater.ReleaseInfo info = initialInfo != null ? initialInfo : selfUpdateInfo;
        boolean hasUpdate = info != null && info.hasUpdate;

        final TextView verTv = label(
                hasUpdate ? ("发现新版本  v" + info.latestVersion + "（当前 v" + installedVer + "）")
                        : ("当前版本  v" + installedVer),
                14f,
                hasUpdate ? C_CYAN_TEXT : C_SUB,
                hasUpdate);
        c.addView(verTv);

        final TextView errTv = label(
                selfUpdateError != null ? selfUpdateError : "",
                13f,
                C_AMBER,
                false);
        errTv.setPadding(0, dp(8), 0, 0);
        errTv.setVisibility(selfUpdateError != null ? View.VISIBLE : View.GONE);
        c.addView(errTv);

        spacer(c, 18);

        final TextView actionBtn = new TextView(this);
        actionBtn.setHapticFeedbackEnabled(false);
        actionBtn.setTextSize(16f);
        actionBtn.setTypeface(Typeface.DEFAULT_BOLD);
        actionBtn.setTextColor(C_EMERALD_INK);
        actionBtn.setGravity(Gravity.CENTER);
        actionBtn.setMinimumHeight(dp(50));
        actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));

        final TextView recheckLink = label("重新检查更新", 13.5f, C_CYAN_TEXT, true);
        recheckLink.setHapticFeedbackEnabled(false);
        recheckLink.setGravity(Gravity.CENTER);
        recheckLink.setMinimumHeight(dp(38));
        recheckLink.setPadding(0, dp(10), 0, 0);
        recheckLink.setVisibility(View.GONE);

        final boolean[] renderedInstallable = new boolean[]{false};
        Runnable refreshCardUi = () -> {
            SteaMuxSelfUpdater.ReleaseInfo cur = selfUpdateInfo;
            boolean upd = cur != null && cur.hasUpdate;
            renderedInstallable[0] = !downloadingSelfUpdate && !checkingSelfUpdate && upd;
            if (checkingSelfUpdate) {
                verTv.setText("正在检查更新（当前 v" + installedVer + "）");
                verTv.setTextColor(C_CYAN_TEXT);
            } else if (upd) {
                verTv.setText("发现新版本  v" + cur.latestVersion + "（当前 v" + installedVer + "）");
                verTv.setTextColor(C_CYAN_TEXT);
            } else if (selfUpdateCheckedOnce && selfUpdateError == null) {
                verTv.setText("当前已是最新版本  v" + installedVer);
                verTv.setTextColor(C_EMERALD);
            } else {
                verTv.setText("当前版本  v" + installedVer);
                verTv.setTextColor(C_SUB);
            }
            if (selfUpdateError != null) {
                errTv.setText(selfUpdateError);
                errTv.setVisibility(View.VISIBLE);
            } else {
                errTv.setVisibility(View.GONE);
            }
            recheckLink.setVisibility((selfUpdateCheckedOnce && !upd && !checkingSelfUpdate && !downloadingSelfUpdate && selfUpdateError == null)
                    ? View.VISIBLE : View.GONE);
            if (downloadingSelfUpdate) {
                actionBtn.setText("正在下载 " + selfUpdatePercent + "%...");
                actionBtn.setTextColor(C_EMERALD_INK);
                actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));
            } else if (checkingSelfUpdate) {
                actionBtn.setText("正在检查...");
                actionBtn.setTextColor(C_SUB);
                actionBtn.setBackground(box(C_ELEVATED, 14, 0, 0));
            } else if (upd) {
                actionBtn.setText(SteaMuxSelfUpdater.hasVerifiedReadyApk()
                        ? ("立即安装 v" + cur.latestVersion)
                        : ("更新到最新版 v" + cur.latestVersion));
                actionBtn.setTextColor(C_EMERALD_INK);
                actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));
            } else if (selfUpdateError != null) {
                actionBtn.setText("重新检查");
                actionBtn.setTextColor(C_EMERALD_INK);
                actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));
            } else if (selfUpdateCheckedOnce) {
                actionBtn.setText("已是最新版本");
                actionBtn.setTextColor(C_EMERALD);
                actionBtn.setBackground(box(0xFF0C2920, 14, 0xFF1E5D48, 1));
            } else {
                actionBtn.setText("检查更新");
                actionBtn.setTextColor(C_EMERALD_INK);
                actionBtn.setBackground(box(C_EMERALD, 14, 0, 0));
            }
        };
        refreshCardUi.run();
        activeSelfUpdateCardRefresh = () -> {
            if (d.isShowing()) {
                refreshCardUi.run();
            }
        };

        Runnable triggerFreshCheck = () -> {
            if (downloadingSelfUpdate || checkingSelfUpdate) return;
            errTv.setVisibility(View.GONE);
            triggerSelfUpdateCheckInternal(true, () -> {
                if (d.isShowing()) {
                    refreshCardUi.run();
                }
            });
            refreshCardUi.run();
        };
        recheckLink.setOnClickListener(v -> triggerFreshCheck.run());

        actionBtn.setOnClickListener(v -> {
            if (downloadingSelfUpdate || checkingSelfUpdate) return;
            final SteaMuxSelfUpdater.ReleaseInfo cur = selfUpdateInfo;
            if (cur != null && cur.hasUpdate && renderedInstallable[0]) {
                Runnable startSelfDl = () -> {
                    downloadingSelfUpdate = true;
                    selfUpdatePercent = 1;
                    refreshCardUi.run();
                    rebuild();

                    SteaMuxSelfUpdater.downloadAndInstall(this, cur, new SteaMuxSelfUpdater.DownloadCallback() {
                        @Override
                        public void onProgress(int percent, long downloadedBytes, long totalBytes) {
                            selfUpdatePercent = percent;
                            if (d.isShowing()) refreshCardUi.run();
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
                    checkCellularGateThenRun(" SteaMux v" + cur.latestVersion + " 更新包", startSelfDl);
                }
            } else if (selfUpdateCheckedOnce && selfUpdateError == null) {
                d.dismiss();
            } else {
                triggerFreshCheck.run();
            }
        });
        c.addView(actionBtn);
        c.addView(recheckLink);

        spacer(c, 14);
        LinearLayout relLink = new LinearLayout(this);
        relLink.setHapticFeedbackEnabled(false);
        relLink.setOrientation(LinearLayout.HORIZONTAL);
        relLink.setGravity(Gravity.CENTER);
        relLink.setMinimumHeight(dp(40));
        relLink.addView(label("版本发布页", 13.5f, C_SUB, true));
        View extIcon = SteaMuxIcons.create(this, SteaMuxIcons.Kind.EXTERNAL_LINK, C_SUB, 14);
        LinearLayout.LayoutParams elp = new LinearLayout.LayoutParams(dp(14), dp(14));
        elp.leftMargin = dp(5);
        relLink.addView(extIcon, elp);
        relLink.setOnClickListener(v -> {
            d.dismiss();
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("https://github.com/xinna2001/steamux/releases")));
        });
        c.addView(relLink);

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
                    final boolean hasSavesToBackUp = store.hasAnySaves(game.appId);
                    if (hasSavesToBackUp) {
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
                            store.recordVerificationOutcome(game.appId, false, selectedMods, false);
                            verifiedUpToDateApps.remove(game.appId);
                            startSts2EngineDownloadAndInstall(game);
                        } else {
                            store.recordVerificationOutcome(game.appId, doBase, selectedMods, false);
                            if (store.describeVerifiedRightLabel(game.appId, store.listInstalledMods(game.appId), true) != null) {
                                verifiedUpToDateApps.put(game.appId, true);
                            } else {
                                verifiedUpToDateApps.remove(game.appId);
                            }
                            rebuild();
                            String scope = doBase ? "《" + game.titleZh + "》本体" : "";
                            if (verifiedMods > 0) scope += (doBase ? "和 " : "") + verifiedMods + " 个所选 Mod";
                            toast((hasSavesToBackUp ? "存档已备份，" : "") + scope + "已核验");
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

    /** 17: 登录 Steam Prompt Card (for uninstalled game detail CTA) */
    private void showSteamLoginPromptSheet(SteaMuxCatalogAndStore.GameSpec game) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("登录 Steam", d));
        spacer(c, 8);
        c.addView(label("验证正版入库需要先登录 Steam（各账号本机存档自动隔离），也可直接从手机导入已有的正版游戏文件。", 13.5f, C_SUB, false));
        spacer(c, 16);

        c.addView(makeFullCtaButton("登录 Steam", C_EMERALD, C_EMERALD_INK, null, () -> {
            d.dismiss();
            showSteamLoginCardSheet(false, false);
        }));
        spacer(c, 10);
        c.addView(makeSheetBtn("从本地导入正版游戏文件", C_ELEVATED, C_CYAN_TEXT, () -> {
            d.dismiss();
            showGameFileImportSheet(game);
        }));
        disableHapticsTree(c);
        d.show();
    }

    private EditText makeModalInputField(String hint, int inputType, String autofillHint) {
        EditText et = new EditText(this);
        et.setHapticFeedbackEnabled(false);
        et.setHint(hint);
        et.setHintTextColor(C_MUTED);
        et.setTextColor(C_INK);
        et.setTextSize(15f);
        et.setSingleLine(true);
        et.setInputType(inputType);
        et.setPadding(dp(14), dp(13), dp(14), dp(13));
        et.setBackground(box(0xFF0A111B, 13, 0xFF1F3046, 1));
        et.setOnFocusChangeListener((v, hasFocus) ->
                v.setBackground(box(0xFF0A111B, 13, hasFocus ? C_CYAN : 0xFF1F3046, 1)));
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && autofillHint != null) {
            et.setAutofillHints(autofillHint);
        }
        return et;
    }

    private View makeKeepSignedInCard(final boolean[] keepState, final String subOn, final String subOff) {
        final LinearLayout card = new LinearLayout(this);
        card.setHapticFeedbackEnabled(false);
        card.setOrientation(LinearLayout.HORIZONTAL);
        card.setGravity(Gravity.CENTER_VERTICAL);
        card.setPadding(dp(13), dp(10), dp(13), dp(10));

        final LinearLayout textCol = new LinearLayout(this);
        textCol.setOrientation(LinearLayout.VERTICAL);
        textCol.addView(label("保持登录", 14f, C_INK, true));
        final TextView subTv = label(keepState[0] ? subOn : subOff, 11.5f, C_SUB, false);
        subTv.setPadding(0, dp(2), dp(8), 0);
        textCol.addView(subTv);
        card.addView(textCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        final FrameLayout swSlot = new FrameLayout(this);
        final Runnable[] refreshSwitch = new Runnable[1];
        refreshSwitch[0] = () -> {
            card.setBackground(box(keepState[0] ? 0xFF0A211C : 0xFF0A111B, 13, keepState[0] ? 0xFF1A5243 : 0xFF1F3046, 1));
            subTv.setText(keepState[0] ? subOn : subOff);
            swSlot.removeAllViews();
            swSlot.addView(makeSwitchWidget(keepState[0], () -> {
                if (!card.isEnabled()) return;
                keepState[0] = !keepState[0];
                refreshSwitch[0].run();
            }));
        };
        refreshSwitch[0].run();
        card.addView(swSlot);
        card.setOnClickListener(v -> {
            if (!card.isEnabled()) return;
            keepState[0] = !keepState[0];
            refreshSwitch[0].run();
        });
        return card;
    }

    /**
     * 04: Minimalist Centered Steam Login Card (ARMux-grade Keep-Signed-In + Read-Only Password Dots):
     * - Keeps password dots (••••••••) visible in read-only state during login & Guard verification (never blanks prematurely!).
     * - Pre-auth official route check: shows clean "连不上 Steam，请检查网络" + [重试] without raw WebView errors!
     */
    private void showSteamLoginCardSheet(final boolean clearExistingSession, final boolean forceOfflinePreview) {
        final String previousSteamId = store.getSteamId64();
        if (clearExistingSession) {
            if (store.signOutSteam()) {
                workshopResults.clear();
                try {
                    CookieManager.getInstance().removeAllCookies(null);
                    CookieManager.getInstance().flush();
                } catch (Throwable ignored) {}
            }
            rebuild();
        }

        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose("登录 Steam", d));
        spacer(c, 14);

        final EditText acctInput = makeModalInputField(
                "Steam 账号",
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS,
                Build.VERSION.SDK_INT >= Build.VERSION_CODES.O ? View.AUTOFILL_HINT_USERNAME : null);
        String savedLastAcct = store.getLastSteamAccountName();
        if (!clearExistingSession && !savedLastAcct.isEmpty()) {
            acctInput.setText(savedLastAcct);
            acctInput.setSelection(savedLastAcct.length());
        }
        c.addView(acctInput);
        spacer(c, 11);

        final EditText passInput = makeModalInputField(
                "密码",
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD,
                Build.VERSION.SDK_INT >= Build.VERSION_CODES.O ? View.AUTOFILL_HINT_PASSWORD : null);
        c.addView(passInput);

        final String[] lastSubmittedAcct = new String[]{""};
        acctInput.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {}
            @Override
            public void afterTextChanged(Editable s) {
                String cur = s != null ? s.toString().trim() : "";
                if (!lastSubmittedAcct[0].isEmpty() && !lastSubmittedAcct[0].equalsIgnoreCase(cur)) {
                    passInput.setText("");
                    lastSubmittedAcct[0] = "";
                }
            }
        });

        final LinearLayout guardWrap = new LinearLayout(this);
        guardWrap.setOrientation(LinearLayout.VERTICAL);
        guardWrap.setVisibility(View.GONE);
        spacer(guardWrap, 11);
        final EditText guardInput = makeModalInputField(
                "Steam 令牌验证码",
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS,
                null);
        guardWrap.addView(guardInput);
        c.addView(guardWrap);

        spacer(c, 11);
        final boolean[] keepSignedIn = new boolean[]{true};
        final View keepCard = makeKeepSignedInCard(
                keepSignedIn,
                "加密保存到系统密钥库，覆盖更新免重登",
                "仅本次打开有效，退出应用后不留存");
        c.addView(keepCard);

        // Inline route/error banner with [重试] entry (hidden when healthy)
        final LinearLayout noticeBar = new LinearLayout(this);
        noticeBar.setOrientation(LinearLayout.HORIZONTAL);
        noticeBar.setGravity(Gravity.CENTER_VERTICAL);
        noticeBar.setPadding(dp(12), dp(9), dp(10), dp(9));
        noticeBar.setBackground(box(0xFF241B11, 12, 0xFF543915, 1));
        final TextView noticeTv = label("连不上 Steam，请检查网络", 12.5f, C_AMBER, true);
        noticeBar.addView(noticeTv, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        LinearLayout.LayoutParams noticeLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        noticeLp.topMargin = dp(12);
        noticeBar.setVisibility(forceOfflinePreview ? View.VISIBLE : View.GONE);

        final boolean[] busy = new boolean[]{false};
        final boolean[] sheetDismissed = new boolean[]{false};
        final int[] precheckSeq = new int[]{0};
        final SteaMuxAndroidSteamAuth.RouteProbe[] latestHealthyProbe = new SteaMuxAndroidSteamAuth.RouteProbe[]{null};
        final SteaMuxAndroidSteamAuth.AuthOutcome[] pendingGuardState = new SteaMuxAndroidSteamAuth.AuthOutcome[]{null};
        final ConnectivityManager[] loginCmRef = new ConnectivityManager[]{null};
        final ConnectivityManager.NetworkCallback[] loginNetCbRef = new ConnectivityManager.NetworkCallback[]{null};
        d.setOnDismissListener(dlg -> {
            sheetDismissed[0] = true;
            passInput.setText("");
            guardInput.setText("");
            if (loginCmRef[0] != null && loginNetCbRef[0] != null) {
                try { loginCmRef[0].unregisterNetworkCallback(loginNetCbRef[0]); } catch (Throwable ignored) {}
            }
            if (activeModalDialog == dlg) {
                activeModalDialog = null;
            }
        });

        final Runnable setCredInputsEditableFalse = () -> {
            acctInput.setEnabled(false);
            passInput.setEnabled(false);
            keepCard.setEnabled(false);
            acctInput.setAlpha(0.72f);
            passInput.setAlpha(0.72f);
            keepCard.setAlpha(0.55f);
        };
        final Runnable setCredInputsEditableTrue = () -> {
            acctInput.setEnabled(true);
            passInput.setEnabled(true);
            keepCard.setEnabled(true);
            acctInput.setAlpha(1.0f);
            passInput.setAlpha(1.0f);
            keepCard.setAlpha(1.0f);
        };

        final TextView submitBtn = new TextView(this);
        submitBtn.setHapticFeedbackEnabled(false);
        submitBtn.setText("登录");
        submitBtn.setTextSize(16f);
        submitBtn.setTypeface(Typeface.DEFAULT_BOLD);
        submitBtn.setTextColor(C_EMERALD_INK);
        submitBtn.setGravity(Gravity.CENTER);
        submitBtn.setMinimumHeight(dp(50));
        submitBtn.setBackground(box(C_EMERALD, 14, 0, 0));

        Runnable runRoutePrecheck = () -> {
            final int mySeq = ++precheckSeq[0];
            if (forceOfflinePreview) {
                latestHealthyProbe[0] = null;
                noticeTv.setText("连不上 Steam，请检查网络");
                noticeBar.setVisibility(View.VISIBLE);
                return;
            }
            bgPool.execute(() -> {
                final SteaMuxAndroidSteamAuth.RouteProbe probe = SteaMuxAndroidSteamAuth.probeOfficialRoutes(this);
                uiHandler.post(() -> {
                    if (mySeq < precheckSeq[0]) return;
                    if (sheetDismissed[0] || !d.isShowing() || busy[0]) return;
                    if (latestHealthyProbe[0] != null && probe.probedAtMs < latestHealthyProbe[0].probedAtMs) return;
                    if (!probe.reachable) {
                        latestHealthyProbe[0] = null;
                        noticeTv.setText(probe.userHint);
                        noticeBar.setVisibility(View.VISIBLE);
                    } else {
                        latestHealthyProbe[0] = probe;
                        if (pendingGuardState[0] != null) {
                            String guardPrompt = pendingGuardState[0].guardPrompt;
                            if (guardPrompt != null && !guardPrompt.isEmpty()) {
                                noticeTv.setText(guardPrompt);
                                noticeBar.setVisibility(View.VISIBLE);
                            } else {
                                noticeBar.setVisibility(View.GONE);
                            }
                        } else if (probe.userHint != null && !probe.userHint.isEmpty()) {
                            noticeTv.setText(probe.userHint);
                            noticeBar.setVisibility(View.VISIBLE);
                        } else {
                            noticeBar.setVisibility(View.GONE);
                        }
                    }
                });
            });
        };

        View retryPill = makeCyanOutlinePill("重试", runRoutePrecheck);
        LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        rlp.leftMargin = dp(8);
        noticeBar.addView(retryPill, rlp);
        c.addView(noticeBar, noticeLp);

        spacer(c, 15);

        submitBtn.setOnClickListener(v -> {
            if (busy[0]) return;
            final SteaMuxAndroidSteamAuth.AuthOutcome guardSnap = pendingGuardState[0];
            final String acct = acctInput.getText().toString().trim();
            final String pass = passInput.getText().toString();
            final String code = guardInput.getText().toString().trim();
            final boolean rememberChoice = keepSignedIn[0];
            if (guardSnap != null) {
                if (code.isEmpty()) {
                    noticeTv.setText("请输入 Steam 令牌验证码");
                    noticeBar.setVisibility(View.VISIBLE);
                    return;
                }
            } else if (acct.isEmpty() || pass.isEmpty()) {
                noticeTv.setText("请输入 Steam 账号和密码");
                noticeBar.setVisibility(View.VISIBLE);
                return;
            }

            lastSubmittedAcct[0] = acct;
            busy[0] = true;
            setCredInputsEditableFalse.run();
            guardInput.setEnabled(false);
            submitBtn.setText(guardSnap != null ? "正在核验验证码..." : "正在连接 Steam...");
            submitBtn.setAlpha(0.75f);
            noticeBar.setVisibility(View.GONE);

            final SteaMuxAndroidSteamAuth.RouteProbe cachedProbe = latestHealthyProbe[0];
            bgPool.execute(() -> {
                final SteaMuxAndroidSteamAuth.AuthOutcome outcome = (guardSnap != null)
                        ? SteaMuxAndroidSteamAuth.submitGuardCode(
                                this,
                                guardSnap.apiOrigin,
                                guardSnap.clientId,
                                guardSnap.requestId,
                                guardSnap.steamId64,
                                guardSnap.guardCodeType,
                                code,
                                guardSnap.accountName)
                        : SteaMuxAndroidSteamAuth.beginSignIn(this, acct, pass, cachedProbe, rememberChoice);

                uiHandler.post(() -> {
                    busy[0] = false;
                    submitBtn.setAlpha(1.0f);
                    if (sheetDismissed[0] || !d.isShowing()) return;

                    if (outcome.status == SteaMuxAndroidSteamAuth.AuthOutcome.STATUS_SUCCESS) {
                        int savedMode = store.saveAuthenticatedSteamSession(
                                outcome.steamId64,
                                outcome.accountName,
                                outcome.accessToken,
                                outcome.refreshToken,
                                rememberChoice);
                        if (store.didSteamOldAuthSurvive() || !outcome.steamId64.equals(store.getSteamId64())) {
                            pendingGuardState[0] = null;
                            setCredInputsEditableTrue.run();
                            guardInput.setEnabled(true);
                            guardInput.setText("");
                            guardWrap.setVisibility(View.GONE);
                            String keepOldMsg = "旧账号仍在（系统密钥库暂无法更新登录凭证），请解锁手机屏幕后重试";
                            noticeTv.setText(keepOldMsg);
                            noticeBar.setVisibility(View.VISIBLE);
                            submitBtn.setText("登录");
                            rebuild();
                            toast(keepOldMsg);
                            return;
                        }
                        if (previousSteamId != null && !previousSteamId.equals(outcome.steamId64)) {
                            workshopResults.clear();
                        }
                        d.dismiss();
                        rebuild();
                        if (store.didSteamPersistenceFallback()) {
                            toast("已登录 Steam：" + store.getSteamAccountLabel() + "（系统密钥库暂不可写，本次仅当前会话有效）");
                        } else if (savedMode == SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY) {
                            toast("已登录 Steam：" + store.getSteamAccountLabel() + "（仅本次有效）");
                        } else {
                            toast("已登录并保存 Steam：" + store.getSteamAccountLabel());
                        }
                    } else if (outcome.status == SteaMuxAndroidSteamAuth.AuthOutcome.STATUS_NEEDS_GUARD) {
                        pendingGuardState[0] = outcome;
                        // Keep •••••••• password dots visible in read-only state (never clear prematurely!)
                        setCredInputsEditableFalse.run();
                        guardWrap.setVisibility(View.VISIBLE);
                        guardInput.setEnabled(true);
                        guardInput.requestFocus();
                        noticeTv.setText(outcome.guardPrompt);
                        noticeBar.setVisibility(View.VISIBLE);
                        submitBtn.setText("验证并登录");
                    } else if (guardSnap != null &&
                            (outcome.status == SteaMuxAndroidSteamAuth.AuthOutcome.STATUS_GUARD_RETRYABLE
                                    || outcome.status == SteaMuxAndroidSteamAuth.AuthOutcome.STATUS_NETWORK_ERROR)) {
                        // Keep active Guard session AND read-only •••••••• dots intact so next tap retries ONLY the Guard code!
                        pendingGuardState[0] = guardSnap;
                        setCredInputsEditableFalse.run();
                        if (outcome.message != null && outcome.message.contains("不正确")) {
                            guardInput.setText("");
                        }
                        guardWrap.setVisibility(View.VISIBLE);
                        guardInput.setEnabled(true);
                        guardInput.requestFocus();
                        noticeTv.setText(outcome.message);
                        noticeBar.setVisibility(View.VISIBLE);
                        submitBtn.setText("验证并登录");
                    } else {
                        // Initial login error or expired Guard session: re-enable inputs without wiping password unless Guard expired!
                        pendingGuardState[0] = null;
                        latestHealthyProbe[0] = null;
                        setCredInputsEditableTrue.run();
                        guardInput.setEnabled(true);
                        if (guardSnap != null) {
                            guardInput.setText("");
                        }
                        guardWrap.setVisibility(View.GONE);
                        noticeTv.setText(outcome.message);
                        noticeBar.setVisibility(View.VISIBLE);
                        submitBtn.setText("登录");
                    }
                });
            });
        });

        c.addView(submitBtn);
        disableHapticsTree(c);
        d.show();
        runRoutePrecheck.run();
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm != null) {
                ConnectivityManager.NetworkCallback cb = new ConnectivityManager.NetworkCallback() {
                    @Override
                    public void onAvailable(Network network) {
                        uiHandler.post(runRoutePrecheck);
                    }
                    @Override
                    public void onLost(Network network) {
                        uiHandler.post(runRoutePrecheck);
                    }
                };
                cm.registerDefaultNetworkCallback(cb);
                loginCmRef[0] = cm;
                loginNetCbRef[0] = cb;
            }
        } catch (Throwable ignored) {}
    }

    /** 18: 当前账号未拥有这款游戏 Centered Sheet */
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
            if (!store.signOutSteam()) {
                rebuild();
                toast("旧账号仍在（系统密钥库暂无法清除旧凭证），请解锁手机屏幕后重试");
                return;
            }
            workshopResults.clear();
            d.dismiss();
            showSteamLoginCardSheet(true, false);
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
        String persistDesc = store.getSteamAuthState() == SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY
                ? "当前为单次会话登录（退出应用后不留存凭证）；退出账号不会影响 Nexus 账号或本机独立存档。"
                : "当前凭证已加密保存在系统密钥库（覆盖升级免重登）；退出账号不会影响 Nexus 账号或本机独立存档。";
        c.addView(label(persistDesc, 12.5f, C_SUB, false));
        spacer(c, 16);

        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.HORIZONTAL);
        btns.addView(makeSheetBtn("切换账号", C_ELEVATED, C_CYAN_TEXT, () -> {
            if (!store.signOutSteam()) {
                rebuild();
                toast("旧账号仍在（系统密钥库暂无法清除旧凭证），请解锁手机屏幕后重试");
                return;
            }
            workshopResults.clear();
            d.dismiss();
            showSteamLoginCardSheet(true, false);
        }), new LinearLayout.LayoutParams(0, dp(46), 1f));
        View out = makeSheetBtn("退出登录", 0xFF2C1518, C_DANGER, () -> {
            if (!store.signOutSteam()) {
                rebuild();
                toast("系统密钥库暂无法删除登录凭证，请解锁手机屏幕后重试");
                return;
            }
            workshopResults.clear();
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

    private void showNexusAuthSheet() {
        SteaMuxNexusClient.AccountStatus st = nexusClient.getAccountStatus();
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(st.authorized ? ("Nexus 账号 · " + st.userName) : "绑定 Nexus Mods 账号", d));
        spacer(c, 10);

        if (st.authState == SteaMuxNexusClient.AUTH_TEMPORARILY_LOCKED) {
            c.addView(label("系统硬件密钥库当前处于锁定状态，请先解锁手机屏幕后重新打开，原有绑定凭证会自动恢复。", 13.5f, C_AMBER, true));
            spacer(c, 16);
            c.addView(makeSheetBtn("重试读取", C_ELEVATED, C_CYAN_TEXT, () -> {
                d.dismiss();
                rebuild();
            }));
        } else if (st.authorized) {
            String modeNote = st.authState == SteaMuxNexusClient.AUTH_SESSION_ONLY
                    ? "当前为单次会话授权（退出后不留存）。"
                    : "当前授权已加密保存在本机密钥库，应用覆盖更新后依然有效。";
            c.addView(label((st.isPremium
                    ? "会员账号支持点按「安装」直接静默下载并启用模组。"
                    : "支持自动接收模组下载并检查 SMAPI 前置依赖。") + "\n" + modeNote, 13.5f, C_SUB, false));
            final TextView unbindErrTv = label("", 12.5f, C_AMBER, true);
            unbindErrTv.setPadding(0, dp(8), 0, 0);
            unbindErrTv.setVisibility(View.GONE);
            c.addView(unbindErrTv);
            spacer(c, 16);
            c.addView(makeSheetBtn("解除绑定（不影响 Steam 账号）", 0xFF2C1518, C_DANGER, () -> {
                if (!nexusClient.signOut()) {
                    unbindErrTv.setText("系统密钥库删除失败，当前绑定尚未解除，请解锁屏幕后重试");
                    unbindErrTv.setVisibility(View.VISIBLE);
                    rebuild();
                    toast("系统密钥库删除失败，请重试解除绑定");
                    return;
                }
                d.dismiss();
                rebuild();
                toast("已解除 Nexus Mods 账号绑定");
            }));
        } else {
            c.addView(label("粘贴个人 API Key 即可开启自动接收与一键直装。", 13f, C_SUB, false));
            spacer(c, 12);
            final EditText keyInput = makeModalInputField(
                    "粘贴 Personal API Key",
                    InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD,
                    null);
            c.addView(keyInput);
            spacer(c, 11);

            final boolean[] keepNexusSignedIn = new boolean[]{true};
            final View keepNexusCard = makeKeepSignedInCard(
                    keepNexusSignedIn,
                    "加密保存到系统密钥库，覆盖更新免重绑",
                    "仅本次打开有效，退出应用后不留存");
            c.addView(keepNexusCard);

            final TextView errTv = label("", 12.5f, C_AMBER, true);
            errTv.setPadding(0, dp(8), 0, 0);
            errTv.setVisibility(View.GONE);
            c.addView(errTv);
            spacer(c, 14);

            d.setOnDismissListener(dlg -> {
                keyInput.setText("");
                if (activeModalDialog == dlg) activeModalDialog = null;
            });

            final TextView bindBtn = new TextView(this);
            bindBtn.setHapticFeedbackEnabled(false);
            bindBtn.setText("验证并绑定");
            bindBtn.setTextSize(15.5f);
            bindBtn.setTypeface(Typeface.DEFAULT_BOLD);
            bindBtn.setTextColor(C_EMERALD_INK);
            bindBtn.setGravity(Gravity.CENTER);
            bindBtn.setMinimumHeight(dp(48));
            bindBtn.setBackground(box(C_EMERALD, 14, 0, 0));
            bindBtn.setOnClickListener(v -> {
                final String raw = keyInput.getText().toString().trim();
                final boolean rememberChoice = keepNexusSignedIn[0];
                if (raw.isEmpty()) {
                    errTv.setText("请先粘贴 API Key");
                    errTv.setVisibility(View.VISIBLE);
                    return;
                }
                keyInput.setEnabled(false);
                keyInput.setAlpha(0.72f);
                keepNexusCard.setEnabled(false);
                keepNexusCard.setAlpha(0.55f);
                bindBtn.setEnabled(false);
                bindBtn.setText("正在验证...");
                errTv.setVisibility(View.GONE);
                bgPool.execute(() -> {
                    try {
                        final SteaMuxNexusClient.AccountStatus ok = nexusClient.validateAndSaveApiKey(raw, rememberChoice);
                        uiHandler.post(() -> {
                            if (ok.oldAuthSurvived) {
                                if (d.isShowing()) {
                                    keyInput.setEnabled(true);
                                    keyInput.setAlpha(1.0f);
                                    keepNexusCard.setEnabled(true);
                                    keepNexusCard.setAlpha(1.0f);
                                    bindBtn.setEnabled(true);
                                    bindBtn.setText("验证并绑定");
                                    errTv.setText("旧账号仍在（系统密钥库暂无法更新绑定），请解锁手机屏幕后重试");
                                    errTv.setVisibility(View.VISIBLE);
                                }
                                rebuild();
                                toast("旧账号仍在，请解锁手机屏幕后重试");
                                return;
                            }
                            if (d.isShowing()) d.dismiss();
                            rebuild();
                            if (ok.persistenceFallback) {
                                toast("已授权 Nexus：" + ok.userName + "（系统密钥库暂不可写，本次仅当前会话有效）");
                            } else if (ok.authState == SteaMuxNexusClient.AUTH_SESSION_ONLY) {
                                toast("已授权 Nexus 账号：" + ok.userName + "（仅本次有效）");
                            } else {
                                toast("已绑定并保存 Nexus 账号：" + ok.userName);
                            }
                        });
                    } catch (Exception e) {
                        uiHandler.post(() -> {
                            if (!d.isShowing()) return;
                            keyInput.setEnabled(true);
                            keyInput.setAlpha(1.0f);
                            keepNexusCard.setEnabled(true);
                            keepNexusCard.setAlpha(1.0f);
                            bindBtn.setEnabled(true);
                            bindBtn.setText("验证并绑定");
                            errTv.setText(e.getMessage() != null ? e.getMessage() : "连不上 Nexus Mods，请检查网络");
                            errTv.setVisibility(View.VISIBLE);
                        });
                    }
                });
            });
            c.addView(bindBtn);
            spacer(c, 10);
            c.addView(makeSheetBtn("打开个人 API Key 页面", C_ELEVATED, C_CYAN_TEXT, () -> {
                d.dismiss();
                showInAppWebSheet("Nexus Mods API Key", "https://next.nexusmods.com/settings/api-keys");
            }));
        }

        disableHapticsTree(c);
        d.show();
    }

    private void installNexusModFlow(final SteaMuxCatalogAndStore.GameSpec game, final SteaMuxNexusClient.NexusModEntry item) {
        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
            toast("连不上 Nexus Mods，请检查网络");
            return;
        }
        SteaMuxNexusClient.AccountStatus st = nexusClient.getAccountStatus();
        if (st.authorized && st.isPremium) {
            toast("正在下载并安装 " + item.name + "...");
            bgPool.execute(() -> {
                File zip = null;
                try {
                    zip = nexusClient.downloadViaNexusApiIfPossible(game.appId, item.modId, null);
                } catch (Exception ignored) {}
                if (zip != null) {
                    try {
                        final String installedName = store.importModZipFile(game.appId, zip, "Nexus Mods", item.modId);
                        final String msg = formatModInstalledToast(game.appId, installedName);
                        uiHandler.post(() -> {
                            rebuild();
                            toast(msg);
                        });
                    } catch (Exception e) {
                        uiHandler.post(() -> toast(formatModActionFailure("模组安装未完成：", e)));
                    } finally {
                        zip.delete();
                    }
                    return;
                }
                uiHandler.post(() -> showInAppNexusInstallSheet(game, item));
            });
            return;
        }
        showInAppNexusInstallSheet(game, item);
    }

    private void showInAppNexusInstallSheet(final SteaMuxCatalogAndStore.GameSpec game, final SteaMuxNexusClient.NexusModEntry item) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(item.name, d));
        spacer(c, 6);
        final TextView tipTv = label("在下方页面点下载后将自动接收、检查前置依赖并启用模组。", 12.5f, C_SUB, false);
        c.addView(tipTv);
        spacer(c, 10);

        final FrameLayout stage = new FrameLayout(this);
        final LinearLayout errBox = new LinearLayout(this);
        errBox.setOrientation(LinearLayout.VERTICAL);
        errBox.setGravity(Gravity.CENTER);
        errBox.setPadding(dp(18), dp(28), dp(18), dp(28));
        errBox.setBackground(box(C_INPUT, 14, C_BORDER, 1));
        errBox.addView(label("连不上 Nexus Mods，请检查网络", 14.5f, C_AMBER, true));
        spacer(errBox, 14);

        final WebView wv = new WebView(this);
        wv.setHapticFeedbackEnabled(false);
        wv.setBackgroundColor(C_CANVAS);
        WebSettings ws = wv.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        CookieManager.getInstance().setAcceptCookie(true);
        CookieManager.getInstance().setAcceptThirdPartyCookies(wv, true);

        errBox.addView(makeFullCtaButton("重试", C_EMERALD, C_EMERALD_INK, null, () -> {
            if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
                errBox.setVisibility(View.VISIBLE);
                wv.setVisibility(View.GONE);
                return;
            }
            errBox.setVisibility(View.GONE);
            wv.setVisibility(View.VISIBLE);
            wv.loadUrl(item.pageUrl());
        }));

        wv.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri u = request != null ? request.getUrl() : null;
                if (u != null && "nxm".equalsIgnoreCase(u.getScheme())) {
                    if (!nexusClient.getAccountStatus().authorized) {
                        d.dismiss();
                        toast("请先绑定 Nexus API Key，或点页面上的手动下载按钮自动接收");
                        showNexusAuthSheet();
                        return true;
                    }
                    tipTv.setText("已捕获模组链接，正在自动下载并启用...");
                    tipTv.setTextColor(C_CYAN_TEXT);
                    bgPool.execute(() -> {
                        try {
                            File zip = nexusClient.downloadViaNexusApiIfPossible(game.appId, item.modId, u);
                            if (zip == null) throw new java.io.IOException("无法解析下载链接");
                            final String installedName = store.importModZipFile(game.appId, zip, "Nexus Mods", item.modId);
                            zip.delete();
                            final String msg = formatModInstalledToast(game.appId, installedName);
                            uiHandler.post(() -> {
                                if (d.isShowing()) d.dismiss();
                                rebuild();
                                toast(msg);
                            });
                        } catch (Exception e) {
                            uiHandler.post(() -> {
                                tipTv.setText(formatModActionFailure("下载失败：", e));
                                tipTv.setTextColor(C_AMBER);
                            });
                        }
                    });
                    return true;
                }
                return false;
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request != null && request.isForMainFrame()) {
                    wv.setVisibility(View.GONE);
                    errBox.setVisibility(View.VISIBLE);
                }
            }
        });

        wv.setDownloadListener((url, userAgent, contentDisposition, mimetype, contentLength) -> {
            if (url == null || url.isEmpty()) return;
            tipTv.setText("正在自动接收模组压缩包并校验安装...");
            tipTv.setTextColor(C_CYAN_TEXT);
            final String cookies = CookieManager.getInstance().getCookie(url);
            bgPool.execute(() -> {
                try {
                    File zip = nexusClient.downloadZipStreamToTemp(url, cookies, userAgent, "nexus_" + item.modId + ".zip");
                    final String installedName = store.importModZipFile(game.appId, zip, "Nexus Mods", item.modId);
                    zip.delete();
                    final String msg = formatModInstalledToast(game.appId, installedName);
                    uiHandler.post(() -> {
                        if (d.isShowing()) d.dismiss();
                        rebuild();
                        toast(msg);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> {
                        tipTv.setText(formatModActionFailure("安装回滚保护已生效：", e));
                        tipTv.setTextColor(C_AMBER);
                    });
                }
            });
        });

        stage.addView(wv, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(420)));
        stage.addView(errBox, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
            wv.setVisibility(View.GONE);
            errBox.setVisibility(View.VISIBLE);
        } else {
            errBox.setVisibility(View.GONE);
            wv.loadUrl(item.pageUrl());
        }

        c.addView(stage);
        disableHapticsTree(c);
        d.show();
    }

    private void showInAppWebSheet(String title, final String url) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        Dialog d = createBottomSheet(c);

        c.addView(buildSheetHeaderWithClose(title, d));
        spacer(c, 10);

        final FrameLayout stage = new FrameLayout(this);
        final LinearLayout errBox = new LinearLayout(this);
        errBox.setOrientation(LinearLayout.VERTICAL);
        errBox.setGravity(Gravity.CENTER);
        errBox.setPadding(dp(18), dp(28), dp(18), dp(28));
        errBox.setBackground(box(C_INPUT, 14, C_BORDER, 1));
        errBox.addView(label("连不上服务器，请检查网络", 14.5f, C_AMBER, true));
        spacer(errBox, 14);

        final WebView wv = new WebView(this);
        wv.setHapticFeedbackEnabled(false);
        wv.setBackgroundColor(C_CANVAS);
        WebSettings ws = wv.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        CookieManager.getInstance().setAcceptCookie(true);
        CookieManager.getInstance().setAcceptThirdPartyCookies(wv, true);

        errBox.addView(makeFullCtaButton("重试", C_EMERALD, C_EMERALD_INK, null, () -> {
            if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
                wv.setVisibility(View.GONE);
                errBox.setVisibility(View.VISIBLE);
                return;
            }
            errBox.setVisibility(View.GONE);
            wv.setVisibility(View.VISIBLE);
            wv.loadUrl(url);
        }));

        wv.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri u = request != null ? request.getUrl() : null;
                if (u != null && "nxm".equalsIgnoreCase(u.getScheme())) {
                    d.dismiss();
                    handleIncomingNxmUri(selectedAppId, u);
                    return true;
                }
                return false;
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request != null && request.isForMainFrame()) {
                    wv.setVisibility(View.GONE);
                    errBox.setVisibility(View.VISIBLE);
                }
            }
        });

        stage.addView(wv, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(440)));
        stage.addView(errBox, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(this)) {
            wv.setVisibility(View.GONE);
            errBox.setVisibility(View.VISIBLE);
        } else {
            errBox.setVisibility(View.GONE);
            wv.loadUrl(url);
        }

        c.addView(stage);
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

    private void exportGameAndModsFlow(SteaMuxCatalogAndStore.GameSpec game) {
        bgPool.execute(() -> {
            try {
                File zip = store.exportGameAndModsToZip(game.appId);
                uiHandler.post(() -> {
                    if (zip == null) {
                        toast("当前还没有可导出的游戏或模组目录");
                        return;
                    }
                    Uri uri = SteaMuxApkFileProvider.uriForFile(this, zip);
                    Intent share = new Intent(Intent.ACTION_SEND);
                    share.setType("application/zip");
                    share.putExtra(Intent.EXTRA_STREAM, uri);
                    share.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
                    startActivity(Intent.createChooser(share, "导出游戏与模组目录"));
                });
            } catch (Exception e) {
                uiHandler.post(() -> toast("导出目录失败：" + e.getMessage()));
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
            File apk = pendingEngineApkFile;
            pendingEngineApkFile = null;
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O || getPackageManager().canRequestPackageInstalls()) {
                // Let the permission screen's own resume finish before observing the installer.
                uiHandler.post(() -> {
                    if (!isFinishing() && !isDestroyed()) promptInstallDownloadedApk(apk);
                });
            } else {
                toast("未获得安装权限，已取消本次安装");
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
                    final String msg = formatModInstalledToast(targetAppId, name);
                    uiHandler.post(() -> {
                        rebuild();
                        toast(msg);
                    });
                } catch (Exception e) {
                    uiHandler.post(() -> toast(formatModActionFailure("导入 Mod 失败：", e)));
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
