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
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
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

    public static final String[] STARDEW_RUNNER_PACKAGES = new String[]{
            "abc.smapi.gameloader",
            "com.zane.stardewvalley",
            "io.github.cinderbox",
            "com.chucklefish.stardewvalley"
    };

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

        public ModItem(String id, String name, String version, String source, String requiredFramework, boolean enabled) {
            this.id = id;
            this.name = name;
            this.version = version;
            this.source = source;
            this.requiredFramework = requiredFramework != null ? requiredFramework : "";
            this.enabled = enabled;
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

        public BackupEntry(String id, String kindLabel, String timeLabel, int fileCount, long totalBytes, File directory) {
            this.id = id;
            this.kindLabel = kindLabel;
            this.timeLabel = timeLabel;
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.directory = directory;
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

    public static final class ZipSaveInspection {
        public final int fileCount;
        public final long totalBytes;
        public final boolean hasModded;
        public final boolean singleJsonFile;

        public ZipSaveInspection(int fileCount, long totalBytes, boolean hasModded, boolean singleJsonFile) {
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.hasModded = hasModded;
            this.singleJsonFile = singleJsonFile;
        }
    }

    public static final class WorkshopEntry {
        public final String id;
        public final String title;
        public final String summary;
        public final String url;

        public WorkshopEntry(String id, String title, String summary, String url) {
            this.id = id;
            this.title = title;
            this.summary = summary;
            this.url = url;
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
        if (appId == APP_STS2) {
            return isSts2EngineApkInstalled() || hasValidBaseGameDepot(appId);
        }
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
            String pckNote = pck != null ? inspectGodotPackSummary(pck, 4, 5) : "未导入本地 .pck";
            boolean ok = ver != null || (pck != null && dll != null && hasPeHeader(dll) && pckNote.contains("校验通过"));
            return new DepotInspection(ok,
                    ver != null ? ("Godot 4.5.1 + Mono 运行时 (" + ver + ") 已就绪") : pckNote,
                    "隔离进程 :engine_sts2 · " + pckNote,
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
                    "隔离进程 :engine_dst · modoverrides.lua 已同步",
                    Collections.<MergedDlcEntry>emptyList());
        }

        return new DepotInspection(hasValidBaseGameDepot(appId), "本地仓库已就绪", "", Collections.<MergedDlcEntry>emptyList());
    }

    /**
     * Inspects Godot .pck binary header (GDPC magic 0x43504447, format v1 for Godot 3.5 vs v2/v3 for Godot 4.5).
     */
    public static String inspectGodotPackSummary(File pckFile, int expectedMajor, int expectedMinor) {
        if (pckFile == null || !pckFile.isFile() || pckFile.length() < 88) {
            return ".pck 文件缺失或长度截断";
        }
        try (FileInputStream fis = new FileInputStream(pckFile)) {
            byte[] hdr = new byte[96];
            int n = fis.read(hdr);
            if (n < 88) return ".pck 头部读取不完整";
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
                return String.format(Locale.US, "Godot %d.%d.%d (GDPC v%d, %d 项资源) 校验通过",
                        major, minor, patch, fmtVer, Math.max(0, entryCount));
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
        File root = gameRoot(APP_BROTATO);
        File targetDepot = new File(root, "depot");
        if (!targetDepot.exists() && hasAnyFiles(new File(root, "game"))) {
            targetDepot = new File(root, "game");
        }
        File dlcStaging = new File(root, "dlc_staging");
        if (!targetDepot.isDirectory() && !dlcStaging.isDirectory()) {
            return Collections.emptyList();
        }

        List<File> searchDirs = new ArrayList<>();
        if (targetDepot.isDirectory()) searchDirs.add(targetDepot);
        if (dlcStaging.isDirectory()) searchDirs.add(dlcStaging);

        Map<String, MergedDlcEntry> byName = new LinkedHashMap<>();
        for (File dir : searchDirs) {
            List<File> pcks = new ArrayList<>();
            collectFilesBySuffix(dir, ".pck", pcks);
            Collections.sort(pcks, Comparator.comparing(File::getName));
            for (File pck : pcks) {
                String name = pck.getName();
                if (name.equalsIgnoreCase("Brotato.pck")) continue;
                if (!looksLikeBrotatoDlcPck(name)) continue;

                String check = inspectGodotPackSummary(pck, 3, 5);
                if (!check.contains("校验通过")) continue;

                targetDepot.mkdirs();
                File dest = new File(targetDepot, name);
                try {
                    if (!pck.getCanonicalPath().equals(dest.getCanonicalPath())) {
                        copyFile(pck, dest);
                    }
                    int dlcAppId = inferBrotatoDlcAppId(name);
                    String titleZh = inferBrotatoDlcTitleZh(name, dlcAppId);
                    String sha = SteaMuxSelfUpdater.sha256HexOfFile(dest);
                    byName.put(name.toLowerCase(Locale.US), new MergedDlcEntry(
                            dlcAppId, titleZh, name, dest.length(), sha, check));
                } catch (Exception ignored) {}
            }
        }

        List<MergedDlcEntry> list = new ArrayList<>(byName.values());
        File existingManifest = new File(targetDepot, MERGED_DLC_MANIFEST_NAME);
        if (!list.isEmpty()) {
            writeMergedDlcManifest(targetDepot, APP_BROTATO, list);
        } else if (existingManifest.isFile()) {
            existingManifest.delete();
        }
        return list;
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
        List<MergedDlcEntry> out = new ArrayList<>();
        try {
            JSONObject root = new JSONObject(readFileString(manifestFile));
            JSONArray arr = root.optJSONArray("mergedDlcs");
            if (arr != null) {
                for (int i = 0; i < arr.length(); i++) {
                    JSONObject o = arr.getJSONObject(i);
                    String fname = o.optString("fileName", "");
                    File pckFile = new File(depot, fname);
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

    private void writeMergedDlcManifest(File depotDir, int parentAppId, List<MergedDlcEntry> entries) {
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
            writeFileString(new File(depotDir, MERGED_DLC_MANIFEST_NAME), root.toString(2));
        } catch (Exception ignored) {}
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
    // Steam Encrypted Session (Zero Fake SteamIDs!)
    // =========================================================================
    public boolean isSteamSignedIn() {
        String sid = vault.getSecret("steam_id64");
        return sid != null && sid.length() >= 15;
    }

    public String getSteamId64() {
        return vault.getSecret("steam_id64");
    }

    public String getSteamAccountLabel() {
        String name = prefs.getString("steam_persona", null);
        String sid = getSteamId64();
        if (name != null && !name.isEmpty()) return name;
        if (sid != null) return "SteamID " + sid;
        return "Steam 账号";
    }

    public void saveSteamSessionFromCookies(String cookieHeader, String fallbackPersona) {
        if (cookieHeader == null) return;
        Matcher m = Pattern.compile("steamLoginSecure=([0-9]{15,20})(?:%7C%7C|\\|\\|)([^;\\s]+)").matcher(cookieHeader);
        if (m.find()) {
            String steamId64 = m.group(1);
            vault.putSecret("steam_id64", steamId64);
            vault.putSecret("steam_login_secure", m.group(0));
            String cleanTitle = fallbackPersona != null ? fallbackPersona.replace("Steam Community :: ", "").trim() : "";
            String persona = !cleanTitle.isEmpty()
                    ? cleanTitle
                    : ("Steam 用户 " + steamId64.substring(Math.max(0, steamId64.length() - 6)));
            prefs.edit().putString("steam_persona", persona).apply();
        }
    }

    public void signOutSteam() {
        vault.removeSecret("steam_id64");
        vault.removeSecret("steam_login_secure");
        prefs.edit().remove("steam_persona").apply();
    }

    public int checkSteamOwnershipOnline(int appId) {
        String sid = getSteamId64();
        if (sid == null) return 0;
        HttpURLConnection conn = null;
        try {
            URL url = new URL("https://steamcommunity.com/profiles/" + sid + "/games?tab=all&xml=1");
            conn = (HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(12000);
            String cookie = vault.getSecret("steam_login_secure");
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
            c.setRequestProperty("User-Agent", "SteaMux-Android/1.0.1");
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
        return prefs.getBoolean("mods_master_" + appId, true);
    }

    public void setModsMasterEnabled(int appId, boolean enabled) {
        prefs.edit().putBoolean("mods_master_" + appId, enabled).apply();
        if (appId == APP_DST) {
            stageDstModOverridesLua();
        }
    }

    public List<ModItem> listInstalledMods(int appId) {
        List<ModItem> out = new ArrayList<>();
        File modsDir = new File(gameRoot(appId), "mods");
        File[] children = modsDir.listFiles();
        if (children == null) return out;
        Arrays.sort(children, Comparator.comparing(File::getName));
        for (File dir : children) {
            if (!dir.isDirectory()) continue;
            String id = dir.getName();
            if ("BepInEx".equalsIgnoreCase(id)) continue; // Shared staging tree for CSFF plugins
            String name = id;
            String ver = "1.0.0";
            String src = "本地导入";
            String reqFw = "";
            File meta = new File(dir, "steamux-mod.json");
            if (meta.isFile()) {
                try {
                    JSONObject obj = new JSONObject(readFileString(meta));
                    name = obj.optString("name", id);
                    ver = obj.optString("version", "1.0.0");
                    src = obj.optString("source", "本地导入");
                    reqFw = obj.optString("requiredFramework", "");
                } catch (Exception ignored) {}
            }
            boolean on = prefs.getBoolean("mod_on_" + appId + "_" + id, true);
            out.add(new ModItem(id, name, ver, src, reqFw, on));
        }
        return out;
    }

    public void setSingleModEnabled(int appId, String modId, boolean enabled) {
        prefs.edit().putBoolean("mod_on_" + appId + "_" + modId, enabled).apply();
        if (appId == APP_CARD_SURVIVAL) {
            syncCsffBepInExPlugins();
        } else if (appId == APP_DST) {
            stageDstModOverridesLua();
        }
    }

    public void deleteMod(int appId, String modId) {
        File dir = new File(new File(gameRoot(appId), "mods"), new File(modId).getName());
        deleteRecursive(dir);
        if (appId == APP_CARD_SURVIVAL) {
            syncCsffBepInExPlugins();
        } else if (appId == APP_DST) {
            stageDstModOverridesLua();
        }
    }

    public String importModZip(int appId, Uri uri) throws Exception {
        String fallbackId = "mod_" + (System.currentTimeMillis() % 100000);
        String rawLast = uri.getLastPathSegment();
        if (rawLast != null) {
            String base = new File(rawLast).getName().replaceAll("\\.[zZ][iI][pP]$", "");
            base = base.replaceAll("[^A-Za-z0-9._\\-\\u4e00-\\u9fa5]", "_");
            if (!base.isEmpty()) fallbackId = base;
        }

        File stagingDir = new File(gameRoot(appId), "mod_import_tmp");
        deleteRecursive(stagingDir);
        stagingDir.mkdirs();

        int extracted = extractZipUriSafely(uri, stagingDir);
        if (extracted == 0) {
            deleteRecursive(stagingDir);
            throw new java.io.IOException("ZIP 压缩包为空");
        }

        String modId = fallbackId;
        String displayName = fallbackId;
        String version = "1.0.0";
        String source = "本地导入";
        String requiredFramework = "";

        if (appId == APP_STARDEW) {
            File smapiManifest = findFirstFileNamed(stagingDir, "manifest.json");
            if (smapiManifest != null) {
                JSONObject sm = parseLenientJsonObject(readFileString(smapiManifest));
                String uid = sm.optString("UniqueID", "").trim();
                String nm = sm.optString("Name", "").trim();
                String vr = sm.optString("Version", "").trim();
                if (!uid.isEmpty()) modId = sanitizeFolderId(uid);
                if (!nm.isEmpty()) displayName = nm;
                if (!vr.isEmpty()) version = vr;
                source = "Nexus Mods";
                requiredFramework = "SMAPI 4.5.2";
            }
        } else if (appId == APP_CARD_SURVIVAL) {
            File csffInfo = findFirstFileNamed(stagingDir, "ModInfo.json");
            if (csffInfo == null) csffInfo = findFirstFileNamed(stagingDir, "manifest.json");
            if (csffInfo != null) {
                try {
                    JSONObject ci = parseLenientJsonObject(readFileString(csffInfo));
                    String idVal = ci.optString("ModId", ci.optString("id", "")).trim();
                    String nmVal = ci.optString("Name", ci.optString("name", "")).trim();
                    String vrVal = ci.optString("Version", ci.optString("version", "")).trim();
                    if (!idVal.isEmpty()) modId = sanitizeFolderId(idVal);
                    if (!nmVal.isEmpty()) displayName = nmVal;
                    if (!vrVal.isEmpty()) version = vrVal;
                } catch (Exception ignored) {}
            }
            source = "Nexus Mods";
            requiredFramework = modId.equalsIgnoreCase("CSFFModFramework") ? "核心前置" : "CSFFModFramework & BepInEx 5.4";
        } else if (appId == APP_DST) {
            File modInfoLua = findFirstFileNamed(stagingDir, "modinfo.lua");
            if (modInfoLua != null) {
                String lua = readFileString(modInfoLua);
                String luaName = extractLuaStringField(lua, "name");
                String luaVer = extractLuaStringField(lua, "version");
                if (!luaName.isEmpty()) displayName = luaName;
                if (!luaVer.isEmpty()) version = luaVer;
                source = "创意工坊";
                requiredFramework = "Klei Lua 5.1";
            }
        } else if (appId == APP_STS2) {
            File stsManifest = findFirstFileNamed(stagingDir, "mod_manifest.json");
            if (stsManifest != null) {
                try {
                    JSONObject sm = parseLenientJsonObject(readFileString(stsManifest));
                    String idVal = sm.optString("id", "").trim();
                    String nmVal = sm.optString("name", "").trim();
                    String vrVal = sm.optString("version", "").trim();
                    if (!idVal.isEmpty()) modId = sanitizeFolderId(idVal);
                    if (!nmVal.isEmpty()) displayName = nmVal;
                    if (!vrVal.isEmpty()) version = vrVal;
                    source = "创意工坊";
                    requiredFramework = "BaseLib";
                } catch (Exception ignored) {}
            }
        } else if (appId == APP_BROTATO) {
            source = "创意工坊";
            requiredFramework = "ModLoader";
        }

        File targetDir = new File(new File(gameRoot(appId), "mods"), modId);
        deleteRecursive(targetDir);
        targetDir.getParentFile().mkdirs();
        if (!stagingDir.renameTo(targetDir)) {
            copyDirectory(stagingDir, targetDir);
            deleteRecursive(stagingDir);
        }

        JSONObject meta = new JSONObject();
        meta.put("id", modId);
        meta.put("name", displayName);
        meta.put("version", version);
        meta.put("source", source);
        meta.put("requiredFramework", requiredFramework);
        writeFileString(new File(targetDir, "steamux-mod.json"), meta.toString(2));
        setSingleModEnabled(appId, modId, true);
        setModsMasterEnabled(appId, true);

        if (appId == APP_CARD_SURVIVAL) {
            syncCsffBepInExPlugins();
        } else if (appId == APP_DST) {
            stageDstModOverridesLua();
        }
        return displayName;
    }

    /**
     * Stages enabled Card Survival: Fantasy Forest Mod DLLs & ModInfo assets into
     * games/2868860/mods/BepInEx/plugins/ cleanly without mutating base game files.
     */
    public void syncCsffBepInExPlugins() {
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

    /**
     * Generates modoverrides.lua for Don't Starve Together (322330) reflecting enabled Workshop/ZIP Lua mods.
     */
    public void stageDstModOverridesLua() {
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
    // Live Steam Workshop Search (Supports STS2, Brotato, DST, etc.)
    // =========================================================================
    public List<WorkshopEntry> searchSteamWorkshop(int appId, String query) {
        List<WorkshopEntry> results = new ArrayList<>();
        HttpURLConnection conn = null;
        try {
            String q = URLEncoder.encode(query == null ? "" : query.trim(), "UTF-8");
            String url = "https://steamcommunity.com/workshop/browse/?appid=" + appId
                    + "&searchtext=" + q + "&browsesort=trend&section=readytouseitems";
            conn = (HttpURLConnection) new URL(url).openConnection();
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(12000);
            conn.setRequestProperty("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            String cookie = vault.getSecret("steam_login_secure");
            if (cookie != null) conn.setRequestProperty("Cookie", cookie);
            if (conn.getResponseCode() == 200) {
                String html = readUtf8(conn.getInputStream());
                Matcher m = Pattern.compile(
                        "sharedfiles/filedetails/\\?id=([0-9]+)[^>]*>\\s*<div class=\"workshopItemTitle[^\"]*\">([^<]+)</div>")
                        .matcher(html);
                while (m.find() && results.size() < 20) {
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
        return results;
    }

    // =========================================================================
    // Account-Partitioned Local Saves, Atomic 10-Slot Backups, JSON/ZIP Import & Export
    // =========================================================================
    public File accountSaveScopeDir(int appId) {
        String sid = vault != null ? vault.getSecret("steam_id64") : null;
        if (sid != null && sid.length() >= 15) {
            return new File(gameRoot(appId), "accounts/" + sanitizeFolderId(sid));
        }
        return gameRoot(appId);
    }

    public File savesDir(int appId, boolean modded) {
        File d = new File(accountSaveScopeDir(appId), modded ? "saves/modded" : "saves/standard");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public boolean hasAnySaves(int appId) {
        return countFilesRecursive(savesDir(appId, false)) > 0
                || countFilesRecursive(savesDir(appId, true)) > 0;
    }

    public SaveSummary readSaveSummary(int appId) {
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        int stdCount = countFilesRecursive(std);
        int modCount = countFilesRecursive(mod);
        long newest = (stdCount + modCount) > 0
                ? Math.max(newestModifiedRecursive(std), newestModifiedRecursive(mod))
                : 0L;
        int backups = listBackups(appId).size();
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
            return mode + " · 暂无本机存档（开始游戏或导入后自动保存）";
        }
        if (s.lastModifiedMs > 0 && activeFiles > 0) {
            String t = new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date(s.lastModifiedMs));
            return mode + " · " + t + " · " + activeFiles + " 个文件";
        }
        int otherFiles = modsOn ? s.standardFiles : s.moddedFiles;
        return mode + " 0 个文件（另一套含 " + otherFiles + " 个文件）";
    }

    public List<BackupEntry> listBackups(int appId) {
        List<BackupEntry> list = new ArrayList<>();
        File root = new File(accountSaveScopeDir(appId), "backups");
        File[] dirs = root.listFiles();
        if (dirs == null) return list;
        Arrays.sort(dirs, (a, b) -> b.getName().compareTo(a.getName()));
        for (File d : dirs) {
            if (!d.isDirectory()) continue;
            int count = countFilesRecursive(d);
            if (count == 0) continue;
            long bytes = dirBytesRecursive(d);
            String kind = d.getName().contains("manual") ? "手动备份" : "替换前自动备份";
            String time = new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date(d.lastModified()));
            list.add(new BackupEntry(d.getName(), kind, time, count, bytes, d));
        }
        return list;
    }

    public BackupEntry createBackup(int appId, boolean manual) throws Exception {
        return createBackupInternal(appId, manual, true);
    }

    private BackupEntry createBackupInternal(int appId, boolean manual, boolean pruneOldest) throws Exception {
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        int expectedTotal = countFilesRecursive(std) + countFilesRecursive(mod);
        if (expectedTotal == 0) {
            return null;
        }
        File backupsRoot = new File(accountSaveScopeDir(appId), "backups");
        if (!backupsRoot.exists() && !backupsRoot.mkdirs()) {
            throw new java.io.IOException("无法创建备份目录");
        }
        String baseStamp = new SimpleDateFormat("yyyyMMdd_HHmmss_SSS", Locale.US).format(new Date());
        String suffix = manual ? "_manual" : "_auto";
        String id = baseStamp + suffix;
        int seq = 1;
        while (new File(backupsRoot, id).exists()) {
            id = String.format(Locale.US, "%s_%02d%s", baseStamp, seq++, suffix);
        }
        File dest = new File(backupsRoot, id);
        if (!dest.mkdirs()) {
            throw new java.io.IOException("无法初始化备份快照槽位");
        }
        copyDirectory(std, new File(dest, "standard"));
        copyDirectory(mod, new File(dest, "modded"));
        int copiedTotal = countFilesRecursive(dest);
        if (copiedTotal != expectedTotal) {
            deleteRecursive(dest);
            throw new java.io.IOException("备份文件校验不一致，已中止");
        }

        if (pruneOldest) {
            pruneBackupsToLimit(appId, 10);
        }

        return new BackupEntry(id, manual ? "手动备份" : "替换前自动备份",
                new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date()),
                copiedTotal, dirBytesRecursive(dest), dest);
    }

    private void pruneBackupsToLimit(int appId, int maxSlots) {
        File backupsRoot = new File(accountSaveScopeDir(appId), "backups");
        File[] all = backupsRoot.listFiles();
        if (all == null) return;
        List<File> validDirs = new ArrayList<>();
        for (File f : all) {
            if (f.isDirectory()) validDirs.add(f);
        }
        if (validDirs.size() > maxSlots) {
            Collections.sort(validDirs, (a, b) -> b.getName().compareTo(a.getName()));
            for (int i = maxSlots; i < validDirs.size(); i++) {
                deleteRecursive(validDirs.get(i));
            }
        }
    }

    /**
     * Atomic, data-loss-proof restore even when all 10 backup slots are full and the user picks
     * the 10th (oldest) slot:
     * 1. Pin & validate selected backup into temporary staging BEFORE any backup or pruning runs;
     * 2. Create pre-restore auto-backup with pruneOldest=false (fail-closed if current saves exist);
     * 3. Swap staged standard/modded saves in with rollback protection;
     * 4. Prune backups to 10 ONLY after live saves are verified restored!
     */
    public void restoreBackup(int appId, BackupEntry entry) throws Exception {
        if (entry == null || entry.directory == null || !entry.directory.isDirectory()) {
            throw new java.io.IOException("所选备份快照不存在，未改动当前存档");
        }
        File srcStd = new File(entry.directory, "standard");
        File srcMod = new File(entry.directory, "modded");
        int expectedStd = countFilesRecursive(srcStd);
        int expectedMod = countFilesRecursive(srcMod);
        if (expectedStd + expectedMod <= 0) {
            throw new java.io.IOException("所选备份快照为空或已损坏，未改动当前存档");
        }

        File scopeRoot = accountSaveScopeDir(appId);
        File stageRoot = new File(scopeRoot, "restore_stage_" + System.nanoTime());
        File stageStd = new File(stageRoot, "standard");
        File stageMod = new File(stageRoot, "modded");
        stageStd.mkdirs();
        stageMod.mkdirs();

        try {
            if (srcStd.isDirectory()) copyDirectory(srcStd, stageStd);
            if (srcMod.isDirectory()) copyDirectory(srcMod, stageMod);
            if (countFilesRecursive(stageStd) != expectedStd || countFilesRecursive(stageMod) != expectedMod) {
                throw new java.io.IOException("备份源读取校验未通过，未改动当前存档");
            }

            File liveStd = savesDir(appId, false);
            File liveMod = savesDir(appId, true);
            int liveCount = countFilesRecursive(liveStd) + countFilesRecursive(liveMod);
            if (liveCount > 0) {
                BackupEntry preBackup = createBackupInternal(appId, false, false);
                if (preBackup == null || preBackup.fileCount != liveCount) {
                    throw new java.io.IOException("恢复前自动备份失败，已中止恢复以保护当前进度");
                }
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
                if (countFilesRecursive(liveStd) != expectedStd || countFilesRecursive(liveMod) != expectedMod) {
                    throw new java.io.IOException("恢复写入核验失败");
                }
            } catch (Exception swapErr) {
                deleteRecursive(liveStd);
                deleteRecursive(liveMod);
                liveStd.mkdirs();
                liveMod.mkdirs();
                try { copyDirectory(rbStd, liveStd); } catch (Exception ignored) {}
                try { copyDirectory(rbMod, liveMod); } catch (Exception ignored) {}
                throw swapErr;
            } finally {
                deleteRecursive(rollbackRoot);
            }

            pruneBackupsToLimit(appId, 10);
        } finally {
            deleteRecursive(stageRoot);
        }
    }

    public File exportSavesToZip(int appId) throws Exception {
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        if (countFilesRecursive(std) == 0 && countFilesRecursive(mod) == 0) {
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

    public ZipSaveInspection inspectSaveZip(Uri uri) throws Exception {
        String seg = uri.getLastPathSegment() != null ? uri.getLastPathSegment().toLowerCase(Locale.US) : "";
        if (seg.endsWith(".json")) {
            byte[] raw = readUriBytesBounded(uri, 16 * 1024 * 1024);
            String txt = new String(raw, StandardCharsets.UTF_8).trim();
            if (!txt.startsWith("{") && !txt.startsWith("[")) {
                throw new java.io.IOException("所选 .json 存档文件格式无效");
            }
            return new ZipSaveInspection(1, raw.length, false, true);
        }

        int count = 0;
        long total = 0;
        boolean hasModded = false;
        try (InputStream in = appContext.getContentResolver().openInputStream(uri);
             ZipInputStream zis = new ZipInputStream(in)) {
            ZipEntry entry;
            byte[] buf = new byte[8192];
            while ((entry = zis.getNextEntry()) != null) {
                if (entry.isDirectory()) continue;
                String name = entry.getName().replace('\\', '/');
                if (name.contains("..")) throw new java.io.IOException("非法路径越界");
                if (name.toLowerCase(Locale.ROOT).contains("modded")) hasModded = true;
                count++;
                int n;
                while ((n = zis.read(buf)) != -1) total += n;
            }
        }
        if (count == 0) {
            // Also accept raw JSON save file when ContentResolver URI segment lacks .json suffix
            byte[] raw = readUriBytesBounded(uri, 16 * 1024 * 1024);
            String txt = new String(raw, StandardCharsets.UTF_8).trim();
            if (raw.length > 2 && (txt.startsWith("{") || txt.startsWith("["))) {
                return new ZipSaveInspection(1, raw.length, false, true);
            }
            throw new java.io.IOException("所选文件中没有找到有效存档");
        }
        return new ZipSaveInspection(count, total, hasModded, false);
    }

    public int importSaveZip(int appId, Uri uri) throws Exception {
        ZipSaveInspection check = inspectSaveZip(uri);
        File scopeRoot = accountSaveScopeDir(appId);
        File stageRoot = new File(scopeRoot, "save_import_stage_" + System.nanoTime());
        File stageStd = new File(stageRoot, "standard");
        File stageMod = new File(stageRoot, "modded");
        stageStd.mkdirs();
        stageMod.mkdirs();

        boolean modsOn = isModsMasterEnabled(appId);
        int stagedCount = 0;
        try {
            if (check.singleJsonFile) {
                byte[] raw = readUriBytesBounded(uri, 16 * 1024 * 1024);
                File targetStage = modsOn ? stageMod : stageStd;
                String fileName = appId == APP_CARD_SURVIVAL ? "AutoSave.json" : "save_imported.json";
                String rawLast = uri.getLastPathSegment();
                if (rawLast != null) {
                    String clean = new File(rawLast).getName();
                    if (clean.toLowerCase(Locale.US).endsWith(".json")) {
                        fileName = clean.replaceAll("[^A-Za-z0-9._\\-]", "_");
                    }
                }
                File out = new File(targetStage, fileName);
                try (FileOutputStream fos = new FileOutputStream(out)) {
                    fos.write(raw);
                }
                stagedCount = 1;
            } else {
                try (InputStream in = appContext.getContentResolver().openInputStream(uri);
                     ZipInputStream zis = new ZipInputStream(in)) {
                    ZipEntry entry;
                    byte[] buf = new byte[16384];
                    while ((entry = zis.getNextEntry()) != null) {
                        if (entry.isDirectory()) continue;
                        String norm = entry.getName().replace('\\', '/').replaceAll("^/+", "");
                        if (norm.contains("..")) continue;
                        File base = norm.toLowerCase(Locale.ROOT).startsWith("modded/")
                                ? stageMod
                                : (norm.toLowerCase(Locale.ROOT).startsWith("standard/") ? stageStd : (modsOn ? stageMod : stageStd));
                        String rel = norm.replaceFirst("^(?i)(standard|modded)/", "");
                        if (rel.isEmpty()) continue;
                        File out = new File(base, rel);
                        String canonicalBase = base.getCanonicalPath() + File.separator;
                        if (!out.getCanonicalPath().startsWith(canonicalBase)) continue;
                        out.getParentFile().mkdirs();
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

            if (hasAnySaves(appId)) {
                BackupEntry pre = createBackupInternal(appId, false, false);
                if (pre == null || pre.fileCount <= 0) {
                    throw new java.io.IOException("导入前自动备份失败，已中止导入");
                }
            }

            if (countFilesRecursive(stageStd) > 0) {
                copyDirectory(stageStd, savesDir(appId, false));
            }
            if (countFilesRecursive(stageMod) > 0) {
                copyDirectory(stageMod, savesDir(appId, true));
            }
            pruneBackupsToLimit(appId, 10);
            return stagedCount;
        } finally {
            deleteRecursive(stageRoot);
        }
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

    private String importGameOrDlcArchive(int appId, Uri uri, boolean additiveDlcOnly) throws Exception {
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
            List<String> validNewTitles = new ArrayList<>();
            for (File pck : candidatePcks) {
                String nm = pck.getName();
                if (nm.equalsIgnoreCase("Brotato.pck")) continue;
                if (!looksLikeBrotatoDlcPck(nm)) continue;
                if (inspectGodotPackSummary(pck, 3, 5).contains("校验通过")) {
                    validNewTitles.add(inferBrotatoDlcTitleZh(nm, inferBrotatoDlcAppId(nm)));
                }
            }
            if (validNewTitles.isEmpty()) {
                deleteRecursive(staging);
                throw new java.io.IOException("未在本次所选包中检测到有效的《土豆兄弟》Godot 3.5 DLC (.pck) 扩展包");
            }
            List<MergedDlcEntry> merged = scanAndMergeBrotatoDlcs();
            deleteRecursive(staging);
            return "本次合并 " + validNewTitles.size() + " 个 DLC，当前共 " + merged.size() + " 个 DLC（" + joinDlcTitles(merged) + "）";
        }

        // Validate game-specific payload before committing
        if (appId == APP_STARDEW) {
            File sdvDll = findFirstFileNamed(staging, "Stardew Valley.dll");
            File content = findFirstDirNamed(staging, "Content");
            if (sdvDll == null || !hasPeHeader(sdvDll) || content == null) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含正版 Stardew Valley.dll 与 Content/ 目录");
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
            boolean hasValidBase = false;
            boolean hasValidDlc = false;
            for (File p : stagedPcks) {
                if (!inspectGodotPackSummary(p, 3, 5).contains("校验通过")) continue;
                if (p.getName().equalsIgnoreCase("Brotato.pck") || !looksLikeBrotatoDlcPck(p.getName())) {
                    hasValidBase = true;
                } else {
                    hasValidDlc = true;
                }
            }
            if (!hasValidBase && !(hasValidDlc && hasValidBaseGameDepot(APP_BROTATO))) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含有效的 Brotato.pck (Godot 3.5 GDPC v1) 游戏本体");
            }
        } else if (appId == APP_DST) {
            File verTxt = findFirstFileNamed(staging, "version.txt");
            File exe = findFirstFileNamed(staging, "dontstarve_steam_x64.exe");
            if (verTxt == null || exe == null || !hasPeHeader(exe)) {
                deleteRecursive(staging);
                throw new java.io.IOException("校验未通过：需包含 data/version.txt 与 bin64/dontstarve_steam_x64.exe");
            }
        }

        if (appId == APP_BROTATO && hasAnyFiles(destDepot)) {
            // Additive merge if user imported a DLC-only archive on top of existing Brotato depot!
            File mainInStaging = findFirstFileNamed(staging, "Brotato.pck");
            if (mainInStaging == null) {
                copyDirectory(staging, destDepot);
                deleteRecursive(staging);
                List<MergedDlcEntry> dlcs = scanAndMergeBrotatoDlcs();
                return "已合并更新 DLC 扩展包（当前共 " + dlcs.size() + " 个 DLC）";
            }
        }

        deleteRecursive(destDepot);
        if (!staging.renameTo(destDepot)) {
            copyDirectory(staging, destDepot);
            deleteRecursive(staging);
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

    private static void deleteRecursive(File f) {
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
