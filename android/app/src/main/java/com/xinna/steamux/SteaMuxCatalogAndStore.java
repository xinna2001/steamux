package com.xinna.steamux;

import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.StatFs;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLDecoder;
import java.net.URLEncoder;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.Date;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import java.util.zip.ZipOutputStream;

/**
 * 100% De-Mocked SteaMux v1.0.1 Android 5-Game Catalog, Multi-DLC Merger & Runtime Inspector:
 * 1. 2868840 《杀戮尖塔 2》: com.godot.game Godot 4.5.1 Mono runtime check/download + GDPC v3 & sts2.dll check.
 * 2. 413150  《星露谷物语》: PackageManager detection for SMAPI Android / Stardew runners
 *    (abc.smapi.gameloader, com.zane.stardewvalley, io.github.cinderbox) + Stardew Valley.dll & Content/
 *    validation + real SMAPI manifest.json Mod parser.
 * 3. 2868860 《卡牌生存：奇幻森林》: real Assembly-CSharp.dll + globalgamemanagers Unity 2019.4 SerializedFile
 *    header inspection & Android(13) target retargeting in isolated runtime-cache/ + CSFFModFramework /
 *    BepInEx plugins/ Mod ZIP installer + .json / .zip save backup, import & export.
 * 4. 1942280 《土豆兄弟》: real Brotato.pck (GDPC v1, Godot 3.5) inspection + automatic multi-DLC .pck
 *    (*Abyssal*.pck, *NewDawn*.pck, *dlc*.pck) discovery & merge into games/1942280/depot/ with
 *    steamux-merged-dlcs.json manifest + Workshop search + :engine_brotato handoff.
 * 5. 322330  《饥荒联机版》: Workshop search + modinfo.lua Mod ZIP parser + Cluster/local/ZIP saves.
 */
public final class SteaMuxCatalogAndStore {

    public static final int APP_STS2 = 2868840;
    public static final int APP_STARDEW = 413150;
    public static final int APP_CARD_SURVIVAL = 2868860;
    public static final int APP_BROTATO = 1942280;
    public static final int APP_DST = 322330;

    public static final String STS2_ENGINE_PACKAGE = "com.godot.game";
    public static final String[] STS2_ENGINE_APK_URLS = new String[]{
            "https://github.com/ModinMobileSTS/Sts2MobileLauncher/releases/download/v0.1.16-fix/sts2-re-v0.1.16-fix-importer.apk",
            "https://ghfast.top/https://github.com/ModinMobileSTS/Sts2MobileLauncher/releases/download/v0.1.16-fix/sts2-re-v0.1.16-fix-importer.apk"
    };

    public static final String[] STARDEW_SMAPI_RUNNER_PACKAGES = new String[]{
            "abc.smapi.gameloader",
            "com.zane.stardewvalley",
            "io.github.cinderbox"
    };

    public static final String[] STARDEW_RUNNER_PACKAGES = new String[]{
            "abc.smapi.gameloader",
            "com.zane.stardewvalley",
            "io.github.cinderbox",
            "com.chucklefish.stardewvalley"
    };

    private static final String MOD_STAGING_PREFIX = ".steamux-tmp-";
    private static final String MOD_STAGING_SUFFIX = ".staging";
    private static final String MOD_ROLLBACK_PREFIX = ".steamux-rb-";
    private static final String MOD_ROLLBACK_SUFFIX = ".rollback";
    private static final String SUPPORTED_SMAPI_API_VERSION = "4.5.2";

    public static final String[] BROTATO_RUNNER_PACKAGES = new String[]{
            "org.godotengine.brotato",
            "com.blobfish.brotato"
    };

    public static final String[] PC_CONTAINER_PACKAGES = new String[]{
            "com.winlator"
    };

    public static final String MERGED_DLC_MANIFEST_NAME = "steamux-merged-dlcs.json";

    public static final int LAYOUT_POSTER_WALL = 0;
    public static final int LAYOUT_BANNER_ICONS = 1;

    public static final class GameSpec {
        public final int appId;
        public final String titleZh;
        public final String shortGridTitleZh;
        public final String titleEn;
        public final String genreSubtitle;
        public final String sizeEstimate;
        public final int accentColor;
        public final String processName;
        public final Class<?> hostActivityClass;
        public final boolean androidExclusiveBadgeInGrid;
        public final String dependencyTitleZh;
        public final String dependencyDescZh;

        public GameSpec(
                int appId,
                String titleZh,
                String shortGridTitleZh,
                String titleEn,
                String genreSubtitle,
                String sizeEstimate,
                int accentColor,
                String processName,
                Class<?> hostActivityClass,
                boolean androidExclusiveBadgeInGrid,
                String dependencyTitleZh,
                String dependencyDescZh
        ) {
            this.appId = appId;
            this.titleZh = titleZh;
            this.shortGridTitleZh = shortGridTitleZh;
            this.titleEn = titleEn;
            this.genreSubtitle = genreSubtitle;
            this.sizeEstimate = sizeEstimate;
            this.accentColor = accentColor;
            this.processName = processName;
            this.hostActivityClass = hostActivityClass;
            this.androidExclusiveBadgeInGrid = androidExclusiveBadgeInGrid;
            this.dependencyTitleZh = dependencyTitleZh;
            this.dependencyDescZh = dependencyDescZh;
        }
    }

    public static final class ModItem {
        public final String id;
        public final String name;
        public final String version;
        public final String source;
        public final String requiredFramework;
        public boolean enabled;
        public final String issueWarning;
        public final int nexusModId;
        public final String workshopFileId;

        public ModItem(String id, String name, String version, String source, String requiredFramework, boolean enabled) {
            this(id, name, version, source, requiredFramework, enabled, null, 0, "");
        }

        public ModItem(
                String id,
                String name,
                String version,
                String source,
                String requiredFramework,
                boolean enabled,
                String issueWarning,
                int nexusModId
        ) {
            this(id, name, version, source, requiredFramework, enabled, issueWarning, nexusModId, "");
        }

        public ModItem(
                String id,
                String name,
                String version,
                String source,
                String requiredFramework,
                boolean enabled,
                String issueWarning,
                int nexusModId,
                String workshopFileId
        ) {
            this.id = id;
            this.name = name;
            this.version = version;
            this.source = source;
            this.requiredFramework = requiredFramework != null ? requiredFramework : "";
            this.enabled = enabled;
            this.issueWarning = (issueWarning != null && !issueWarning.isEmpty()) ? issueWarning : null;
            this.nexusModId = nexusModId;
            this.workshopFileId = workshopFileId != null ? workshopFileId : "";
        }
    }

    public static final class MergedDlcEntry {
        public final int dlcAppId;
        public final String titleZh;
        public final String fileName;
        public final long sizeBytes;
        public final String sha256;
        public final String engineVersion;

        public MergedDlcEntry(int dlcAppId, String titleZh, String fileName, long sizeBytes, String sha256, String engineVersion) {
            this.dlcAppId = dlcAppId;
            this.titleZh = titleZh;
            this.fileName = fileName;
            this.sizeBytes = sizeBytes;
            this.sha256 = sha256;
            this.engineVersion = engineVersion;
        }
    }

    public static final class DepotInspection {
        public final boolean valid;
        public final String headline;
        public final String detail;
        public final List<MergedDlcEntry> mergedDlcs;

        public DepotInspection(boolean valid, String headline, String detail, List<MergedDlcEntry> mergedDlcs) {
            this.valid = valid;
            this.headline = headline;
            this.detail = detail;
            this.mergedDlcs = mergedDlcs != null ? mergedDlcs : Collections.<MergedDlcEntry>emptyList();
        }
    }

    public static final class BackupEntry {
        public final String id;
        public final String kindLabel;
        public final String timeLabel;
        public final int fileCount;
        public final long totalBytes;
        public final File directory;
        public final String accountKey;

        public BackupEntry(String id, String kindLabel, String timeLabel, int fileCount, long totalBytes, File directory) {
            this(id, kindLabel, timeLabel, fileCount, totalBytes, directory, null);
        }

        public BackupEntry(String id, String kindLabel, String timeLabel, int fileCount, long totalBytes, File directory, String accountKey) {
            this.id = id;
            this.kindLabel = kindLabel;
            this.timeLabel = timeLabel;
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.directory = directory;
            this.accountKey = accountKey;
        }
    }

    public static final class SaveSummary {
        public final int standardFiles;
        public final int moddedFiles;
        public final long lastModifiedMs;
        public final int backupCount;

        public SaveSummary(int standardFiles, int moddedFiles, long lastModifiedMs, int backupCount) {
            this.standardFiles = standardFiles;
            this.moddedFiles = moddedFiles;
            this.lastModifiedMs = lastModifiedMs;
            this.backupCount = backupCount;
        }
    }

    public static final long MAX_SAVE_SCOPE_BYTES = 128L * 1024L * 1024L;
    public static final long MAX_SAVE_ARCHIVE_BYTES = 256L * 1024L * 1024L;

    private static final java.util.concurrent.ConcurrentHashMap<String, Object> SAVE_LOCKS =
            new java.util.concurrent.ConcurrentHashMap<>();
    private static final java.util.concurrent.ConcurrentHashMap<String, java.util.concurrent.atomic.AtomicLong> SAVE_GENERATIONS =
            new java.util.concurrent.ConcurrentHashMap<>();

    private static Object saveLockFor(int appId, String accountKey) {
        String key = appId + ":" + (accountKey != null ? accountKey : "local");
        Object existing = SAVE_LOCKS.get(key);
        if (existing != null) return existing;
        Object created = new Object();
        Object raced = SAVE_LOCKS.putIfAbsent(key, created);
        return raced != null ? raced : created;
    }

    public long currentSaveGeneration(int appId, String accountKey) {
        String key = appId + ":" + (accountKey != null ? accountKey : "local");
        java.util.concurrent.atomic.AtomicLong gen = SAVE_GENERATIONS.get(key);
        return gen != null ? gen.get() : 0L;
    }

    private static void bumpSaveGeneration(int appId, String accountKey) {
        String key = appId + ":" + (accountKey != null ? accountKey : "local");
        java.util.concurrent.atomic.AtomicLong gen = SAVE_GENERATIONS.get(key);
        if (gen == null) {
            java.util.concurrent.atomic.AtomicLong created = new java.util.concurrent.atomic.AtomicLong(0L);
            java.util.concurrent.atomic.AtomicLong raced = SAVE_GENERATIONS.putIfAbsent(key, created);
            gen = raced != null ? raced : created;
        }
        gen.incrementAndGet();
    }

    public static final class ZipSaveInspection {
        public final int fileCount;
        public final long totalBytes;
        public final boolean hasModded;
        public final boolean singleJsonFile;
        public final boolean hasStandard;
        public final boolean hasModConfigOnly;
        public final String streamSha256;
        public final File snapshotFile;
        public final long expectedGeneration;

        public ZipSaveInspection(int fileCount, long totalBytes, boolean hasModded, boolean singleJsonFile) {
            this(fileCount, totalBytes, hasModded, singleJsonFile, !hasModded || singleJsonFile, false, null, null, -1L);
        }

        public ZipSaveInspection(int fileCount, long totalBytes, boolean hasModded, boolean singleJsonFile, boolean hasStandard) {
            this(fileCount, totalBytes, hasModded, singleJsonFile, hasStandard, false, null, null, -1L);
        }

        public ZipSaveInspection(
                int fileCount,
                long totalBytes,
                boolean hasModded,
                boolean singleJsonFile,
                boolean hasStandard,
                boolean hasModConfigOnly,
                String streamSha256,
                File snapshotFile,
                long expectedGeneration
        ) {
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.hasModded = hasModded;
            this.singleJsonFile = singleJsonFile;
            this.hasStandard = hasStandard;
            this.hasModConfigOnly = hasModConfigOnly;
            this.streamSha256 = streamSha256;
            this.snapshotFile = snapshotFile;
            this.expectedGeneration = expectedGeneration;
        }

        public void discardSnapshot() {
            if (snapshotFile != null && snapshotFile.exists()) {
                //noinspection ResultOfMethodCallIgnored
                snapshotFile.delete();
            }
        }
    }

    public static final int STEAM_AUTH_SIGNED_OUT = 0;
    public static final int STEAM_AUTH_SAVED_PERSISTENT = 1;
    public static final int STEAM_AUTH_SESSION_ONLY = 2;
    public static final int STEAM_AUTH_TEMPORARILY_LOCKED = 3;

    public static final int WS_SORT_TREND = 0;
    public static final int WS_SORT_MOST_SUBSCRIBED = 1;
    public static final int WS_SORT_MOST_RECENT = 2;
    public static final int WS_SORT_LAST_UPDATED = 3;
    public static final int WS_SORT_TOP_RATED = 4;
    public static final int WS_SORT_SUBSCRIBED = 5;

    private static final Object STEAM_SESSION_LOCK = new Object();
    private static long steamSessionEpoch = 0L;
    private static String sessionOnlySteamId64 = null;
    private static String sessionOnlyPersona = null;
    private static String sessionOnlyAccessToken = null;
    private static String sessionOnlyRefreshToken = null;
    private static boolean steamPersistenceFallback = false;
    private static boolean steamOldAuthSurvived = false;
    private static volatile boolean steamTokenExpiredNoticePending = false;

    public static void clearSessionStateForTests() {
        synchronized (STEAM_SESSION_LOCK) {
            steamSessionEpoch = 0L;
            sessionOnlySteamId64 = null;
            sessionOnlyPersona = null;
            sessionOnlyAccessToken = null;
            sessionOnlyRefreshToken = null;
            steamPersistenceFallback = false;
            steamOldAuthSurvived = false;
            steamTokenExpiredNoticePending = false;
        }
    }

    public static final class WorkshopEntry {
        public final String id;
        public final String title;
        public final String summary;
        public final String url;
        public final String previewUrl;
        public final String fullDescription;
        public final long fileSizeBytes;
        public final long subscriptions;
        public final float voteScore;
        public final long timeUpdatedEpoch;
        public final List<String> tags;
        public final List<String> requiredChildIds;

        public WorkshopEntry(String id, String title, String summary, String url) {
            this(id, title, summary, url, "", summary, 0L, 0L, 0f, 0L,
                    Collections.<String>emptyList(), Collections.<String>emptyList());
        }

        public WorkshopEntry(
                String id,
                String title,
                String summary,
                String url,
                String previewUrl,
                String fullDescription,
                long fileSizeBytes,
                long subscriptions,
                float voteScore,
                long timeUpdatedEpoch,
                List<String> tags,
                List<String> requiredChildIds
        ) {
            this.id = id;
            this.title = title;
            this.summary = summary != null ? summary : "";
            this.url = url;
            this.previewUrl = previewUrl != null ? previewUrl : "";
            this.fullDescription = fullDescription != null ? fullDescription : "";
            this.fileSizeBytes = fileSizeBytes;
            this.subscriptions = subscriptions;
            this.voteScore = voteScore;
            this.timeUpdatedEpoch = timeUpdatedEpoch;
            this.tags = tags != null ? tags : Collections.<String>emptyList();
            this.requiredChildIds = requiredChildIds != null ? requiredChildIds : Collections.<String>emptyList();
        }
    }

    public static final class WorkshopSearchPage {
        public final int totalCount;
        public final int page;
        public final boolean requiresSignIn;
        public final List<WorkshopEntry> items;
        public final String errorMessage;

        public WorkshopSearchPage(int totalCount, int page, boolean requiresSignIn, List<WorkshopEntry> items) {
            this(totalCount, page, requiresSignIn, items, null);
        }

        public WorkshopSearchPage(
                int totalCount,
                int page,
                boolean requiresSignIn,
                List<WorkshopEntry> items,
                String errorMessage
        ) {
            this.totalCount = totalCount;
            this.page = page;
            this.requiresSignIn = requiresSignIn;
            this.items = items != null ? items : Collections.<WorkshopEntry>emptyList();
            this.errorMessage = (errorMessage != null && !errorMessage.trim().isEmpty()) ? errorMessage.trim() : null;
        }
    }

    public interface ProgressCallback {
        void onProgress(double fraction, String label);
    }

    private final Context appContext;
    private final SteaMuxKeystoreVault vault;
    private final SharedPreferences prefs;
    private final List<GameSpec> catalog;

    public SteaMuxCatalogAndStore(Context context) {
        this.appContext = context.getApplicationContext();
        this.vault = new SteaMuxKeystoreVault(appContext);
        this.prefs = appContext.getSharedPreferences("steamux_clean_prefs_v2", Context.MODE_PRIVATE);
        this.catalog = buildCatalog();
    }

    private static List<GameSpec> buildCatalog() {
        List<GameSpec> list = new ArrayList<>();
        list.add(new GameSpec(
                APP_STS2,
                "杀戮尖塔 2",
                "杀戮尖塔 2",
                "Slay the Spire 2",
                "卡牌构筑 · Roguelike",
                "2.4 GB",
                0xFF23C48E,
                ":engine_sts2",
                IsolatedEngineActivities.Sts2EngineActivity.class,
                false,
                "BaseLib",
                "随已启用工坊 Mod 自动挂载 · 卡牌直触常驻"));
        list.add(new GameSpec(
                APP_STARDEW,
                "星露谷物语",
                "星露谷物语",
                "Stardew Valley",
                "农场模拟 · 角色扮演",
                "680 MB",
                0xFF34D399,
                ":engine_sdv",
                IsolatedEngineActivities.StardewEngineActivity.class,
                false,
                "SMAPI 4.5.2 & Content Patcher",
                "自动识别 manifest.json 依赖 · 农场网格直触常驻"));
        list.add(new GameSpec(
                APP_CARD_SURVIVAL,
                "卡牌生存：奇幻森林",
                "奇幻森林",
                "Card Survival: Fantasy Forest",
                "硬核生存 · 卡牌模拟",
                "1.4 GB",
                0xFF38BDF8,
                ":engine_csff",
                IsolatedEngineActivities.CardSurvivalEngineActivity.class,
                false,
                "CSFFModFramework & BepInEx 5.4",
                "隔离重定向 Unity 2019.4 Android 头 · 自动挂载 plugins/"));
        list.add(new GameSpec(
                APP_BROTATO,
                "土豆兄弟",
                "土豆兄弟",
                "Brotato",
                "竞技场射击 · 多 DLC 合包",
                "380 MB",
                0xFFA78BFA,
                ":engine_brotato",
                IsolatedEngineActivities.BrotatoEngineActivity.class,
                false,
                "ModLoader & 多 DLC 自动合包器",
                "自动发现并合并深海魔怪等 .pck · 左半屏浮动摇杆常驻"));
        list.add(new GameSpec(
                APP_DST,
                "饥荒联机版",
                "饥荒联机版",
                "Don't Starve Together",
                "多人联机 · 荒野生存",
                "3.2 GB",
                0xFFF59E0B,
                ":engine_dst",
                IsolatedEngineActivities.DstEngineActivity.class,
                true,
                "Klei Lua ModOverrides 桥接器",
                "解析 modinfo.lua 并同步 PC 联机工坊配置"));
        return Collections.unmodifiableList(list);
    }

    public List<GameSpec> getAllGames() {
        return catalog;
    }

    public GameSpec findGame(int appId) {
        for (GameSpec g : catalog) {
            if (g.appId == appId) return g;
        }
        return catalog.get(0);
    }

    public GameSpec getHeroFeaturedGame() {
        int recentId = prefs.getInt("last_launched_app_id", APP_STS2);
        GameSpec candidate = findGame(recentId);
        if (isInstalled(candidate.appId)) {
            return candidate;
        }
        for (GameSpec g : catalog) {
            if (isInstalled(g.appId)) return g;
        }
        return catalog.get(0);
    }

    public void recordGameLaunched(int appId) {
        prefs.edit()
                .putInt("last_launched_app_id", appId)
                .putLong("last_played_ms_" + appId, System.currentTimeMillis())
                .apply();
    }

    public List<GameSpec> getGamesFiltered(boolean installedOnly) {
        if (!installedOnly) return catalog;
        List<GameSpec> out = new ArrayList<>();
        for (GameSpec g : catalog) {
            if (isInstalled(g.appId)) out.add(g);
        }
        return out;
    }

    public int countInstalledGames() {
        int n = 0;
        for (GameSpec g : catalog) {
            if (isInstalled(g.appId)) n++;
        }
        return n;
    }

    public int getLayoutMode() {
        return prefs.getInt("layout_mode", LAYOUT_POSTER_WALL);
    }

    public void setLayoutMode(int mode) {
        prefs.edit().putInt("layout_mode", mode).apply();
    }

    public boolean isFilterInstalledOnly() {
        return prefs.getBoolean("filter_installed", false);
    }

    public void setFilterInstalledOnly(boolean val) {
        prefs.edit().putBoolean("filter_installed", val).apply();
    }

    public boolean isAskBeforeCellular() {
        return prefs.getBoolean("ask_cellular", true);
    }

    public void setAskBeforeCellular(boolean val) {
        prefs.edit().putBoolean("ask_cellular", val).apply();
    }

    // =========================================================================
    // Real PackageManager Detection for Per-Game Native Runners
    // =========================================================================
    public String detectInstalledPackage(String[] candidatePackages) {
        PackageManager pm = appContext.getPackageManager();
        for (String pkg : candidatePackages) {
            try {
                PackageInfo info = pm.getPackageInfo(pkg, 0);
                if (info != null) return pkg;
            } catch (PackageManager.NameNotFoundException ignored) {}
        }
        return null;
    }

    public String getPackageVersionNameOrNull(String pkg) {
        if (pkg == null || pkg.isEmpty()) return null;
        try {
            PackageInfo info = appContext.getPackageManager().getPackageInfo(pkg, 0);
            return info != null && info.versionName != null ? info.versionName : "已安装";
        } catch (Throwable ignored) {
            return null;
        }
    }

    public boolean isSts2EngineApkInstalled() {
        return detectInstalledPackage(new String[]{STS2_ENGINE_PACKAGE}) != null;
    }

    public String getSts2EngineVersionName() {
        return getPackageVersionNameOrNull(STS2_ENGINE_PACKAGE);
    }

    public Intent getSts2EngineLaunchIntent() {
        return appContext.getPackageManager().getLaunchIntentForPackage(STS2_ENGINE_PACKAGE);
    }

    public String detectStardewSmapiRunnerPackage() {
        return detectInstalledPackage(STARDEW_SMAPI_RUNNER_PACKAGES);
    }

    public String detectStardewRunnerPackage() {
        return detectInstalledPackage(STARDEW_RUNNER_PACKAGES);
    }

    public String detectBrotatoRunnerPackage() {
        return detectInstalledPackage(BROTATO_RUNNER_PACKAGES);
    }

    public String detectPcContainerPackage() {
        return detectInstalledPackage(PC_CONTAINER_PACKAGES);
    }

    public Intent getRunnerLaunchIntentForGame(int appId) {
        PackageManager pm = appContext.getPackageManager();
        String pkg = null;
        if (appId == APP_STS2) {
            pkg = detectInstalledPackage(new String[]{STS2_ENGINE_PACKAGE});
        } else if (appId == APP_STARDEW) {
            pkg = detectStardewRunnerPackage();
        } else if (appId == APP_BROTATO) {
            pkg = detectBrotatoRunnerPackage();
        } else if (appId == APP_CARD_SURVIVAL || appId == APP_DST) {
            pkg = detectPcContainerPackage();
        }
        return pkg != null ? pm.getLaunchIntentForPackage(pkg) : null;
    }

    // =========================================================================
    // Isolated Game Directories (games/<appId>/depot + backward-compat game/)
    // =========================================================================
    public File gameRoot(int appId) {
        return new File(appContext.getFilesDir(), "games/" + appId);
    }

    public File gameDepotDir(int appId) {
        File depot = new File(gameRoot(appId), "depot");
        if (hasAnyFiles(depot)) {
            return depot;
        }
        File legacy = new File(gameRoot(appId), "game");
        if (hasAnyFiles(legacy)) {
            return legacy;
        }
        return depot;
    }

    public File gamePayloadDir(int appId) {
        return gameDepotDir(appId);
    }

    public File runtimeCacheDir(int appId) {
        File d = new File(gameRoot(appId), "runtime-cache");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    private static boolean hasAnyFiles(File dir) {
        File[] children = dir != null ? dir.listFiles() : null;
        return children != null && children.length > 0;
    }

    public boolean hasLocalGamePayload(int appId) {
        return hasValidBaseGameDepot(appId);
    }

    public boolean hasValidBaseGameDepot(int appId) {
        File depot = gameDepotDir(appId);
        if (!depot.isDirectory()) return false;
        if (appId == APP_STS2) {
            File pck = findFirstFileBySuffix(depot, ".pck");
            File dll = findFirstFileNamed(depot, "sts2.dll");
            return pck != null && dll != null && hasPeHeader(dll)
                    && inspectGodotPackSummary(pck, 4, 5).contains("校验通过");
        }
        if (appId == APP_STARDEW) {
            File sdvDll = findFirstFileNamed(depot, "Stardew Valley.dll");
            File contentDir = findFirstDirNamed(depot, "Content");
            return sdvDll != null && hasPeHeader(sdvDll) && contentDir != null && contentDir.isDirectory();
        }
        if (appId == APP_CARD_SURVIVAL) {
            File csDll = findFirstFileNamed(depot, "Assembly-CSharp.dll");
            File ggm = findFirstFileNamed(depot, "globalgamemanagers");
            return csDll != null && hasPeHeader(csDll) && ggm != null && ggm.isFile() && ggm.length() >= 32;
        }
        if (appId == APP_BROTATO) {
            File mainPck = findFirstFileNamed(depot, "Brotato.pck");
            if (mainPck == null) {
                mainPck = findPrimaryNonDlcPck(depot);
            }
            return mainPck != null && mainPck.isFile()
                    && inspectGodotPackSummary(mainPck, 3, 5).contains("校验通过");
        }
        if (appId == APP_DST) {
            File verTxt = findFirstFileNamed(depot, "version.txt");
            File exe = findFirstFileNamed(depot, "dontstarve_steam_x64.exe");
            return verTxt != null && exe != null && hasPeHeader(exe);
        }
        return hasAnyFiles(depot);
    }

    public boolean isInstalled(int appId) {
        // Strictly separate external runner readiness from base-game installation so having a runner APK
        // without a validated base depot NEVER reports the game as installed!
        return hasValidBaseGameDepot(appId);
    }

    public String buildPosterCardSubtitle(GameSpec game) {
        boolean installed = isInstalled(game.appId);
        if (!installed) {
            return "未下载 · " + game.sizeEstimate;
        }
        List<ModItem> mods = listInstalledMods(game.appId);
        int enabledMods = 0;
        for (ModItem m : mods) {
            if (m.enabled) enabledMods++;
        }
        if (game.appId == APP_BROTATO) {
            List<MergedDlcEntry> dlcs = readMergedDlcs(APP_BROTATO);
            if (!dlcs.isEmpty()) {
                return "已安装 · " + dlcs.size() + " 个 DLC";
            }
        }
        if (isModsMasterEnabled(game.appId) && enabledMods > 0) {
            return "已安装 · " + enabledMods + " 个 Mod";
        }
        if (!mods.isEmpty()) {
            return "已安装 · " + mods.size() + " 个 Mod";
        }
        return "已安装 · 本地保存";
    }

    // =========================================================================
    // Real Per-Game Binary Depot Inspection, Unity Retargeting & Multi-DLC Merge
    // =========================================================================
    public DepotInspection inspectGameDepotAndRuntime(int appId) {
        return inspectDepotInternal(appId, false);
    }

    public DepotInspection prepareAndInspectDepotForLaunch(int appId) {
        return inspectDepotInternal(appId, true);
    }

    private DepotInspection inspectDepotInternal(int appId, boolean allowWritePreparation) {
        File depot = gameDepotDir(appId);
        if (appId == APP_STS2) {
            String ver = getSts2EngineVersionName();
            File pck = findFirstFileBySuffix(depot, ".pck");
            File dll = findFirstFileNamed(depot, "sts2.dll");
            boolean baseOk = pck != null && dll != null && hasPeHeader(dll)
                    && inspectGodotPackSummary(pck, 4, 5).contains("校验通过");
            String pckNote = baseOk
                    ? inspectGodotPackSummary(pck, 4, 5)
                    : "尚未导入《杀戮尖塔 2》正版游戏本体";
            String runnerNote = ver != null
                    ? ("Godot 4.5.1 运行器 (" + ver + ") 已安装")
                    : "待安装 Godot 4.5.1 运行器";
            return new DepotInspection(baseOk,
                    baseOk ? pckNote : (ver != null ? (runnerNote + " · 待导入游戏本体") : pckNote),
                    runnerNote + " · " + pckNote,
                    Collections.<MergedDlcEntry>emptyList());
        }

        if (appId == APP_STARDEW) {
            String runnerPkg = detectStardewRunnerPackage();
            File sdvDll = findFirstFileNamed(depot, "Stardew Valley.dll");
            File contentDir = findFirstDirNamed(depot, "Content");
            boolean dllOk = sdvDll != null && hasPeHeader(sdvDll);
            boolean contentOk = contentDir != null && contentDir.isDirectory();
            boolean ok = dllOk && contentOk;
            String runnerDesc = runnerPkg != null
                    ? ("已检测到安卓运行器 " + runnerPkg)
                    : "未检测到外部 SMAPI 安卓运行器（支持本地正版仓库校验与模组管理）";
            String depotDesc = ok
                    ? "Stardew Valley.dll (.NET PE) + Content/ 校验通过"
                    : "待导入 Stardew Valley.dll 与 Content/ 正版目录";
            return new DepotInspection(ok, ok ? depotDesc : "待导入《星露谷物语》正版游戏目录",
                    runnerDesc + " · " + depotDesc, Collections.<MergedDlcEntry>emptyList());
        }

        if (appId == APP_CARD_SURVIVAL) {
            File csDll = findFirstFileNamed(depot, "Assembly-CSharp.dll");
            File ggm = findFirstFileNamed(depot, "globalgamemanagers");
            boolean dllOk = csDll != null && hasPeHeader(csDll);
            String unitySummary = "待导入 Managed/Assembly-CSharp.dll 与 globalgamemanagers";
            boolean ggmOk = false;
            if (ggm != null && ggm.isFile()) {
                String retargeted = inspectAndRetargetUnityGlobalGameManagers(
                        ggm, allowWritePreparation ? runtimeCacheDir(APP_CARD_SURVIVAL) : null);
                if (retargeted != null) {
                    ggmOk = true;
                    unitySummary = allowWritePreparation
                            ? ("Unity " + retargeted + " 已隔离重定向至 Android(13) 缓存")
                            : ("Unity " + retargeted + " 资源头校验通过");
                } else {
                    unitySummary = "globalgamemanagers 头部格式异常";
                }
            }
            File bepPlugins = new File(new File(gameRoot(APP_CARD_SURVIVAL), "mods"), "BepInEx/plugins");
            int pluginDlls = countFilesWithSuffix(bepPlugins, ".dll");
            String detail = unitySummary + (dllOk ? " · Assembly-CSharp.dll 校验通过" : "")
                    + (pluginDlls > 0 ? (" · 已挂载 " + pluginDlls + " 个 BepInEx 插件 DLL") : "");
            return new DepotInspection(dllOk && ggmOk, unitySummary, detail, Collections.<MergedDlcEntry>emptyList());
        }

        if (appId == APP_BROTATO) {
            List<MergedDlcEntry> merged = allowWritePreparation ? scanAndMergeBrotatoDlcs() : readMergedDlcs(APP_BROTATO);
            File mainPck = findFirstFileNamed(depot, "Brotato.pck");
            if (mainPck == null) {
                mainPck = findPrimaryNonDlcPck(depot);
            }
            boolean ok = false;
            String pckHeadline = "待导入 Brotato.pck (Godot 3.5 GDPC v1)";
            if (mainPck != null && mainPck.isFile()) {
                String check = inspectGodotPackSummary(mainPck, 3, 5);
                ok = check.contains("校验通过");
                pckHeadline = check;
            }
            String dlcNote = merged.isEmpty()
                    ? "支持导入深海魔怪、新黎明等多 DLC .pck 自动合包"
                    : ("已合并 " + merged.size() + " 个 DLC (" + joinDlcTitles(merged) + ") · 左半屏浮动摇杆就绪");
            return new DepotInspection(ok, pckHeadline, dlcNote, merged);
        }

        if (appId == APP_DST) {
            File verTxt = findFirstFileNamed(depot, "version.txt");
            File exe = findFirstFileNamed(depot, "dontstarve_steam_x64.exe");
            boolean ok = verTxt != null && exe != null && hasPeHeader(exe);
            String buildVer = "未知构建";
            if (verTxt != null) {
                try { buildVer = readFileString(verTxt).trim(); } catch (Exception ignored) {}
            }
            if (allowWritePreparation) {
                stageDstModOverridesLua();
            }
            String headline = ok
                    ? ("饥荒联机版 PC 构建 #" + buildVer + " 校验通过")
                    : "待导入 data/version.txt 与 bin64/dontstarve_steam_x64.exe";
            return new DepotInspection(ok, headline,
                    ok ? "独立运行环境 · modoverrides.lua 已同步" : headline,
                    Collections.<MergedDlcEntry>emptyList());
        }

        return new DepotInspection(hasValidBaseGameDepot(appId), "本地仓库已就绪", "", Collections.<MergedDlcEntry>emptyList());
    }

    private static boolean readFullyExact(InputStream in, byte[] buf, int off, int len) throws java.io.IOException {
        int total = 0;
        while (total < len) {
            int n = in.read(buf, off + total, len - total);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    private static boolean skipFullyExact(InputStream in, long bytes) throws java.io.IOException {
        long remaining = bytes;
        byte[] scratch = null;
        while (remaining > 0) {
            long skipped = in.skip(remaining);
            if (skipped > 0) {
                remaining -= skipped;
                continue;
            }
            if (scratch == null) scratch = new byte[4096];
            int toRead = (int) Math.min(scratch.length, remaining);
            int n = in.read(scratch, 0, toRead);
            if (n <= 0) return false;
            remaining -= n;
        }
        return true;
    }

    /**
     * Inspects Godot .pck binary header (GDPC magic 0x43504447, format v1 for Godot 3.5 vs v2/v3 for Godot 4.5)
     * and verifies directory table completeness and entry payload bounds against file length.
     */
    public static String inspectGodotPackSummary(File pckFile, int expectedMajor, int expectedMinor) {
        if (pckFile == null || !pckFile.isFile() || pckFile.length() < 88) {
            return ".pck 文件缺失或长度截断";
        }
        long fileLen = pckFile.length();
        try (java.io.BufferedInputStream bis = new java.io.BufferedInputStream(new FileInputStream(pckFile), 32768)) {
            byte[] hdr = new byte[88];
            if (!readFullyExact(bis, hdr, 0, 88)) return ".pck 头部读取不完整";
            ByteBuffer bb = ByteBuffer.wrap(hdr).order(ByteOrder.LITTLE_ENDIAN);
            int magic = bb.getInt(0);
            if (magic != 0x43504447) {
                return "非合法 GDPC 资源包头";
            }
            int fmtVer = bb.getInt(4);
            int major = bb.getInt(8);
            int minor = bb.getInt(12);
            int patch = bb.getInt(16);
            if (major != expectedMajor || minor != expectedMinor) {
                return String.format(Locale.US, "引擎版本不匹配 (检测到 Godot %d.%d.%d PCK v%d，需 %d.%d)",
                        major, minor, patch, fmtVer, expectedMajor, expectedMinor);
            }
            if (fmtVer <= 1) {
                int entryCount = bb.getInt(84);
                if (entryCount < 0 || entryCount > 500_000) {
                    return ".pck 目录项数量异常";
                }
                long pos = 88L;
                byte[] lenBuf = new byte[4];
                byte[] tailBuf = new byte[32];
                ByteBuffer lenBb = ByteBuffer.wrap(lenBuf).order(ByteOrder.LITTLE_ENDIAN);
                ByteBuffer tailBb = ByteBuffer.wrap(tailBuf).order(ByteOrder.LITTLE_ENDIAN);
                for (int i = 0; i < entryCount; i++) {
                    if (pos + 4L > fileLen || !readFullyExact(bis, lenBuf, 0, 4)) {
                        return ".pck 目录表已截断损坏";
                    }
                    int pathLen = lenBb.getInt(0);
                    if (pathLen <= 0 || pathLen > 16384 || pos + 36L + pathLen > fileLen) {
                        return ".pck 目录路径记录越界损坏";
                    }
                    if (!skipFullyExact(bis, pathLen) || !readFullyExact(bis, tailBuf, 0, 32)) {
                        return ".pck 目录条目读取不完整";
                    }
                    long entryOffset = tailBb.getLong(0);
                    long entrySize = tailBb.getLong(8);
                    if (entryOffset < 0L || entrySize < 0L || entryOffset > fileLen || entrySize > fileLen - entryOffset) {
                        return ".pck 资源数据区偏移越界截断";
                    }
                    pos += 36L + pathLen;
                }
                return String.format(Locale.US, "Godot %d.%d.%d (GDPC v%d, %d 项资源) 校验通过",
                        major, minor, patch, fmtVer, entryCount);
            }
            long fileBase = bb.getLong(24);
            long dirOffset = fmtVer >= 3 ? bb.getLong(32) : 0L;
            if (fileBase < 0L || fileBase > fileLen || dirOffset < 0L || (dirOffset > 0L && dirOffset + 4L > fileLen)) {
                return ".pck 目录偏移越界损坏";
            }
            return String.format(Locale.US, "Godot %d.%d.%d (GDPC v%d) 校验通过", major, minor, patch, fmtVer);
        } catch (Exception e) {
            return ".pck 校验异常: " + e.getMessage();
        }
    }

    /**
     * Inspects Unity 2019.4+ SerializedFile header on globalgamemanagers and writes an Android(13)-retargeted
     * copy into isolated runtime-cache/globalgamemanagers.retargeted without mutating read-only depot/.
     */
    public static String inspectAndRetargetUnityGlobalGameManagers(File ggmFile, File isolatedCacheDir) {
        if (ggmFile == null || !ggmFile.isFile() || ggmFile.length() < 32) {
            return null;
        }
        try {
            int headLen = (int) Math.min(ggmFile.length(), 4096L);
            byte[] head = new byte[headLen];
            try (FileInputStream fis = new FileInputStream(ggmFile)) {
                if (fis.read(head) < 32) return null;
            }
            ByteBuffer be = ByteBuffer.wrap(head).order(ByteOrder.BIG_ENDIAN);
            int formatVersion = be.getInt(8);
            if (formatVersion < 15 || formatVersion > 25) {
                return null;
            }
            boolean metaBigEndian = head[16] != 0;
            int cursor = formatVersion >= 22 ? 48 : 20;
            int nulIdx = -1;
            for (int i = cursor; i < head.length; i++) {
                if (head[i] == 0) {
                    nulIdx = i;
                    break;
                }
            }
            if (nulIdx <= cursor || nulIdx + 5 > head.length) {
                return null;
            }
            String unityVersion = new String(head, cursor, nulIdx - cursor, StandardCharsets.US_ASCII);
            int platformOffset = nulIdx + 1;

            // Stage retargeted copy into isolated cache (targetPlatform = 13 for Android)
            if (isolatedCacheDir != null && ggmFile.length() <= 64L * 1024L * 1024L) {
                isolatedCacheDir.mkdirs();
                File staged = new File(isolatedCacheDir, "globalgamemanagers.retargeted");
                if (!staged.isFile() || staged.length() != ggmFile.length()) {
                    byte[] full = readAllBytesBounded(ggmFile, 64 * 1024 * 1024);
                    ByteBuffer patchBuf = ByteBuffer.wrap(full, platformOffset, 4)
                            .order(metaBigEndian ? ByteOrder.BIG_ENDIAN : ByteOrder.LITTLE_ENDIAN);
                    patchBuf.putInt(13); // UnityBuildTargetId.Android = 13
                    try (FileOutputStream fos = new FileOutputStream(staged)) {
                        fos.write(full);
                    }
                }
            }
            return unityVersion;
        } catch (Exception e) {
            return null;
        }
    }

    /**
     * Discovers all Brotato DLC .pck archives (*Abyssal*.pck, *NewDawn*.pck, *dlc*.pck) across depot/
     * and dlc_staging/, merges them into games/1942280/depot/ without touching Brotato.pck, and writes
     * games/1942280/depot/steamux-merged-dlcs.json.
     */
    public List<MergedDlcEntry> scanAndMergeBrotatoDlcs() {
        try {
            File dlcStaging = new File(gameRoot(APP_BROTATO), "dlc_staging");
            return commitBrotatoDlcMergeStrict(dlcStaging.isDirectory() ? dlcStaging : null);
        } catch (Exception ignored) {
            return readMergedDlcsWithoutRescan(APP_BROTATO);
        }
    }

    /**
     * Atomically validates and commits candidate Brotato DLC .pck files (if stagingSourceDir != null)
     * together with games/1942280/depot/steamux-merged-dlcs.json as a single all-or-nothing transaction.
     * Any write/permission/checksum failure rolls back targetDepot and manifest byte-for-byte and throws IOException.
     */
    private List<MergedDlcEntry> commitBrotatoDlcMergeStrict(File stagingSourceDir) throws java.io.IOException {
        File root = gameRoot(APP_BROTATO);
        File targetDepot = new File(root, "depot");
        if (!targetDepot.exists() && hasAnyFiles(new File(root, "game"))) {
            targetDepot = new File(root, "game");
        }
        boolean hasStaging = stagingSourceDir != null && stagingSourceDir.isDirectory();
        if (!targetDepot.isDirectory() && !hasStaging) {
            return Collections.emptyList();
        }

        File rollbackDepot = new File(root, "depot_dlc_tx_rb_" + System.nanoTime());
        deleteRecursive(rollbackDepot);
        boolean hadTargetDepot = targetDepot.exists();
        try {
            if (hadTargetDepot) {
                copyDirectoryWithEmptyDirs(targetDepot, rollbackDepot);
            }
        } catch (Exception snapErr) {
            deleteRecursive(rollbackDepot);
            throw new java.io.IOException("无法创建 DLC 合并回滚快照：" + snapErr.getMessage(), snapErr);
        }

        boolean keepRollbackSnapshot = false;
        try {
            if (!targetDepot.exists() && !targetDepot.mkdirs() && !targetDepot.isDirectory()) {
                throw new java.io.IOException("无法创建目标 DLC 目录");
            }
            File manifestFile = new File(targetDepot, MERGED_DLC_MANIFEST_NAME);
            Set<String> expectedStagedNames = new java.util.LinkedHashSet<>();

            if (hasStaging) {
                List<File> stagedPcks = new ArrayList<>();
                collectFilesBySuffix(stagingSourceDir, ".pck", stagedPcks);
                Collections.sort(stagedPcks, Comparator.comparing(File::getAbsolutePath));

                String stagingPrefix = stagingSourceDir.getCanonicalPath() + File.separator;
                List<File[]> copyPlan = new ArrayList<>();
                for (File pck : stagedPcks) {
                    String name = pck.getName();
                    if (name.equalsIgnoreCase("Brotato.pck")) continue;
                    if (!looksLikeBrotatoDlcPck(name)) {
                        throw new java.io.IOException("无法识别的《土豆兄弟》DLC 扩展包文件名：" + name);
                    }
                    String check = inspectGodotPackSummary(pck, 3, 5);
                    if (!check.contains("校验通过")) {
                        throw new java.io.IOException("DLC 资源包校验未通过 (" + name + ")：" + check);
                    }
                    File existingMatch = findFirstFileNamed(targetDepot, name);
                    File dest;
                    if (existingMatch != null) {
                        dest = existingMatch;
                    } else {
                        String pckCanon = pck.getCanonicalPath();
                        String rel = pckCanon.startsWith(stagingPrefix)
                                ? pckCanon.substring(stagingPrefix.length())
                                : name;
                        dest = new File(targetDepot, rel);
                    }
                    if (dest.exists() && !dest.canWrite()) {
                        throw new java.io.IOException("目标 DLC 文件不可写：" + dest.getName());
                    }
                    copyPlan.add(new File[]{pck, dest});
                    expectedStagedNames.add(name.toLowerCase(Locale.US));
                }

                if (!copyPlan.isEmpty() && manifestFile.exists() && !manifestFile.canWrite()) {
                    throw new java.io.IOException("DLC 合包清单文件不可写：" + manifestFile.getName());
                }

                for (File[] pair : copyPlan) {
                    File src = pair[0];
                    File dst = pair[1];
                    if (!src.getCanonicalPath().equals(dst.getCanonicalPath())) {
                        copyFile(src, dst);
                    }
                    if (!dst.isFile() || dst.length() != src.length()) {
                        throw new java.io.IOException("DLC 写入后长度校验不匹配：" + dst.getName());
                    }
                    String srcSha = SteaMuxSelfUpdater.sha256HexOfFile(src);
                    String dstSha = SteaMuxSelfUpdater.sha256HexOfFile(dst);
                    if (!srcSha.equalsIgnoreCase(dstSha)) {
                        throw new java.io.IOException("DLC 写入后摘要校验不匹配：" + dst.getName());
                    }
                }
            }

            List<File> depotPcks = new ArrayList<>();
            collectFilesBySuffix(targetDepot, ".pck", depotPcks);
            Collections.sort(depotPcks, Comparator.comparing(File::getName));

            Map<String, MergedDlcEntry> byName = new LinkedHashMap<>();
            for (File pck : depotPcks) {
                String name = pck.getName();
                if (name.equalsIgnoreCase("Brotato.pck")) continue;
                if (!looksLikeBrotatoDlcPck(name)) continue;

                String check = inspectGodotPackSummary(pck, 3, 5);
                if (!check.contains("校验通过")) {
                    throw new java.io.IOException("仓库内 DLC 校验未通过 (" + name + ")：" + check);
                }
                int dlcAppId = inferBrotatoDlcAppId(name);
                String titleZh = inferBrotatoDlcTitleZh(name, dlcAppId);
                String sha = SteaMuxSelfUpdater.sha256HexOfFile(pck);
                byName.put(name.toLowerCase(Locale.US), new MergedDlcEntry(
                        dlcAppId, titleZh, name, pck.length(), sha, check));
            }

            for (String reqName : expectedStagedNames) {
                if (!byName.containsKey(reqName)) {
                    throw new java.io.IOException("DLC 合包结果缺少新写入项：" + reqName);
                }
            }

            List<MergedDlcEntry> list = new ArrayList<>(byName.values());
            if (!list.isEmpty()) {
                writeMergedDlcManifestStrict(targetDepot, APP_BROTATO, list);
                List<MergedDlcEntry> verifiedManifest = readMergedDlcsWithoutRescan(APP_BROTATO);
                Set<String> recordedNames = new HashSet<>();
                for (MergedDlcEntry m : verifiedManifest) {
                    recordedNames.add(m.fileName.toLowerCase(Locale.US));
                }
                for (MergedDlcEntry m : list) {
                    if (!recordedNames.contains(m.fileName.toLowerCase(Locale.US))) {
                        throw new java.io.IOException("DLC 清单写回校验缺失条目：" + m.fileName);
                    }
                }
            } else if (manifestFile.isFile()) {
                if (!manifestFile.canWrite() || !manifestFile.delete()) {
                    throw new java.io.IOException("无法移除过期的 DLC 合包清单");
                }
            }
            return list;
        } catch (Exception txErr) {
            try {
                restoreDepotSnapshotExact(rollbackDepot, targetDepot, hadTargetDepot);
            } catch (Exception restoreErr) {
                keepRollbackSnapshot = true;
                txErr.addSuppressed(restoreErr);
            }
            if (txErr instanceof java.io.IOException) {
                throw (java.io.IOException) txErr;
            }
            throw new java.io.IOException("DLC 合包事务提交失败：" + txErr.getMessage(), txErr);
        } finally {
            if (!keepRollbackSnapshot) {
                deleteRecursive(rollbackDepot);
            }
        }
    }

    private static void restoreDepotSnapshotExact(File snapshotDir, File targetDir, boolean existedBefore) throws java.io.IOException {
        if (!existedBefore) {
            deleteRecursive(targetDir);
            if (targetDir.exists()) {
                throw new java.io.IOException("回滚清理新建目录失败：" + targetDir.getName());
            }
            return;
        }
        if (snapshotDir == null || !snapshotDir.isDirectory()) {
            throw new java.io.IOException("回滚快照目录缺失");
        }
        try {
            pruneFilesNotInSnapshot(snapshotDir, targetDir);
            restoreChangedFilesFromSnapshot(snapshotDir, targetDir);
            verifyDirectoryMatchesSnapshot(snapshotDir, targetDir);
        } catch (Exception e) {
            if (e instanceof java.io.IOException) throw (java.io.IOException) e;
            throw new java.io.IOException("回滚恢复目录失败：" + e.getMessage(), e);
        }
    }

    private static void pruneFilesNotInSnapshot(File snapNode, File targetNode) throws java.io.IOException {
        if (targetNode == null || !targetNode.exists()) return;
        if (!snapNode.exists()) {
            deleteRecursive(targetNode);
            if (targetNode.exists()) {
                throw new java.io.IOException("无法移除未提交的新增文件：" + targetNode.getName());
            }
            return;
        }
        if (targetNode.isDirectory() != snapNode.isDirectory()) {
            deleteRecursive(targetNode);
            if (targetNode.exists()) {
                throw new java.io.IOException("无法移除类型冲突节点：" + targetNode.getName());
            }
            return;
        }
        if (targetNode.isDirectory()) {
            File[] children = targetNode.listFiles();
            if (children != null) {
                for (File child : children) {
                    pruneFilesNotInSnapshot(new File(snapNode, child.getName()), child);
                }
            }
        }
    }

    private static void restoreChangedFilesFromSnapshot(File snapNode, File targetNode) throws Exception {
        if (snapNode.isDirectory()) {
            if (!targetNode.exists() && !targetNode.mkdirs() && !targetNode.isDirectory()) {
                throw new java.io.IOException("回滚恢复子目录失败：" + targetNode.getName());
            }
            File[] children = snapNode.listFiles();
            if (children != null) {
                for (File child : children) {
                    restoreChangedFilesFromSnapshot(child, new File(targetNode, child.getName()));
                }
            }
            return;
        }
        if (targetNode.isFile() && filesEqualStreamed(snapNode, targetNode)) {
            return;
        }
        copyFile(snapNode, targetNode);
        targetNode.setLastModified(snapNode.lastModified());
    }

    private static void verifyDirectoryMatchesSnapshot(File snapNode, File targetNode) throws java.io.IOException {
        if (snapNode.isDirectory()) {
            if (!targetNode.isDirectory()) {
                throw new java.io.IOException("回滚校验目录缺失：" + targetNode.getName());
            }
            File[] snapChildren = snapNode.listFiles();
            File[] targetChildren = targetNode.listFiles();
            int snapCount = snapChildren == null ? 0 : snapChildren.length;
            int targetCount = targetChildren == null ? 0 : targetChildren.length;
            if (snapCount != targetCount) {
                throw new java.io.IOException("回滚校验子节点数量不一致：" + targetNode.getName());
            }
            if (snapChildren != null) {
                for (File child : snapChildren) {
                    verifyDirectoryMatchesSnapshot(child, new File(targetNode, child.getName()));
                }
            }
            return;
        }
        if (!targetNode.isFile() || !filesEqualStreamed(snapNode, targetNode)) {
            throw new java.io.IOException("回滚校验文件内容不一致：" + targetNode.getName());
        }
    }

    private static boolean filesEqualStreamed(File a, File b) throws java.io.IOException {
        if (a.length() != b.length()) return false;
        try (FileInputStream inA = new FileInputStream(a);
             FileInputStream inB = new FileInputStream(b)) {
            byte[] bufA = new byte[32768];
            byte[] bufB = new byte[32768];
            long remaining = a.length();
            while (remaining > 0) {
                int chunk = (int) Math.min(bufA.length, remaining);
                if (!readFullyExact(inA, bufA, 0, chunk) || !readFullyExact(inB, bufB, 0, chunk)) {
                    return false;
                }
                for (int i = 0; i < chunk; i++) {
                    if (bufA[i] != bufB[i]) return false;
                }
                remaining -= chunk;
            }
            return true;
        }
    }

    public List<MergedDlcEntry> readMergedDlcs(int appId) {
        File depot = gameDepotDir(appId);
        if (!depot.isDirectory()) return Collections.emptyList();
        File manifestFile = new File(depot, MERGED_DLC_MANIFEST_NAME);
        if (!manifestFile.isFile()) {
            if (appId == APP_BROTATO) {
                List<File> pcks = new ArrayList<>();
                collectFilesBySuffix(depot, ".pck", pcks);
                boolean hasCandidateDlc = false;
                for (File f : pcks) {
                    if (!f.getName().equalsIgnoreCase("Brotato.pck") && looksLikeBrotatoDlcPck(f.getName())) {
                        hasCandidateDlc = true;
                        break;
                    }
                }
                if (hasCandidateDlc) {
                    return scanAndMergeBrotatoDlcs();
                }
            }
            return Collections.emptyList();
        }
        return readMergedDlcsWithoutRescan(appId);
    }

    private List<MergedDlcEntry> readMergedDlcsWithoutRescan(int appId) {
        File depot = gameDepotDir(appId);
        if (!depot.isDirectory()) return Collections.emptyList();
        File manifestFile = new File(depot, MERGED_DLC_MANIFEST_NAME);
        if (!manifestFile.isFile()) return Collections.emptyList();
        List<MergedDlcEntry> out = new ArrayList<>();
        try {
            JSONObject root = new JSONObject(readFileString(manifestFile));
            JSONArray arr = root.optJSONArray("mergedDlcs");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) {
                    JSONObject o = arr.getJSONObject(i);
                    String fname = o.optString("fileName", "");
                    File pckFile = new File(depot, fname);
                    if (!pckFile.isFile() && !fname.isEmpty()) {
                        File nested = findFirstFileNamed(depot, fname);
                        if (nested != null) pckFile = nested;
                    }
                    if (!fname.isEmpty() && pckFile.isFile()
                            && inspectGodotPackSummary(pckFile, 3, 5).contains("校验通过")) {
                        out.add(new MergedDlcEntry(
                                o.optInt("dlcAppId", 2868390),
                                o.optString("titleZh", fname),
                                fname,
                                o.optLong("sizeBytes", pckFile.length()),
                                o.optString("sha256Hex", ""),
                                o.optString("engineVersion", "Godot 3.5")));
                    }
                }
            }
        } catch (Exception ignored) {}
        return out;
    }

    private void writeMergedDlcManifestStrict(File depotDir, int parentAppId, List<MergedDlcEntry> entries) throws java.io.IOException {
        File manifestFile = new File(depotDir, MERGED_DLC_MANIFEST_NAME);
        if (manifestFile.exists() && !manifestFile.canWrite()) {
            throw new java.io.IOException("DLC 合包清单只读不可写：" + manifestFile.getName());
        }
        try {
            JSONObject root = new JSONObject();
            root.put("parentAppId", parentAppId);
            root.put("updatedAtMs", System.currentTimeMillis());
            JSONArray arr = new JSONArray();
            for (MergedDlcEntry e : entries) {
                JSONObject o = new JSONObject();
                o.put("dlcAppId", e.dlcAppId);
                o.put("titleZh", e.titleZh);
                o.put("fileName", e.fileName);
                o.put("sizeBytes", e.sizeBytes);
                o.put("sha256Hex", e.sha256);
                o.put("engineVersion", e.engineVersion);
                arr.put(o);
            }
            root.put("mergedDlcs", arr);
            writeFileString(manifestFile, root.toString(2));
        } catch (Exception e) {
            if (e instanceof java.io.IOException) throw (java.io.IOException) e;
            throw new java.io.IOException("写入 DLC 合包清单失败：" + e.getMessage(), e);
        }
    }

    private static boolean looksLikeBrotatoDlcPck(String fileName) {
        String lower = fileName.toLowerCase(Locale.US);
        return lower.contains("abyssal")
                || lower.contains("newdawn")
                || lower.contains("new_dawn")
                || lower.contains("dlc")
                || lower.contains("expansion");
    }

    private static int inferBrotatoDlcAppId(String fileName) {
        String lower = fileName.toLowerCase(Locale.US);
        if (lower.contains("abyssal")) return 2868390;
        if (lower.contains("newdawn") || lower.contains("new_dawn") || lower.contains("dawn")) return 3937900;
        return 19422801;
    }

    private static String inferBrotatoDlcTitleZh(String fileName, int dlcAppId) {
        if (dlcAppId == 2868390) return "深海魔怪 (Abyssal Terrors)";
        if (dlcAppId == 3937900) return "新黎明 (New Dawn)";
        return fileName.replaceAll("(?i)\\.pck$", "");
    }

    private static String joinDlcTitles(List<MergedDlcEntry> list) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < list.size(); i++) {
            if (i > 0) sb.append("、");
            sb.append(list.get(i).titleZh);
        }
        return sb.toString();
    }

    // =========================================================================
    // Steam Encrypted Session (Zero Fake SteamIDs + Keep-Signed-In + Renewal!)
    // =========================================================================
    private static final String STEAM_SESSION_V2_KEY = "steam_session_v2";

    private static String encodeSteamSessionV2(String sid, String persona, String accessToken, String refreshToken) {
        try {
            JSONObject obj = new JSONObject();
            obj.put("v", 2);
            obj.put("steamId64", sid != null ? sid : "");
            obj.put("persona", persona != null ? persona : "");
            obj.put("accessToken", accessToken != null ? accessToken : "");
            obj.put("refreshToken", refreshToken != null ? refreshToken : "");
            return obj.toString();
        } catch (Exception e) {
            return "";
        }
    }

    private static String[] tryParseSteamSessionV2(String raw) {
        if (raw == null || raw.trim().length() < 12) return null;
        try {
            JSONObject obj = new JSONObject(raw);
            String sid = obj.optString("steamId64", "").trim();
            if (sid.length() < 15) return null;
            String persona = obj.optString("persona", "").trim();
            String access = obj.optString("accessToken", "");
            String refresh = obj.optString("refreshToken", "");
            return new String[]{sid, persona, access, refresh};
        } catch (Exception e) {
            return null;
        }
    }

    private boolean hasSurvivingPersistedSteamAuth() {
        SteaMuxKeystoreVault.ReadResult r1 = vault.readSecretWithStatus(STEAM_SESSION_V2_KEY);
        if (r1.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND) return true;
        SteaMuxKeystoreVault.ReadResult r2 = vault.readSecretWithStatus("steam_id64");
        return r2.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND;
    }

    private String getEffectiveSteamLoginCookie() {
        synchronized (STEAM_SESSION_LOCK) {
            if (sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15) {
                if (sessionOnlyAccessToken != null && !sessionOnlyAccessToken.isEmpty()) {
                    return "steamLoginSecure=" + sessionOnlySteamId64 + "%7C%7C" + sessionOnlyAccessToken;
                }
                return null;
            }
            String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
            if (v2 != null) {
                return !v2[2].isEmpty() ? ("steamLoginSecure=" + v2[0] + "%7C%7C" + v2[2]) : null;
            }
            return vault.getSecret("steam_login_secure");
        }
    }

    public int getSteamAuthState() {
        synchronized (STEAM_SESSION_LOCK) {
            if (sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15) {
                return STEAM_AUTH_SESSION_ONLY;
            }
            SteaMuxKeystoreVault.ReadResult v2Res = vault.readSecretWithStatus(STEAM_SESSION_V2_KEY);
            if (v2Res.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR) {
                return STEAM_AUTH_TEMPORARILY_LOCKED;
            }
            if (v2Res.status == SteaMuxKeystoreVault.ReadStatus.FOUND) {
                String[] parsed = tryParseSteamSessionV2(v2Res.value);
                return parsed != null ? STEAM_AUTH_SAVED_PERSISTENT : STEAM_AUTH_SIGNED_OUT;
            }
            SteaMuxKeystoreVault.ReadResult sidRes = vault.readSecretWithStatus("steam_id64");
            if (sidRes.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR) {
                return STEAM_AUTH_TEMPORARILY_LOCKED;
            }
            if (sidRes.status == SteaMuxKeystoreVault.ReadStatus.FOUND
                    && sidRes.value != null && sidRes.value.length() >= 15) {
                SteaMuxKeystoreVault.ReadResult rtRes = vault.readSecretWithStatus("steam_refresh_token");
                SteaMuxKeystoreVault.ReadResult ckRes = vault.readSecretWithStatus("steam_login_secure");
                if (rtRes.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR
                        || ckRes.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR) {
                    return STEAM_AUTH_TEMPORARILY_LOCKED;
                }
                return STEAM_AUTH_SAVED_PERSISTENT;
            }
            return STEAM_AUTH_SIGNED_OUT;
        }
    }

    public boolean isSteamSignedIn() {
        int st = getSteamAuthState();
        return st == STEAM_AUTH_SAVED_PERSISTENT || st == STEAM_AUTH_SESSION_ONLY;
    }

    public boolean isSteamAuthTemporarilyLocked() {
        return getSteamAuthState() == STEAM_AUTH_TEMPORARILY_LOCKED;
    }

    public boolean didSteamPersistenceFallback() {
        synchronized (STEAM_SESSION_LOCK) {
            return steamPersistenceFallback;
        }
    }

    public boolean didSteamOldAuthSurvive() {
        synchronized (STEAM_SESSION_LOCK) {
            return steamOldAuthSurvived;
        }
    }

    public boolean consumeSteamTokenExpiredFlag() {
        synchronized (STEAM_SESSION_LOCK) {
            if (steamTokenExpiredNoticePending) {
                steamTokenExpiredNoticePending = false;
                return true;
            }
            return false;
        }
    }

    public String getSteamId64() {
        synchronized (STEAM_SESSION_LOCK) {
            if (sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15) {
                return sessionOnlySteamId64;
            }
            String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
            if (v2 != null) return v2[0];
            return vault.getSecret("steam_id64");
        }
    }

    public String getLastSteamAccountName() {
        String last = prefs != null ? prefs.getString("steam_last_account_name", "") : "";
        return last != null ? last : "";
    }

    public String getSteamAccountLabel() {
        synchronized (STEAM_SESSION_LOCK) {
            if (sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15) {
                if (sessionOnlyPersona != null && !sessionOnlyPersona.isEmpty()) {
                    return sessionOnlyPersona;
                }
                return "SteamID " + sessionOnlySteamId64;
            }
            String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
            if (v2 != null && !v2[1].isEmpty()) return v2[1];
            String name = prefs.getString("steam_persona", null);
            String sid = getSteamId64();
            if (name != null && !name.isEmpty()) return name;
            if (sid != null) return "SteamID " + sid;
            if (isSteamAuthTemporarilyLocked()) return "Steam 账号（钥匙串待解锁）";
            return "Steam 账号";
        }
    }

    public void saveSteamSessionFromCookies(String cookieHeader, String fallbackPersona) {
        if (cookieHeader == null) return;
        Matcher m = Pattern.compile("steamLoginSecure=([0-9]{15,20})(?:%7C%7C|\\|\\|)([^;\\s]+)").matcher(cookieHeader);
        if (m.find()) {
            String steamId64 = m.group(1);
            String tok = m.group(2);
            String cleanTitle = fallbackPersona != null ? fallbackPersona.replace("Steam Community :: ", "").trim() : "";
            saveAuthenticatedSteamSession(steamId64, cleanTitle, tok, null, true);
        }
    }

    public void saveAuthenticatedSteamSession(String steamId64, String accountName, String accessToken, String refreshToken) {
        saveAuthenticatedSteamSession(steamId64, accountName, accessToken, refreshToken, true);
    }

    public int saveAuthenticatedSteamSession(
            String steamId64,
            String accountName,
            String accessToken,
            String refreshToken,
            boolean keepSignedIn
    ) {
        if (steamId64 == null || steamId64.length() < 15) return STEAM_AUTH_SIGNED_OUT;
        String cleanAcct = accountName != null ? accountName.trim() : "";
        String persona = !cleanAcct.isEmpty()
                ? cleanAcct
                : ("Steam 用户 " + steamId64.substring(Math.max(0, steamId64.length() - 6)));
        String safeAccess = accessToken != null ? accessToken : "";
        String safeRefresh = refreshToken != null ? refreshToken : "";

        synchronized (STEAM_SESSION_LOCK) {
            steamSessionEpoch++;
            if (!keepSignedIn) {
                vault.removeSecret(STEAM_SESSION_V2_KEY);
                vault.removeSecret("steam_id64");
                vault.removeSecret("steam_login_secure");
                vault.removeSecret("steam_refresh_token");
                prefs.edit().remove("steam_persona").commit();
                if (hasSurvivingPersistedSteamAuth()) {
                    sessionOnlySteamId64 = null;
                    sessionOnlyPersona = null;
                    sessionOnlyAccessToken = null;
                    sessionOnlyRefreshToken = null;
                    steamPersistenceFallback = false;
                    steamOldAuthSurvived = true;
                    steamTokenExpiredNoticePending = false;
                    return getSteamAuthState();
                }
                sessionOnlySteamId64 = steamId64;
                sessionOnlyPersona = persona;
                sessionOnlyAccessToken = accessToken;
                sessionOnlyRefreshToken = refreshToken;
                steamPersistenceFallback = false;
                steamOldAuthSurvived = false;
                steamTokenExpiredNoticePending = false;
                return STEAM_AUTH_SESSION_ONLY;
            }

            String recordJson = encodeSteamSessionV2(steamId64, persona, safeAccess, safeRefresh);
            boolean persisted = !recordJson.isEmpty() && vault.putSecret(STEAM_SESSION_V2_KEY, recordJson);
            if (persisted) {
                SteaMuxKeystoreVault.ReadResult verify = vault.readSecretWithStatus(STEAM_SESSION_V2_KEY);
                String[] vp = verify.status == SteaMuxKeystoreVault.ReadStatus.FOUND ? tryParseSteamSessionV2(verify.value) : null;
                persisted = vp != null
                        && steamId64.equals(vp[0])
                        && persona.equals(vp[1])
                        && safeAccess.equals(vp[2])
                        && safeRefresh.equals(vp[3]);
            }

            if (!persisted) {
                // Never silently claim persistent binding or leave half-written split keys when Keystore write fails!
                vault.removeSecret(STEAM_SESSION_V2_KEY);
                vault.removeSecret("steam_id64");
                vault.removeSecret("steam_login_secure");
                vault.removeSecret("steam_refresh_token");
                prefs.edit().remove("steam_persona").commit();
                if (hasSurvivingPersistedSteamAuth()) {
                    sessionOnlySteamId64 = null;
                    sessionOnlyPersona = null;
                    sessionOnlyAccessToken = null;
                    sessionOnlyRefreshToken = null;
                    steamPersistenceFallback = true;
                    steamOldAuthSurvived = true;
                    steamTokenExpiredNoticePending = false;
                    return getSteamAuthState();
                }
                sessionOnlySteamId64 = steamId64;
                sessionOnlyPersona = persona;
                sessionOnlyAccessToken = accessToken;
                sessionOnlyRefreshToken = refreshToken;
                steamPersistenceFallback = true;
                steamOldAuthSurvived = false;
                steamTokenExpiredNoticePending = false;
                return STEAM_AUTH_SESSION_ONLY;
            }

            vault.removeSecret("steam_id64");
            vault.removeSecret("steam_login_secure");
            vault.removeSecret("steam_refresh_token");
            SharedPreferences.Editor ed = prefs.edit().remove("steam_persona");
            if (!cleanAcct.isEmpty()) {
                ed.putString("steam_last_account_name", cleanAcct);
            }
            ed.commit();
            sessionOnlySteamId64 = null;
            sessionOnlyPersona = null;
            sessionOnlyAccessToken = null;
            sessionOnlyRefreshToken = null;
            steamPersistenceFallback = false;
            steamOldAuthSurvived = false;
            steamTokenExpiredNoticePending = false;
            return STEAM_AUTH_SAVED_PERSISTENT;
        }
    }

    private boolean signOutSteamLocked() {
        steamSessionEpoch++;
        sessionOnlySteamId64 = null;
        sessionOnlyPersona = null;
        sessionOnlyAccessToken = null;
        sessionOnlyRefreshToken = null;
        steamPersistenceFallback = false;
        steamOldAuthSurvived = false;
        steamTokenExpiredNoticePending = false;
        vault.removeSecret(STEAM_SESSION_V2_KEY);
        vault.removeSecret("steam_id64");
        vault.removeSecret("steam_login_secure");
        vault.removeSecret("steam_refresh_token");
        prefs.edit().remove("steam_persona").commit();
        boolean cleared = !hasSurvivingPersistedSteamAuth();
        if (!cleared) {
            steamOldAuthSurvived = true;
        }
        return cleared;
    }

    public boolean signOutSteam() {
        synchronized (STEAM_SESSION_LOCK) {
            return signOutSteamLocked();
        }
    }

    public String getSteamRefreshTokenForWorkshop() {
        synchronized (STEAM_SESSION_LOCK) {
            if (sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15) {
                return sessionOnlyRefreshToken != null ? sessionOnlyRefreshToken : "";
            }
            String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
            if (v2 != null) return v2[3];
            String rt = vault.getSecret("steam_refresh_token");
            return rt != null ? rt : "";
        }
    }

    private static String extractTokenFromLoginCookie(String cookie) {
        if (cookie == null || cookie.isEmpty()) return null;
        int idxEnc = cookie.indexOf("%7C%7C");
        if (idxEnc >= 0) {
            return cookie.substring(idxEnc + 6).trim();
        }
        int idxPipe = cookie.indexOf("||");
        if (idxPipe >= 0) {
            return cookie.substring(idxPipe + 2).trim();
        }
        return null;
    }

    /**
     * Returns a non-expired Steam WebAPI AccessToken, renewing transparently via stored RefreshToken
     * when expired or near expiry, or flagging clean re-auth if the RefreshToken itself expired/revoked.
     * Session identity + epoch verification and write-back/sign-out execute atomically inside STEAM_SESSION_LOCK
     * so an in-flight renewal from an old signed-out/switched account NEVER overwrites or clears the current session!
     */
    public String ensureFreshSteamAccessToken() {
        final long capturedEpoch;
        final String sid;
        final String currentAccess;
        final String refreshToken;
        final boolean inSessionOnly;
        synchronized (STEAM_SESSION_LOCK) {
            capturedEpoch = steamSessionEpoch;
            inSessionOnly = sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15;
            if (inSessionOnly) {
                sid = sessionOnlySteamId64;
                currentAccess = sessionOnlyAccessToken;
                refreshToken = sessionOnlyRefreshToken;
            } else {
                String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
                if (v2 != null) {
                    sid = v2[0];
                    currentAccess = v2[2];
                    refreshToken = v2[3];
                } else {
                    sid = vault.getSecret("steam_id64");
                    currentAccess = extractTokenFromLoginCookie(vault.getSecret("steam_login_secure"));
                    refreshToken = vault.getSecret("steam_refresh_token");
                }
            }
            if (sid == null || sid.length() < 15) return null;

            if (currentAccess != null && !currentAccess.isEmpty()
                    && !currentAccess.equals(refreshToken)
                    && !SteaMuxAndroidSteamAuth.isJwtExpiredOrNearExpiry(currentAccess, 120L)) {
                return currentAccess;
            }

            if (refreshToken == null || refreshToken.isEmpty()) {
                if (currentAccess != null && !currentAccess.isEmpty()
                        && !SteaMuxAndroidSteamAuth.isJwtExpiredOrNearExpiry(currentAccess, 0L)) {
                    return currentAccess;
                }
                return null;
            }
        }

        SteaMuxAndroidSteamAuth.TokenRenewalResult ren =
                SteaMuxAndroidSteamAuth.renewAccessToken(appContext, refreshToken, sid);

        synchronized (STEAM_SESSION_LOCK) {
            boolean nowSessionOnly = sessionOnlySteamId64 != null && sessionOnlySteamId64.length() >= 15;
            String nowSid;
            String nowPersona = "";
            String nowAccess;
            String nowRefresh;
            boolean nowFromV2 = false;
            if (nowSessionOnly) {
                nowSid = sessionOnlySteamId64;
                nowPersona = sessionOnlyPersona != null ? sessionOnlyPersona : "";
                nowAccess = sessionOnlyAccessToken;
                nowRefresh = sessionOnlyRefreshToken;
            } else {
                String[] v2 = tryParseSteamSessionV2(vault.getSecret(STEAM_SESSION_V2_KEY));
                if (v2 != null) {
                    nowFromV2 = true;
                    nowSid = v2[0];
                    nowPersona = v2[1];
                    nowAccess = v2[2];
                    nowRefresh = v2[3];
                } else {
                    nowSid = vault.getSecret("steam_id64");
                    nowPersona = prefs.getString("steam_persona", "");
                    nowAccess = extractTokenFromLoginCookie(vault.getSecret("steam_login_secure"));
                    nowRefresh = vault.getSecret("steam_refresh_token");
                }
            }

            boolean sameActiveSession = (steamSessionEpoch == capturedEpoch)
                    && (nowSessionOnly == inSessionOnly)
                    && sid.equals(nowSid)
                    && refreshToken.equals(nowRefresh != null ? nowRefresh : "");
            if (!sameActiveSession) {
                return null;
            }

            if (ren.status == SteaMuxAndroidSteamAuth.TokenRenewalResult.STATUS_RENEWED
                    && ren.accessToken != null && !ren.accessToken.isEmpty()) {
                if (nowSessionOnly) {
                    sessionOnlyAccessToken = ren.accessToken;
                } else if (nowFromV2) {
                    String updated = encodeSteamSessionV2(nowSid, nowPersona, ren.accessToken, nowRefresh);
                    if (!updated.isEmpty()) {
                        vault.putSecret(STEAM_SESSION_V2_KEY, updated);
                    }
                } else {
                    vault.putSecret("steam_login_secure", "steamLoginSecure=" + nowSid + "%7C%7C" + ren.accessToken);
                }
                return ren.accessToken;
            }

            if (ren.status == SteaMuxAndroidSteamAuth.TokenRenewalResult.STATUS_EXPIRED_OR_REVOKED) {
                signOutSteamLocked();
                steamTokenExpiredNoticePending = true;
                return null;
            }

            if (nowAccess != null && !nowAccess.isEmpty()
                    && !nowAccess.equals(nowRefresh)
                    && !SteaMuxAndroidSteamAuth.isJwtExpiredOrNearExpiry(nowAccess, 0L)) {
                return nowAccess;
            }
            return null;
        }
    }

    public int checkSteamOwnershipOnline(int appId) {
        String sid = getSteamId64();
        if (sid == null) return 0;

        // 1. Official WebAPI over api.steampowered.com (works directly in Mainland China with renewed AccessToken!)
        String accessToken = ensureFreshSteamAccessToken();
        if (!sid.equals(getSteamId64())) return -1;
        if (accessToken != null && !accessToken.isEmpty()) {
            HttpURLConnection apiConn = null;
            try {
                String apiUrl = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?access_token="
                        + URLEncoder.encode(accessToken, "UTF-8")
                        + "&steamid=" + URLEncoder.encode(sid, "UTF-8")
                        + "&include_played_free_games=1&include_free_sub=1&format=json";
                apiConn = (HttpURLConnection) new URL(apiUrl).openConnection();
                apiConn.setConnectTimeout(7000);
                apiConn.setReadTimeout(9000);
                apiConn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
                if (apiConn.getResponseCode() == 200) {
                    String jsonRaw = readUtf8(apiConn.getInputStream());
                    if (jsonRaw != null && jsonRaw.contains("\"response\"")) {
                        Matcher m = Pattern.compile("\"appid\"\\s*:\\s*" + appId + "\\b").matcher(jsonRaw);
                        if (m.find()) return 1;
                        if (jsonRaw.contains("\"games\"") || jsonRaw.contains("\"game_count\"")) {
                            return 0;
                        }
                    }
                }
            } catch (Exception ignored) {
            } finally {
                if (apiConn != null) apiConn.disconnect();
            }
        }

        // 2. Fallback to Steam Community XML only if WebAPI is unavailable
        HttpURLConnection conn = null;
        try {
            URL url = new URL("https://steamcommunity.com/profiles/" + sid + "/games?tab=all&xml=1");
            conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(6000);
            conn.setReadTimeout(8000);
            String cookie = getEffectiveSteamLoginCookie();
            if (cookie != null) {
                conn.setRequestProperty("Cookie", cookie);
            }
            if (conn.getResponseCode() != 200) return -1;
            String xml = readUtf8(conn.getInputStream());
            if (xml.contains("<privacyState>private</privacyState>") && !xml.contains("<appID>")) {
                return -1;
            }
            if (xml.contains("<gamesList>")) {
                return xml.contains("<appID>" + appId + "</appID>") ? 1 : 0;
            }
            return -1;
        } catch (Exception e) {
            return -1;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    // =========================================================================
    // On-Demand Download of MIT-Licensed STS2 Godot 4.5.1 Mono Android Runtime
    // =========================================================================
    public File downloadSts2EngineApk(ProgressCallback progress, boolean[] cancelFlag) throws Exception {
        File outFile = new File(SteaMuxApkFileProvider.sharedDir(appContext), "sts2-godot451-mono-runtime.apk");
        File tmpFile = new File(SteaMuxApkFileProvider.sharedDir(appContext), "sts2-godot451-mono-runtime.apk.part");
        Exception lastError = null;

        for (String urlStr : STS2_ENGINE_APK_URLS) {
            if (cancelFlag[0]) throw new InterruptedException("已暂停下载");
            HttpURLConnection conn = null;
            try {
                progress.onProgress(0.02, "正在连接引擎镜像源...");
                conn = openFollowingRedirects(urlStr, cancelFlag);
                int code = conn.getResponseCode();
                if (code != 200) {
                    throw new java.io.IOException("HTTP " + code);
                }
                long total = conn.getContentLengthLong();
                try (InputStream in = conn.getInputStream();
                     FileOutputStream fos = new FileOutputStream(tmpFile)) {
                    byte[] buf = new byte[32768];
                    long done = 0;
                    int n;
                    int lastPct = -1;
                    while ((n = in.read(buf)) != -1) {
                        if (cancelFlag[0]) {
                            throw new InterruptedException("已暂停下载");
                        }
                        fos.write(buf, 0, n);
                        done += n;
                        if (total > 0) {
                            int pct = (int) (done * 100L / total);
                            if (pct != lastPct) {
                                lastPct = pct;
                                progress.onProgress(Math.min(0.99, done / (double) total),
                                        formatBytes(done) + " / " + formatBytes(total));
                            }
                        } else {
                            progress.onProgress(0.5, formatBytes(done));
                        }
                    }
                }
                if (tmpFile.length() < 1024 * 1024) {
                    throw new java.io.IOException("引擎安装包体积异常，正在切换备用节点");
                }
                if (outFile.exists()) outFile.delete();
                if (!tmpFile.renameTo(outFile)) {
                    copyFile(tmpFile, outFile);
                    tmpFile.delete();
                }
                progress.onProgress(1.0, "下载完成，正在拉起安装...");
                return outFile;
            } catch (InterruptedException ie) {
                throw ie;
            } catch (Exception e) {
                lastError = e;
            } finally {
                if (conn != null) conn.disconnect();
            }
        }
        throw lastError != null ? lastError : new java.io.IOException("无法连接引擎下载源");
    }

    private static HttpURLConnection openFollowingRedirects(String urlStr, boolean[] cancelFlag) throws Exception {
        String current = urlStr;
        for (int hop = 0; hop < 6; hop++) {
            if (cancelFlag[0]) throw new InterruptedException("已暂停下载");
            HttpURLConnection c = (HttpURLConnection) new URL(current).openConnection();
            c.setInstanceFollowRedirects(false);
            c.setConnectTimeout(12000);
            c.setReadTimeout(20000);
            c.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
            int code = c.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = c.getHeaderField("Location");
                c.disconnect();
                if (loc == null) throw new java.io.IOException("Redirect missing Location");
                current = new URL(new URL(current), loc).toString();
                continue;
            }
            return c;
        }
        throw new java.io.IOException("Too many redirects");
    }

    // =========================================================================
    // Per-Game Isolated Mod Parsers (SMAPI manifest.json / CSFF BepInEx / DST modinfo.lua)
    // =========================================================================
    public boolean isModsMasterEnabled(int appId) {
        synchronized (modsTxLock) {
            return prefs == null || prefs.getBoolean("mods_master_" + appId, true);
        }
    }

    public void setModsMasterEnabled(int appId, boolean enabled) {
        synchronized (modsTxLock) {
            prefs.edit().putBoolean("mods_master_" + appId, enabled).apply();
            if (appId == APP_DST) {
                stageDstModOverridesLua();
            }
        }
    }

    private final Object modsTxLock = new Object();
    private int activeModImportDepth = 0;

    public List<ModItem> listInstalledMods(int appId) {
        synchronized (modsTxLock) {
        List<ModItem> out = new ArrayList<>();
        File modsDir = new File(gameRoot(appId), "mods");
        if (activeModImportDepth == 0) {
            recoverInterruptedModSwaps(modsDir);
        }
        File[] children = modsDir.listFiles();
        if (children == null) return out;
        Arrays.sort(children, Comparator.comparing(File::getName));

        final class RawMod {
            final String id, uniqueId, name, ver, cleanSemVer, src, reqFw, minApiVer, workshopFileId;
            final List<String> reqDeps;
            final int nexusModId;
            final boolean userOn;
            RawMod(String id, String uniqueId, String name, String ver, String cleanSemVer, String src, String reqFw,
                   String minApiVer, List<String> reqDeps, int nexusModId, String workshopFileId, boolean userOn) {
                this.id = id;
                this.uniqueId = uniqueId;
                this.name = name;
                this.ver = ver;
                this.cleanSemVer = cleanSemVer;
                this.src = src;
                this.reqFw = reqFw;
                this.minApiVer = minApiVer;
                this.reqDeps = reqDeps;
                this.nexusModId = nexusModId;
                this.workshopFileId = workshopFileId != null ? workshopFileId : "";
                this.userOn = userOn;
            }
        }

        List<RawMod> rawList = new ArrayList<>();

        for (File dir : children) {
            if (!dir.isDirectory()) continue;
            String id = dir.getName();
            if (id.startsWith(".") || "BepInEx".equalsIgnoreCase(id)) {
                continue;
            }
            String name = id;
            String uniqueId = id;
            String ver = "1.0.0";
            String src = "本地导入";
            String reqFw = "";
            String minApiVer = "";
            String reqDepsCsv = "";
            int nxId = 0;
            String wsFileId = "";
            File meta = new File(dir, "steamux-mod.json");
            JSONObject metaObj = null;
            if (meta.isFile()) {
                try {
                    JSONObject obj = new JSONObject(readFileString(meta));
                    metaObj = obj;
                    name = obj.optString("name", id);
                    uniqueId = obj.optString("uniqueId", id);
                    ver = obj.optString("version", "1.0.0");
                    src = obj.optString("source", "本地导入");
                    reqFw = obj.optString("requiredFramework", "");
                    minApiVer = obj.optString("minimumApiVersion", "");
                    reqDepsCsv = obj.optString("requiredDepsCsv", "");
                    wsFileId = obj.optString("workshopFileId", "").trim();
                    String nxStr = obj.optString("nexusModId", "0");
                    try { nxId = Integer.parseInt(nxStr.trim()); } catch (NumberFormatException ignored) {}
                } catch (Exception ignored) {}
            }
            List<String> reqDeps = new ArrayList<>();
            if (reqDepsCsv != null && !reqDepsCsv.trim().isEmpty()) {
                for (String part : reqDepsCsv.split(",")) {
                    String trimmed = part.trim();
                    if (!trimmed.isEmpty()) reqDeps.add(trimmed);
                }
            }
            if (appId == APP_STARDEW) {
                File mf = new File(dir, "manifest.json");
                if (mf.isFile()) {
                    try {
                        String rawMf = readFileString(mf);
                        JSONObject sm = parseLenientJsonObject(rawMf);
                        String uid = sm.optString("UniqueID", "").trim();
                        if (!uid.isEmpty()) uniqueId = uid;
                        String mv = sm.optString("Version", "").trim();
                        if (!mv.isEmpty()) ver = mv.replaceFirst("^[vV]", "");
                    String mav = sm.optString("MinimumApiVersion", "").trim().replaceFirst("^[vV]", "");
                    if (!mav.isEmpty() && (minApiVer.isEmpty() || compareModSemVer(mav, minApiVer) > 0)) {
                        minApiVer = mav;
                    }
                    String[] minApiHolder = new String[]{minApiVer};
                    // Always re-parse manifest.json dependencies so legacy RC8 metadata without MinimumVersion is upgraded!
                    extractSmapiRequiredDepsAndApiFromRaw(rawMf, reqDeps, minApiHolder);
                    minApiVer = minApiHolder[0];
                    } catch (Exception ignored) {}
                }
            }

            boolean userOn = resolveModUserSelected(appId, id, metaObj);
            String cleanSemVer = ver.trim().replaceFirst("^[vV]", "");
            rawList.add(new RawMod(id, uniqueId, name, ver, cleanSemVer, src, reqFw, minApiVer, reqDeps, nxId, wsFileId, userOn));
        }

        boolean masterOn = isModsMasterEnabled(appId);
        // Evaluate dependency readiness from per-mod user selection independent of MasterEnabled,
        // so turning Master OFF disables effective loading WITHOUT falsely reporting missing dependencies!
        java.util.Map<String, Boolean> depReadyById = new java.util.HashMap<>();
        java.util.Map<String, String> warnById = new java.util.HashMap<>();
        for (RawMod r : rawList) {
            depReadyById.put(r.id, r.userOn);
            warnById.put(r.id, null);
        }

        boolean changed = true;
        while (changed) {
            changed = false;
            java.util.Map<String, String> activeVersions = new java.util.HashMap<>();
            java.util.Map<String, Boolean> wsAllReady = new java.util.HashMap<>();
            java.util.Map<String, String> wsSemVer = new java.util.HashMap<>();
            for (RawMod r : rawList) {
                boolean rReady = Boolean.TRUE.equals(depReadyById.get(r.id));
                if (r.workshopFileId != null && !r.workshopFileId.isEmpty()) {
                    String wk = r.workshopFileId.toLowerCase(Locale.US);
                    Boolean prev = wsAllReady.get(wk);
                    wsAllReady.put(wk, prev == null ? rReady : (prev && rReady));
                    wsSemVer.put(wk, r.cleanSemVer);
                }
                if (!rReady) continue;
                activeVersions.put(r.id.toLowerCase(Locale.US), r.cleanSemVer);
                if (r.uniqueId != null && !r.uniqueId.isEmpty()) {
                    activeVersions.put(r.uniqueId.toLowerCase(Locale.US), r.cleanSemVer);
                }
            }
            for (java.util.Map.Entry<String, Boolean> we : wsAllReady.entrySet()) {
                if (Boolean.TRUE.equals(we.getValue())) {
                    activeVersions.put(we.getKey(), wsSemVer.get(we.getKey()));
                }
            }
            for (RawMod r : rawList) {
                String warn = computeModIssueWarning(r.minApiVer, r.reqDeps, activeVersions);
                warnById.put(r.id, warn);
                boolean shouldBeReady = r.userOn && warn == null;
                if (Boolean.TRUE.equals(depReadyById.get(r.id)) != shouldBeReady) {
                    depReadyById.put(r.id, shouldBeReady);
                    changed = true;
                }
            }
        }

        // Exclude mutual/cyclic required dependency loops via bottom-up topological grounding (Kahn least fixed point)
        Set<String> groundedIds = new HashSet<>();
        boolean groundedProgress = true;
        while (groundedProgress) {
            groundedProgress = false;
            java.util.Map<String, String> groundedVersions = new java.util.HashMap<>();
            java.util.Map<String, Boolean> wsAllGrounded = new java.util.HashMap<>();
            java.util.Map<String, String> wsGroundedSemVer = new java.util.HashMap<>();
            for (RawMod r : rawList) {
                boolean rGrounded = groundedIds.contains(r.id);
                if (r.workshopFileId != null && !r.workshopFileId.isEmpty()) {
                    String wk = r.workshopFileId.toLowerCase(Locale.US);
                    Boolean prev = wsAllGrounded.get(wk);
                    wsAllGrounded.put(wk, prev == null ? rGrounded : (prev && rGrounded));
                    wsGroundedSemVer.put(wk, r.cleanSemVer);
                }
                if (!rGrounded) continue;
                groundedVersions.put(r.id.toLowerCase(Locale.US), r.cleanSemVer);
                if (r.uniqueId != null && !r.uniqueId.isEmpty()) {
                    groundedVersions.put(r.uniqueId.toLowerCase(Locale.US), r.cleanSemVer);
                }
            }
            for (java.util.Map.Entry<String, Boolean> we : wsAllGrounded.entrySet()) {
                if (Boolean.TRUE.equals(we.getValue())) {
                    groundedVersions.put(we.getKey(), wsGroundedSemVer.get(we.getKey()));
                }
            }
            for (RawMod r : rawList) {
                if (groundedIds.contains(r.id) || !Boolean.TRUE.equals(depReadyById.get(r.id))) continue;
                if (computeModIssueWarning(r.minApiVer, r.reqDeps, groundedVersions) == null) {
                    groundedIds.add(r.id);
                    groundedProgress = true;
                }
            }
        }

        for (RawMod r : rawList) {
            if (Boolean.TRUE.equals(depReadyById.get(r.id)) && !groundedIds.contains(r.id)) {
                depReadyById.put(r.id, false);
                warnById.put(r.id, "存在循环前置依赖，无法加载");
            }
            boolean effectiveOn = masterOn && Boolean.TRUE.equals(depReadyById.get(r.id));
            String warn = warnById.get(r.id);
            out.add(new ModItem(r.id, r.name, r.ver, r.src, r.reqFw, effectiveOn, warn, r.nexusModId, r.workshopFileId));
        }
        return out;
        }
    }

    private boolean resolveModUserSelected(int appId, String modId, JSONObject metaOrNull) {
        String prefKey = "mod_on_" + appId + "_" + modId;
        if (prefs.contains(prefKey)) {
            return prefs.getBoolean(prefKey, true);
        }
        JSONObject meta = metaOrNull;
        if (meta == null) {
            File metaFile = new File(new File(new File(gameRoot(appId), "mods"), new File(modId).getName()), "steamux-mod.json");
            if (metaFile.isFile()) {
                try {
                    meta = new JSONObject(readFileString(metaFile));
                } catch (Exception ignored) {}
            }
        }
        if (meta != null) {
            String supCsv = meta.optString("supersedesCsv", "").trim();
            if (!supCsv.isEmpty()) {
                for (String rawOld : supCsv.split(",")) {
                    String oldId = rawOld.trim();
                    if (oldId.isEmpty()) continue;
                    String oldKey = "mod_on_" + appId + "_" + oldId;
                    if (prefs.contains(oldKey)) {
                        return prefs.getBoolean(oldKey, meta.optBoolean("defaultUserOn", true));
                    }
                }
            }
            if (meta.has("defaultUserOn")) {
                return meta.optBoolean("defaultUserOn", true);
            }
        }
        return true;
    }

    public boolean isSingleModSelected(int appId, String modId) {
        synchronized (modsTxLock) {
            return resolveModUserSelected(appId, modId, null);
        }
    }

    /**
     * Returns Nexus Mod IDs that are currently installed, enabled (including Master switch), and dependency-ready.
     */
    public Set<Integer> getInstalledNexusModIds(int appId) {
        Set<Integer> ids = new HashSet<>();
        for (ModItem m : listInstalledMods(appId)) {
            if (m.nexusModId > 0 && m.enabled && m.issueWarning == null) {
                ids.add(m.nexusModId);
            }
        }
        return ids;
    }

    /**
     * Single-scan O(N) map of all installed Nexus Mod states:
     * 1 = active & ready, 2 = missing/incompatible dependencies, 3 = installed but disabled.
     */
    public Map<Integer, Integer> getAllNexusModStates(int appId) {
        List<ModItem> all = listInstalledMods(appId);
        Map<Integer, boolean[]> agg = new LinkedHashMap<>();
        for (ModItem m : all) {
            if (m.nexusModId <= 0) continue;
            boolean[] flags = agg.get(m.nexusModId);
            if (flags == null) {
                flags = new boolean[]{true, false}; // [allActive, anyWarn]
                agg.put(m.nexusModId, flags);
            }
            if (!m.enabled) flags[0] = false;
            if (m.issueWarning != null) flags[1] = true;
        }
        Map<Integer, Integer> out = new LinkedHashMap<>();
        for (Map.Entry<Integer, boolean[]> e : agg.entrySet()) {
            boolean allActive = e.getValue()[0];
            boolean anyWarn = e.getValue()[1];
            int st = (allActive && !anyWarn) ? 1 : (anyWarn ? 2 : 3);
            out.put(e.getKey(), st);
        }
        return out;
    }

    /**
     * Single-scan O(N) map of all installed Steam Workshop item states:
     * 1 = active & ready, 2 = missing/incompatible dependencies, 3 = installed but disabled.
     */
    public Map<String, Integer> getAllWorkshopModStates(int appId) {
        List<ModItem> all = listInstalledMods(appId);
        Map<String, boolean[]> agg = new LinkedHashMap<>();
        for (ModItem m : all) {
            if (m.workshopFileId == null || m.workshopFileId.isEmpty()) continue;
            boolean[] flags = agg.get(m.workshopFileId);
            if (flags == null) {
                flags = new boolean[]{true, false};
                agg.put(m.workshopFileId, flags);
            }
            if (!m.enabled) flags[0] = false;
            if (m.issueWarning != null) flags[1] = true;
        }
        Map<String, Integer> out = new LinkedHashMap<>();
        for (Map.Entry<String, boolean[]> e : agg.entrySet()) {
            boolean allActive = e.getValue()[0];
            boolean anyWarn = e.getValue()[1];
            int st = (allActive && !anyWarn) ? 1 : (anyWarn ? 2 : 3);
            out.put(e.getKey(), st);
        }
        return out;
    }

    /**
     * 0 = not installed, 1 = active & ready, 2 = missing/incompatible dependencies, 3 = installed but disabled.
     */
    public int getNexusModState(int appId, int nexusModId) {
        if (nexusModId <= 0) return 0;
        Integer st = getAllNexusModStates(appId).get(nexusModId);
        return st != null ? st : 0;
    }

    public void setSingleModEnabled(int appId, String modId, boolean enabled) {
        synchronized (modsTxLock) {
            prefs.edit().putBoolean("mod_on_" + appId + "_" + modId, enabled).apply();
            if (appId == APP_CARD_SURVIVAL) {
                syncCsffBepInExPlugins();
            } else if (appId == APP_DST) {
                stageDstModOverridesLua();
            }
        }
    }

    public static final String MOD_RECOVERY_PENDING_MESSAGE = "正在恢复上次安装，请稍后重试";

    private enum ModSwapRecoveryStatus {
        READY,
        WAITING_RECOVERY
    }

    public boolean isModRecoveryPending(int appId) {
        synchronized (modsTxLock) {
            File modsDir = new File(gameRoot(appId), "mods");
            return recoverInterruptedModSwaps(modsDir) == ModSwapRecoveryStatus.WAITING_RECOVERY;
        }
    }

    public void deleteMod(int appId, String modId) {
        synchronized (modsTxLock) {
            File modsRoot = new File(gameRoot(appId), "mods");
            if (activeModImportDepth == 0 && recoverInterruptedModSwaps(modsRoot) == ModSwapRecoveryStatus.WAITING_RECOVERY) {
                throw new IllegalStateException(MOD_RECOVERY_PENDING_MESSAGE);
            }
            File dir = new File(modsRoot, new File(modId).getName());
            ensureTreeDeletableUnchecked(dir, "模组目录");
            deleteRecursive(dir);
            if (dir.exists()) {
                throw new IllegalStateException("模组目录受系统保护，未能完全删除：" + dir.getName());
            }
            verifiedAppFingerprintMap.remove(appId);
            verifiedAppOnlineMap.remove(appId);
            if (appId == APP_CARD_SURVIVAL) {
                syncCsffBepInExPlugins();
            } else if (appId == APP_DST) {
                if (isInstalled(APP_DST)) {
                    stageDstModOverridesLua();
                } else {
                    File lua = new File(new File(gameRoot(APP_DST), "runtime-cache"), "modoverrides.lua");
                    if (lua.exists()) lua.delete();
                }
            } else {
                File idx = new File(new File(gameRoot(appId), "runtime-cache"), "active-mods.tsv");
                if (idx.exists()) idx.delete();
            }
        }
    }

    public static final class WorkshopBatchItem {
        public final File zipFile;
        public final String workshopFileId;
        public final String fallbackTitle;
        public final List<String> requiredWorkshopIds;

        public WorkshopBatchItem(
                File zipFile,
                String workshopFileId,
                String fallbackTitle,
                List<String> requiredWorkshopIds
        ) {
            this.zipFile = zipFile;
            this.workshopFileId = workshopFileId != null ? workshopFileId.trim() : "";
            this.fallbackTitle = fallbackTitle;
            this.requiredWorkshopIds = requiredWorkshopIds != null ? requiredWorkshopIds : Collections.<String>emptyList();
        }
    }

    private static final class ModArchiveSpec {
        final Uri uri;
        final String sourceOverride;
        final int nexusModId;
        final String workshopFileId;
        final String fallbackDisplayName;
        final List<String> extraRequiredDeps;

        ModArchiveSpec(
                Uri uri,
                String sourceOverride,
                int nexusModId,
                String workshopFileId,
                String fallbackDisplayName,
                List<String> extraRequiredDeps
        ) {
            this.uri = uri;
            this.sourceOverride = sourceOverride;
            this.nexusModId = nexusModId;
            this.workshopFileId = workshopFileId != null ? workshopFileId.trim() : "";
            this.fallbackDisplayName = fallbackDisplayName;
            this.extraRequiredDeps = extraRequiredDeps != null ? extraRequiredDeps : Collections.<String>emptyList();
        }
    }

    public String importModZip(int appId, Uri uri) throws Exception {
        return importModZipInternal(appId, uri, null, 0, "", null);
    }

    public String importModZipFile(int appId, File zipFile, String sourceOverride, int nexusModId) throws Exception {
        if (zipFile == null || !zipFile.isFile()) {
            throw new java.io.IOException("未找到下载的模组压缩包");
        }
        return importModZipInternal(appId, Uri.fromFile(zipFile), sourceOverride, nexusModId, "", null);
    }

    public String importWorkshopZipFile(int appId, File zipFile, String workshopFileId, String fallbackTitle) throws Exception {
        if (zipFile == null || !zipFile.isFile()) {
            throw new java.io.IOException("未找到下载的创意工坊模组文件");
        }
        String cleanWsId = workshopFileId != null ? workshopFileId.trim() : "";
        return importModZipInternal(appId, Uri.fromFile(zipFile), "创意工坊", 0, cleanWsId, fallbackTitle);
    }

    public List<String> importWorkshopZipBatch(int appId, List<WorkshopBatchItem> items) throws Exception {
        if (items == null || items.isEmpty()) {
            return Collections.emptyList();
        }
        List<ModArchiveSpec> specs = new ArrayList<>(items.size());
        for (WorkshopBatchItem item : items) {
            if (item == null || item.zipFile == null || !item.zipFile.isFile()) {
                throw new java.io.IOException("未找到下载的创意工坊模组文件");
            }
            specs.add(new ModArchiveSpec(
                    Uri.fromFile(item.zipFile),
                    "创意工坊",
                    0,
                    item.workshopFileId,
                    item.fallbackTitle,
                    item.requiredWorkshopIds));
        }
        return importModUnitsBatchInternal(appId, specs);
    }

    private String importModZipInternal(
            int appId,
            Uri uri,
            String sourceOverride,
            int nexusModId,
            String workshopFileId,
            String fallbackDisplayName
    ) throws Exception {
        List<String> labels = importModUnitsBatchInternal(
                appId,
                Collections.singletonList(new ModArchiveSpec(
                        uri,
                        sourceOverride,
                        nexusModId,
                        workshopFileId,
                        fallbackDisplayName,
                        Collections.<String>emptyList())));
        return labels.get(0);
    }

    private static final class NonStardewPayloadScan {
        int validPckCount = 0;
        int validDllCount = 0;
        int gdOrGodotAssetCount = 0;
        int luaCount = 0;
    }

    private static void scanAndValidateNonStardewTree(File dir, NonStardewPayloadScan out) throws Exception {
        File[] kids = dir != null ? dir.listFiles() : null;
        if (kids == null) return;
        for (File k : kids) {
            if (k.isDirectory()) {
                String dn = k.getName();
                if ("__MACOSX".equalsIgnoreCase(dn) || dn.startsWith(".")) continue;
                scanAndValidateNonStardewTree(k, out);
                continue;
            }
            if (!k.isFile()) continue;
            String lower = k.getName().toLowerCase(Locale.US);
            long len = k.length();
            if (lower.endsWith(".pck")) {
                if (len < 108L) {
                    throw new java.io.IOException("模组资源包 .pck 损坏或未完整下载");
                }
                byte[] magic = new byte[4];
                try (java.io.FileInputStream fis = new java.io.FileInputStream(k)) {
                    if (fis.read(magic) != 4
                            || magic[0] != 'G' || magic[1] != 'D' || magic[2] != 'P' || magic[3] != 'C') {
                        throw new java.io.IOException("模组资源包 .pck 文件头校验失败");
                    }
                }
                out.validPckCount++;
            } else if (lower.endsWith(".dll")) {
                if (len < 2L) {
                    throw new java.io.IOException("模组程序集 .dll 为空或损坏");
                }
                out.validDllCount++;
            } else if (len > 0L && (lower.endsWith(".gd") || lower.endsWith(".gdc")
                    || lower.endsWith(".tres") || lower.endsWith(".tscn"))) {
                out.gdOrGodotAssetCount++;
            } else if (len > 0L && lower.endsWith(".lua")) {
                out.luaCount++;
            }
        }
    }

    private List<String> importModUnitsBatchInternal(int appId, List<ModArchiveSpec> specs) throws Exception {
        synchronized (modsTxLock) {
        File modsRoot = new File(gameRoot(appId), "mods");
        modsRoot.mkdirs();
        if (activeModImportDepth == 0 && recoverInterruptedModSwaps(modsRoot) == ModSwapRecoveryStatus.WAITING_RECOVERY) {
            throw new java.io.IOException(MOD_RECOVERY_PENDING_MESSAGE);
        }

        activeModImportDepth++;
        try {
        String batchId = java.util.UUID.randomUUID().toString().replace("-", "");

        final class StagedModUnit {
            final String modId;
            final String displayName;
            final File stagingDir;
            final File targetDir;
            final File rollbackDir;
            final boolean hadExisting;
            final boolean prevHadPrefKey;
            final boolean prevUserOn;
            final boolean initialUserOnForNew;
            boolean movedLiveToRollback = false;
            boolean movedStagingToLive = false;
            StagedModUnit(String modId, String displayName, File stagingDir, File targetDir, File rollbackDir,
                          boolean hadExisting, boolean prevHadPrefKey, boolean prevUserOn, boolean initialUserOnForNew) {
                this.modId = modId;
                this.displayName = displayName;
                this.stagingDir = stagingDir;
                this.targetDir = targetDir;
                this.rollbackDir = rollbackDir;
                this.hadExisting = hadExisting;
                this.prevHadPrefKey = prevHadPrefKey;
                this.prevUserOn = prevUserOn;
                this.initialUserOnForNew = initialUserOnForNew;
            }
        }

        final class SupersededModUnit {
            final String oldModId;
            final File targetDir;
            final File rollbackDir;
            final boolean prevHadPrefKey;
            final boolean prevUserOn;
            boolean movedLiveToRollback = false;
            SupersededModUnit(String oldModId, File targetDir, File rollbackDir, boolean prevHadPrefKey, boolean prevUserOn) {
                this.oldModId = oldModId;
                this.targetDir = targetDir;
                this.rollbackDir = rollbackDir;
                this.prevHadPrefKey = prevHadPrefKey;
                this.prevUserOn = prevUserOn;
            }
        }

        Map<String, List<File>> existingByWorkshopId = new HashMap<>();
        File[] existingModChildren = modsRoot.listFiles();
        if (existingModChildren != null) {
            for (File dir : existingModChildren) {
                if (!dir.isDirectory() || dir.getName().startsWith(".") || "BepInEx".equalsIgnoreCase(dir.getName())) {
                    continue;
                }
                File meta = new File(dir, "steamux-mod.json");
                if (!meta.isFile()) continue;
                try {
                    JSONObject obj = new JSONObject(readFileString(meta));
                    String wsId = obj.optString("workshopFileId", "").trim();
                    if (!wsId.isEmpty()) {
                        List<File> list = existingByWorkshopId.get(wsId);
                        if (list == null) {
                            list = new ArrayList<>();
                            existingByWorkshopId.put(wsId, list);
                        }
                        list.add(dir);
                    }
                } catch (Exception ignored) {}
            }
        }

        List<File> rawUnpackDirs = new ArrayList<>();
        List<StagedModUnit> stagedUnits = new ArrayList<>();
        List<SupersededModUnit> supersededUnits = new ArrayList<>();
        List<String> perSpecDisplayLabels = new ArrayList<>(specs.size());
        Set<String> seenBatchIdsLower = new HashSet<>();
        Set<String> seenSupersededIdsLower = new HashSet<>();
        Set<String> seenWorkshopIdsInBatch = new HashSet<>();

        try {
            for (int specIdx = 0; specIdx < specs.size(); specIdx++) {
                ModArchiveSpec spec = specs.get(specIdx);
                Uri uri = spec.uri;
                String sourceOverride = spec.sourceOverride;
                int nexusModId = spec.nexusModId;
                String workshopFileId = spec.workshopFileId;
                if (!workshopFileId.isEmpty() && !seenWorkshopIdsInBatch.add(workshopFileId)) {
                    throw new java.io.IOException("同一批安装的创意工坊编号重复：" + workshopFileId);
                }
                String fallbackDisplayName = spec.fallbackDisplayName;
                String defaultSource = (sourceOverride != null && !sourceOverride.isEmpty()) ? sourceOverride : "本地导入";

                String fallbackId = "mod_" + ((System.currentTimeMillis() + specIdx) % 100000);
                String rawLast = uri.getLastPathSegment();
                if (rawLast != null) {
                    String base = new File(rawLast).getName().replaceAll("\\.[zZ][iI][pP]$", "");
                    base = base.replaceAll("[^A-Za-z0-9._\\-\\u4e00-\\u9fa5]", "_");
                    if (!base.isEmpty()) fallbackId = base;
                }

                File rawUnpackDir = new File(modsRoot, MOD_STAGING_PREFIX + "unpack_" + specIdx + "_" + System.nanoTime() + MOD_STAGING_SUFFIX);
                deleteRecursive(rawUnpackDir);
                rawUnpackDir.mkdirs();
                rawUnpackDirs.add(rawUnpackDir);

                int extracted = extractZipUriSafely(uri, rawUnpackDir);
                if (extracted == 0) {
                    throw new java.io.IOException("ZIP 压缩包为空");
                }

                flattenSingleWrapperFolderIfPresent(rawUnpackDir);
                int unitsBeforeSpec = stagedUnits.size();
                List<File> priorWsDirs = !workshopFileId.isEmpty()
                        ? existingByWorkshopId.get(workshopFileId)
                        : null;

                if (appId == APP_STARDEW) {
                    List<File> manifestRoots = new ArrayList<>();
                    collectTopLevelManifestDirs(rawUnpackDir, manifestRoots);
                    if (manifestRoots.isEmpty()) {
                        throw new java.io.IOException("模组包不完整，已保留旧版（未找到 manifest.json）");
                    }
                    Set<String> seenIds = new HashSet<>();
                    for (File modSrcDir : manifestRoots) {
                        File smapiManifest = new File(modSrcDir, "manifest.json");
                        String rawManifestText = readFileString(smapiManifest);
                        JSONObject sm;
                        try {
                            sm = parseLenientJsonObject(rawManifestText);
                        } catch (Exception badJson) {
                            throw new java.io.IOException("模组包不完整，已保留旧版（manifest.json 损坏）");
                        }
                        String uid = sm.optString("UniqueID", "").trim();
                        if (uid.isEmpty()) {
                            throw new java.io.IOException("模组包不完整，已保留旧版（缺少 UniqueID）");
                        }
                        String unitId = sanitizeFolderId(uid);
                        if (!seenIds.add(unitId.toLowerCase(Locale.US)) || !seenBatchIdsLower.add(unitId.toLowerCase(Locale.US))) {
                            throw new java.io.IOException("模组压缩包内存在重复的 UniqueID：" + uid);
                        }

                        String entryDll = sm.optString("EntryDll", "").trim().replace('\\', '/');
                        boolean hasValidContentPackFor = hasValidSmapiContentPackFor(rawManifestText);
                        if (!entryDll.isEmpty()) {
                            if (entryDll.contains("..") || entryDll.contains(":")) {
                                throw new java.io.IOException("模组入口文件路径不合法");
                            }
                            File dllFile = findCaseInsensitiveRelativeFile(modSrcDir, entryDll);
                            if (dllFile == null || !dllFile.isFile() || dllFile.length() <= 0) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（缺少 " + entryDll + "）");
                            }
                        } else {
                            if (!hasValidContentPackFor) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（缺少入口或内容包声明）");
                            }
                            if (countSubstantiveModPayloadFiles(modSrcDir) <= 0) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（缺少模组内容文件）");
                            }
                            File contentJson = findCaseInsensitiveRelativeFile(modSrcDir, "content.json");
                            if (contentJson != null) {
                                if (!contentJson.isFile() || contentJson.length() <= 0) {
                                    throw new java.io.IOException("模组包不完整，已保留旧版（content.json 为空）");
                                }
                                try {
                                    parseLenientJsonObject(readFileString(contentJson));
                                } catch (Exception badContentJson) {
                                    throw new java.io.IOException("模组包不完整，已保留旧版（content.json 损坏）");
                                }
                            }
                        }

                        String nm = sm.optString("Name", "").trim();
                        String vr = sm.optString("Version", "").trim();
                        String minApi = sm.optString("MinimumApiVersion", "").trim().replaceFirst("^[vV]", "");
                        String unitName = !nm.isEmpty() ? nm : unitId;
                        String unitVer = !vr.isEmpty() ? vr : "1.0.0";
                        List<String> reqDeps = new ArrayList<>();
                        String[] minApiHolder = new String[]{minApi};
                        extractSmapiRequiredDepsAndApiFromRaw(rawManifestText, reqDeps, minApiHolder);
                        minApi = minApiHolder[0];
                        for (String extDep : spec.extraRequiredDeps) {
                            if (extDep != null && !extDep.trim().isEmpty() && !reqDeps.contains(extDep.trim())) {
                                reqDeps.add(extDep.trim());
                            }
                        }

                        File unitStage = new File(modsRoot, MOD_STAGING_PREFIX + unitId + MOD_STAGING_SUFFIX);
                        File rollbackDir = new File(modsRoot, MOD_ROLLBACK_PREFIX + unitId + MOD_ROLLBACK_SUFFIX);
                        deleteRecursive(unitStage);
                        if (rollbackDir.exists()) {
                            throw new java.io.IOException(MOD_RECOVERY_PENDING_MESSAGE);
                        }
                        copyDirectory(modSrcDir, unitStage);

                        File targetDir = new File(modsRoot, unitId);
                        boolean hadExisting = targetDir.isDirectory();
                        boolean initialUserOn = true;
                        if (hadExisting) {
                            preserveExistingModUserData(targetDir, unitStage);
                            initialUserOn = resolveModUserSelected(appId, unitId, null);
                        } else if (priorWsDirs != null && priorWsDirs.size() == 1 && manifestRoots.size() == 1) {
                            File oldWsDir = priorWsDirs.get(0);
                            if (oldWsDir.isDirectory()) {
                                preserveExistingModUserData(oldWsDir, unitStage);
                                initialUserOn = resolveModUserSelected(appId, oldWsDir.getName(), null);
                            }
                        }

                        StringBuilder depCsv = new StringBuilder();
                        for (int i = 0; i < reqDeps.size(); i++) {
                            if (i > 0) depCsv.append(',');
                            depCsv.append(reqDeps.get(i));
                        }
                        JSONObject meta = new JSONObject();
                        meta.put("id", unitId);
                        meta.put("uniqueId", uid);
                        meta.put("name", unitName);
                        meta.put("version", unitVer);
                        meta.put("source", defaultSource);
                        meta.put("requiredFramework", "SMAPI 4.5.2");
                        meta.put("requiredDepsCsv", depCsv.toString());
                        meta.put("batchId", batchId);
                        meta.put("defaultUserOn", initialUserOn);
                        if (minApi != null && !minApi.isEmpty()) {
                            meta.put("minimumApiVersion", minApi);
                        }
                        if (nexusModId > 0) {
                            meta.put("nexusModId", String.valueOf(nexusModId));
                        }
                        if (!workshopFileId.isEmpty()) {
                            meta.put("workshopFileId", workshopFileId);
                        }
                        writeFileStringAtomically(new File(unitStage, "steamux-mod.json"), meta.toString(2));

                        String prefKey = "mod_on_" + appId + "_" + unitId;
                        boolean prevHadKey = prefs.contains(prefKey);
                        boolean prevUserOn = prefs.getBoolean(prefKey, true);
                        stagedUnits.add(new StagedModUnit(unitId, unitName, unitStage, targetDir, rollbackDir, hadExisting, prevHadKey, prevUserOn, initialUserOn));
                    }
                } else {
                    NonStardewPayloadScan payloadScan = new NonStardewPayloadScan();
                    scanAndValidateNonStardewTree(rawUnpackDir, payloadScan);

                    String modId = !workshopFileId.isEmpty()
                            ? sanitizeFolderId("ws_" + workshopFileId)
                            : fallbackId;
                    String rawUniqueId = modId;
                    String displayName = (fallbackDisplayName != null && !fallbackDisplayName.trim().isEmpty())
                            ? fallbackDisplayName.trim()
                            : fallbackId;
                    String version = "1.0.0";
                    String source = defaultSource;
                    String requiredFramework = "";

                    if (appId == APP_CARD_SURVIVAL) {
                        File csffInfo = findFirstFileNamed(rawUnpackDir, "ModInfo.json");
                        if (csffInfo == null) csffInfo = findFirstFileNamed(rawUnpackDir, "manifest.json");
                        if (csffInfo != null) {
                            if (csffInfo.length() <= 0L) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（清单文件为空）");
                            }
                            JSONObject ci;
                            try {
                                ci = parseLenientJsonObject(readFileString(csffInfo));
                            } catch (Exception badCi) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（清单文件损坏）");
                            }
                            validateDeclaredModFiles(csffInfo.getParentFile(), rawUnpackDir, ci, payloadScan, false);
                            String idVal = ci.optString("ModId", ci.optString("id", ci.optString("UniqueID", ""))).trim();
                            String nmVal = ci.optString("Name", ci.optString("name", "")).trim();
                            String vrVal = ci.optString("Version", ci.optString("version", "")).trim();
                            if (idVal.isEmpty() && payloadScan.validDllCount <= 0) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（缺少模组标识与插件程序集）");
                            }
                            if (countSubstantiveModPayloadFiles(rawUnpackDir) <= 0) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（缺少插件或模组内容文件）");
                            }
                            if (!idVal.isEmpty()) {
                                rawUniqueId = idVal;
                                modId = sanitizeFolderId(idVal);
                            }
                            if (!nmVal.isEmpty()) displayName = nmVal;
                            if (!vrVal.isEmpty()) version = vrVal;
                        } else if (payloadScan.validDllCount <= 0) {
                            throw new java.io.IOException("模组包不完整，已保留旧版（缺少 ModInfo.json 或 .dll 插件）");
                        }
                        requiredFramework = modId.equalsIgnoreCase("CSFFModFramework") ? "核心前置" : "CSFFModFramework & BepInEx 5.4";
                    } else if (appId == APP_DST) {
                        File modInfoLua = findFirstFileNamed(rawUnpackDir, "modinfo.lua");
                        File modMainLua = findFirstFileNamed(rawUnpackDir, "modmain.lua");
                        File modWorldGenLua = findFirstFileNamed(rawUnpackDir, "modworldgenmain.lua");
                        if (modInfoLua != null) {
                            if (modInfoLua.length() <= 0L) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（modinfo.lua 为空）");
                            }
                            String lua = readFileString(modInfoLua);
                            String luaName = extractLuaStringField(lua, "name");
                            String luaVer = extractLuaStringField(lua, "version");
                            boolean hasEntryLua = (modMainLua != null && modMainLua.length() > 0L)
                                    || (modWorldGenLua != null && modWorldGenLua.length() > 0L)
                                    || countSubstantiveModPayloadFiles(rawUnpackDir) > 0;
                            if (luaName.isEmpty() || !hasEntryLua) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（modinfo.lua 损坏或缺少模组脚本）");
                            }
                            displayName = luaName;
                            if (!luaVer.isEmpty()) version = luaVer;
                            if (sourceOverride == null || sourceOverride.isEmpty()) source = "创意工坊";
                            requiredFramework = "Klei Lua 5.1";
                        } else if (modMainLua != null && modMainLua.length() > 0L) {
                            requiredFramework = "Klei Lua 5.1";
                        } else {
                            throw new java.io.IOException("模组包不完整，已保留旧版（缺少 modinfo.lua 或有效脚本）");
                        }
                    } else if (appId == APP_STS2) {
                        File stsManifest = findFirstFileNamed(rawUnpackDir, "mod_manifest.json");
                        if (stsManifest != null) {
                            if (stsManifest.length() <= 0L) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（mod_manifest.json 为空）");
                            }
                            JSONObject sm;
                            try {
                                sm = parseLenientJsonObject(readFileString(stsManifest));
                            } catch (Exception badStsManifest) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（mod_manifest.json 损坏）");
                            }
                            String idVal = sm.optString("id", sm.optString("pck_name", "")).trim();
                            if (idVal.isEmpty()) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（mod_manifest.json 缺少 id）");
                            }
                            validateDeclaredModFiles(stsManifest.getParentFile(), rawUnpackDir, sm, payloadScan, true);
                            String nmVal = sm.optString("name", "").trim();
                            String vrVal = sm.optString("version", "").trim();
                            rawUniqueId = idVal;
                            modId = sanitizeFolderId(idVal);
                            if (!nmVal.isEmpty()) displayName = nmVal;
                            if (!vrVal.isEmpty()) version = vrVal;
                            requiredFramework = "BaseLib";
                        } else if (payloadScan.validPckCount > 0 || payloadScan.validDllCount > 0) {
                            requiredFramework = "BaseLib";
                        } else {
                            throw new java.io.IOException("模组包不完整，已保留旧版（缺少 mod_manifest.json 或有效模组资源）");
                        }
                    } else if (appId == APP_BROTATO) {
                        File broManifest = findFirstFileNamed(rawUnpackDir, "manifest.json");
                        if (broManifest != null) {
                            if (broManifest.length() <= 0L) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（manifest.json 为空）");
                            }
                            try {
                                JSONObject bm = parseLenientJsonObject(readFileString(broManifest));
                                validateDeclaredModFiles(broManifest.getParentFile(), rawUnpackDir, bm, payloadScan, false);
                                String nmVal = bm.optString("name", bm.optString("Name", "")).trim();
                                String vrVal = bm.optString("version_number", bm.optString("version", "")).trim();
                                if (!nmVal.isEmpty()) displayName = nmVal;
                                if (!vrVal.isEmpty()) version = vrVal;
                            } catch (java.io.IOException ioEx) {
                                throw ioEx;
                            } catch (Exception badBroJson) {
                                throw new java.io.IOException("模组包不完整，已保留旧版（manifest.json 损坏）");
                            }
                        }
                        if (payloadScan.validPckCount <= 0 && payloadScan.gdOrGodotAssetCount <= 0) {
                            throw new java.io.IOException("模组包不完整，已保留旧版（缺少有效模组资源或脚本）");
                        }
                        requiredFramework = "ModLoader";
                    }

                    File existingCheckDir = new File(modsRoot, modId);
                    boolean existingHadPayload = existingCheckDir.isDirectory()
                            && countSubstantiveModPayloadFiles(existingCheckDir) > 0;
                    if (!existingHadPayload && priorWsDirs != null) {
                        for (File pDir : priorWsDirs) {
                            if (pDir != null && pDir.isDirectory() && countSubstantiveModPayloadFiles(pDir) > 0) {
                                existingHadPayload = true;
                                break;
                            }
                        }
                    }
                    if (existingHadPayload && countSubstantiveModPayloadFiles(rawUnpackDir) <= 0) {
                        throw new java.io.IOException("模组更新包缺少实际模组文件，已保留旧版");
                    }

                    if (!seenBatchIdsLower.add(modId.toLowerCase(Locale.US))) {
                        throw new java.io.IOException("同一批安装的模组包含冲突标识：" + modId);
                    }

                    File unitStage = new File(modsRoot, MOD_STAGING_PREFIX + modId + MOD_STAGING_SUFFIX);
                    File rollbackDir = new File(modsRoot, MOD_ROLLBACK_PREFIX + modId + MOD_ROLLBACK_SUFFIX);
                    deleteRecursive(unitStage);
                    if (rollbackDir.exists()) {
                        throw new java.io.IOException(MOD_RECOVERY_PENDING_MESSAGE);
                    }
                    copyDirectory(rawUnpackDir, unitStage);

                    File targetDir = new File(modsRoot, modId);
                    boolean hadExisting = targetDir.isDirectory();
                    boolean initialUserOn = true;
                    if (hadExisting) {
                        preserveExistingModUserData(targetDir, unitStage);
                        initialUserOn = resolveModUserSelected(appId, modId, null);
                    } else if (priorWsDirs != null && !priorWsDirs.isEmpty()) {
                        File oldWsDir = priorWsDirs.get(0);
                        if (oldWsDir.isDirectory()) {
                            preserveExistingModUserData(oldWsDir, unitStage);
                            initialUserOn = resolveModUserSelected(appId, oldWsDir.getName(), null);
                        }
                    }

                    StringBuilder depCsv = new StringBuilder();
                    for (String extDep : spec.extraRequiredDeps) {
                        if (extDep != null && !extDep.trim().isEmpty()) {
                            if (depCsv.length() > 0) depCsv.append(',');
                            depCsv.append(extDep.trim());
                        }
                    }

                    JSONObject meta = new JSONObject();
                    meta.put("id", modId);
                    meta.put("uniqueId", rawUniqueId);
                    meta.put("name", displayName);
                    meta.put("version", version);
                    meta.put("source", source);
                    meta.put("requiredFramework", requiredFramework);
                    meta.put("requiredDepsCsv", depCsv.toString());
                    meta.put("batchId", batchId);
                    meta.put("defaultUserOn", initialUserOn);
                    if (nexusModId > 0) {
                        meta.put("nexusModId", String.valueOf(nexusModId));
                    }
                    if (!workshopFileId.isEmpty()) {
                        meta.put("workshopFileId", workshopFileId);
                    }
                    writeFileStringAtomically(new File(unitStage, "steamux-mod.json"), meta.toString(2));

                    String prefKey = "mod_on_" + appId + "_" + modId;
                    boolean prevHadKey = prefs.contains(prefKey);
                    boolean prevUserOn = prefs.getBoolean(prefKey, true);
                    stagedUnits.add(new StagedModUnit(modId, displayName, unitStage, targetDir, rollbackDir, hadExisting, prevHadKey, prevUserOn, initialUserOn));
                }

                // Ensure strictly one active folder mapping per workshopFileId when a valid update renames its manifest ID!
                if (priorWsDirs != null && !priorWsDirs.isEmpty()) {
                    Set<String> newIdsForSpecLower = new HashSet<>();
                    for (int ui = unitsBeforeSpec; ui < stagedUnits.size(); ui++) {
                        newIdsForSpecLower.add(stagedUnits.get(ui).modId.toLowerCase(Locale.US));
                    }
                    List<String> specSupersededIds = new ArrayList<>();
                    for (File oldDir : priorWsDirs) {
                        String oldId = oldDir.getName();
                        String oldKeyLower = oldId.toLowerCase(Locale.US);
                        if (!newIdsForSpecLower.contains(oldKeyLower) && seenSupersededIdsLower.add(oldKeyLower)) {
                            File oldRb = new File(modsRoot, MOD_ROLLBACK_PREFIX + oldId + MOD_ROLLBACK_SUFFIX);
                            if (oldRb.exists()) {
                                throw new java.io.IOException(MOD_RECOVERY_PENDING_MESSAGE);
                            }
                            String oldPrefKey = "mod_on_" + appId + "_" + oldId;
                            supersededUnits.add(new SupersededModUnit(
                                    oldId,
                                    oldDir,
                                    oldRb,
                                    prefs.contains(oldPrefKey),
                                    prefs.getBoolean(oldPrefKey, true)));
                            specSupersededIds.add(oldId);
                        }
                    }
                    if (!specSupersededIds.isEmpty() && stagedUnits.size() > unitsBeforeSpec) {
                        StringBuilder supSb = new StringBuilder();
                        for (int si = 0; si < specSupersededIds.size(); si++) {
                            if (si > 0) supSb.append(',');
                            supSb.append(specSupersededIds.get(si));
                        }
                        File primaryMeta = new File(stagedUnits.get(unitsBeforeSpec).stagingDir, "steamux-mod.json");
                        JSONObject metaObj = new JSONObject(readFileString(primaryMeta));
                        metaObj.put("supersedesCsv", supSb.toString());
                        writeFileStringAtomically(primaryMeta, metaObj.toString(2));
                    }
                }

                int addedForSpec = stagedUnits.size() - unitsBeforeSpec;
                String specLabel = addedForSpec == 1
                        ? stagedUnits.get(unitsBeforeSpec).displayName
                        : (stagedUnits.get(unitsBeforeSpec).displayName + " 等 " + addedForSpec + " 项");
                perSpecDisplayLabels.add(specLabel);
            }

            // Guard against another item in the same batch colliding with a superseded folder name
            for (SupersededModUnit sup : supersededUnits) {
                if (seenBatchIdsLower.contains(sup.oldModId.toLowerCase(Locale.US))) {
                    throw new java.io.IOException("同一批安装的模组包含冲突标识：" + sup.oldModId);
                }
            }

            if (stagedUnits.size() > 1) {
                StringBuilder peersSb = new StringBuilder();
                for (int i = 0; i < stagedUnits.size(); i++) {
                    if (i > 0) peersSb.append(',');
                    peersSb.append(stagedUnits.get(i).modId);
                }
                String peersCsv = peersSb.toString();
                for (StagedModUnit u : stagedUnits) {
                    File mfMeta = new File(u.stagingDir, "steamux-mod.json");
                    JSONObject metaObj = new JSONObject(readFileString(mfMeta));
                    metaObj.put("batchPeersCsv", peersCsv);
                    writeFileStringAtomically(mfMeta, metaObj.toString(2));
                }
            }
        } catch (Exception err) {
            for (File d : rawUnpackDirs) {
                deleteRecursive(d);
            }
            for (StagedModUnit u : stagedUnits) {
                deleteRecursive(u.stagingDir);
            }
            throw err;
        } finally {
            for (File d : rawUnpackDirs) {
                deleteRecursive(d);
            }
        }

        // Atomic batch commit: record explicit in-flight pending tx (including pre-tx toggle states), swap all units, then clear pending tx BEFORE deleting .rollback!
        File pendingTxFile = new File(modsRoot, ".steamux-pending-tx.txt");
        try {
            StringBuilder createdCsv = new StringBuilder();
            StringBuilder upgradedCsv = new StringBuilder();
            StringBuilder prefsSnapCsv = new StringBuilder();
            for (StagedModUnit u : stagedUnits) {
                if (u.hadExisting) {
                    if (upgradedCsv.length() > 0) upgradedCsv.append(',');
                    upgradedCsv.append(u.modId);
                } else {
                    if (createdCsv.length() > 0) createdCsv.append(',');
                    createdCsv.append(u.modId);
                }
                if (prefsSnapCsv.length() > 0) prefsSnapCsv.append(',');
                prefsSnapCsv.append(URLEncoder.encode(u.modId, "UTF-8"))
                        .append(':')
                        .append(u.prevHadPrefKey ? (u.prevUserOn ? '1' : '0') : '-');
            }
            for (SupersededModUnit sup : supersededUnits) {
                if (upgradedCsv.length() > 0) upgradedCsv.append(',');
                upgradedCsv.append(sup.oldModId);
                if (prefsSnapCsv.length() > 0) prefsSnapCsv.append(',');
                prefsSnapCsv.append(URLEncoder.encode(sup.oldModId, "UTF-8"))
                        .append(':')
                        .append(sup.prevHadPrefKey ? (sup.prevUserOn ? '1' : '0') : '-');
            }
            writeFileStringAtomically(pendingTxFile,
                    "STATE=PENDING\nAPP=" + appId + "\nBATCH=" + batchId
                            + "\nCREATED=" + createdCsv
                            + "\nUPGRADED=" + upgradedCsv
                            + "\nPREFS=" + prefsSnapCsv + "\n");

            for (SupersededModUnit sup : supersededUnits) {
                if (sup.targetDir.exists()) {
                    moveDirectoryWithStagingFallback(modsRoot, sup.targetDir, sup.rollbackDir);
                    sup.movedLiveToRollback = true;
                }
            }

            for (StagedModUnit u : stagedUnits) {
                if (u.hadExisting && u.targetDir.exists()) {
                    moveDirectoryWithStagingFallback(modsRoot, u.targetDir, u.rollbackDir);
                    u.movedLiveToRollback = true;
                }
                u.movedStagingToLive = true;
                moveDirectoryWithStagingFallback(modsRoot, u.stagingDir, u.targetDir);
                if (!isCompleteModDirectory(u.targetDir)) {
                    throw new java.io.IOException("模组目录落盘校验未通过");
                }
            }

            if (appId == APP_CARD_SURVIVAL) {
                syncCsffBepInExPlugins();
            } else if (appId == APP_DST) {
                stageDstModOverridesLua();
            }

            // Single atomic commit point: clear explicit pending-tx marker BEFORE mutating prefs or deleting .rollback!
            if (pendingTxFile.exists() && !pendingTxFile.delete()) {
                throw new java.io.IOException("无法完成模组事务提交标记清理");
            }
        } catch (Exception swapErr) {
            for (StagedModUnit u : stagedUnits) {
                deleteRecursive(u.stagingDir);
                String prefKey = "mod_on_" + appId + "_" + u.modId;
                if (!u.hadExisting) {
                    if (u.movedStagingToLive) {
                        deleteRecursive(u.targetDir);
                    }
                    if (!u.prevHadPrefKey) {
                        prefs.edit().remove(prefKey).apply();
                    } else {
                        prefs.edit().putBoolean(prefKey, u.prevUserOn).apply();
                    }
                } else if (u.movedLiveToRollback && u.rollbackDir.exists()) {
                    if (u.movedStagingToLive) {
                        deleteRecursive(u.targetDir);
                    }
                    restoreRollbackDirectory(u.rollbackDir, u.targetDir);
                    if (!u.prevHadPrefKey) {
                        prefs.edit().remove(prefKey).apply();
                    } else {
                        prefs.edit().putBoolean(prefKey, u.prevUserOn).apply();
                    }
                }
            }
            for (SupersededModUnit sup : supersededUnits) {
                if (sup.movedLiveToRollback && sup.rollbackDir.exists()) {
                    restoreRollbackDirectory(sup.rollbackDir, sup.targetDir);
                }
                String oldPrefKey = "mod_on_" + appId + "_" + sup.oldModId;
                if (!sup.prevHadPrefKey) {
                    prefs.edit().remove(oldPrefKey).apply();
                } else {
                    prefs.edit().putBoolean(oldPrefKey, sup.prevUserOn).apply();
                }
            }
            deleteRecursive(pendingTxFile);
            if (appId == APP_CARD_SURVIVAL) {
                try { syncCsffBepInExPlugins(); } catch (Exception ignored) {}
            } else if (appId == APP_DST) {
                try { stageDstModOverridesLua(); } catch (Exception ignored) {}
            }
            throw swapErr;
        }

        for (StagedModUnit u : stagedUnits) {
            if (!u.hadExisting) {
                prefs.edit().putBoolean("mod_on_" + appId + "_" + u.modId, u.initialUserOnForNew).apply();
            }
            deleteRecursive(u.rollbackDir);
        }
        for (SupersededModUnit sup : supersededUnits) {
            prefs.edit().remove("mod_on_" + appId + "_" + sup.oldModId).apply();
            deleteRecursive(sup.rollbackDir);
        }

        return perSpecDisplayLabels;
        } finally {
            activeModImportDepth--;
        }
        }
    }

    private static void moveDirectoryWithStagingFallback(File modsRoot, File src, File dst) throws Exception {
        deleteRecursive(dst);
        if (src.renameTo(dst)) {
            return;
        }
        File tmpCopy = new File(modsRoot, MOD_STAGING_PREFIX + "copy_" + System.nanoTime() + MOD_STAGING_SUFFIX);
        deleteRecursive(tmpCopy);
        try {
            copyDirectory(src, tmpCopy);
            if (!tmpCopy.renameTo(dst)) {
                copyDirectory(tmpCopy, dst);
                deleteRecursive(tmpCopy);
            }
            deleteRecursive(src);
        } catch (Exception e) {
            deleteRecursive(tmpCopy);
            deleteRecursive(dst);
            throw e;
        }
    }

    private static void writeFileStringAtomically(File dst, String content) throws Exception {
        if (dst.getParentFile() != null) dst.getParentFile().mkdirs();
        File partial = new File(dst.getParentFile(), dst.getName() + ".partial");
        try {
            writeFileString(partial, content);
            try {
                java.nio.file.Files.move(
                        partial.toPath(),
                        dst.toPath(),
                        java.nio.file.StandardCopyOption.REPLACE_EXISTING,
                        java.nio.file.StandardCopyOption.ATOMIC_MOVE);
            } catch (Exception moveEx) {
                java.nio.file.Files.move(
                        partial.toPath(),
                        dst.toPath(),
                        java.nio.file.StandardCopyOption.REPLACE_EXISTING);
            }
        } catch (Exception e) {
            deleteRecursive(partial);
            throw e;
        }
    }

    private static String[] tryReadExplicitPendingModTx(File pendingTxFile) {
        if (pendingTxFile == null || !pendingTxFile.isFile()) return null;
        try {
            String raw = readFileString(pendingTxFile);
            boolean isPending = false;
            String batchId = "";
            String created = "";
            String upgraded = "";
            String appStr = "";
            String prefsSnap = "";
            for (String rawLine : raw.split("\\r?\\n")) {
                String line = rawLine.trim();
                if ("STATE=PENDING".equals(line)) {
                    isPending = true;
                } else if (line.startsWith("APP=")) {
                    appStr = line.substring("APP=".length()).trim();
                } else if (line.startsWith("BATCH=")) {
                    batchId = line.substring("BATCH=".length()).trim();
                } else if (line.startsWith("CREATED=")) {
                    created = line.substring("CREATED=".length()).trim();
                } else if (line.startsWith("UPGRADED=")) {
                    upgraded = line.substring("UPGRADED=".length()).trim();
                } else if (line.startsWith("PREFS=")) {
                    prefsSnap = line.substring("PREFS=".length()).trim();
                }
            }
            return (isPending && !batchId.isEmpty()) ? new String[]{batchId, created, upgraded, appStr, prefsSnap} : null;
        } catch (Exception e) {
            return null;
        }
    }

    private static int resolveAppIdFromModsDir(File modsDir, String fallbackAppStr) {
        if (fallbackAppStr != null && !fallbackAppStr.isEmpty()) {
            try { return Integer.parseInt(fallbackAppStr.trim()); } catch (NumberFormatException ignored) {}
        }
        if (modsDir != null && modsDir.getParentFile() != null) {
            try { return Integer.parseInt(modsDir.getParentFile().getName().trim()); } catch (NumberFormatException ignored) {}
        }
        return 0;
    }

    private void restorePendingTxPrefsSnapshot(int appId, String prefsSnap) {
        if (appId <= 0 || prefsSnap == null || prefsSnap.isEmpty()) return;
        SharedPreferences.Editor ed = prefs.edit();
        for (String entry : prefsSnap.split(",")) {
            String item = entry.trim();
            int colon = item.lastIndexOf(':');
            if (colon <= 0 || colon >= item.length() - 1) continue;
            try {
                String modId = URLDecoder.decode(item.substring(0, colon), "UTF-8");
                String flag = item.substring(colon + 1);
                String prefKey = "mod_on_" + appId + "_" + modId;
                if ("1".equals(flag)) {
                    ed.putBoolean(prefKey, true);
                } else if ("0".equals(flag)) {
                    ed.putBoolean(prefKey, false);
                } else if ("-".equals(flag)) {
                    ed.remove(prefKey);
                }
            } catch (Exception ignored) {}
        }
        ed.apply();
    }

    private static File findCommittedSupersedingLiveMod(File modsDir, String oldId) {
        if (modsDir == null || oldId == null || oldId.isEmpty()) return null;
        File[] list = modsDir.listFiles();
        if (list == null) return null;
        for (File cand : list) {
            if (!cand.isDirectory() || cand.getName().startsWith(".") || !isCompleteModDirectory(cand)) {
                continue;
            }
            File meta = new File(cand, "steamux-mod.json");
            try {
                JSONObject obj = new JSONObject(readFileString(meta));
                String supCsv = obj.optString("supersedesCsv", "").trim();
                if (supCsv.isEmpty()) continue;
                boolean matchesOld = false;
                for (String rawSup : supCsv.split(",")) {
                    if (oldId.equalsIgnoreCase(rawSup.trim())) {
                        matchesOld = true;
                        break;
                    }
                }
                if (!matchesOld) continue;
                String bid = obj.optString("batchId", "").trim();
                String peers = obj.optString("batchPeersCsv", "").trim();
                if (!bid.isEmpty() && allPeersCompleteWithBatch(modsDir, bid, peers)) {
                    return cand;
                }
            } catch (Exception ignored) {}
        }
        return null;
    }

    private ModSwapRecoveryStatus recoverInterruptedModSwaps(File modsDir) {
        synchronized (modsTxLock) {
        if (activeModImportDepth > 0) return ModSwapRecoveryStatus.READY;
        File[] children = modsDir != null ? modsDir.listFiles() : null;
        if (children == null) return ModSwapRecoveryStatus.READY;

        // Probe pending transaction marker readability FIRST before cleaning or mutating anything!
        File pendingTxFile = new File(modsDir, ".steamux-pending-tx.txt");
        if (pendingTxFile.isFile()) {
            try {
                readFileString(pendingTxFile);
            } catch (Exception unreadableEx) {
                // Transaction marker file exists on disk but is temporarily unreadable/locked:
                // keep marker and rollback folders untouched and signal WAITING_RECOVERY!
                return ModSwapRecoveryStatus.WAITING_RECOVERY;
            }
        }

        // 1. Clean abandoned staging directories & partial temp files (never delete legitimate mod folders ending in .partial!)
        for (File f : children) {
            String nm = f.getName();
            if ((nm.startsWith(MOD_STAGING_PREFIX) && nm.endsWith(MOD_STAGING_SUFFIX))
                    || (f.isFile() && nm.endsWith(".partial"))
                    || ".steamux-committed-batches.txt".equals(nm)) {
                deleteRecursive(f);
            }
        }

        // 2. Roll back ONLY an explicit, verified in-flight pending transaction (.steamux-pending-tx.txt).
        // Never infer "uncommitted" from missing/evicted/unreadable ledgers!
        String[] pendingTx = tryReadExplicitPendingModTx(pendingTxFile);
        if (pendingTx != null) {
            boolean txResolved = true;
            String txBatchId = pendingTx[0];
            int txAppId = resolveAppIdFromModsDir(modsDir, pendingTx[3]);
            if (!pendingTx[2].isEmpty()) {
                for (String rawId : pendingTx[2].split(",")) {
                    String safeId = new File(rawId.trim()).getName();
                    if (safeId.isEmpty()) continue;
                    File rb = new File(modsDir, MOD_ROLLBACK_PREFIX + safeId + MOD_ROLLBACK_SUFFIX);
                    File live = new File(modsDir, safeId);
                    if (isCompleteModDirectory(rb)) {
                        restoreRollbackDirectory(rb, live);
                        if (rb.exists() || !isCompleteModDirectory(live)) {
                            txResolved = false;
                        }
                    } else if (isCompleteModDirectory(live) && rb.exists()) {
                        deleteRecursive(rb);
                        if (rb.exists()) {
                            txResolved = false;
                        }
                    }
                }
            }
            if (!pendingTx[1].isEmpty()) {
                for (String rawId : pendingTx[1].split(",")) {
                    String safeId = new File(rawId.trim()).getName();
                    if (safeId.isEmpty() || safeId.startsWith(".")) continue;
                    File live = new File(modsDir, safeId);
                    if (!live.exists()) continue;
                    String[] liveInfo = readModBatchInfo(live);
                    if (txBatchId.equals(liveInfo[0]) || !isCompleteModDirectory(live)) {
                        deleteRecursive(live);
                        if (live.exists()) {
                            txResolved = false;
                        }
                    }
                }
            }
            restorePendingTxPrefsSnapshot(txAppId, pendingTx[4]);
            if (!txResolved) {
                return ModSwapRecoveryStatus.WAITING_RECOVERY;
            }
            deleteRecursive(pendingTxFile);
            if (pendingTxFile.exists()) {
                return ModSwapRecoveryStatus.WAITING_RECOVERY;
            }
        } else if (pendingTxFile.isFile()) {
            deleteRecursive(pendingTxFile);
            if (pendingTxFile.exists()) {
                return ModSwapRecoveryStatus.WAITING_RECOVERY;
            }
        }

        // 3. Resolve remaining .steamux-rb-<id>.rollback and legacy <id>.rollback backups with completeness, peer-coherence & rename-supersede checks
        int inferredAppId = resolveAppIdFromModsDir(modsDir, null);
        File[] secondPass = modsDir.listFiles();
        if (secondPass == null) return ModSwapRecoveryStatus.READY;
        for (File f : secondPass) {
            if (!f.exists()) continue;
            String nm = f.getName();
            if (nm.startsWith(MOD_ROLLBACK_PREFIX) && nm.endsWith(MOD_ROLLBACK_SUFFIX)) {
                String liveName = nm.substring(MOD_ROLLBACK_PREFIX.length(), nm.length() - MOD_ROLLBACK_SUFFIX.length());
                File live = new File(modsDir, liveName);
                boolean rbComplete = isCompleteModDirectory(f);
                boolean liveComplete = isCompleteModDirectory(live);

                if (liveComplete) {
                    String[] liveBatch = readModBatchInfo(live);
                    if (!rbComplete) {
                        // Incomplete .rollback coexisting with intact live mod -> discard incomplete backup and preserve live!
                        deleteRecursive(f);
                    } else if (liveBatch[0] != null && allPeersCompleteWithBatch(modsDir, liveBatch[0], liveBatch[1])) {
                        // No pending tx exists and all batch peers completed at liveBatch[0] -> leftover post-commit .rollback, roll forward!
                        deleteRecursive(f);
                    } else {
                        restoreRollbackDirectory(f, live);
                    }
                } else {
                    File supersedingLive = findCommittedSupersedingLiveMod(modsDir, liveName);
                    if (supersedingLive != null) {
                        // Post-commit crash during Workshop manifest ID rename (Old -> New): New and all its peers committed!
                        // Carry over Old's toggle if New's wasn't flushed yet, remove Old's stale toggle, and discard Old's .rollback!
                        if (inferredAppId > 0) {
                            String oldPrefKey = "mod_on_" + inferredAppId + "_" + liveName;
                            String newPrefKey = "mod_on_" + inferredAppId + "_" + supersedingLive.getName();
                            SharedPreferences.Editor ed = prefs.edit();
                            if (!prefs.contains(newPrefKey) && prefs.contains(oldPrefKey)) {
                                ed.putBoolean(newPrefKey, prefs.getBoolean(oldPrefKey, true));
                            }
                            ed.remove(oldPrefKey).apply();
                        }
                        deleteRecursive(f);
                    } else {
                        restoreRollbackDirectory(f, live);
                    }
                }
            } else if (!nm.startsWith(".") && nm.endsWith(".rollback") && f.isDirectory()) {
                String liveName = nm.substring(0, nm.length() - ".rollback".length());
                if (!liveName.isEmpty()) {
                    String rbUid = readManifestUniqueIdOrNull(f);
                    if (rbUid != null && rbUid.equalsIgnoreCase(nm)) {
                        continue;
                    }
                    File live = new File(modsDir, liveName);
                    boolean rbComplete = isCompleteModDirectory(f);
                    boolean liveComplete = isCompleteModDirectory(live);
                    if (!liveComplete && rbComplete) {
                        restoreRollbackDirectory(f, live);
                    } else if (liveComplete && !rbComplete) {
                        deleteRecursive(f);
                    }
                }
            }
        }

        // Wait for recovery if any internal .steamux-rb-*.rollback folder remains unresolved
        File[] finalPass = modsDir.listFiles();
        if (finalPass != null) {
            for (File rem : finalPass) {
                String rn = rem.getName();
                if (rn.startsWith(MOD_ROLLBACK_PREFIX) && rn.endsWith(MOD_ROLLBACK_SUFFIX)) {
                    return ModSwapRecoveryStatus.WAITING_RECOVERY;
                }
            }
        }
        return ModSwapRecoveryStatus.READY;
        }
    }

    private static boolean allPeersCompleteWithBatch(File modsDir, String batchId, String peersCsv) {
        if (peersCsv == null || peersCsv.trim().isEmpty()) return true;
        for (String rawPeer : peersCsv.split(",")) {
            String peerId = rawPeer.trim();
            if (peerId.isEmpty()) continue;
            File peerDir = new File(modsDir, peerId);
            if (!isCompleteModDirectory(peerDir)) return false;
            String[] peerBatch = readModBatchInfo(peerDir);
            if (!batchId.equals(peerBatch[0])) return false;
        }
        return true;
    }

    private static String[] readModBatchInfo(File modDir) {
        File meta = new File(modDir, "steamux-mod.json");
        if (!meta.isFile()) return new String[]{null, null};
        try {
            JSONObject obj = new JSONObject(readFileString(meta));
            String bid = obj.optString("batchId", "").trim();
            String peers = obj.optString("batchPeersCsv", "").trim();
            return new String[]{bid.isEmpty() ? null : bid, peers.isEmpty() ? null : peers};
        } catch (Exception e) {
            return new String[]{null, null};
        }
    }

    private static void validateDeclaredModFiles(
            File manifestDir,
            File rootDir,
            JSONObject manifest,
            NonStardewPayloadScan scan,
            boolean isSts2
    ) throws java.io.IOException {
        File primaryBase = manifestDir != null ? manifestDir : rootDir;
        String idVal = manifest.optString("id", manifest.optString("ModId", manifest.optString("pck_name", ""))).trim();
        String pckStem = manifest.optString("pck_name", "").trim();

        for (String dllKey : new String[]{"dll", "entry_dll", "EntryDll", "PluginDll", "assembly", "dll_path"}) {
            if (!manifest.has(dllKey)) continue;
            String rel = manifest.optString(dllKey, "").trim().replace('\\', '/');
            if (rel.isEmpty() || "null".equalsIgnoreCase(rel)) continue;
            if (rel.startsWith("/") || rel.contains("..") || rel.contains(":")) {
                throw new java.io.IOException("模组声明文件路径不合法：" + rel);
            }
            File f = findCaseInsensitiveRelativeFile(primaryBase, rel);
            if ((f == null || !f.isFile()) && rootDir != null && !rootDir.equals(primaryBase)) {
                f = findCaseInsensitiveRelativeFile(rootDir, rel);
            }
            if (f == null || !f.isFile() || f.length() <= 0L) {
                throw new java.io.IOException("模组包不完整，已保留旧版（缺少声明文件 " + rel + "）");
            }
        }

        for (String pckKey : new String[]{"pck", "pck_path"}) {
            if (!manifest.has(pckKey)) continue;
            String rel = manifest.optString(pckKey, "").trim().replace('\\', '/');
            if (rel.isEmpty() || "null".equalsIgnoreCase(rel)) continue;
            if (rel.startsWith("/") || rel.contains("..") || rel.contains(":")) {
                throw new java.io.IOException("模组声明资源包路径不合法：" + rel);
            }
            File f = findCaseInsensitiveRelativeFile(primaryBase, rel);
            if ((f == null || !f.isFile()) && rootDir != null && !rootDir.equals(primaryBase)) {
                f = findCaseInsensitiveRelativeFile(rootDir, rel);
            }
            if (!isValidGdpcFile(f)) {
                throw new java.io.IOException("模组包不完整，已保留旧版（缺少或损坏声明资源包 " + rel + "）");
            }
        }

        if (isSts2) {
            boolean hasDllKey = manifest.has("has_dll");
            boolean hasPckKey = manifest.has("has_pck");
            boolean wantDll = false;
            boolean wantPck = false;
            if (hasDllKey) {
                boolean bFalse = manifest.optBoolean("has_dll", false);
                boolean bTrue = manifest.optBoolean("has_dll", true);
                if (bFalse != bTrue) {
                    throw new java.io.IOException("模组包不完整，已保留旧版（has_dll 字段必须为布尔值）");
                }
                wantDll = bFalse;
            }
            if (hasPckKey) {
                boolean bFalse = manifest.optBoolean("has_pck", false);
                boolean bTrue = manifest.optBoolean("has_pck", true);
                if (bFalse != bTrue) {
                    throw new java.io.IOException("模组包不完整，已保留旧版（has_pck 字段必须为布尔值）");
                }
                wantPck = bFalse;
            }
            if (hasDllKey && hasPckKey && !wantDll && !wantPck) {
                throw new java.io.IOException("模组包不完整，已保留旧版（清单未声明任何代码或资源包）");
            }
            if (wantDll) {
                File matchedDll = null;
                if (!idVal.isEmpty()) {
                    matchedDll = findFirstFileNamed(rootDir, idVal + ".dll");
                    if (matchedDll == null) {
                        matchedDll = findFirstFileNamed(rootDir, sanitizeFolderId(idVal) + ".dll");
                    }
                }
                if (matchedDll == null && !pckStem.isEmpty()) {
                    String cleanStem = pckStem.toLowerCase(Locale.US).endsWith(".pck")
                            ? pckStem.substring(0, pckStem.length() - 4)
                            : pckStem;
                    matchedDll = findFirstFileNamed(rootDir, cleanStem + ".dll");
                }
                if (matchedDll == null || !matchedDll.isFile() || matchedDll.length() <= 0L
                        || (scan != null && scan.validDllCount <= 0)) {
                    throw new java.io.IOException("模组包不完整，已保留旧版（缺少声明的 " + (idVal.isEmpty() ? ".dll" : (idVal + ".dll")) + "）");
                }
            }
            if (wantPck) {
                File matchedPck = null;
                if (!pckStem.isEmpty()) {
                    String pckFileName = pckStem.toLowerCase(Locale.US).endsWith(".pck") ? pckStem : (pckStem + ".pck");
                    matchedPck = findFirstFileNamed(rootDir, pckFileName);
                }
                if (matchedPck == null && !idVal.isEmpty()) {
                    matchedPck = findFirstFileNamed(rootDir, idVal + ".pck");
                    if (matchedPck == null) {
                        matchedPck = findFirstFileNamed(rootDir, sanitizeFolderId(idVal) + ".pck");
                    }
                }
                if (matchedPck == null) {
                    matchedPck = findFirstFileNamed(rootDir, "prepared.pck");
                }
                if ((matchedPck != null && !isValidGdpcFile(matchedPck))
                        || (matchedPck == null && (scan == null || scan.validPckCount <= 0))) {
                    throw new java.io.IOException("模组包不完整，已保留旧版（缺少声明的 .pck 资源包）");
                }
            }
        }
    }

    private static boolean isValidGdpcFile(File f) {
        if (f == null || !f.isFile() || f.length() < 108L) return false;
        byte[] magic = new byte[4];
        try (java.io.FileInputStream fis = new java.io.FileInputStream(f)) {
            return fis.read(magic) == 4
                    && magic[0] == 'G' && magic[1] == 'D' && magic[2] == 'P' && magic[3] == 'C';
        } catch (Exception e) {
            return false;
        }
    }

    private static boolean isCompleteModDirectory(File modDir) {
        if (modDir == null || !modDir.isDirectory()) return false;
        File meta = new File(modDir, "steamux-mod.json");
        if (!meta.isFile()) return false;
        try {
            new JSONObject(readFileString(meta));
        } catch (Exception e) {
            return false;
        }
        File stsMf = findFirstFileNamed(modDir, "mod_manifest.json");
        if (stsMf != null) {
            try {
                NonStardewPayloadScan scan = new NonStardewPayloadScan();
                scanAndValidateNonStardewTree(modDir, scan);
                JSONObject sm = parseLenientJsonObject(readFileString(stsMf));
                if (sm.optString("id", sm.optString("pck_name", "")).trim().isEmpty()) return false;
                validateDeclaredModFiles(stsMf.getParentFile(), modDir, sm, scan, true);
            } catch (Exception e) {
                return false;
            }
        }
        File mf = new File(modDir, "manifest.json");
        if (mf.isFile()) {
            try {
                JSONObject sm = parseLenientJsonObject(readFileString(mf));
                String entryDll = sm.optString("EntryDll", "").trim().replace('\\', '/');
                if (!entryDll.isEmpty()) {
                    File dll = findCaseInsensitiveRelativeFile(modDir, entryDll);
                    if (dll == null || !dll.isFile() || dll.length() <= 0) return false;
                }
            } catch (Exception e) {
                return false;
            }
        }
        return true;
    }

    private static boolean hasValidSmapiContentPackFor(String rawManifest) {
        if (rawManifest == null) return false;
        String clean = rawManifest.replace("\uFEFF", "")
                .replaceAll("(?s)/\\*.*?\\*/", "")
                .replaceAll("(?m)^\\s*//.*$", "");
        Matcher cp = Pattern.compile("\"ContentPackFor\"\\s*:\\s*\\{([^}]*)\\}").matcher(clean);
        if (!cp.find()) return false;
        Matcher uid = Pattern.compile("\"UniqueID\"\\s*:\\s*\"([^\"]+)\"").matcher(cp.group(1));
        return uid.find() && !uid.group(1).trim().isEmpty();
    }

    private static int countSubstantiveModPayloadFiles(File dir) {
        File[] kids = dir != null ? dir.listFiles() : null;
        if (kids == null) return 0;
        int count = 0;
        for (File k : kids) {
            if (k.isDirectory()) {
                count += countSubstantiveModPayloadFiles(k);
            } else if (k.isFile() && k.length() > 0 && !isManifestOrDocFilename(k.getName())) {
                count++;
            }
        }
        return count;
    }

    private static boolean isManifestOrDocFilename(String fileName) {
        if (fileName == null || fileName.trim().isEmpty()) return true;
        String lower = fileName.toLowerCase(Locale.US);
        if ("manifest.json".equals(lower) || "mod_manifest.json".equals(lower)
                || "modinfo.json".equals(lower) || "modinfo.lua".equals(lower)
                || "steamux-mod.json".equals(lower) || ".steamux-mod.json".equals(lower)
                || ".ds_store".equals(lower) || "thumbs.db".equals(lower)) {
            return true;
        }
        int dot = lower.lastIndexOf('.');
        String stem = dot > 0 ? lower.substring(0, dot) : lower;
        return "readme".equals(stem) || "license".equals(stem) || "licence".equals(stem)
                || "changelog".equals(stem) || "changes".equals(stem) || "credits".equals(stem);
    }

    private static void restoreRollbackDirectory(File rollbackDir, File liveDir) {
        try {
            if (liveDir.exists()) {
                deleteRecursive(liveDir);
            }
            if (!rollbackDir.renameTo(liveDir)) {
                copyDirectory(rollbackDir, liveDir);
                deleteRecursive(rollbackDir);
            }
        } catch (Exception ignored) {}
    }

    private static String readManifestUniqueIdOrNull(File modDir) {
        File mf = new File(modDir, "manifest.json");
        if (!mf.isFile()) return null;
        try {
            JSONObject obj = parseLenientJsonObject(readFileString(mf));
            String u = obj.optString("UniqueID", "").trim();
            return u.isEmpty() ? null : u;
        } catch (Exception e) {
            return null;
        }
    }

    private static int countRegularFilesExcludingManifest(File dir) {
        File[] kids = dir != null ? dir.listFiles() : null;
        if (kids == null) return 0;
        int count = 0;
        for (File k : kids) {
            if (k.isDirectory()) {
                count += countRegularFilesExcludingManifest(k);
            } else if (!"manifest.json".equalsIgnoreCase(k.getName()) && !"steamux-mod.json".equalsIgnoreCase(k.getName())) {
                count++;
            }
        }
        return count;
    }

    private static void collectTopLevelManifestDirs(File dir, List<File> outDirs) {
        if (dir == null || !dir.isDirectory()) return;
        File mf = new File(dir, "manifest.json");
        if (mf.isFile()) {
            outDirs.add(dir);
            return;
        }
        File[] kids = dir.listFiles();
        if (kids == null) return;
        java.util.Arrays.sort(kids, (a, b) -> a.getName().compareToIgnoreCase(b.getName()));
        for (File k : kids) {
            if (!k.isDirectory()) continue;
            String n = k.getName();
            if ("__MACOSX".equalsIgnoreCase(n) || n.startsWith(".")) continue;
            collectTopLevelManifestDirs(k, outDirs);
        }
    }

    private static File findCaseInsensitiveRelativeFile(File rootDir, String relSlash) {
        File direct = new File(rootDir, relSlash);
        if (direct.isFile()) return direct;
        return findCaseInsensitiveWalk(rootDir, rootDir, relSlash);
    }

    private static File findCaseInsensitiveWalk(File rootDir, File cur, String targetRel) {
        File[] kids = cur.listFiles();
        if (kids == null) return null;
        String rootPrefix = rootDir.getAbsolutePath();
        for (File k : kids) {
            if (k.isDirectory()) {
                File found = findCaseInsensitiveWalk(rootDir, k, targetRel);
                if (found != null) return found;
            } else {
                String abs = k.getAbsolutePath();
                if (abs.startsWith(rootPrefix)) {
                    String rel = abs.substring(rootPrefix.length()).replace('\\', '/');
                    while (rel.startsWith("/")) rel = rel.substring(1);
                    if (rel.equalsIgnoreCase(targetRel)) return k;
                }
            }
        }
        return null;
    }

    private static void preserveExistingModUserData(File existingDir, File stagingDir) throws Exception {
        preserveExistingModUserDataWalk(existingDir, existingDir, stagingDir);
    }

    private static void preserveExistingModUserDataWalk(File rootExisting, File cur, File stagingRoot) throws Exception {
        File[] kids = cur.listFiles();
        if (kids == null) return;
        String prefix = rootExisting.getAbsolutePath();
        for (File k : kids) {
            if (k.isDirectory()) {
                preserveExistingModUserDataWalk(rootExisting, k, stagingRoot);
            } else {
                String abs = k.getAbsolutePath();
                if (!abs.startsWith(prefix)) continue;
                String rel = abs.substring(prefix.length()).replace('\\', '/');
                while (rel.startsWith("/")) rel = rel.substring(1);
                String name = k.getName();
                String lowerName = name.toLowerCase(Locale.US);
                if ("manifest.json".equals(lowerName) || "steamux-mod.json".equals(lowerName)
                        || ".steamux-mod.json".equals(lowerName)
                        || lowerName.endsWith(".dll") || lowerName.endsWith(".exe")
                        || lowerName.endsWith(".so") || lowerName.endsWith(".dylib")
                        || lowerName.endsWith(".pck")) {
                    continue;
                }

                boolean isConfig = "config.json".equalsIgnoreCase(name);
                String[] segments = rel.split("/");
                boolean isUserData = false;
                for (int i = 0; i < segments.length - 1; i++) {
                    if ("data".equalsIgnoreCase(segments[i]) || "appdata".equalsIgnoreCase(segments[i])) {
                        isUserData = true;
                        break;
                    }
                }
                if (!isConfig && !isUserData) continue;

                File dst = new File(stagingRoot, rel);
                if (dst.getParentFile() != null) dst.getParentFile().mkdirs();
                // Always preserve player's existing config.json and data/appdata values over incoming template defaults!
                copyFile(k, dst);
            }
        }
    }

    private static void flattenSingleWrapperFolderIfPresent(File stagingDir) throws Exception {
        File[] list = stagingDir.listFiles();
        if (list == null) return;
        List<File> meaningful = new ArrayList<>();
        for (File f : list) {
            String n = f.getName();
            if ("__MACOSX".equalsIgnoreCase(n) || ".DS_Store".equalsIgnoreCase(n) || n.startsWith("._")) {
                deleteRecursive(f);
                continue;
            }
            meaningful.add(f);
        }
        if (meaningful.size() == 1 && meaningful.get(0).isDirectory()) {
            promoteSubdirToStagingRoot(stagingDir, meaningful.get(0));
        }
    }

    private static void promoteSubdirToStagingRoot(File stagingDir, File nestedRoot) throws Exception {
        File lifted = new File(stagingDir.getParentFile(), stagingDir.getName() + "_lift");
        deleteRecursive(lifted);
        copyDirectory(nestedRoot, lifted);
        deleteRecursive(stagingDir);
        if (!lifted.renameTo(stagingDir)) {
            copyDirectory(lifted, stagingDir);
            deleteRecursive(lifted);
        }
    }

    /**
     * Self-contained SMAPI manifest.json dependency extractor (zero org.json nested-object dependency
     * so standalone JDK regression tests work identically to Android devices).
     */
    public static void extractSmapiRequiredDepsFromRaw(String rawManifest, List<String> outDeps) {
        extractSmapiRequiredDepsAndApiFromRaw(rawManifest, outDeps, new String[]{""});
    }

    public static void extractSmapiRequiredDepsAndApiFromRaw(String rawManifest, List<String> outDeps, String[] inOutMinApiVer) {
        if (rawManifest == null || outDeps == null) return;
        String clean = rawManifest.replace("\uFEFF", "")
                .replaceAll("(?s)/\\*.*?\\*/", "")
                .replaceAll("(?m)^\\s*//.*$", "");

        // 1. ContentPackFor: { "UniqueID": "...", "MinimumVersion": "..." }
        Matcher cp = Pattern.compile("\"ContentPackFor\"\\s*:\\s*\\{([^}]*)\\}").matcher(clean);
        if (cp.find()) {
            String body = cp.group(1);
            Matcher uid = Pattern.compile("\"UniqueID\"\\s*:\\s*\"([^\"]+)\"").matcher(body);
            Matcher minV = Pattern.compile("\"MinimumVersion\"\\s*:\\s*\"([^\"]+)\"").matcher(body);
            if (uid.find()) {
                addRequiredSmapiDepWithVersion(outDeps, uid.group(1), minV.find() ? minV.group(1) : null, inOutMinApiVer);
            }
        }

        // 2. Dependencies: [ { "UniqueID": "...", "MinimumVersion": "...", "IsRequired": true/false }, ... ]
        Matcher depsArr = Pattern.compile("\"Dependencies\"\\s*:\\s*\\[(.*?)\\]", Pattern.DOTALL).matcher(clean);
        if (depsArr.find()) {
            Matcher itemObj = Pattern.compile("\\{([^}]*)\\}").matcher(depsArr.group(1));
            while (itemObj.find()) {
                String body = itemObj.group(1);
                Matcher uid = Pattern.compile("\"UniqueID\"\\s*:\\s*\"([^\"]+)\"").matcher(body);
                if (!uid.find()) continue;
                Matcher req = Pattern.compile("\"IsRequired\"\\s*:\\s*(true|false)", Pattern.CASE_INSENSITIVE).matcher(body);
                boolean isRequired = !req.find() || "true".equalsIgnoreCase(req.group(1));
                if (isRequired) {
                    Matcher minV = Pattern.compile("\"MinimumVersion\"\\s*:\\s*\"([^\"]+)\"").matcher(body);
                    addRequiredSmapiDepWithVersion(outDeps, uid.group(1), minV.find() ? minV.group(1) : null, inOutMinApiVer);
                }
            }
        }
    }

    private static void addRequiredSmapiDepWithVersion(List<String> outDeps, String rawUid, String rawMinVer, String[] inOutMinApiVer) {
        if (rawUid == null) return;
        String uid = rawUid.trim();
        if (uid.isEmpty()) return;
        String cleanMin = rawMinVer != null ? rawMinVer.trim().replaceFirst("^[vV]", "") : "";
        if ("SMAPI".equalsIgnoreCase(uid) || "Pathoschild.SMAPI".equalsIgnoreCase(uid)) {
            if (!cleanMin.isEmpty() && inOutMinApiVer != null && inOutMinApiVer.length > 0) {
                String cur = inOutMinApiVer[0] != null ? inOutMinApiVer[0] : "";
                if (cur.isEmpty() || compareModSemVer(cleanMin, cur) > 0) {
                    inOutMinApiVer[0] = cleanMin;
                }
            }
            return;
        }
        String spec = cleanMin.isEmpty() ? uid : (uid + "|" + cleanMin);
        for (int i = 0; i < outDeps.size(); i++) {
            String ex = outDeps.get(i);
            String exUid = ex.contains("|") ? ex.substring(0, ex.indexOf('|')) : ex;
            if (exUid.equalsIgnoreCase(uid)) {
                if (!cleanMin.isEmpty()) {
                    String exMin = ex.contains("|") ? ex.substring(ex.indexOf('|') + 1) : "";
                    if (exMin.isEmpty() || compareModSemVer(cleanMin, exMin) > 0) {
                        outDeps.set(i, spec);
                    }
                }
                return;
            }
        }
        outDeps.add(spec);
    }

    private static String computeModIssueWarning(String minApiVer, List<String> reqDeps, java.util.Map<String, String> activeVersions) {
        if (minApiVer != null && !minApiVer.trim().isEmpty()) {
            if (compareModSemVer(SUPPORTED_SMAPI_API_VERSION, minApiVer) < 0) {
                return "需要 SMAPI >= " + minApiVer + "（当前兼容规范 " + SUPPORTED_SMAPI_API_VERSION + "）";
            }
        }
        if (reqDeps == null || reqDeps.isEmpty()) return null;
        List<String> missing = new ArrayList<>();
        List<String> outdated = new ArrayList<>();
        for (String spec : reqDeps) {
            int bar = spec.indexOf('|');
            String depUid = (bar >= 0 ? spec.substring(0, bar) : spec).trim();
            String minVer = (bar >= 0 ? spec.substring(bar + 1) : "").trim();
            if (depUid.isEmpty()) continue;

            String installedVer = activeVersions.get(depUid.toLowerCase(Locale.US));
            if (installedVer == null) {
                installedVer = activeVersions.get(sanitizeFolderId(depUid).toLowerCase(Locale.US));
            }
            if (installedVer == null) {
                missing.add(minVer.isEmpty() ? depUid : (depUid + " (>= " + minVer + ")"));
            } else if (!minVer.isEmpty() && compareModSemVer(installedVer, minVer) < 0) {
                outdated.add(depUid + " 需要 >= " + minVer + "（当前 " + installedVer + "）");
            }
        }
        if (!missing.isEmpty()) {
            StringBuilder sb = new StringBuilder("缺少前置依赖：");
            for (int i = 0; i < missing.size(); i++) {
                if (i > 0) sb.append("、");
                sb.append(missing.get(i));
            }
            return sb.toString();
        }
        if (!outdated.isEmpty()) {
            StringBuilder sb = new StringBuilder("前置版本过低：");
            for (int i = 0; i < outdated.size(); i++) {
                if (i > 0) sb.append("；");
                sb.append(outdated.get(i));
            }
            return sb.toString();
        }
        return null;
    }

    public static int compareModSemVer(String actualRaw, String requiredRaw) {
        int[] a = parseSemVerParts(actualRaw);
        int[] b = parseSemVerParts(requiredRaw);
        int n = Math.max(a.length, b.length);
        for (int i = 0; i < n; i++) {
            int av = i < a.length ? a[i] : 0;
            int bv = i < b.length ? b[i] : 0;
            if (av != bv) return Integer.compare(av, bv);
        }

        // SemVer 2.0.0: pre-release version has lower precedence than normal release (e.g. 2.0.0-beta.1 < 2.0.0)
        String preA = extractSemVerPreRelease(actualRaw);
        String preB = extractSemVerPreRelease(requiredRaw);
        if (preA.isEmpty() && preB.isEmpty()) return 0;
        if (preA.isEmpty()) return 1;
        if (preB.isEmpty()) return -1;

        String[] pa = preA.split("\\.");
        String[] pb = preB.split("\\.");
        int m = Math.min(pa.length, pb.length);
        for (int i = 0; i < m; i++) {
            Integer ia = tryParseUnsignedInt(pa[i]);
            Integer ib = tryParseUnsignedInt(pb[i]);
            if (ia != null && ib != null) {
                int cmp = Integer.compare(ia, ib);
                if (cmp != 0) return cmp;
            } else if ((ia != null) != (ib != null)) {
                return ia != null ? -1 : 1;
            } else {
                int cmp = pa[i].compareTo(pb[i]);
                if (cmp != 0) return cmp;
            }
        }
        return Integer.compare(pa.length, pb.length);
    }

    private static String extractSemVerPreRelease(String raw) {
        if (raw == null) return "";
        String noBuild = raw.trim().replaceFirst("^[vV]", "");
        int plus = noBuild.indexOf('+');
        if (plus >= 0) noBuild = noBuild.substring(0, plus);
        int dash = noBuild.indexOf('-');
        return dash >= 0 ? noBuild.substring(dash + 1).trim() : "";
    }

    private static Integer tryParseUnsignedInt(String s) {
        if (s == null || s.isEmpty()) return null;
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c < '0' || c > '9') return null;
        }
        try {
            return Integer.parseInt(s);
        } catch (NumberFormatException e) {
            return null;
        }
    }

    private static int[] parseSemVerParts(String raw) {
        if (raw == null || raw.trim().isEmpty()) return new int[]{0, 0, 0};
        String core = raw.trim().replaceFirst("^[vV]", "");
        int dash = core.indexOf('-');
        if (dash >= 0) core = core.substring(0, dash);
        int plus = core.indexOf('+');
        if (plus >= 0) core = core.substring(0, plus);
        String[] segs = core.split("\\.");
        int[] res = new int[Math.max(3, segs.length)];
        for (int i = 0; i < segs.length; i++) {
            StringBuilder digits = new StringBuilder();
            String s = segs[i];
            for (int c = 0; c < s.length(); c++) {
                char ch = s.charAt(c);
                if (ch >= '0' && ch <= '9') digits.append(ch);
                else break;
            }
            if (digits.length() > 0) {
                try { res[i] = Integer.parseInt(digits.toString()); } catch (NumberFormatException ignored) {}
            }
        }
        return res;
    }

    /**
     * Stages enabled Card Survival: Fantasy Forest Mod DLLs & ModInfo assets into
     * games/2868860/mods/BepInEx/plugins/ cleanly without mutating base game files.
     */
    public void syncCsffBepInExPlugins() {
        synchronized (modsTxLock) {
            File modsRoot = new File(gameRoot(APP_CARD_SURVIVAL), "mods");
            File pluginsOut = new File(modsRoot, "BepInEx/plugins");
            deleteRecursive(pluginsOut);
            if (!isModsMasterEnabled(APP_CARD_SURVIVAL)) {
                return;
            }
            pluginsOut.mkdirs();
            List<ModItem> mods = listInstalledMods(APP_CARD_SURVIVAL);
            for (ModItem m : mods) {
                if (!m.enabled) continue;
                File srcModDir = new File(modsRoot, m.id);
                if (!srcModDir.isDirectory()) continue;
                File outSlot = new File(pluginsOut, m.id);
                outSlot.mkdirs();
                try {
                    copyDirectory(srcModDir, outSlot);
                } catch (Exception ignored) {}
            }
        }
    }

    /**
     * Generates modoverrides.lua for Don't Starve Together (322330) reflecting enabled Workshop/ZIP Lua mods.
     */
    public void stageDstModOverridesLua() {
        synchronized (modsTxLock) {
            try {
                File cache = runtimeCacheDir(APP_DST);
                StringBuilder sb = new StringBuilder();
                sb.append("return {\n");
                if (isModsMasterEnabled(APP_DST)) {
                    for (ModItem m : listInstalledMods(APP_DST)) {
                        if (m.enabled) {
                            String safeKey = m.id.replace("\"", "");
                            sb.append("  [\"").append(safeKey).append("\"] = { enabled = true },\n");
                        }
                    }
                }
                sb.append("}\n");
                writeFileString(new File(cache, "modoverrides.lua"), sb.toString());
            } catch (Exception ignored) {}
        }
    }

    /**
     * Verifies and re-synchronizes each selected Mod ID on disk with full readback verification so One-Tap Update
     * with Mod-only selections genuinely executes and validates every checked item.
     */
    public int verifyAndSyncSelectedMods(int appId, Set<String> selectedModIds) throws Exception {
        synchronized (modsTxLock) {
        if (selectedModIds == null || selectedModIds.isEmpty()) return 0;
        File modsRoot = new File(gameRoot(appId), "mods");
        int verified = 0;
        for (String modId : selectedModIds) {
            if (modId == null || modId.isEmpty()) continue;
            File modDir = new File(modsRoot, new File(modId).getName());
            if (!modDir.isDirectory() || countFilesRecursive(modDir) <= 0) {
                throw new java.io.IOException("所选 Mod 目录缺失或为空：" + modId);
            }
            File meta = new File(modDir, "steamux-mod.json");
            if (meta.isFile()) {
                byte[] metaBytes = readAllBytesBounded(meta, 1024 * 1024);
                if (!isValidStrictJson(metaBytes)) {
                    throw new java.io.IOException("所选 Mod 元数据已损坏：" + modId);
                }
            }
            verified++;
        }

        if (appId == APP_CARD_SURVIVAL) {
            syncCsffBepInExPlugins();
            if (isModsMasterEnabled(APP_CARD_SURVIVAL)) {
                File pluginsOut = new File(modsRoot, "BepInEx/plugins");
                for (ModItem m : listInstalledMods(APP_CARD_SURVIVAL)) {
                    if (m.enabled && selectedModIds.contains(m.id)) {
                        File slot = new File(pluginsOut, m.id);
                        if (!slot.isDirectory() || countFilesRecursive(slot) <= 0) {
                            throw new java.io.IOException("BepInEx 插件目录回读核验失败：" + m.name);
                        }
                    }
                }
            }
        } else if (appId == APP_DST) {
            stageDstModOverridesLua();
            File lua = new File(runtimeCacheDir(APP_DST), "modoverrides.lua");
            if (!lua.isFile() || lua.length() <= 0) {
                throw new java.io.IOException("modoverrides.lua 回读核验失败");
            }
        } else {
            // Stage verified active mod index in isolated runtime-cache/active-mods.tsv and read back!
            File cache = runtimeCacheDir(appId);
            File idxFile = new File(cache, "active-mods.tsv");
            StringBuilder sb = new StringBuilder("STEAMUX_MOD_INDEX_V1\n");
            for (ModItem m : listInstalledMods(appId)) {
                if (selectedModIds.contains(m.id)) {
                    sb.append(m.id).append('\t').append(m.version).append('\t').append(m.enabled ? "1" : "0").append('\n');
                }
            }
            writeFileString(idxFile, sb.toString());
            if (!idxFile.isFile() || !readFileString(idxFile).startsWith("STEAMUX_MOD_INDEX_V1")) {
                throw new java.io.IOException("Mod 索引缓存回读核验失败");
            }
        }
        return verified;
        }
    }

    private static JSONObject parseLenientJsonObject(String raw) throws Exception {
        if (raw == null) return new JSONObject();
        String s = raw.replace("\uFEFF", "");
        // Strip /* ... */ block comments and // line comments used in SMAPI manifest.json
        s = s.replaceAll("(?s)/\\*.*?\\*/", "");
        s = s.replaceAll("(?m)^\\s*//.*$", "");
        // Strip trailing commas before } or ]
        s = s.replaceAll(",\\s*([}\\]])", "$1");
        return new JSONObject(s);
    }

    private static String extractLuaStringField(String luaSource, String fieldName) {
        if (luaSource == null) return "";
        Matcher m = Pattern.compile("(?m)^\\s*" + Pattern.quote(fieldName) + "\\s*=\\s*[\"']([^\"'\\r\\n]+)[\"']")
                .matcher(luaSource);
        return m.find() ? m.group(1).trim() : "";
    }

    private static String sanitizeFolderId(String raw) {
        String clean = raw.replaceAll("[^A-Za-z0-9._\\-\\u4e00-\\u9fa5]", "_");
        return clean.isEmpty() ? "mod_item" : clean;
    }

    // =========================================================================
    // Live Steam Workshop Search via Official api.steampowered.com (Mainland-Ready!)
    // =========================================================================
    public List<WorkshopEntry> searchSteamWorkshop(int appId, String query) {
        return searchSteamWorkshopPage(appId, query, WS_SORT_TREND, 1).items;
    }

    private static String parseWorkshopNumericId(String raw) {
        if (raw == null) return null;
        String s = raw.trim();
        if (s.matches("[1-9][0-9]{4,19}")) return s;
        Matcher m = Pattern.compile("steamcommunity\\.com/(?:sharedfiles|workshop)/filedetails/\\?(?:[^#\\s]*&)?id=([1-9][0-9]{4,19})")
                .matcher(s);
        return m.find() ? m.group(1) : null;
    }

    public WorkshopSearchPage searchSteamWorkshopPage(int appId, String query, int sortMode, int page) {
        int safePage = Math.max(1, page);
        String trimmedQuery = query != null ? query.trim() : "";

        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(appContext)) {
            return new WorkshopSearchPage(
                    0,
                    safePage,
                    !isSteamSignedIn(),
                    Collections.<WorkshopEntry>emptyList(),
                    "连不上 Steam 创意工坊，请检查网络后重试");
        }

        // 1. Direct Workshop ID / URL lookup via official ISteamRemoteStorage/GetPublishedFileDetails/v1/ (works without login!)
        String directId = parseWorkshopNumericId(trimmedQuery);
        if (directId != null) {
            HttpURLConnection idConn = null;
            try {
                idConn = (HttpURLConnection) new URL("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/").openConnection();
                idConn.setRequestMethod("POST");
                idConn.setConnectTimeout(7000);
                idConn.setReadTimeout(9000);
                idConn.setDoOutput(true);
                idConn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
                idConn.setRequestProperty("Content-Type", "application/x-www-form-urlencoded; charset=UTF-8");
                byte[] post = ("itemcount=1&publishedfileids%5B0%5D=" + URLEncoder.encode(directId, "UTF-8")).getBytes(StandardCharsets.UTF_8);
                idConn.getOutputStream().write(post);
                if (idConn.getResponseCode() == 200) {
                    JSONObject root = new JSONObject(readUtf8(idConn.getInputStream()));
                    JSONObject resp = root.optJSONObject("response");
                    JSONArray arr = resp != null ? resp.optJSONArray("publishedfiledetails") : null;
                    List<WorkshopEntry> parsed = parsePublishedFileArray(arr, appId);
                    if (!parsed.isEmpty()) {
                        return new WorkshopSearchPage(parsed.size(), 1, false, parsed, null);
                    }
                }
            } catch (Exception ignored) {
            } finally {
                if (idConn != null) idConn.disconnect();
            }
        }

        // 2. Authenticated Official IPublishedFileService over api.steampowered.com (direct HTTPS in Mainland China!)
        String accessToken = ensureFreshSteamAccessToken();
        String sid = getSteamId64();
        if (sortMode == WS_SORT_SUBSCRIBED && (accessToken == null || accessToken.isEmpty() || sid == null)) {
            return new WorkshopSearchPage(0, safePage, true, Collections.<WorkshopEntry>emptyList(), null);
        }
        boolean apiAttempted = false;
        if (accessToken != null && !accessToken.isEmpty()) {
            apiAttempted = true;
            HttpURLConnection apiConn = null;
            try {
                String apiUrl;
                if (sortMode == WS_SORT_SUBSCRIBED && sid != null) {
                    apiUrl = "https://api.steampowered.com/IPublishedFileService/GetUserFiles/v1/?access_token="
                            + URLEncoder.encode(accessToken, "UTF-8")
                            + "&steamid=" + URLEncoder.encode(sid, "UTF-8")
                            + "&appid=" + appId
                            + "&page=" + safePage
                            + "&numperpage=24"
                            + "&type=mysubscriptions";
                } else {
                    int queryType;
                    switch (sortMode) {
                        case WS_SORT_MOST_SUBSCRIBED:
                            queryType = 9;
                            break;
                        case WS_SORT_MOST_RECENT:
                            queryType = 1;
                            break;
                        case WS_SORT_LAST_UPDATED:
                            queryType = 21;
                            break;
                        case WS_SORT_TOP_RATED:
                            queryType = 0;
                            break;
                        default:
                            queryType = !trimmedQuery.isEmpty() ? 12 : 3;
                            break;
                    }
                    StringBuilder sb = new StringBuilder();
                    sb.append("https://api.steampowered.com/IPublishedFileService/QueryFiles/v1/?access_token=")
                            .append(URLEncoder.encode(accessToken, "UTF-8"))
                            .append("&appid=").append(appId)
                            .append("&page=").append(safePage)
                            .append("&numperpage=24")
                            .append("&query_type=").append(queryType)
                            .append("&language=6")
                            .append("&return_vote_data=true")
                            .append("&return_tags=true")
                            .append("&return_children=true")
                            .append("&return_short_description=true")
                            .append("&strip_description_bbcode=true");
                    if (queryType == 3) {
                        sb.append("&days=7");
                    }
                    if (!trimmedQuery.isEmpty()) {
                        sb.append("&search_text=").append(URLEncoder.encode(trimmedQuery, "UTF-8"));
                    }
                    apiUrl = sb.toString();
                }
                apiConn = (HttpURLConnection) new URL(apiUrl).openConnection();
                apiConn.setConnectTimeout(7500);
                apiConn.setReadTimeout(9500);
                apiConn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
                if (apiConn.getResponseCode() == 200) {
                    JSONObject root = new JSONObject(readUtf8(apiConn.getInputStream()));
                    JSONObject resp = root.optJSONObject("response");
                    int total = resp != null ? resp.optInt("total", 0) : 0;
                    JSONArray details = resp != null ? resp.optJSONArray("publishedfiledetails") : null;
                    List<WorkshopEntry> parsed = parsePublishedFileArray(details, appId);
                    return new WorkshopSearchPage(
                            Math.max(total, (safePage - 1) * 24 + parsed.size()),
                            safePage,
                            false,
                            parsed,
                            null);
                }
            } catch (Exception ignored) {
            } finally {
                if (apiConn != null) apiConn.disconnect();
            }
        }

        // 3. Fallback unauthenticated community HTML scrape (for overseas unauthenticated browsing)
        List<WorkshopEntry> results = new ArrayList<>();
        boolean communityOk = false;
        HttpURLConnection conn = null;
        try {
            String browseSort;
            switch (sortMode) {
                case WS_SORT_MOST_SUBSCRIBED: browseSort = "totaluniquesubscribers"; break;
                case WS_SORT_MOST_RECENT: browseSort = "mostrecent"; break;
                case WS_SORT_LAST_UPDATED: browseSort = "lastupdated"; break;
                case WS_SORT_TOP_RATED: browseSort = "toprated"; break;
                default: browseSort = "trend"; break;
            }
            String q = URLEncoder.encode(trimmedQuery, "UTF-8");
            String url = "https://steamcommunity.com/workshop/browse/?appid=" + appId
                    + "&searchtext=" + q + "&browsesort=" + browseSort + "&section=readytouseitems&p=" + safePage;
            conn = (HttpURLConnection) new URL(url).openConnection();
            conn.setConnectTimeout(4500);
            conn.setReadTimeout(5500);
            conn.setRequestProperty("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            String cookie = getEffectiveSteamLoginCookie();
            if (cookie != null) conn.setRequestProperty("Cookie", cookie);
            if (conn.getResponseCode() == 200) {
                communityOk = true;
                String html = readUtf8(conn.getInputStream());
                Matcher m = Pattern.compile(
                        "sharedfiles/filedetails/\\?id=([0-9]+)[^>]*>\\s*<div class=\"workshopItemTitle[^\"]*\">([^<]+)</div>")
                        .matcher(html);
                while (m.find() && results.size() < 24) {
                    String id = m.group(1);
                    String title = htmlUnescape(m.group(2).trim());
                    results.add(new WorkshopEntry(id, title, "创意工坊 #" + id,
                            "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id));
                }
            }
        } catch (Exception ignored) {
        } finally {
            if (conn != null) conn.disconnect();
        }
        String err = (!communityOk && results.isEmpty())
                ? (apiAttempted || isSteamSignedIn()
                        ? "连不上 Steam 创意工坊，请检查网络后重试"
                        : "请先登录 Steam 或检查网络后重试")
                : null;
        return new WorkshopSearchPage(results.size(), safePage, results.isEmpty() && !isSteamSignedIn(), results, err);
    }

    private static List<WorkshopEntry> parsePublishedFileArray(JSONArray arr, int expectedAppId) {
        if (arr == null || arr.length() == 0) return Collections.emptyList();
        List<WorkshopEntry> out = new ArrayList<>();
        for (int i = 0; i < arr.length(); i++) {
            JSONObject d = arr.optJSONObject(i);
            if (d == null) continue;
            int resCode = d.optInt("result", 1);
            if (resCode != 1) continue;
            int consumerApp = d.optInt("consumer_appid", expectedAppId);
            if (consumerApp != 0 && consumerApp != expectedAppId) continue;
            String id = d.optString("publishedfileid", "").trim();
            String title = d.optString("title", "").trim();
            if (id.isEmpty() || title.isEmpty()) continue;
            String preview = d.optString("preview_url", "").trim();
            String shortDesc = d.optString("short_description", "").replaceAll("\\s+", " ").trim();
            String fullDesc = d.optString("file_description", "").trim();
            if (shortDesc.isEmpty() && !fullDesc.isEmpty()) {
                String cleanFull = fullDesc.replaceAll("\\[/?[a-zA-Z0-9_=*\"'\\s]+\\]", "").replaceAll("\\s+", " ").trim();
                shortDesc = cleanFull.length() > 140 ? (cleanFull.substring(0, 140) + "…") : cleanFull;
            }
            if (fullDesc.isEmpty()) fullDesc = shortDesc;
            long fsize = d.optLong("file_size", 0L);
            long subs = d.optLong("subscriptions", 0L);
            long updated = d.optLong("time_updated", 0L);
            float score = 0f;
            JSONObject voteObj = d.optJSONObject("vote_data");
            if (voteObj != null) {
                score = (float) voteObj.optDouble("score", 0.0);
            }
            List<String> tags = new ArrayList<>();
            JSONArray tagArr = d.optJSONArray("tags");
            if (tagArr != null) {
                for (int t = 0; t < tagArr.length() && tags.size() < 4; t++) {
                    JSONObject tagObj = tagArr.optJSONObject(t);
                    if (tagObj == null) continue;
                    String tName = tagObj.optString("display_name", tagObj.optString("tag", "")).trim();
                    if (!tName.isEmpty() && !"Mod".equalsIgnoreCase(tName)) {
                        tags.add(tName);
                    }
                }
            }
            List<String> children = new ArrayList<>();
            JSONArray childArr = d.optJSONArray("children");
            if (childArr != null) {
                for (int c = 0; c < childArr.length(); c++) {
                    JSONObject cObj = childArr.optJSONObject(c);
                    if (cObj == null) continue;
                    String cid = cObj.optString("publishedfileid", "").trim();
                    if (!cid.isEmpty()) children.add(cid);
                }
            }
            out.add(new WorkshopEntry(
                    id,
                    title,
                    shortDesc.isEmpty() ? ("创意工坊 #" + id) : shortDesc,
                    "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id,
                    preview,
                    fullDesc,
                    fsize,
                    subs,
                    score,
                    updated,
                    tags,
                    children));
        }
        return out;
    }

    // =========================================================================
    // Account-Partitioned Local Saves, Atomic 10-Slot Backups, JSON/ZIP Import & Export
    // =========================================================================
    public static final String BACKUP_MANIFEST_FILE = ".steamux-backup-manifest.tsv";

    public String currentAccountKey() {
        String sid = getSteamId64();
        if (sid != null && sid.length() >= 15) {
            return sanitizeFolderId(sid);
        }
        return "local";
    }

    private File scopeDirForAccount(int appId, String accountKey) {
        if (accountKey != null && !"local".equals(accountKey)) {
            return new File(gameRoot(appId), "accounts/" + sanitizeFolderId(accountKey));
        }
        return gameRoot(appId);
    }

    private File savesDirForAccount(int appId, String accountKey, boolean modded) {
        File d = new File(scopeDirForAccount(appId, accountKey), modded ? "saves/modded" : "saves/standard");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    private File backupsDirForAccount(int appId, String accountKey) {
        return new File(scopeDirForAccount(appId, accountKey), "backups");
    }

    public File accountSaveScopeDir(int appId) {
        return scopeDirForAccount(appId, currentAccountKey());
    }

    public File savesDir(int appId, boolean modded) {
        return savesDirForAccount(appId, currentAccountKey(), modded);
    }

    public boolean hasAnySaves(int appId) {
        String acct = currentAccountKey();
        return countSaveFilesRecursive(savesDirForAccount(appId, acct, false)) > 0
                || countSaveFilesRecursive(savesDirForAccount(appId, acct, true)) > 0;
    }

    /**
     * Checks whether unassigned local/guest saves exist under games/<appId>/saves while a Steam account is signed in.
     * Unassigned saves are NEVER automatically assigned to an arbitrary signed-in user; they require explicit user claim.
     */
    public boolean hasUnassignedLocalSaves(int appId) {
        String acct = currentAccountKey();
        if ("local".equals(acct)) return false;
        File guestStd = new File(gameRoot(appId), "saves/standard");
        File guestMod = new File(gameRoot(appId), "saves/modded");
        return countSaveFilesRecursive(guestStd) > 0 || countSaveFilesRecursive(guestMod) > 0;
    }

    public boolean hasUnassignedLegacyBackups(int appId) {
        String acct = currentAccountKey();
        if ("local".equals(acct)) return false;
        return !listBackupsForAccount(appId, "local").isEmpty();
    }

    public File exportUnassignedLegacyBackupsToZip(int appId) throws Exception {
        List<BackupEntry> legacy = listBackupsForAccount(appId, "local");
        if (legacy.isEmpty()) return null;
        String stamp = new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date());
        File outZip = new File(SteaMuxApkFileProvider.sharedDir(appContext),
                "SteaMux_LegacyBackups_" + appId + "_" + stamp + ".zip");
        try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(outZip))) {
            for (BackupEntry b : legacy) {
                zipDirInto(new File(b.directory, "standard"), b.id + "/standard", zos);
                zipDirInto(new File(b.directory, "modded"), b.id + "/modded", zos);
            }
        }
        return outZip;
    }

    /**
     * Explicitly claims unassigned local/guest saves into the currently signed-in Steam account:
     * 1. Stages current account saves + guest saves into an isolated temp directory FIRST so any file/dir collision
     *    fails cleanly without touching live account saves or creating orphan backups;
     * 2. Creates pre-claim safety backup and swaps atomically under the per-(appId, account) save lock.
     */
    public int claimUnassignedLocalSavesToCurrentAccount(int appId) throws Exception {
        final String lockedAcct = currentAccountKey();
        if ("local".equals(lockedAcct)) {
            throw new java.io.IOException("请先登录目标 Steam 账号后再认领未绑定存档");
        }
        synchronized (saveLockFor(appId, lockedAcct)) {
            File guestStd = new File(gameRoot(appId), "saves/standard");
            File guestMod = new File(gameRoot(appId), "saves/modded");
            int guestCount = countSaveFilesRecursive(guestStd) + countSaveFilesRecursive(guestMod);
            if (guestCount <= 0) {
                throw new java.io.IOException("未发现可认领的未登录本机存档");
            }

            File scopeRoot = scopeDirForAccount(appId, lockedAcct);
            File acctStd = savesDirForAccount(appId, lockedAcct, false);
            File acctMod = savesDirForAccount(appId, lockedAcct, true);
            File stageRoot = new File(scopeRoot, "claim_stage_" + System.nanoTime());
            File stageStd = new File(stageRoot, "standard");
            File stageMod = new File(stageRoot, "modded");
            stageStd.mkdirs();
            stageMod.mkdirs();

            try {
                // Stage both current account directories (including empty dirs) and overlay guest saves FIRST!
                copyDirectoryWithEmptyDirs(acctStd, stageStd);
                copyDirectoryWithEmptyDirs(acctMod, stageMod);
                if (guestStd.isDirectory()) copyDirectoryWithEmptyDirs(guestStd, stageStd);
                if (guestMod.isDirectory()) copyDirectoryWithEmptyDirs(guestMod, stageMod);

                if (!lockedAcct.equals(currentAccountKey())) {
                    throw new java.io.IOException("认领期间检测到账号已切换，已中止写入");
                }

                BackupEntry pre = null;
                int existingAcctFiles = countSaveFilesRecursive(acctStd) + countSaveFilesRecursive(acctMod);
                if (existingAcctFiles > 0) {
                    pre = createBackupInternalForAccount(appId, lockedAcct, false, false);
                    if (pre == null || pre.fileCount != existingAcctFiles) {
                        throw new java.io.IOException("认领前自动备份当前账号存档失败，已中止操作");
                    }
                }

                if (!lockedAcct.equals(currentAccountKey())) {
                    if (pre != null) deleteRecursive(pre.directory);
                    throw new java.io.IOException("认领提交前检测到账号已切换，已安全回滚");
                }

                File rbRoot = new File(scopeRoot, "claim_rb_" + System.nanoTime());
                File rbStd = new File(rbRoot, "standard");
                File rbMod = new File(rbRoot, "modded");
                rbStd.mkdirs();
                rbMod.mkdirs();
                copyDirectoryWithEmptyDirs(acctStd, rbStd);
                copyDirectoryWithEmptyDirs(acctMod, rbMod);

                try {
                    deleteRecursive(acctStd);
                    deleteRecursive(acctMod);
                    if (!stageStd.renameTo(acctStd)) {
                        copyDirectoryWithEmptyDirs(stageStd, acctStd);
                    }
                    if (!stageMod.renameTo(acctMod)) {
                        copyDirectoryWithEmptyDirs(stageMod, acctMod);
                    }
                } catch (Exception swapErr) {
                    deleteRecursive(acctStd);
                    deleteRecursive(acctMod);
                    acctStd.mkdirs();
                    acctMod.mkdirs();
                    try { copyDirectoryWithEmptyDirs(rbStd, acctStd); } catch (Exception ignored) {}
                    try { copyDirectoryWithEmptyDirs(rbMod, acctMod); } catch (Exception ignored) {}
                    if (pre != null) deleteRecursive(pre.directory);
                    throw swapErr;
                } finally {
                    deleteRecursive(rbRoot);
                }

                bumpSaveGeneration(appId, lockedAcct);
                pruneBackupsToLimitForAccount(appId, lockedAcct, 10, null);
                return guestCount;
            } finally {
                deleteRecursive(stageRoot);
            }
        }
    }

    public SaveSummary readSaveSummary(int appId) {
        String acct = currentAccountKey();
        File std = savesDirForAccount(appId, acct, false);
        File mod = savesDirForAccount(appId, acct, true);
        int stdCount = countSaveFilesRecursive(std);
        int modCount = countSaveFilesRecursive(mod);
        long newest = (stdCount + modCount) > 0
                ? Math.max(newestModifiedRecursive(std), newestModifiedRecursive(mod))
                : 0L;
        int backups = listBackupsForAccount(appId, acct).size();
        return new SaveSummary(stdCount, modCount, newest, backups);
    }

    public String formatLocalSaveStatus(int appId) {
        SaveSummary s = readSaveSummary(appId);
        if (s.standardFiles + s.moddedFiles <= 0) {
            return "暂无本机存档";
        }
        if (s.lastModifiedMs > 0) {
            String t = new SimpleDateFormat("HH:mm", Locale.CHINA).format(new Date(s.lastModifiedMs));
            return "已保存到手机 · " + t;
        }
        return "已保存到手机";
    }

    public String formatDetailedSaveSubtitle(int appId) {
        boolean modsOn = isModsMasterEnabled(appId);
        SaveSummary s = readSaveSummary(appId);
        String mode = modsOn ? "Mod 存档" : "原版存档";
        int activeFiles = modsOn ? s.moddedFiles : s.standardFiles;
        if (s.standardFiles + s.moddedFiles <= 0) {
            return mode + " · 开始游戏或导入后自动保存在本机";
        }
        if (s.lastModifiedMs > 0 && activeFiles > 0) {
            String t = new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date(s.lastModifiedMs));
            return mode + " · " + t + " · " + activeFiles + " 个文件";
        }
        int otherFiles = modsOn ? s.standardFiles : s.moddedFiles;
        return mode + " 0 个文件（另一套含 " + otherFiles + " 个文件）";
    }

    public List<BackupEntry> listBackups(int appId) {
        return listBackupsForAccount(appId, currentAccountKey());
    }

    private List<BackupEntry> listBackupsForAccount(int appId, String lockedAcct) {
        List<BackupEntry> rawList = new ArrayList<>();
        File root = backupsDirForAccount(appId, lockedAcct);
        File[] dirs = root.listFiles();
        if (dirs == null) return rawList;
        Arrays.sort(dirs, (a, b) -> b.getName().compareTo(a.getName()));
        for (File d : dirs) {
            if (!d.isDirectory()) continue;
            if (d.getName().endsWith(".partial")) continue;
            BackupManifestSummary summary = readAndVerifyBackupManifestQuick(d, lockedAcct);
            if (summary == null && "local".equals(lockedAcct) && !new File(d, BACKUP_MANIFEST_FILE).exists()) {
                summary = inspectAndSealLegacyLocalBackup(d);
            }
            if (summary == null || summary.fileCount <= 0) continue;
            String kind = d.getName().contains("manual") ? "手动备份" : "替换前自动备份";
            String time = formatBackupTimestampLabel(d);
            rawList.add(new BackupEntry(d.getName(), kind, time, summary.fileCount, summary.totalBytes, d, lockedAcct));
            if (rawList.size() >= 10) break;
        }

        Map<String, Integer> sameSecondCounts = new LinkedHashMap<>();
        for (BackupEntry e : rawList) {
            Integer prev = sameSecondCounts.get(e.timeLabel);
            sameSecondCounts.put(e.timeLabel, prev == null ? 1 : (prev + 1));
        }
        Map<String, Integer> remainingOrdinal = new LinkedHashMap<>(sameSecondCounts);
        List<BackupEntry> out = new ArrayList<>(rawList.size());
        for (BackupEntry e : rawList) {
            int totalWithSameTime = sameSecondCounts.get(e.timeLabel);
            if (totalWithSameTime > 1) {
                int ord = remainingOrdinal.get(e.timeLabel);
                remainingOrdinal.put(e.timeLabel, ord - 1);
                out.add(new BackupEntry(e.id, e.kindLabel, e.timeLabel + " · #" + ord, e.fileCount, e.totalBytes, e.directory, e.accountKey));
            } else {
                out.add(e);
            }
        }
        return out;
    }

    private static String formatBackupTimestampLabel(File backupDir) {
        String name = backupDir != null ? backupDir.getName() : "";
        Matcher m = Pattern.compile("^(\\d{4})(\\d{2})(\\d{2})_(\\d{2})(\\d{2})(\\d{2})(?:_(\\d{3}))?(?:_(\\d{2}))?_(?:manual|auto)$")
                .matcher(name);
        if (m.matches()) {
            String base = m.group(2) + "-" + m.group(3) + " " + m.group(4) + ":" + m.group(5) + ":" + m.group(6);
            String seq = m.group(8);
            return (seq != null && !seq.isEmpty()) ? (base + " #" + seq) : base;
        }
        long ts = backupDir != null ? backupDir.lastModified() : System.currentTimeMillis();
        return new SimpleDateFormat("MM-dd HH:mm:ss", Locale.CHINA).format(new Date(ts));
    }

    private static BackupManifestSummary inspectAndSealLegacyLocalBackup(File backupDir) {
        if (backupDir == null || !backupDir.isDirectory() || backupDir.getName().endsWith(".partial")) return null;
        if (new File(backupDir, BACKUP_MANIFEST_FILE).exists()) return null;
        try {
            List<File> files = new ArrayList<>();
            collectRegularSaveFiles(new File(backupDir, "standard"), files);
            collectRegularSaveFiles(new File(backupDir, "modded"), files);
            if (files.isEmpty()) return null;
            Collections.sort(files, Comparator.comparing(File::getAbsolutePath));
            String prefix = backupDir.getCanonicalPath() + File.separator;
            long totalBytes = 0L;
            Map<String, String> map = new LinkedHashMap<>();
            StringBuilder linesBuf = new StringBuilder();
            for (File f : files) {
                long len = f.length();
                if (len <= 0L || len > MAX_SAVE_SCOPE_BYTES) return null;
                if (f.getName().toLowerCase(Locale.US).endsWith(".json")) {
                    byte[] raw = readFileBytesBounded(f, 16 * 1024 * 1024);
                    if (!isValidStrictJson(raw)) return null;
                }
                totalBytes += len;
                if (totalBytes > MAX_SAVE_ARCHIVE_BYTES) return null;
                String rel = f.getCanonicalPath().substring(prefix.length()).replace('\\', '/');
                String sha = sha256HexLocal(f);
                map.put(rel, len + "\t" + sha);
                linesBuf.append(rel).append('\t').append(len).append('\t').append(sha).append('\n');
            }
            String manifestText = "STEAMUX_BACKUP_V1|local|" + files.size() + "|" + totalBytes + "\n" + linesBuf;
            File tmpMf = new File(backupDir, BACKUP_MANIFEST_FILE + ".tmp");
            File destMf = new File(backupDir, BACKUP_MANIFEST_FILE);
            writeFileString(tmpMf, manifestText);
            if (!tmpMf.renameTo(destMf)) {
                writeFileString(destMf, manifestText);
                deleteRecursive(tmpMf);
            }
            return new BackupManifestSummary("local", files.size(), totalBytes, map);
        } catch (Exception e) {
            return null;
        }
    }

    public BackupEntry createBackup(int appId, boolean manual) throws Exception {
        final String lockedAcct = currentAccountKey();
        synchronized (saveLockFor(appId, lockedAcct)) {
            return createBackupInternalForAccount(appId, lockedAcct, manual, true);
        }
    }

    private BackupEntry createBackupInternal(int appId, boolean manual, boolean pruneOldest) throws Exception {
        return createBackupInternalForAccount(appId, currentAccountKey(), manual, pruneOldest);
    }

    private BackupEntry createBackupInternalForAccount(int appId, String lockedAcct, boolean manual, boolean pruneOldest) throws Exception {
        File std = savesDirForAccount(appId, lockedAcct, false);
        File mod = savesDirForAccount(appId, lockedAcct, true);
        int expectedTotal = countSaveFilesRecursive(std) + countSaveFilesRecursive(mod);
        if (expectedTotal == 0) {
            return null;
        }
        File backupsRoot = backupsDirForAccount(appId, lockedAcct);
        if (!backupsRoot.exists() && !backupsRoot.mkdirs()) {
            throw new java.io.IOException("无法创建备份目录");
        }
        String baseStamp = new SimpleDateFormat("yyyyMMdd_HHmmss_SSS", Locale.US).format(new Date());
        String suffix = manual ? "_manual" : "_auto";
        String id = baseStamp + suffix;
        int seq = 1;
        while (new File(backupsRoot, id).exists() || new File(backupsRoot, id + ".partial").exists()) {
            id = String.format(Locale.US, "%s_%02d%s", baseStamp, seq++, suffix);
        }
        File dest = new File(backupsRoot, id);
        File partialDir = new File(backupsRoot, id + ".partial");
        deleteRecursive(partialDir);
        if (!partialDir.mkdirs()) {
            throw new java.io.IOException("无法初始化临时备份快照目录");
        }

        long totalBytes = 0L;
        int copiedTotal = 0;
        try {
            copyDirectory(std, new File(partialDir, "standard"));
            copyDirectory(mod, new File(partialDir, "modded"));

            List<File> copiedFiles = new ArrayList<>();
            collectRegularSaveFiles(new File(partialDir, "standard"), copiedFiles);
            collectRegularSaveFiles(new File(partialDir, "modded"), copiedFiles);
            copiedTotal = copiedFiles.size();
            if (copiedTotal != expectedTotal || copiedTotal <= 0) {
                throw new java.io.IOException("备份文件数量核验不一致，已中止");
            }

            Collections.sort(copiedFiles, Comparator.comparing(File::getAbsolutePath));
            String partialPrefix = partialDir.getCanonicalPath() + File.separator;
            StringBuilder manifest = new StringBuilder();
            StringBuilder linesBuf = new StringBuilder();
            for (File f : copiedFiles) {
                long len = f.length();
                totalBytes += len;
                String rel = f.getCanonicalPath().substring(partialPrefix.length()).replace('\\', '/');
                String sha = sha256HexLocal(f);
                linesBuf.append(rel).append('\t').append(len).append('\t').append(sha).append('\n');
            }
            manifest.append("STEAMUX_BACKUP_V1|")
                    .append(lockedAcct).append('|')
                    .append(copiedTotal).append('|')
                    .append(totalBytes).append('\n')
                    .append(linesBuf);
            writeFileString(new File(partialDir, BACKUP_MANIFEST_FILE), manifest.toString());

            if (!partialDir.renameTo(dest)) {
                copyDirectory(partialDir, dest);
                deleteRecursive(partialDir);
            }
            if (readAndVerifyBackupManifestQuick(dest, lockedAcct) == null) {
                deleteRecursive(dest);
                throw new java.io.IOException("备份清单落盘校验失败");
            }
        } catch (Exception err) {
            deleteRecursive(partialDir);
            deleteRecursive(dest);
            throw err;
        }

        if (pruneOldest) {
            pruneBackupsToLimitForAccount(appId, lockedAcct, 10, id);
        }

        return new BackupEntry(id, manual ? "手动备份" : "替换前自动备份",
                formatBackupTimestampLabel(dest),
                copiedTotal, totalBytes, dest, lockedAcct);
    }

    private void pruneBackupsToLimit(int appId, int maxSlots) {
        pruneBackupsToLimitForAccount(appId, currentAccountKey(), maxSlots, null);
    }

    private void pruneBackupsToLimitForAccount(int appId, String lockedAcct, int maxSlots, String protectedBackupId) {
        File backupsRoot = backupsDirForAccount(appId, lockedAcct);
        File[] all = backupsRoot.listFiles();
        if (all == null) return;
        List<File> validDirs = new ArrayList<>();
        for (File f : all) {
            if (!f.isDirectory()) continue;
            if (f.getName().endsWith(".partial")) {
                deleteRecursive(f);
                continue;
            }
            if (readAndVerifyBackupManifestQuick(f, lockedAcct) != null) {
                validDirs.add(f);
            }
        }
        if (validDirs.size() <= maxSlots) return;
        Collections.sort(validDirs, (a, b) -> b.getName().compareTo(a.getName()));

        Set<String> keepNames = new HashSet<>();
        if (protectedBackupId != null && !protectedBackupId.isEmpty()) {
            for (File f : validDirs) {
                if (protectedBackupId.equals(f.getName())) {
                    keepNames.add(f.getName());
                    break;
                }
            }
        }
        for (File f : validDirs) {
            if (keepNames.size() >= maxSlots) break;
            keepNames.add(f.getName());
        }
        for (File f : validDirs) {
            if (!keepNames.contains(f.getName())) {
                deleteRecursive(f);
            }
        }
    }

    /**
     * Atomic, account-pinned, manifest-verified restore:
     * 1. Locks accountKey at entry and verifies backup belongs to the exact account & passes full SHA-256 manifest verification;
     * 2. Stages standard/ & modded/ into isolated temporary folder;
     * 3. Re-verifies active accountKey has NOT switched before creating pre-restore safety backup and before committing swap;
     * 4. Protects the restored backup's own slot ID during 10-slot rotation so both the pre-restore snapshot and the restored source remain!
     */
    public void restoreBackup(int appId, BackupEntry entry) throws Exception {
        final String lockedAcct = currentAccountKey();
        if (entry == null || entry.directory == null || !entry.directory.isDirectory()) {
            throw new java.io.IOException("所选备份快照不存在，未改动当前存档");
        }
        if (entry.accountKey != null && !entry.accountKey.equals(lockedAcct)) {
            throw new java.io.IOException("该备份快照属于其他 Steam 账号，已拒绝跨账号恢复");
        }

        synchronized (saveLockFor(appId, lockedAcct)) {
            File expectedBackupsRoot = backupsDirForAccount(appId, lockedAcct);
            String expectedRootPrefix = expectedBackupsRoot.getCanonicalPath() + File.separator;
            if (!entry.directory.getCanonicalPath().startsWith(expectedRootPrefix)) {
                throw new java.io.IOException("备份目录不属于当前登录账号，已拒绝恢复");
            }

            if ("local".equals(lockedAcct) && !new File(entry.directory, BACKUP_MANIFEST_FILE).exists()) {
                inspectAndSealLegacyLocalBackup(entry.directory);
            }
            BackupManifestSummary verifiedManifest = verifyBackupDirectoryFull(entry.directory, lockedAcct);
            File srcStd = new File(entry.directory, "standard");
            File srcMod = new File(entry.directory, "modded");
            int expectedStd = countSaveFilesRecursive(srcStd);
            int expectedMod = countSaveFilesRecursive(srcMod);
            if (expectedStd + expectedMod != verifiedManifest.fileCount || verifiedManifest.fileCount <= 0) {
                throw new java.io.IOException("所选备份快照不完整或已损坏，未改动当前存档");
            }

            File scopeRoot = scopeDirForAccount(appId, lockedAcct);
            File stageRoot = new File(scopeRoot, "restore_stage_" + System.nanoTime());
            File stageStd = new File(stageRoot, "standard");
            File stageMod = new File(stageRoot, "modded");
            stageStd.mkdirs();
            stageMod.mkdirs();

            try {
                if (srcStd.isDirectory()) copyDirectory(srcStd, stageStd);
                if (srcMod.isDirectory()) copyDirectory(srcMod, stageMod);
                if (countSaveFilesRecursive(stageStd) != expectedStd || countSaveFilesRecursive(stageMod) != expectedMod) {
                    throw new java.io.IOException("备份源读取校验未通过，未改动当前存档");
                }

                // Re-verify account has NOT switched mid-restore BEFORE touching live saves or creating backups!
                if (!lockedAcct.equals(currentAccountKey())) {
                    throw new java.io.IOException("恢复期间检测到 Steam 账号已切换，已中止写入以保护各账号存档");
                }

                File liveStd = savesDirForAccount(appId, lockedAcct, false);
                File liveMod = savesDirForAccount(appId, lockedAcct, true);
                int liveCount = countSaveFilesRecursive(liveStd) + countSaveFilesRecursive(liveMod);
                BackupEntry preBackup = null;
                if (liveCount > 0) {
                    preBackup = createBackupInternalForAccount(appId, lockedAcct, false, false);
                    if (preBackup == null || preBackup.fileCount != liveCount) {
                        throw new java.io.IOException("恢复前自动备份失败，已中止恢复以保护当前进度");
                    }
                }

                if (!lockedAcct.equals(currentAccountKey())) {
                    if (preBackup != null) deleteRecursive(preBackup.directory);
                    throw new java.io.IOException("恢复提交前检测到 Steam 账号已切换，已安全回滚");
                }

                File rollbackRoot = new File(scopeRoot, "restore_rollback_" + System.nanoTime());
                File rbStd = new File(rollbackRoot, "standard");
                File rbMod = new File(rollbackRoot, "modded");
                rbStd.mkdirs();
                rbMod.mkdirs();
                copyDirectory(liveStd, rbStd);
                copyDirectory(liveMod, rbMod);

                try {
                    deleteRecursive(liveStd);
                    deleteRecursive(liveMod);
                    liveStd.mkdirs();
                    liveMod.mkdirs();
                    copyDirectory(stageStd, liveStd);
                    copyDirectory(stageMod, liveMod);
                    if (countSaveFilesRecursive(liveStd) != expectedStd || countSaveFilesRecursive(liveMod) != expectedMod) {
                        throw new java.io.IOException("恢复写入核验失败");
                    }
                } catch (Exception swapErr) {
                    deleteRecursive(liveStd);
                    deleteRecursive(liveMod);
                    liveStd.mkdirs();
                    liveMod.mkdirs();
                    try { copyDirectory(rbStd, liveStd); } catch (Exception ignored) {}
                    try { copyDirectory(rbMod, liveMod); } catch (Exception ignored) {}
                    if (preBackup != null) deleteRecursive(preBackup.directory);
                    throw swapErr;
                } finally {
                    deleteRecursive(rollbackRoot);
                }

                bumpSaveGeneration(appId, lockedAcct);
                pruneBackupsToLimitForAccount(appId, lockedAcct, 10, entry.id);
            } finally {
                deleteRecursive(stageRoot);
            }
        }
    }

    public File exportSavesToZip(int appId) throws Exception {
        final String acct = currentAccountKey();
        synchronized (saveLockFor(appId, acct)) {
            File std = savesDirForAccount(appId, acct, false);
            File mod = savesDirForAccount(appId, acct, true);
            if (countSaveFilesRecursive(std) == 0 && countSaveFilesRecursive(mod) == 0) {
                return null;
            }
            String stamp = new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date());
            File outZip = new File(SteaMuxApkFileProvider.sharedDir(appContext), "SteaMux_Saves_" + appId + "_" + stamp + ".zip");
            try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(outZip))) {
                zipDirInto(std, "standard", zos);
                zipDirInto(mod, "modded", zos);
            }
            return outZip;
        }
    }

    public String describeExportableGameAndMods(int appId) {
        synchronized (modsTxLock) {
            File depot = gameDepotDir(appId);
            File modsRoot = new File(gameRoot(appId), "mods");
            if (activeModImportDepth == 0) {
                recoverInterruptedModSwaps(modsRoot);
            }
            boolean hasDepot = hasAnyFiles(depot);
            int modCount = 0;
            File[] modKids = modsRoot.listFiles();
            if (modKids != null) {
                for (File k : modKids) {
                    if (k.isDirectory() && !k.getName().startsWith(".") && !"BepInEx".equalsIgnoreCase(k.getName())) {
                        modCount++;
                    }
                }
            }
            if (hasDepot && modCount > 0) return "含游戏与 " + modCount + " 个 Mod";
            if (hasDepot) return "含游戏目录";
            if (modCount > 0) return "已整理 " + modCount + " 个 Mod";
            return "暂无可导出目录";
        }
    }

    public File exportGameAndModsToZip(int appId) throws Exception {
        synchronized (modsTxLock) {
            File depot = gameDepotDir(appId);
            File modsRoot = new File(gameRoot(appId), "mods");
            if (activeModImportDepth == 0) {
                recoverInterruptedModSwaps(modsRoot);
            }

            List<File> modDirs = new ArrayList<>();
            File[] modKids = modsRoot.listFiles();
            if (modKids != null) {
                Arrays.sort(modKids, Comparator.comparing(File::getName));
                for (File k : modKids) {
                    if (k.isDirectory() && !k.getName().startsWith(".") && !"BepInEx".equalsIgnoreCase(k.getName())) {
                        modDirs.add(k);
                    }
                }
            }

            boolean hasDepot = hasAnyFiles(depot);
            if (!hasDepot && modDirs.isEmpty()) {
                return null;
            }

            String stamp = new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date());
            File sharedDir = SteaMuxApkFileProvider.sharedDir(appContext);
            File outZip = new File(sharedDir, "SteaMux_GameMods_" + appId + "_" + stamp + ".zip");
            File partialZip = new File(sharedDir, outZip.getName() + ".partial");
            deleteRecursive(partialZip);

            Set<String> seenEntries = new HashSet<>();
            int[] writtenCount = new int[]{0};
            try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(partialZip))) {
                for (File modDir : modDirs) {
                    zipFilteredTreeDeduplicated(modDir, modDir, "Mods/" + modDir.getName(), zos, seenEntries, writtenCount, true);
                }
                if (hasDepot) {
                    zipFilteredTreeDeduplicated(depot, depot, "", zos, seenEntries, writtenCount, false);
                }
            } catch (Exception e) {
                deleteRecursive(partialZip);
                throw e;
            }

            if (writtenCount[0] == 0) {
                deleteRecursive(partialZip);
                return null;
            }
            if (outZip.exists()) outZip.delete();
            if (!partialZip.renameTo(outZip)) {
                copyFile(partialZip, outZip);
                deleteRecursive(partialZip);
            }
            return outZip;
        }
    }

    private static void zipFilteredTreeDeduplicated(
            File rootDir,
            File cur,
            String prefix,
            ZipOutputStream zos,
            Set<String> seenLowerPaths,
            int[] writtenCount,
            boolean isModDir
    ) throws Exception {
        File[] kids = cur != null ? cur.listFiles() : null;
        if (kids == null) return;
        Arrays.sort(kids, Comparator.comparing(File::getName));
        String rootAbs = rootDir.getAbsolutePath();
        byte[] buf = new byte[16384];
        for (File k : kids) {
            if (k.isDirectory()) {
                if (isModDir && k.getName().startsWith(".")) continue;
                zipFilteredTreeDeduplicated(rootDir, k, prefix, zos, seenLowerPaths, writtenCount, isModDir);
            } else {
                String fn = k.getName();
                if (fn.endsWith(".partial")) continue;
                if (isModDir && ("steamux-mod.json".equalsIgnoreCase(fn) || ".steamux-mod.json".equalsIgnoreCase(fn))) {
                    continue;
                }
                String abs = k.getAbsolutePath();
                if (!abs.startsWith(rootAbs)) continue;
                String rel = abs.substring(rootAbs.length()).replace('\\', '/');
                while (rel.startsWith("/")) rel = rel.substring(1);
                String entryName = (prefix == null || prefix.isEmpty()) ? rel : (prefix + "/" + rel);
                if (!seenLowerPaths.add(entryName.toLowerCase(Locale.US))) {
                    continue;
                }
                zos.putNextEntry(new java.util.zip.ZipEntry(entryName));
                try (FileInputStream fis = new FileInputStream(k)) {
                    int r;
                    while ((r = fis.read(buf)) != -1) {
                        zos.write(buf, 0, r);
                    }
                }
                zos.closeEntry();
                writtenCount[0]++;
            }
        }
    }

    public ZipSaveInspection inspectSaveZip(Uri uri) throws Exception {
        return inspectSaveZipInternal(uri, null, -1L);
    }

    public ZipSaveInspection inspectSaveZipForAccount(int appId, String expectedAccountKey, Uri uri) throws Exception {
        String acct = (expectedAccountKey != null && !expectedAccountKey.isEmpty()) ? expectedAccountKey : currentAccountKey();
        long gen = currentSaveGeneration(appId, acct);
        File snapDir = new File(appContext.getFilesDir(), "save_snapshots");
        if (!snapDir.exists()) snapDir.mkdirs();
        File snap = new File(snapDir, "save_snap_" + System.nanoTime() + ".bin");
        try {
            return inspectSaveZipInternal(uri, snap, gen);
        } catch (Exception e) {
            deleteRecursive(snap);
            throw e;
        }
    }

    private ZipSaveInspection inspectSaveZipInternal(Uri uri, File snapshotOut, long expectedGen) throws Exception {
        File rawCopy = snapshotOut;
        boolean tempCreatedHere = false;
        if (rawCopy == null) {
            File snapDir = new File(appContext.getFilesDir(), "save_snapshots");
            if (!snapDir.exists()) snapDir.mkdirs();
            rawCopy = new File(snapDir, "inspect_once_" + System.nanoTime() + ".bin");
            tempCreatedHere = true;
        }
        try {
            String streamSha = copyUriToSnapshotWithSha256(uri, rawCopy, MAX_SAVE_ARCHIVE_BYTES + (16L * 1024L * 1024L));
            ZipSaveInspection inspected = inspectSnapshotFile(rawCopy, uri, streamSha, tempCreatedHere ? null : rawCopy, expectedGen);
            if (tempCreatedHere) {
                deleteRecursive(rawCopy);
            }
            return inspected;
        } catch (Exception err) {
            if (tempCreatedHere) {
                deleteRecursive(rawCopy);
            }
            throw err;
        }
    }

    private static ZipSaveInspection inspectSnapshotFile(
            File snapshotFile,
            Uri originalUri,
            String streamSha256,
            File retainedSnapshot,
            long expectedGen
    ) throws Exception {
        String seg = (originalUri != null && originalUri.getLastPathSegment() != null)
                ? new File(originalUri.getLastPathSegment()).getName().toLowerCase(Locale.US)
                : "";
        if (seg.endsWith(".json")) {
            byte[] raw = readFileBytesBounded(snapshotFile, 16 * 1024 * 1024);
            if (!isValidStrictJson(raw)) {
                throw new java.io.IOException("所选 .json 存档文件格式损坏或已截断");
            }
            return new ZipSaveInspection(1, raw.length, false, true, true, false, streamSha256, retainedSnapshot, expectedGen);
        }

        int count = 0;
        long stdTotal = 0L;
        long modTotal = 0L;
        boolean hasModProgress = false;
        boolean hasModConfig = false;
        boolean hasStandard = false;
        boolean structured = false;
        List<String> entryNames = new ArrayList<>();

        try (InputStream in = new FileInputStream(snapshotFile);
             ZipInputStream zis = new ZipInputStream(in)) {
            ZipEntry entry;
            byte[] buf = new byte[8192];
            while ((entry = zis.getNextEntry()) != null) {
                if (entry.isDirectory()) continue;
                String name = entry.getName().replace('\\', '/').replaceAll("^/+", "");
                if (name.isEmpty() || name.contains("..") || name.contains(":")) {
                    throw new java.io.IOException("存档压缩包包含非法越界路径");
                }
                if (name.startsWith("__MACOSX/") || name.endsWith(".DS_Store") || new File(name).getName().startsWith("._")) {
                    continue;
                }
                String lower = name.toLowerCase(Locale.ROOT);
                boolean inMod = false;
                if (lower.startsWith("modded/")) {
                    inMod = true;
                    structured = true;
                    String inner = lower.substring("modded/".length());
                    if (isSaveConfigSidecarName(inner)) {
                        hasModConfig = true;
                    } else {
                        hasModProgress = true;
                    }
                } else if (lower.startsWith("standard/")) {
                    hasStandard = true;
                    structured = true;
                } else {
                    if (isRejectedRootNonSaveName(name)) {
                        throw new java.io.IOException("所选压缩包包含非存档文件：" + name);
                    }
                    hasStandard = true;
                }

                long entryBytes = 0L;
                if (lower.endsWith(".json")) {
                    ByteArrayOutputStream jbos = new ByteArrayOutputStream();
                    int r;
                    while ((r = zis.read(buf)) != -1) {
                        entryBytes += r;
                        if (inMod) {
                            modTotal += r;
                            if (modTotal > MAX_SAVE_SCOPE_BYTES) throw new java.io.IOException("Mod 存档解压体积超出单档位上限");
                        } else {
                            stdTotal += r;
                            if (stdTotal > MAX_SAVE_SCOPE_BYTES) throw new java.io.IOException("原版存档解压体积超出单档位上限");
                        }
                        if (stdTotal + modTotal > MAX_SAVE_ARCHIVE_BYTES) {
                            throw new java.io.IOException("存档解压总体积超出上限");
                        }
                        jbos.write(buf, 0, r);
                    }
                    if (entryBytes <= 0L || !isValidStrictJson(jbos.toByteArray())) {
                        throw new java.io.IOException("压缩包内 JSON 存档文件已截断或格式错误：" + name);
                    }
                } else {
                    int n;
                    while ((n = zis.read(buf)) != -1) {
                        entryBytes += n;
                        if (inMod) {
                            modTotal += n;
                            if (modTotal > MAX_SAVE_SCOPE_BYTES) throw new java.io.IOException("Mod 存档解压体积超出单档位上限");
                        } else {
                            stdTotal += n;
                            if (stdTotal > MAX_SAVE_SCOPE_BYTES) throw new java.io.IOException("原版存档解压体积超出单档位上限");
                        }
                        if (stdTotal + modTotal > MAX_SAVE_ARCHIVE_BYTES) {
                            throw new java.io.IOException("存档解压总体积超出上限");
                        }
                    }
                    if (entryBytes <= 0L) {
                        throw new java.io.IOException("存档压缩包包含空存档文件：" + name);
                    }
                }
                entryNames.add(name);
                count++;
            }
        }

        if (structured) {
            for (String nm : entryNames) {
                String low = nm.toLowerCase(Locale.ROOT);
                if (!low.startsWith("standard/") && !low.startsWith("modded/")) {
                    throw new java.io.IOException("存档压缩包目录结构混杂：" + nm);
                }
            }
        }
        if (count == 0) {
            if (snapshotFile.length() > 0 && snapshotFile.length() <= 16L * 1024L * 1024L) {
                byte[] raw = readFileBytesBounded(snapshotFile, 16 * 1024 * 1024);
                if (isValidStrictJson(raw)) {
                    return new ZipSaveInspection(1, raw.length, false, true, true, false, streamSha256, retainedSnapshot, expectedGen);
                }
            }
            throw new java.io.IOException("所选文件中没有找到有效存档");
        }
        long total = stdTotal + modTotal;
        boolean modConfigOnly = !hasModProgress && hasModConfig;
        return new ZipSaveInspection(count, total, hasModProgress, false, hasStandard, modConfigOnly, streamSha256, retainedSnapshot, expectedGen);
    }

    public int importInspectedSaveZip(int appId, String expectedAccountKey, Uri originalUri, ZipSaveInspection inspected) throws Exception {
        if (inspected == null || inspected.snapshotFile == null || !inspected.snapshotFile.isFile()) {
            throw new java.io.IOException("预览缓存副本不存在，请重新选择存档文件");
        }
        final String lockedAcct = currentAccountKey();
        if (expectedAccountKey != null && !expectedAccountKey.equals(lockedAcct)) {
            inspected.discardSnapshot();
            throw new java.io.IOException("确认期间 Steam 账号已切换，已取消导入以保护各账号存档");
        }
        try {
            String currentSnapSha = sha256HexLocal(inspected.snapshotFile);
            if (inspected.streamSha256 != null && !inspected.streamSha256.equalsIgnoreCase(currentSnapSha)) {
                throw new java.io.IOException("预览缓存校验未通过，已中止导入");
            }
            return commitSaveImportFromSnapshot(appId, lockedAcct, originalUri, inspected.snapshotFile, inspected, inspected.expectedGeneration);
        } finally {
            inspected.discardSnapshot();
        }
    }

    public int importSaveZip(int appId, Uri uri) throws Exception {
        final String lockedAcct = currentAccountKey();
        ZipSaveInspection check = inspectSaveZip(uri);

        File snapDir = new File(appContext.getFilesDir(), "save_snapshots");
        if (!snapDir.exists()) snapDir.mkdirs();
        File snapFile = new File(snapDir, "import_commit_" + System.nanoTime() + ".bin");
        try {
            String secondReadSha = copyUriToSnapshotWithSha256(uri, snapFile, MAX_SAVE_ARCHIVE_BYTES + (16L * 1024L * 1024L));
            if (check.streamSha256 != null && !check.streamSha256.equalsIgnoreCase(secondReadSha)) {
                throw new java.io.IOException("存档源文件在校验与提交期间发生变化，已拒绝导入");
            }
            return commitSaveImportFromSnapshot(appId, lockedAcct, uri, snapFile, check, -1L);
        } finally {
            deleteRecursive(snapFile);
        }
    }

    private int commitSaveImportFromSnapshot(
            int appId,
            String lockedAcct,
            Uri originalUri,
            File verifiedSnapshotFile,
            ZipSaveInspection check,
            long requiredGeneration
    ) throws Exception {
        synchronized (saveLockFor(appId, lockedAcct)) {
            if (!lockedAcct.equals(currentAccountKey())) {
                throw new java.io.IOException("导入期间检测到 Steam 账号已切换，已中止写入");
            }
            if (requiredGeneration >= 0L && currentSaveGeneration(appId, lockedAcct) != requiredGeneration) {
                throw new java.io.IOException("确认期间本机存档已发生变更，请重新选择预览后再导入");
            }

            File scopeRoot = scopeDirForAccount(appId, lockedAcct);
            File liveStd = savesDirForAccount(appId, lockedAcct, false);
            File liveMod = savesDirForAccount(appId, lockedAcct, true);

            File stageRoot = new File(scopeRoot, "save_import_stage_" + System.nanoTime());
            File nextStd = new File(stageRoot, "standard");
            File nextMod = new File(stageRoot, "modded");
            nextStd.mkdirs();
            nextMod.mkdirs();

            boolean modsOn = isModsMasterEnabled(appId);
            int stagedCount = 0;
            try {
                // Clone BOTH liveStd and liveMod INSIDE the per-account lock so concurrent Standard + Mod imports
                // serialize cleanly and never overwrite each other's scope!
                copyDirectoryWithEmptyDirs(liveStd, nextStd);
                copyDirectoryWithEmptyDirs(liveMod, nextMod);

                if (check.singleJsonFile) {
                    byte[] raw = readFileBytesBounded(verifiedSnapshotFile, 16 * 1024 * 1024);
                    if (!isValidStrictJson(raw)) {
                        throw new java.io.IOException("所选 JSON 存档文件已截断或格式无效");
                    }
                    File targetStage = modsOn ? nextMod : nextStd;
                    String fileName = appId == APP_CARD_SURVIVAL ? "AutoSave.json" : "save_imported.json";
                    String rawLast = originalUri != null ? originalUri.getLastPathSegment() : null;
                    if (rawLast != null) {
                        String clean = new File(rawLast).getName();
                        if (clean.toLowerCase(Locale.US).endsWith(".json")) {
                            fileName = clean.replaceAll("[^A-Za-z0-9._\\-]", "_");
                        }
                    }
                    File out = new File(targetStage, fileName);
                    if (out.isDirectory()) {
                        throw new java.io.IOException("目标存档路径与已有目录同名冲突：" + fileName);
                    }
                    try (FileOutputStream fos = new FileOutputStream(out)) {
                        fos.write(raw);
                    }
                    stagedCount = 1;
                } else {
                    try (InputStream in = new FileInputStream(verifiedSnapshotFile);
                         ZipInputStream zis = new ZipInputStream(in)) {
                        ZipEntry entry;
                        byte[] buf = new byte[16384];
                        while ((entry = zis.getNextEntry()) != null) {
                            if (entry.isDirectory()) continue;
                            String norm = entry.getName().replace('\\', '/').replaceAll("^/+", "");
                            if (norm.isEmpty() || norm.contains("..") || norm.contains(":")) {
                                throw new java.io.IOException("存档路径越界");
                            }
                            if (norm.startsWith("__MACOSX/") || norm.endsWith(".DS_Store") || new File(norm).getName().startsWith("._")) {
                                continue;
                            }
                            String lower = norm.toLowerCase(Locale.ROOT);
                            File base = lower.startsWith("modded/")
                                    ? nextMod
                                    : (lower.startsWith("standard/") ? nextStd : ((check.hasModded && !check.hasStandard) ? nextMod : nextStd));
                            String rel = norm.replaceFirst("^(?i)(standard|modded)/", "");
                            if (rel.isEmpty()) continue;
                            File out = new File(base, rel);
                            String canonicalBase = base.getCanonicalPath() + File.separator;
                            if (!out.getCanonicalPath().startsWith(canonicalBase)) {
                                throw new java.io.IOException("存档路径越界");
                            }
                            if (out.isDirectory()) {
                                throw new java.io.IOException("导入文件与现有存档子目录同名冲突：" + norm);
                            }
                            File parent = out.getParentFile();
                            if (parent != null) {
                                if (parent.isFile()) {
                                    throw new java.io.IOException("导入目录与现有存档文件同名冲突：" + norm);
                                }
                                parent.mkdirs();
                            }
                            try (FileOutputStream fos = new FileOutputStream(out)) {
                                int n;
                                while ((n = zis.read(buf)) != -1) fos.write(buf, 0, n);
                            }
                            stagedCount++;
                        }
                    }
                }

                if (stagedCount <= 0) {
                    throw new java.io.IOException("所选文件中没有有效存档内容");
                }

                if (!lockedAcct.equals(currentAccountKey())) {
                    throw new java.io.IOException("导入期间检测到 Steam 账号已切换，已中止写入");
                }

                int prevTotal = countSaveFilesRecursive(liveStd) + countSaveFilesRecursive(liveMod);
                BackupEntry pre = null;
                if (prevTotal > 0) {
                    pre = createBackupInternalForAccount(appId, lockedAcct, false, false);
                    if (pre == null || pre.fileCount != prevTotal) {
                        throw new java.io.IOException("导入前自动备份失败，已中止导入");
                    }
                }

                if (!lockedAcct.equals(currentAccountKey())) {
                    if (pre != null) deleteRecursive(pre.directory);
                    throw new java.io.IOException("导入提交前检测到 Steam 账号已切换，已安全回滚");
                }

                File rbRoot = new File(scopeRoot, "save_import_rb_" + System.nanoTime());
                File rbStd = new File(rbRoot, "standard");
                File rbMod = new File(rbRoot, "modded");
                rbStd.mkdirs();
                rbMod.mkdirs();
                copyDirectoryWithEmptyDirs(liveStd, rbStd);
                copyDirectoryWithEmptyDirs(liveMod, rbMod);

                try {
                    deleteRecursive(liveStd);
                    deleteRecursive(liveMod);
                    if (!nextStd.renameTo(liveStd)) {
                        copyDirectoryWithEmptyDirs(nextStd, liveStd);
                    }
                    if (!nextMod.renameTo(liveMod)) {
                        copyDirectoryWithEmptyDirs(nextMod, liveMod);
                    }
                } catch (Exception swapErr) {
                    deleteRecursive(liveStd);
                    deleteRecursive(liveMod);
                    liveStd.mkdirs();
                    liveMod.mkdirs();
                    try { copyDirectoryWithEmptyDirs(rbStd, liveStd); } catch (Exception ignored) {}
                    try { copyDirectoryWithEmptyDirs(rbMod, liveMod); } catch (Exception ignored) {}
                    if (pre != null) deleteRecursive(pre.directory);
                    throw swapErr;
                } finally {
                    deleteRecursive(rbRoot);
                }

                bumpSaveGeneration(appId, lockedAcct);
                pruneBackupsToLimitForAccount(appId, lockedAcct, 10, null);
                return stagedCount;
            } finally {
                deleteRecursive(stageRoot);
            }
        }
    }

    private String copyUriToSnapshotWithSha256(Uri uri, File snapshotDest, long maxBytes) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        long total = 0L;
        try (InputStream in = appContext.getContentResolver().openInputStream(uri);
             FileOutputStream fos = new FileOutputStream(snapshotDest)) {
            if (in == null) {
                throw new java.io.IOException("无法打开所选存档文件输入流");
            }
            byte[] buf = new byte[16384];
            int n;
            while ((n = in.read(buf)) != -1) {
                total += n;
                if (total > maxBytes) {
                    throw new java.io.IOException("存档文件体积超出安全上限");
                }
                md.update(buf, 0, n);
                fos.write(buf, 0, n);
            }
        }
        byte[] digest = md.digest();
        StringBuilder sb = new StringBuilder(digest.length * 2);
        for (byte b : digest) {
            sb.append(String.format(Locale.US, "%02x", b & 0xff));
        }
        return sb.toString();
    }

    private static byte[] readFileBytesBounded(File file, int maxBytes) throws Exception {
        if (file == null || !file.isFile()) return new byte[0];
        if (file.length() > maxBytes) {
            throw new java.io.IOException("单文件大小超出上限");
        }
        ByteArrayOutputStream bos = new ByteArrayOutputStream((int) Math.max(64L, file.length()));
        try (FileInputStream fis = new FileInputStream(file)) {
            byte[] buf = new byte[8192];
            int n;
            int total = 0;
            while ((n = fis.read(buf)) != -1) {
                total += n;
                if (total > maxBytes) throw new java.io.IOException("单文件大小超出上限");
                bos.write(buf, 0, n);
            }
        }
        return bos.toByteArray();
    }

    private static boolean isSaveConfigSidecarName(String lowerInnerRel) {
        String fname = new File(lowerInnerRel).getName().toLowerCase(Locale.US);
        return "mod_cfg.json".equals(fname)
                || "mod_config.json".equals(fname)
                || "mods-settings.json".equals(fname)
                || "config.json".equals(fname)
                || fname.endsWith(".cfg");
    }

    /**
     * Imports a full game depot ZIP (or Brotato DLC .pck ZIP when additiveMerge == true) into
     * games/<appId>/depot/, running real per-game validation, Unity header retargeting, or multi-DLC merge!
     */
    public String importGameZip(int appId, Uri uri) throws Exception {
        return importGameOrDlcArchive(appId, uri, false);
    }

    public String importBrotatoDlcArchive(Uri uri) throws Exception {
        return importGameOrDlcArchive(APP_BROTATO, uri, true);
    }

    private static final java.util.concurrent.ConcurrentHashMap<String, java.util.concurrent.locks.ReentrantLock> DEPOT_OP_LOCKS =
            new java.util.concurrent.ConcurrentHashMap<>();

    private java.util.concurrent.locks.ReentrantLock depotOpLock(int appId) {
        File root = gameRoot(appId);
        String key;
        try {
            key = root.getCanonicalPath();
        } catch (java.io.IOException e) {
            key = root.getAbsolutePath();
        }
        java.util.concurrent.locks.ReentrantLock existing = DEPOT_OP_LOCKS.get(key);
        if (existing != null) return existing;
        java.util.concurrent.locks.ReentrantLock created = new java.util.concurrent.locks.ReentrantLock();
        java.util.concurrent.locks.ReentrantLock raced = DEPOT_OP_LOCKS.putIfAbsent(key, created);
        return raced != null ? raced : created;
    }

    public boolean isDepotImportInFlight(int appId) {
        java.util.concurrent.locks.ReentrantLock lock = depotOpLock(appId);
        return lock.isLocked() && !lock.isHeldByCurrentThread();
    }

    private String importGameOrDlcArchive(int appId, Uri uri, boolean additiveDlcOnly) throws Exception {
        java.util.concurrent.locks.ReentrantLock lock = depotOpLock(appId);
        if (!lock.tryLock()) {
            throw new java.io.IOException("当前游戏正在执行导入或卸载操作，请等待完成后再试");
        }
        try {
            return importGameOrDlcArchiveLocked(appId, uri, additiveDlcOnly);
        } finally {
            lock.unlock();
        }
    }

    private String importGameOrDlcArchiveLocked(int appId, Uri uri, boolean additiveDlcOnly) throws Exception {
        File root = gameRoot(appId);
        File destDepot = new File(root, "depot");
        File staging = new File(root, additiveDlcOnly ? "dlc_staging" : "depot_staging");
        deleteRecursive(staging);
        staging.mkdirs();

        String rawLast = uri.getLastPathSegment() != null ? new File(uri.getLastPathSegment()).getName() : "";
        int count;
        if (rawLast.toLowerCase(Locale.US).endsWith(".pck")) {
            File outPck = new File(staging, rawLast.replaceAll("[^A-Za-z0-9._\\-]", "_"));
            try (InputStream in = appContext.getContentResolver().openInputStream(uri);
                 FileOutputStream fos = new FileOutputStream(outPck)) {
                byte[] buf = new byte[32768];
                int n;
                while ((n = in.read(buf)) != -1) fos.write(buf, 0, n);
            }
            count = outPck.length() > 0 ? 1 : 0;
        } else {
            count = extractZipUriSafely(uri, staging);
        }

        if (count == 0) {
            deleteRecursive(staging);
            throw new java.io.IOException("所选压缩包或资源文件为空");
        }

        if (additiveDlcOnly && appId == APP_BROTATO) {
            List<File> candidatePcks = new ArrayList<>();
            collectFilesBySuffix(staging, ".pck", candidatePcks);
            Set<String> incomingDlcNames = new java.util.LinkedHashSet<>();
            for (File pck : candidatePcks) {
                String check = inspectGodotPackSummary(pck, 3, 5);
                if (!check.contains("校验通过")) {
                    deleteRecursive(staging);
                    throw new java.io.IOException("压缩包内包含损坏或截断的 .pck 资源文件 (" + pck.getName() + ")：" + check);
                }
                String nm = pck.getName();
                if (nm.equalsIgnoreCase("Brotato.pck")) continue;
                if (!looksLikeBrotatoDlcPck(nm)) {
                    deleteRecursive(staging);
                    throw new java.io.IOException("压缩包内包含无法识别的《土豆兄弟》扩展包文件名：" + nm);
                }
                incomingDlcNames.add(nm.toLowerCase(Locale.US));
            }
            if (incomingDlcNames.isEmpty()) {
                deleteRecursive(staging);
                throw new java.io.IOException("未在本次所选包中检测到有效的《土豆兄弟》Godot 3.5 DLC (.pck) 扩展包");
            }
            List<MergedDlcEntry> merged;
            try {
                merged = commitBrotatoDlcMergeStrict(staging);
            } finally {
                deleteRecursive(staging);
            }
            int actualWritten = 0;
            for (MergedDlcEntry entry : merged) {
                if (incomingDlcNames.contains(entry.fileName.toLowerCase(Locale.US))) {
                    actualWritten++;
                }
            }
            return "本次合并 " + actualWritten + " 个 DLC，当前共 " + merged.size() + " 个 DLC（" + joinDlcTitles(merged) + "）";
        }

        // Validate game-specific payload in staging BEFORE touching destDepot (including APP_STS2!)
        if (appId == APP_STS2) {
            File pck = findFirstFileBySuffix(staging, ".pck");
            File dll = findFirstFileNamed(staging, "sts2.dll");
            if (pck == null || dll == null || !hasPeHeader(dll)
                    || !inspectGodotPackSummary(pck, 4, 5).contains("校验通过")) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含正版《杀戮尖塔 2》Godot 4.5 .pck 与 sts2.dll 本体文件");
            }
        } else if (appId == APP_STARDEW) {
            File sdvDll = findFirstFileNamed(staging, "Stardew Valley.dll");
            File content = findFirstDirNamed(staging, "Content");
            if (sdvDll == null || !hasPeHeader(sdvDll) || content == null || countSaveFilesRecursive(content) <= 0) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含非空正版 Stardew Valley.dll 与非空 Content/ 目录");
            }
        } else if (appId == APP_CARD_SURVIVAL) {
            File csDll = findFirstFileNamed(staging, "Assembly-CSharp.dll");
            File ggm = findFirstFileNamed(staging, "globalgamemanagers");
            if (csDll == null || !hasPeHeader(csDll) || ggm == null) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含 Managed/Assembly-CSharp.dll 与 globalgamemanagers");
            }
            String unityVer = inspectAndRetargetUnityGlobalGameManagers(ggm, runtimeCacheDir(APP_CARD_SURVIVAL));
            if (unityVer == null) {
                deleteRecursive(staging);
                throw new java.io.IOException("globalgamemanagers 非有效的 Unity 2019.4 资源头");
            }
        } else if (appId == APP_BROTATO) {
            List<File> stagedPcks = new ArrayList<>();
            collectFilesBySuffix(staging, ".pck", stagedPcks);
            boolean hasBaseCandidate = false;
            boolean hasCorruptPck = false;
            boolean hasValidBase = false;
            boolean hasValidDlc = false;
            for (File p : stagedPcks) {
                boolean isDlcPck = !p.getName().equalsIgnoreCase("Brotato.pck") && looksLikeBrotatoDlcPck(p.getName());
                if (!isDlcPck) {
                    hasBaseCandidate = true;
                }
                if (!inspectGodotPackSummary(p, 3, 5).contains("校验通过")) {
                    hasCorruptPck = true;
                    continue;
                }
                if (!isDlcPck) {
                    hasValidBase = true;
                } else {
                    hasValidDlc = true;
                }
            }
            if (hasCorruptPck || (hasBaseCandidate && !hasValidBase)
                    || (!hasValidBase && !(hasValidDlc && hasValidBaseGameDepot(APP_BROTATO)))) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含完整有效的 Brotato.pck (Godot 3.5 GDPC v1) 游戏本体且不含损坏的 .pck 文件");
            }
        } else if (appId == APP_DST) {
            File verTxt = findFirstFileNamed(staging, "version.txt");
            File exe = findFirstFileNamed(staging, "dontstarve_steam_x64.exe");
            if (verTxt == null || verTxt.length() <= 0 || exe == null || !hasPeHeader(exe)) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含 data/version.txt 与 bin64/dontstarve_steam_x64.exe");
            }
        }

        if (appId == APP_BROTATO && hasAnyFiles(destDepot)) {
            File mainInStaging = findFirstFileNamed(staging, "Brotato.pck");
            if (mainInStaging == null) {
                // Additive merge when importing a valid DLC-only archive on top of an existing valid Brotato depot!
                List<MergedDlcEntry> dlcs;
                try {
                    dlcs = commitBrotatoDlcMergeStrict(staging);
                } finally {
                    deleteRecursive(staging);
                }
                return "已合并更新 DLC 扩展包（当前共 " + dlcs.size() + " 个 DLC）";
            } else {
                // Preserve any previously imported valid Brotato DLC .pck files in destDepot so importing DLC first
                // and base Brotato.pck second retains all accepted DLC packs!
                List<File> existingPcks = new ArrayList<>();
                collectFilesBySuffix(destDepot, ".pck", existingPcks);
                for (File oldPck : existingPcks) {
                    String nm = oldPck.getName();
                    if (nm.equalsIgnoreCase("Brotato.pck") || !looksLikeBrotatoDlcPck(nm)) continue;
                    if (!inspectGodotPackSummary(oldPck, 3, 5).contains("校验通过")) continue;
                    if (findFirstFileNamed(staging, nm) == null) {
                        String depotPrefix = destDepot.getCanonicalPath() + File.separator;
                        String oldPath = oldPck.getCanonicalPath();
                        File targetCopy = oldPath.startsWith(depotPrefix)
                                ? new File(staging, oldPath.substring(depotPrefix.length()))
                                : new File(staging, nm);
                        if (targetCopy.getParentFile() != null) targetCopy.getParentFile().mkdirs();
                        copyFile(oldPck, targetCopy);
                    }
                }
            }
        }

        commitValidatedDepotSwap(staging, destDepot, appId);
        if (appId == APP_BROTATO) {
            commitBrotatoDlcMergeStrict(null);
        }

        // Remove legacy v1.0.0 game/ folder if migrated to depot/
        File legacy = new File(root, "game");
        if (legacy.isDirectory() && !legacy.equals(destDepot)) {
            deleteRecursive(legacy);
        }

        DepotInspection post = inspectGameDepotAndRuntime(appId);
        return "已通过校验并导入 " + count + " 个文件 · " + post.headline;
    }

    public String getUsedStorageLabel() {
        long used = dirBytesRecursive(new File(appContext.getFilesDir(), "games"));
        return formatBytes(used);
    }

    public String getUsedGameAndModsStorageLabel() {
        File gamesDir = new File(appContext.getFilesDir(), "games");
        File[] appDirs = gamesDir.listFiles();
        long sum = 0L;
        if (appDirs != null) {
            for (File d : appDirs) {
                if (!d.isDirectory()) continue;
                try {
                    int aid = Integer.parseInt(d.getName());
                    sum += measureGameFilesBytes(aid) + measureModsBytes(aid);
                } catch (NumberFormatException ignored) {}
            }
        }
        return formatBytes(sum);
    }

    public String getUsedSavesStorageLabel() {
        File gamesDir = new File(appContext.getFilesDir(), "games");
        File[] appDirs = gamesDir.listFiles();
        long sum = 0L;
        if (appDirs != null) {
            for (File d : appDirs) {
                if (!d.isDirectory()) continue;
                try {
                    int aid = Integer.parseInt(d.getName());
                    sum += measureSavesBytes(aid);
                } catch (NumberFormatException ignored) {}
            }
        }
        return formatBytes(sum);
    }

    private List<File> listDepotTempDirs(File root) {
        List<File> dirs = new ArrayList<>();
        dirs.add(new File(root, "depot_staging"));
        dirs.add(new File(root, "dlc_staging"));
        File[] children = root.listFiles();
        if (children != null) {
            for (File child : children) {
                String nm = child.getName();
                if (nm.startsWith("depot_rollback_") || nm.startsWith("game_rollback_")) {
                    dirs.add(child);
                }
            }
        }
        return dirs;
    }

    public long measureGameFilesBytes(int appId) {
        File root = gameRoot(appId);
        long sum = dirBytesRecursive(new File(root, "depot"))
                + dirBytesRecursive(new File(root, "game"))
                + dirBytesRecursive(new File(root, "runtime-cache"));
        for (File tmp : listDepotTempDirs(root)) {
            sum += dirBytesRecursive(tmp);
        }
        return sum;
    }

    public long measureModsBytes(int appId) {
        return dirBytesRecursive(new File(gameRoot(appId), "mods"));
    }

    public long measureSavesBytes(int appId) {
        File root = gameRoot(appId);
        return dirBytesRecursive(new File(root, "accounts"))
                + dirBytesRecursive(new File(root, "saves"))
                + dirBytesRecursive(new File(root, "backups"));
    }

    private final java.util.Map<Integer, String> verifiedAppFingerprintMap = new java.util.concurrent.ConcurrentHashMap<>();
    private final java.util.Map<Integer, Boolean> verifiedAppOnlineMap = new java.util.concurrent.ConcurrentHashMap<>();

    private String computeVerificationFingerprint(int appId, List<ModItem> currentMods) {
        StringBuilder sb = new StringBuilder();
        sb.append(currentAccountKey()).append('|').append(isInstalled(appId)).append('|');
        List<String> entries = new ArrayList<>();
        if (currentMods != null) {
            for (ModItem m : currentMods) {
                if (m != null) {
                    entries.add(m.id + ":" + m.version + ":" + (m.enabled ? "1" : "0"));
                }
            }
        }
        Collections.sort(entries);
        for (String e : entries) sb.append(e).append(';');
        return sb.toString();
    }

    public void recordVerificationOutcome(int appId, boolean doBase, Set<String> selectedMods, boolean onlineCompared) {
        List<ModItem> allMods = listInstalledMods(appId);
        boolean coversAllMods = true;
        for (ModItem m : allMods) {
            if (selectedMods == null || !selectedMods.contains(m.id)) {
                coversAllMods = false;
                break;
            }
        }
        if (!doBase || !coversAllMods) {
            verifiedAppFingerprintMap.remove(appId);
            verifiedAppOnlineMap.remove(appId);
            return;
        }
        verifiedAppFingerprintMap.put(appId, computeVerificationFingerprint(appId, allMods));
        verifiedAppOnlineMap.put(appId, onlineCompared);
    }

    public String describeVerifiedRightLabel(int appId, List<ModItem> currentMods, boolean uiMarked) {
        if (!uiMarked) return null;
        String recorded = verifiedAppFingerprintMap.get(appId);
        if (recorded == null || !recorded.equals(computeVerificationFingerprint(appId, currentMods))) {
            verifiedAppFingerprintMap.remove(appId);
            verifiedAppOnlineMap.remove(appId);
            return null;
        }
        boolean online = Boolean.TRUE.equals(verifiedAppOnlineMap.get(appId));
        return online ? "已是最新 · 已核验" : "本机文件已核验";
    }

    private static void ensureTreeDeletable(File target, String label) throws java.io.IOException {
        if (target == null || !target.exists()) return;
        File parent = target.getParentFile();
        if (parent != null && parent.exists() && !parent.canWrite()) {
            throw new java.io.IOException(label + "所在上级目录受只读保护，无法删除");
        }
        if (target.isDirectory()) {
            File[] children = target.listFiles();
            if (children == null) {
                throw new java.io.IOException(label + "受系统权限限制，无法读取");
            }
            if (children.length > 0 && !target.canWrite()) {
                throw new java.io.IOException(label + "受只读保护，无法删除");
            }
            for (File child : children) {
                if (child.isDirectory()) {
                    ensureTreeDeletable(child, label);
                }
            }
        }
    }

    private static void ensureTreeDeletableUnchecked(File target, String label) {
        try {
            ensureTreeDeletable(target, label);
        } catch (java.io.IOException e) {
            throw new IllegalStateException(e.getMessage(), e);
        }
    }

    public void ensurePendingModTxReadableLockFree(int appId) throws java.io.IOException {
        File modsDir = new File(gameRoot(appId), "mods");
        File pendingTxFile = new File(modsDir, ".steamux-pending-tx.txt");
        if (pendingTxFile.isFile()) {
            try {
                readFileString(pendingTxFile);
            } catch (Exception unreadableEx) {
                throw new java.io.IOException(MOD_RECOVERY_PENDING_MESSAGE);
            }
        }
    }

    public void ensureAccountSavesDeletable(int appId, String expectedAccountKey) throws java.io.IOException {
        String pinnedAcct = "local".equals(expectedAccountKey) ? "local" : sanitizeFolderId(expectedAccountKey);
        ensureTreeDeletable(savesDirForAccount(appId, pinnedAcct, false), "原版存档目录");
        ensureTreeDeletable(savesDirForAccount(appId, pinnedAcct, true), "Mod 存档目录");
        ensureTreeDeletable(backupsDirForAccount(appId, pinnedAcct), "备份快照目录");
        if ("local".equals(pinnedAcct)) {
            ensureTreeDeletable(new File(gameRoot(appId), "saves"), "访客存档目录");
            ensureTreeDeletable(new File(gameRoot(appId), "backups"), "访客快照目录");
        }
    }

    public void preflightCleanupSelection(int appId, boolean clearMods, boolean clearSaves, String expectedAccountKey)
            throws java.io.IOException {
        if (isDepotImportInFlight(appId)) {
            throw new java.io.IOException("当前游戏正在导入资源文件，请等待导入完成后再卸载");
        }
        if (clearSaves) {
            verifySaveDeleteTargetMatches(expectedAccountKey);
            ensureAccountSavesDeletable(appId, expectedAccountKey);
        }
        if (clearMods) {
            ensurePendingModTxReadableLockFree(appId);
            ensureTreeDeletable(new File(gameRoot(appId), "mods"), "模组目录");
        }
        File root = gameRoot(appId);
        ensureTreeDeletable(new File(root, "depot"), "游戏本体目录");
        ensureTreeDeletable(new File(root, "game"), "游戏目录");
        ensureTreeDeletable(new File(root, "runtime-cache"), "运行缓存目录");
        for (File tmp : listDepotTempDirs(root)) {
            ensureTreeDeletable(tmp, "导入暂存与回滚目录");
        }
    }

    public long clearModsVerifiedForUninstall(int appId, boolean verifyAccount, String expectedAccountKey)
            throws java.io.IOException {
        synchronized (modsTxLock) {
            if (verifyAccount) {
                verifySaveDeleteTargetMatches(expectedAccountKey);
            }
            return clearAllMods(appId);
        }
    }

    /**
     * Deletes downloaded/imported game depot, DLC packs, and runtime cache for appId while keeping
     * all account saves, backups, and installed mods untouched.
     */
    public long uninstallGameFilesKeepSaves(int appId) {
        java.util.concurrent.locks.ReentrantLock lock = depotOpLock(appId);
        if (!lock.tryLock()) {
            throw new IllegalStateException("当前游戏正在导入资源文件，请等待导入完成后再卸载");
        }
        try {
            File root = gameRoot(appId);
            File depot = new File(root, "depot");
            File gameDir = new File(root, "game");
            File rtCache = new File(root, "runtime-cache");
            List<File> tempDirs = listDepotTempDirs(root);
            ensureTreeDeletableUnchecked(depot, "游戏本体目录");
            ensureTreeDeletableUnchecked(gameDir, "游戏目录");
            ensureTreeDeletableUnchecked(rtCache, "运行缓存目录");
            for (File tmp : tempDirs) {
                ensureTreeDeletableUnchecked(tmp, "导入暂存与回滚目录");
            }
            long before = measureGameFilesBytes(appId);
            deleteRecursive(depot);
            deleteRecursive(gameDir);
            deleteRecursive(rtCache);
            for (File tmp : tempDirs) {
                deleteRecursive(tmp);
            }
            File dlcManifest = new File(root, MERGED_DLC_MANIFEST_NAME);
            if (dlcManifest.exists() && !dlcManifest.delete()) {
                throw new IllegalStateException("DLC 合并清单受只读保护，无法删除");
            }
            long after = measureGameFilesBytes(appId);
            boolean tempStillExists = false;
            for (File tmp : listDepotTempDirs(root)) {
                if (tmp.exists()) {
                    tempStillExists = true;
                    break;
                }
            }
            if (depot.exists() || gameDir.exists() || rtCache.exists() || tempStillExists || after > 0L) {
                throw new IllegalStateException("游戏本体文件受系统保护，未能完全删除");
            }
            verifiedAppFingerprintMap.remove(appId);
            verifiedAppOnlineMap.remove(appId);
            return Math.max(0L, before - after);
        } finally {
            lock.unlock();
        }
    }

    /**
     * Removes all installed mods and resets per-mod flags for appId while keeping game depot and saves intact.
     */
    public long clearAllMods(int appId) {
        synchronized (modsTxLock) {
            File modsRoot = new File(gameRoot(appId), "mods");
            if (activeModImportDepth == 0 && recoverInterruptedModSwaps(modsRoot) == ModSwapRecoveryStatus.WAITING_RECOVERY) {
                throw new IllegalStateException(MOD_RECOVERY_PENDING_MESSAGE);
            }
            ensureTreeDeletableUnchecked(modsRoot, "模组目录");
            long before = dirBytesRecursive(modsRoot);
            deleteRecursive(modsRoot);
            if (modsRoot.exists()) {
                throw new IllegalStateException("模组目录受系统保护，未能完全清空");
            }
            if (prefs != null) {
                SharedPreferences.Editor ed = prefs.edit();
                String prefix = "mod_on_" + appId + "_";
                for (String k : new ArrayList<>(prefs.getAll().keySet())) {
                    if (k != null && k.startsWith(prefix)) {
                        ed.remove(k);
                    }
                }
                ed.putBoolean("mods_master_" + appId, false);
                ed.apply();
            }
            verifiedAppFingerprintMap.remove(appId);
            verifiedAppOnlineMap.remove(appId);
            File rtCache = new File(gameRoot(appId), "runtime-cache");
            File activeIdx = new File(rtCache, "active-mods.tsv");
            if (activeIdx.exists()) {
                //noinspection ResultOfMethodCallIgnored
                activeIdx.delete();
            }
            if (appId == APP_CARD_SURVIVAL) {
                syncCsffBepInExPlugins();
            } else if (appId == APP_DST) {
                if (isInstalled(APP_DST)) {
                    stageDstModOverridesLua();
                } else {
                    File lua = new File(rtCache, "modoverrides.lua");
                    if (lua.exists()) {
                        //noinspection ResultOfMethodCallIgnored
                        lua.delete();
                    }
                }
            }
            File[] rtLeft = rtCache.listFiles();
            if (rtLeft != null && rtLeft.length == 0) {
                //noinspection ResultOfMethodCallIgnored
                rtCache.delete();
            }
            return Math.max(0L, before - dirBytesRecursive(modsRoot));
        }
    }

    public static final class SaveDeleteTarget {
        public final boolean verified;
        public final String accountKey;
        public final String displayLabel;
        public final String blockReason;

        public SaveDeleteTarget(boolean verified, String accountKey, String displayLabel, String blockReason) {
            this.verified = verified;
            this.accountKey = accountKey;
            this.displayLabel = displayLabel;
            this.blockReason = blockReason;
        }
    }

    public SaveDeleteTarget resolveVerifiedSaveDeleteTarget() {
        synchronized (STEAM_SESSION_LOCK) {
            int st = getSteamAuthState();
            if (st == STEAM_AUTH_TEMPORARILY_LOCKED) {
                return new SaveDeleteTarget(false, null, "凭据库受锁保护",
                        "系统凭据库当前受锁保护，无法确认账号身份，已禁止删除存档以防误删。");
            }
            if (st == STEAM_AUTH_SAVED_PERSISTENT || st == STEAM_AUTH_SESSION_ONLY) {
                String sid = getSteamId64();
                if (sid == null || sid.length() < 15) {
                    return new SaveDeleteTarget(false, null, "账号待核实",
                            "当前无法确认已登录账号的 SteamID，已禁止删除存档以保护数据。");
                }
                for (int i = 0; i < sid.length(); i++) {
                    if (!Character.isDigit(sid.charAt(i))) {
                        return new SaveDeleteTarget(false, null, "账号待核实",
                                "当前 SteamID 格式异常，已禁止删除存档以保护数据。");
                    }
                }
                String acctKey = sanitizeFolderId(sid);
                return new SaveDeleteTarget(true, acctKey, getSteamAccountLabel() + " (" + acctKey + ")", null);
            }
            SteaMuxKeystoreVault.ReadResult v2Res = vault.readSecretWithStatus(STEAM_SESSION_V2_KEY);
            SteaMuxKeystoreVault.ReadResult sidRes = vault.readSecretWithStatus("steam_id64");
            SteaMuxKeystoreVault.ReadResult rtRes = vault.readSecretWithStatus("steam_refresh_token");
            SteaMuxKeystoreVault.ReadResult ckRes = vault.readSecretWithStatus("steam_login_secure");
            if (v2Res.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND
                    || sidRes.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND
                    || rtRes.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND
                    || ckRes.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND) {
                return new SaveDeleteTarget(false, null, "凭据待核实",
                        "检测到未解锁或残缺的登录凭据，已禁止删除存档以保护数据。");
            }
            return new SaveDeleteTarget(true, "local", "未登录访客槽位", null);
        }
    }

    public void verifySaveDeleteTargetMatches(String expectedAccountKey) throws java.io.IOException {
        if (expectedAccountKey == null || expectedAccountKey.trim().isEmpty()) {
            throw new java.io.IOException("未提供经过确认的账号标识，已中止删除存档。");
        }
        SaveDeleteTarget live = resolveVerifiedSaveDeleteTarget();
        if (!live.verified || !expectedAccountKey.equals(live.accountKey)) {
            throw new java.io.IOException(live.blockReason != null
                    ? live.blockReason
                    : "当前账号状态已变更，已中止删除存档以保护其他账号数据。");
        }
    }

    public long measureSavesBytesForAccount(int appId, String accountKey) {
        if (accountKey == null || accountKey.trim().isEmpty()) {
            return 0L;
        }
        String key = "local".equals(accountKey) ? "local" : sanitizeFolderId(accountKey);
        if ("local".equals(key)) {
            return dirBytesRecursive(new File(gameRoot(appId), "saves"))
                    + dirBytesRecursive(new File(gameRoot(appId), "backups"));
        }
        return dirBytesRecursive(scopeDirForAccount(appId, key));
    }

    /**
     * Deletes local saves & backup snapshots ONLY for the explicitly confirmed expectedAccountKey,
     * failing closed if the active account switched or if credentials are temporarily locked.
     */
    public long clearAccountSavesVerified(int appId, String expectedAccountKey) throws java.io.IOException {
        verifySaveDeleteTargetMatches(expectedAccountKey);
        final String pinnedAcct = "local".equals(expectedAccountKey) ? "local" : sanitizeFolderId(expectedAccountKey);
        synchronized (saveLockFor(appId, pinnedAcct)) {
            verifySaveDeleteTargetMatches(pinnedAcct);
            ensureAccountSavesDeletable(appId, pinnedAcct);
            File std = savesDirForAccount(appId, pinnedAcct, false);
            File mod = savesDirForAccount(appId, pinnedAcct, true);
            File bak = backupsDirForAccount(appId, pinnedAcct);
            long before = dirBytesRecursive(std) + dirBytesRecursive(mod) + dirBytesRecursive(bak);
            deleteRecursive(std);
            deleteRecursive(mod);
            deleteRecursive(bak);
            long after = dirBytesRecursive(std) + dirBytesRecursive(mod) + dirBytesRecursive(bak);
            if (std.exists() || mod.exists() || bak.exists() || after > 0L) {
                throw new java.io.IOException("本机存档或快照目录受只读保护，未能完成删除");
            }
            long freed = Math.max(0L, before - after);
            if ("local".equals(pinnedAcct)) {
                File legSaves = new File(gameRoot(appId), "saves");
                File legBaks = new File(gameRoot(appId), "backups");
                long legBefore = dirBytesRecursive(legSaves) + dirBytesRecursive(legBaks);
                deleteRecursive(legSaves);
                deleteRecursive(legBaks);
                long legAfter = dirBytesRecursive(legSaves) + dirBytesRecursive(legBaks);
                if (legSaves.exists() || legBaks.exists() || legAfter > 0L) {
                    throw new java.io.IOException("访客存档或快照目录受只读保护，未能完成删除");
                }
                freed += Math.max(0L, legBefore - legAfter);
            }
            bumpSaveGeneration(appId, pinnedAcct);
            return freed;
        }
    }

    public String getFreeStorageLabel() {
        try {
            StatFs stat = new StatFs(appContext.getFilesDir().getAbsolutePath());
            return formatBytes(stat.getAvailableBytes());
        } catch (Exception e) {
            return "充足";
        }
    }

    public static String formatBytes(long bytes) {
        if (bytes >= 1024L * 1024L * 1024L) {
            return String.format(Locale.US, "%.2f GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }
        if (bytes >= 1024L * 1024L) {
            return String.format(Locale.US, "%.1f MB", bytes / (1024.0 * 1024.0));
        }
        if (bytes >= 1024L) {
            return String.format(Locale.US, "%d KB", bytes / 1024L);
        }
        return bytes + " B";
    }

    // =========================================================================
    // File & Binary Inspection Utilities
    // =========================================================================
    public static boolean hasPeHeader(File f) {
        if (f == null || !f.isFile() || f.length() < 2) return false;
        try (FileInputStream fis = new FileInputStream(f)) {
            int b0 = fis.read();
            int b1 = fis.read();
            return b0 == 0x4D && b1 == 0x5A;
        } catch (Exception e) {
            return false;
        }
    }

    private static File findFirstFileNamed(File dir, String exactName) {
        if (dir == null || !dir.isDirectory()) return null;
        File[] list = dir.listFiles();
        if (list == null) return null;
        for (File f : list) {
            if (f.isFile() && f.getName().equalsIgnoreCase(exactName)) return f;
        }
        for (File f : list) {
            if (f.isDirectory()) {
                File sub = findFirstFileNamed(f, exactName);
                if (sub != null) return sub;
            }
        }
        return null;
    }

    private static File findFirstDirNamed(File dir, String exactName) {
        if (dir == null || !dir.isDirectory()) return null;
        File[] list = dir.listFiles();
        if (list == null) return null;
        for (File f : list) {
            if (f.isDirectory() && f.getName().equalsIgnoreCase(exactName)) return f;
        }
        for (File f : list) {
            if (f.isDirectory()) {
                File sub = findFirstDirNamed(f, exactName);
                if (sub != null) return sub;
            }
        }
        return null;
    }

    private static File findFirstFileBySuffix(File dir, String suffixLower) {
        if (dir == null || !dir.isDirectory()) return null;
        File[] list = dir.listFiles();
        if (list == null) return null;
        for (File f : list) {
            if (f.isFile() && f.getName().toLowerCase(Locale.US).endsWith(suffixLower)) return f;
        }
        for (File f : list) {
            if (f.isDirectory()) {
                File sub = findFirstFileBySuffix(f, suffixLower);
                if (sub != null) return sub;
            }
        }
        return null;
    }

    private static File findPrimaryNonDlcPck(File dir) {
        List<File> pcks = new ArrayList<>();
        collectFilesBySuffix(dir, ".pck", pcks);
        for (File f : pcks) {
            if (!looksLikeBrotatoDlcPck(f.getName())) return f;
        }
        return null;
    }

    private static void collectFilesBySuffix(File dir, String suffixLower, List<File> out) {
        if (dir == null || !dir.isDirectory()) return;
        File[] list = dir.listFiles();
        if (list == null) return;
        for (File f : list) {
            if (f.isDirectory()) collectFilesBySuffix(f, suffixLower, out);
            else if (f.getName().toLowerCase(Locale.US).endsWith(suffixLower)) out.add(f);
        }
    }

    private static int countFilesWithSuffix(File dir, String suffixLower) {
        List<File> out = new ArrayList<>();
        collectFilesBySuffix(dir, suffixLower, out);
        return out.size();
    }

    private byte[] readUriBytesBounded(Uri uri, int maxBytes) throws Exception {
        try (InputStream in = appContext.getContentResolver().openInputStream(uri);
             ByteArrayOutputStream bos = new ByteArrayOutputStream()) {
            if (in == null) throw new java.io.IOException("无法读取所选文件");
            byte[] buf = new byte[16384];
            int total = 0;
            int n;
            while ((n = in.read(buf)) != -1) {
                total += n;
                if (total > maxBytes) throw new java.io.IOException("文件超出大小限制");
                bos.write(buf, 0, n);
            }
            return bos.toByteArray();
        }
    }

    private static byte[] readAllBytesBounded(File file, int maxBytes) throws Exception {
        try (FileInputStream fis = new FileInputStream(file);
             ByteArrayOutputStream bos = new ByteArrayOutputStream((int) Math.min(file.length(), maxBytes))) {
            byte[] buf = new byte[32768];
            int total = 0;
            int n;
            while ((n = fis.read(buf)) != -1) {
                total += n;
                if (total > maxBytes) throw new java.io.IOException("File too large");
                bos.write(buf, 0, n);
            }
            return bos.toByteArray();
        }
    }

    private int extractZipUriSafely(Uri uri, File targetDir) throws Exception {
        int count = 0;
        String canonicalRoot = targetDir.getCanonicalPath() + File.separator;
        try (InputStream in = appContext.getContentResolver().openInputStream(uri);
             ZipInputStream zis = new ZipInputStream(in)) {
            ZipEntry e;
            byte[] buf = new byte[32768];
            while ((e = zis.getNextEntry()) != null) {
                if (e.isDirectory()) continue;
                String rel = e.getName().replace('\\', '/').replaceAll("^/+", "");
                if (rel.contains("..")) continue;
                File out = new File(targetDir, rel);
                if (!out.getCanonicalPath().startsWith(canonicalRoot)) continue;
                out.getParentFile().mkdirs();
                try (FileOutputStream fos = new FileOutputStream(out)) {
                    int n;
                    while ((n = zis.read(buf)) != -1) fos.write(buf, 0, n);
                }
                count++;
            }
        }
        return count;
    }

    private static void zipDirInto(File dir, String prefix, ZipOutputStream zos) throws Exception {
        File[] files = dir.listFiles();
        if (files == null) return;
        byte[] buf = new byte[16384];
        for (File f : files) {
            String entryPath = prefix + "/" + f.getName();
            if (f.isDirectory()) {
                zipDirInto(f, entryPath, zos);
            } else {
                zos.putNextEntry(new ZipEntry(entryPath));
                try (FileInputStream fis = new FileInputStream(f)) {
                    int n;
                    while ((n = fis.read(buf)) != -1) zos.write(buf, 0, n);
                }
                zos.closeEntry();
            }
        }
    }

    private static final class BackupManifestSummary {
        final String accountKey;
        final int fileCount;
        final long totalBytes;
        final Map<String, String> entriesByRelPath;

        BackupManifestSummary(String accountKey, int fileCount, long totalBytes, Map<String, String> entriesByRelPath) {
            this.accountKey = accountKey;
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.entriesByRelPath = entriesByRelPath;
        }
    }

    private static BackupManifestSummary readAndVerifyBackupManifestQuick(File backupDir, String expectedAccountKey) {
        if (backupDir == null || !backupDir.isDirectory() || backupDir.getName().endsWith(".partial")) return null;
        File mf = new File(backupDir, BACKUP_MANIFEST_FILE);
        if (!mf.isFile()) return null;
        try {
            String raw = readFileString(mf);
            String[] lines = raw.split("\\r?\\n");
            if (lines.length < 2 || !lines[0].startsWith("STEAMUX_BACKUP_V1|")) return null;
            String[] hdr = lines[0].split("\\|", -1);
            if (hdr.length < 4) return null;
            String acct = hdr[1];
            if (expectedAccountKey != null && !expectedAccountKey.equals(acct)) return null;
            int expectedCount = Integer.parseInt(hdr[2]);
            long expectedBytes = Long.parseLong(hdr[3]);
            if (expectedCount <= 0) return null;

            Map<String, String> map = new LinkedHashMap<>();
            for (int i = 1; i < lines.length; i++) {
                String ln = lines[i].trim();
                if (ln.isEmpty()) continue;
                String[] cols = ln.split("\\t", -1);
                if (cols.length < 3) return null;
                File target = new File(backupDir, cols[0].replace('/', File.separatorChar));
                long expectedLen = Long.parseLong(cols[1]);
                if (!target.isFile() || target.length() != expectedLen) return null;
                map.put(cols[0], cols[1] + "\t" + cols[2]);
            }
            if (map.size() != expectedCount) return null;
            int actualCount = countSaveFilesRecursive(new File(backupDir, "standard"))
                    + countSaveFilesRecursive(new File(backupDir, "modded"));
            if (actualCount != expectedCount) return null;
            return new BackupManifestSummary(acct, expectedCount, expectedBytes, map);
        } catch (Exception e) {
            return null;
        }
    }

    private static BackupManifestSummary verifyBackupDirectoryFull(File backupDir, String expectedAccountKey) throws Exception {
        BackupManifestSummary quick = readAndVerifyBackupManifestQuick(backupDir, expectedAccountKey);
        if (quick == null) {
            throw new java.io.IOException("备份快照清单缺失、文件不完整或内容已变动，已拒绝恢复");
        }
        for (Map.Entry<String, String> e : quick.entriesByRelPath.entrySet()) {
            File f = new File(backupDir, e.getKey().replace('/', File.separatorChar));
            String[] parts = e.getValue().split("\\t", -1);
            long expectedLen = Long.parseLong(parts[0]);
            String expectedSha = parts[1];
            if (!f.isFile() || f.length() != expectedLen) {
                throw new java.io.IOException("备份文件缺失或字节长度不匹配：" + e.getKey());
            }
            String actualSha = sha256HexLocal(f);
            if (!expectedSha.equalsIgnoreCase(actualSha)) {
                throw new java.io.IOException("备份文件 SHA-256 完整性校验失败：" + e.getKey());
            }
        }
        return quick;
    }

    private static String sha256HexLocal(File file) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (FileInputStream fis = new FileInputStream(file)) {
            byte[] buf = new byte[16384];
            int n;
            while ((n = fis.read(buf)) != -1) {
                md.update(buf, 0, n);
            }
        }
        byte[] digest = md.digest();
        StringBuilder sb = new StringBuilder(digest.length * 2);
        for (byte b : digest) {
            sb.append(String.format(Locale.US, "%02x", b & 0xff));
        }
        return sb.toString();
    }

    private static boolean isRejectedRootNonSaveName(String relPath) {
        String name = new File(relPath).getName().toLowerCase(Locale.US);
        if (name.startsWith("readme") || name.startsWith("license") || name.startsWith("changelog") || name.startsWith("notes.")) {
            return true;
        }
        return name.endsWith(".dll") || name.endsWith(".exe") || name.endsWith(".pck")
                || name.endsWith(".apk") || name.endsWith(".ipa") || name.endsWith(".so")
                || name.endsWith(".md") || name.endsWith(".sh") || name.endsWith(".bat");
    }

    /**
     * Self-contained strict RFC-8259 JSON object/array validator (zero org.json dependency so standalone JDK tests work).
     */
    public static boolean isValidStrictJson(byte[] raw) {
        if (raw == null || raw.length < 2) return false;
        String s;
        try {
            int off = (raw.length >= 3 && (raw[0] & 0xFF) == 0xEF && (raw[1] & 0xFF) == 0xBB && (raw[2] & 0xFF) == 0xBF) ? 3 : 0;
            s = new String(raw, off, raw.length - off, StandardCharsets.UTF_8);
        } catch (Exception e) {
            return false;
        }
        int[] idx = new int[]{0};
        skipJsonWs(s, idx);
        if (idx[0] >= s.length()) return false;
        char first = s.charAt(idx[0]);
        if (first != '{' && first != '[') return false;
        if (!parseJsonValue(s, idx, 0)) return false;
        skipJsonWs(s, idx);
        return idx[0] == s.length();
    }

    private static void skipJsonWs(String s, int[] idx) {
        while (idx[0] < s.length()) {
            char c = s.charAt(idx[0]);
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n') idx[0]++;
            else break;
        }
    }

    private static boolean parseJsonValue(String s, int[] idx, int depth) {
        if (depth > 256) return false;
        skipJsonWs(s, idx);
        if (idx[0] >= s.length()) return false;
        char c = s.charAt(idx[0]);
        if (c == '{') {
            idx[0]++;
            skipJsonWs(s, idx);
            if (idx[0] < s.length() && s.charAt(idx[0]) == '}') {
                idx[0]++;
                return true;
            }
            while (true) {
                skipJsonWs(s, idx);
                if (!parseJsonString(s, idx)) return false;
                skipJsonWs(s, idx);
                if (idx[0] >= s.length() || s.charAt(idx[0]) != ':') return false;
                idx[0]++;
                if (!parseJsonValue(s, idx, depth + 1)) return false;
                skipJsonWs(s, idx);
                if (idx[0] >= s.length()) return false;
                char sep = s.charAt(idx[0]);
                if (sep == '}') {
                    idx[0]++;
                    return true;
                }
                if (sep != ',') return false;
                idx[0]++;
            }
        }
        if (c == '[') {
            idx[0]++;
            skipJsonWs(s, idx);
            if (idx[0] < s.length() && s.charAt(idx[0]) == ']') {
                idx[0]++;
                return true;
            }
            while (true) {
                if (!parseJsonValue(s, idx, depth + 1)) return false;
                skipJsonWs(s, idx);
                if (idx[0] >= s.length()) return false;
                char sep = s.charAt(idx[0]);
                if (sep == ']') {
                    idx[0]++;
                    return true;
                }
                if (sep != ',') return false;
                idx[0]++;
            }
        }
        if (c == '"') return parseJsonString(s, idx);
        if (c == 't') {
            if (s.startsWith("true", idx[0])) { idx[0] += 4; return true; }
            return false;
        }
        if (c == 'f') {
            if (s.startsWith("false", idx[0])) { idx[0] += 5; return true; }
            return false;
        }
        if (c == 'n') {
            if (s.startsWith("null", idx[0])) { idx[0] += 4; return true; }
            return false;
        }
        if (c == '-' || (c >= '0' && c <= '9')) return parseJsonNumber(s, idx);
        return false;
    }

    private static boolean parseJsonString(String s, int[] idx) {
        if (idx[0] >= s.length() || s.charAt(idx[0]) != '"') return false;
        idx[0]++;
        while (idx[0] < s.length()) {
            char c = s.charAt(idx[0]++);
            if (c == '"') return true;
            if (c < 0x20) return false;
            if (c == '\\') {
                if (idx[0] >= s.length()) return false;
                char esc = s.charAt(idx[0]++);
                if (esc == 'u') {
                    if (idx[0] + 4 > s.length()) return false;
                    for (int k = 0; k < 4; k++) {
                        char h = s.charAt(idx[0]++);
                        boolean hex = (h >= '0' && h <= '9') || (h >= 'a' && h <= 'f') || (h >= 'A' && h <= 'F');
                        if (!hex) return false;
                    }
                } else if (esc != '"' && esc != '\\' && esc != '/' && esc != 'b'
                        && esc != 'f' && esc != 'n' && esc != 'r' && esc != 't') {
                    return false;
                }
            }
        }
        return false;
    }

    private static boolean parseJsonNumber(String s, int[] idx) {
        int n = s.length();
        if (s.charAt(idx[0]) == '-') idx[0]++;
        if (idx[0] >= n) return false;
        char d = s.charAt(idx[0]);
        if (d == '0') {
            idx[0]++;
        } else if (d >= '1' && d <= '9') {
            while (idx[0] < n && s.charAt(idx[0]) >= '0' && s.charAt(idx[0]) <= '9') idx[0]++;
        } else {
            return false;
        }
        if (idx[0] < n && s.charAt(idx[0]) == '.') {
            idx[0]++;
            if (idx[0] >= n || s.charAt(idx[0]) < '0' || s.charAt(idx[0]) > '9') return false;
            while (idx[0] < n && s.charAt(idx[0]) >= '0' && s.charAt(idx[0]) <= '9') idx[0]++;
        }
        if (idx[0] < n && (s.charAt(idx[0]) == 'e' || s.charAt(idx[0]) == 'E')) {
            idx[0]++;
            if (idx[0] < n && (s.charAt(idx[0]) == '+' || s.charAt(idx[0]) == '-')) idx[0]++;
            if (idx[0] >= n || s.charAt(idx[0]) < '0' || s.charAt(idx[0]) > '9') return false;
            while (idx[0] < n && s.charAt(idx[0]) >= '0' && s.charAt(idx[0]) <= '9') idx[0]++;
        }
        return true;
    }

    private void commitValidatedDepotSwap(File staging, File dest, int appId) throws Exception {
        File parent = dest.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        File rollback = new File(parent, dest.getName() + "_rollback_" + System.nanoTime());
        deleteRecursive(rollback);
        boolean hadLive = dest.exists();
        if (hadLive && !dest.renameTo(rollback)) {
            copyDirectoryWithEmptyDirs(dest, rollback);
            deleteRecursive(dest);
        }
        try {
            if (!staging.renameTo(dest)) {
                copyDirectoryWithEmptyDirs(staging, dest);
                deleteRecursive(staging);
            }
            // Keep rollback alive UNTIL final post-swap integrity check succeeds!
            if (!hasValidBaseGameDepot(appId)) {
                throw new java.io.IOException("导入后本体完整性核验未通过");
            }
        } catch (Exception swapErr) {
            deleteRecursive(staging);
            deleteRecursive(dest);
            if (hadLive && rollback.exists()) {
                if (!rollback.renameTo(dest)) {
                    try { copyDirectoryWithEmptyDirs(rollback, dest); } catch (Exception ignored) {}
                }
            }
            throw swapErr;
        } finally {
            deleteRecursive(rollback);
        }
    }

    private static void copyDirectoryWithEmptyDirs(File src, File dst) throws Exception {
        if (src == null || !src.isDirectory()) return;
        if (dst.isFile()) {
            throw new java.io.IOException("目标路径已被同名文件占用：" + dst.getName());
        }
        dst.mkdirs();
        File[] children = src.listFiles();
        if (children == null) return;
        for (File c : children) {
            File target = new File(dst, c.getName());
            if (c.isDirectory()) copyDirectoryWithEmptyDirs(c, target);
            else {
                if (target.isDirectory()) {
                    throw new java.io.IOException("目标路径已被同名目录占用：" + target.getName());
                }
                copyFile(c, target);
            }
        }
    }

    private static void collectRegularSaveFiles(File dir, List<File> out) {
        if (dir == null || !dir.isDirectory()) return;
        File[] list = dir.listFiles();
        if (list == null) return;
        for (File f : list) {
            if (f.isDirectory()) collectRegularSaveFiles(f, out);
            else if (f.isFile() && !BACKUP_MANIFEST_FILE.equals(f.getName())) out.add(f);
        }
    }

    public static int countSaveFilesRecursive(File dir) {
        if (dir == null || !dir.isDirectory()) return 0;
        File[] list = dir.listFiles();
        if (list == null) return 0;
        int c = 0;
        for (File f : list) {
            if (f.isDirectory()) c += countSaveFilesRecursive(f);
            else if (f.isFile() && !BACKUP_MANIFEST_FILE.equals(f.getName())) c++;
        }
        return c;
    }

    public static void copyDirectory(File src, File dst) throws Exception {
        if (!src.isDirectory()) return;
        dst.mkdirs();
        File[] children = src.listFiles();
        if (children == null) return;
        for (File c : children) {
            File target = new File(dst, c.getName());
            if (c.isDirectory()) copyDirectory(c, target);
            else copyFile(c, target);
        }
    }

    private static void copyFile(File src, File dst) throws Exception {
        dst.getParentFile().mkdirs();
        try (FileInputStream in = new FileInputStream(src);
             FileOutputStream out = new FileOutputStream(dst)) {
            byte[] buf = new byte[32768];
            int n;
            while ((n = in.read(buf)) != -1) out.write(buf, 0, n);
        }
    }

    public static int countFilesRecursive(File dir) {
        if (!dir.isDirectory()) return 0;
        File[] list = dir.listFiles();
        if (list == null) return 0;
        int c = 0;
        for (File f : list) c += f.isDirectory() ? countFilesRecursive(f) : 1;
        return c;
    }

    public static long newestModifiedRecursive(File dir) {
        if (!dir.isDirectory()) return 0;
        File[] list = dir.listFiles();
        if (list == null) return 0;
        long max = 0;
        for (File f : list) {
            long m = f.isDirectory() ? newestModifiedRecursive(f) : f.lastModified();
            if (m > max) max = m;
        }
        return max;
    }

    public static long dirBytesRecursive(File dir) {
        if (!dir.isDirectory()) return 0;
        File[] list = dir.listFiles();
        if (list == null) return 0;
        long sum = 0;
        for (File f : list) sum += f.isDirectory() ? dirBytesRecursive(f) : f.length();
        return sum;
    }

    public static void deleteRecursive(File f) {
        if (f == null || !f.exists()) return;
        if (f.isDirectory()) {
            File[] c = f.listFiles();
            if (c != null) for (File child : c) deleteRecursive(child);
        }
        f.delete();
    }

    private static String readUtf8(InputStream in) throws Exception {
        try (ByteArrayOutputStream bos = new ByteArrayOutputStream()) {
            byte[] buf = new byte[8192];
            int n;
            while ((n = in.read(buf)) != -1) bos.write(buf, 0, n);
            return new String(bos.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static String readFileString(File f) throws Exception {
        try (FileInputStream fis = new FileInputStream(f)) {
            return readUtf8(fis);
        }
    }

    private static void writeFileString(File f, String s) throws Exception {
        f.getParentFile().mkdirs();
        try (FileOutputStream fos = new FileOutputStream(f)) {
            fos.write(s.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static String htmlUnescape(String s) {
        return s.replace("&amp;", "&").replace("&quot;", "\"").replace("&#39;", "'")
                .replace("&lt;", "<").replace("&gt;", ">");
    }
}
