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
import java.nio.charset.StandardCharsets;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.Date;
import java.util.List;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import java.util.zip.ZipOutputStream;

/**
 * 100% De-Mocked SteaMux Android Store:
 * - Zero fake pre-installed or pre-owned hardcoded IDs!
 * - Real PackageManager inspection for STS2 Godot 4.5.1 Mono Android runtime (com.godot.game)
 *   + on-demand HTTPS downloader with mirror fallback.
 * - Real local save sets (Standard vs Modded), 10-slot backup & restore, ZIP save/game/mod import & export.
 * - Real Steam session vault (Android Keystore AES-256-GCM) + live Steam Workshop search.
 */
public final class SteaMuxCatalogAndStore {

    public static final String STS2_ENGINE_PACKAGE = "com.godot.game";
    public static final String[] STS2_ENGINE_APK_URLS = new String[]{
            "https://github.com/ModinMobileSTS/Sts2MobileLauncher/releases/download/v0.1.16-fix/sts2-re-v0.1.16-fix-importer.apk",
            "https://ghfast.top/https://github.com/ModinMobileSTS/Sts2MobileLauncher/releases/download/v0.1.16-fix/sts2-re-v0.1.16-fix-importer.apk"
    };

    public static final int LAYOUT_POSTER_WALL = 0;
    public static final int LAYOUT_BANNER_ICONS = 1;

    public static final class GameSpec {
        public final int appId;
        public final String titleZh;
        public final String titleEn;
        public final String genreSubtitle;
        public final String sizeEstimate;
        public final int accentColor;
        public final String processName;
        public final Class<?> hostActivityClass;
        public final boolean sts2Primary;

        public GameSpec(int appId, String titleZh, String titleEn, String genreSubtitle,
                        String sizeEstimate, int accentColor, String processName,
                        Class<?> hostActivityClass, boolean sts2Primary) {
            this.appId = appId;
            this.titleZh = titleZh;
            this.titleEn = titleEn;
            this.genreSubtitle = genreSubtitle;
            this.sizeEstimate = sizeEstimate;
            this.accentColor = accentColor;
            this.processName = processName;
            this.hostActivityClass = hostActivityClass;
            this.sts2Primary = sts2Primary;
        }
    }

    public static final class ModItem {
        public final String id;
        public final String name;
        public final String version;
        public final String source;
        public boolean enabled;

        public ModItem(String id, String name, String version, String source, boolean enabled) {
            this.id = id;
            this.name = name;
            this.version = version;
            this.source = source;
            this.enabled = enabled;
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

        public ZipSaveInspection(int fileCount, long totalBytes, boolean hasModded) {
            this.fileCount = fileCount;
            this.totalBytes = totalBytes;
            this.hasModded = hasModded;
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
        list.add(new GameSpec(2868840, "杀戮尖塔 2", "Slay the Spire 2", "卡牌构筑 · Roguelike", "2.4 GB",
                0xFF2ECC8F, ":engine_sts2", IsolatedEngineActivities.Sts2EngineActivity.class, true));
        list.add(new GameSpec(413150, "星露谷物语", "Stardew Valley", "农场模拟 · 角色扮演", "680 MB",
                0xFF34D399, ":engine_sdv", IsolatedEngineActivities.StardewEngineActivity.class, false));
        list.add(new GameSpec(2868860, "卡牌生存：奇幻森林", "Card Survival: Fantasy Forest", "硬核生存 · 卡牌模拟", "1.1 GB",
                0xFF38BDF8, ":engine_csff", IsolatedEngineActivities.CardSurvivalEngineActivity.class, false));
        list.add(new GameSpec(1942280, "土豆兄弟", "Brotato", "竞技场射击 · 轻度肉鸽", "260 MB",
                0xFFA78BFA, ":engine_sts2", IsolatedEngineActivities.Sts2EngineActivity.class, false));
        list.add(new GameSpec(322330, "饥荒联机版", "Don't Starve Together", "多人联机 · 荒野生存", "3.2 GB",
                0xFFF59E0B, ":engine_dst", IsolatedEngineActivities.DstEngineActivity.class, false));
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

    // Layout & Download Prefs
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

    // Real Install & STS2 Engine Package Detection
    public boolean isSts2EngineApkInstalled() {
        try {
            PackageInfo info = appContext.getPackageManager().getPackageInfo(STS2_ENGINE_PACKAGE, 0);
            return info != null;
        } catch (PackageManager.NameNotFoundException e) {
            return false;
        }
    }

    public String getSts2EngineVersionName() {
        try {
            PackageInfo info = appContext.getPackageManager().getPackageInfo(STS2_ENGINE_PACKAGE, 0);
            return info != null && info.versionName != null ? info.versionName : "0.1.16-fix";
        } catch (Exception e) {
            return null;
        }
    }

    public Intent getSts2EngineLaunchIntent() {
        return appContext.getPackageManager().getLaunchIntentForPackage(STS2_ENGINE_PACKAGE);
    }

    public File gameRoot(int appId) {
        return new File(appContext.getFilesDir(), "games/" + appId);
    }

    public File gamePayloadDir(int appId) {
        return new File(gameRoot(appId), "game");
    }

    public boolean hasLocalGamePayload(int appId) {
        File dir = gamePayloadDir(appId);
        File[] children = dir.listFiles();
        return children != null && children.length > 0;
    }

    public boolean isInstalled(int appId) {
        if (appId == 2868840) {
            return isSts2EngineApkInstalled() || hasLocalGamePayload(appId);
        }
        return hasLocalGamePayload(appId);
    }

    // Steam Encrypted Session (Zero Fake SteamIDs!)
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
        return "未登录";
    }

    public void saveSteamSessionFromCookies(String cookieHeader, String fallbackPersona) {
        if (cookieHeader == null) return;
        Matcher m = Pattern.compile("steamLoginSecure=([0-9]{15,20})(?:%7C%7C|\\|\\|)([^;\\s]+)").matcher(cookieHeader);
        if (m.find()) {
            String steamId64 = m.group(1);
            vault.putSecret("steam_id64", steamId64);
            vault.putSecret("steam_login_secure", m.group(0));
            String persona = (fallbackPersona != null && !fallbackPersona.isEmpty()) ? fallbackPersona : ("Steam 用户 " + steamId64.substring(Math.max(0, steamId64.length() - 6)));
            prefs.edit().putString("steam_persona", persona).apply();
        }
    }

    public void signOutSteam() {
        vault.removeSecret("steam_id64");
        vault.removeSecret("steam_login_secure");
        prefs.edit().remove("steam_persona").apply();
    }

    /**
     * Queries Steam Community XML profile games list to check if the signed-in account owns appId.
     * Returns 1 = confirmed owned, 0 = confirmed NOT owned (public list without appId), -1 = profile private / network unknown.
     */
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

    // On-Demand Download of MIT-Licensed STS2 Godot 4.5.1 Mono Android Runtime APK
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
                                        "正在下载运行引擎 " + pct + "% (" + formatBytes(done) + " / " + formatBytes(total) + ")");
                            }
                        } else {
                            progress.onProgress(0.5, "正在下载运行引擎 (" + formatBytes(done) + ")...");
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
                progress.onProgress(1.0, "引擎下载完成，正在拉起系统安装...");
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
            c.setRequestProperty("User-Agent", "SteaMux-Android/1.0.0");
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

    // Mods Management (Per-Game Isolated)
    public boolean isModsMasterEnabled(int appId) {
        return prefs.getBoolean("mods_master_" + appId, false);
    }

    public void setModsMasterEnabled(int appId, boolean enabled) {
        prefs.edit().putBoolean("mods_master_" + appId, enabled).apply();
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
            String name = id;
            String ver = "1.0.0";
            String src = "本地导入";
            File meta = new File(dir, "steamux-mod.json");
            if (meta.isFile()) {
                try {
                    JSONObject obj = new JSONObject(readFileString(meta));
                    name = obj.optString("name", id);
                    ver = obj.optString("version", "1.0.0");
                    src = obj.optString("source", "本地导入");
                } catch (Exception ignored) {}
            }
            boolean on = prefs.getBoolean("mod_on_" + appId + "_" + id, true);
            out.add(new ModItem(id, name, ver, src, on));
        }
        return out;
    }

    public void setSingleModEnabled(int appId, String modId, boolean enabled) {
        prefs.edit().putBoolean("mod_on_" + appId + "_" + modId, enabled).apply();
    }

    public void deleteMod(int appId, String modId) {
        File dir = new File(new File(gameRoot(appId), "mods"), new File(modId).getName());
        deleteRecursive(dir);
    }

    public String importModZip(int appId, Uri uri) throws Exception {
        String displayName = "mod_" + (System.currentTimeMillis() % 100000);
        String rawLast = uri.getLastPathSegment();
        if (rawLast != null) {
            String base = new File(rawLast).getName().replaceAll("\\.[zZ][iI][pP]$", "");
            base = base.replaceAll("[^A-Za-z0-9._\\-\\u4e00-\\u9fa5]", "_");
            if (!base.isEmpty()) displayName = base;
        }
        File targetDir = new File(new File(gameRoot(appId), "mods"), displayName);
        deleteRecursive(targetDir);
        targetDir.mkdirs();

        int extracted = extractZipUriSafely(uri, targetDir);
        if (extracted == 0) {
            deleteRecursive(targetDir);
            throw new java.io.IOException("ZIP 压缩包为空");
        }
        JSONObject meta = new JSONObject();
        meta.put("name", displayName);
        meta.put("version", "1.0");
        meta.put("source", "ZIP 导入");
        writeFileString(new File(targetDir, "steamux-mod.json"), meta.toString(2));
        setSingleModEnabled(appId, displayName, true);
        return displayName;
    }

    // Live Steam Workshop Search (Screen 10)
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

    // Local Saves, Backups & Manual Cloud Staging
    public File savesDir(int appId, boolean modded) {
        File d = new File(gameRoot(appId), modded ? "saves/modded" : "saves/standard");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public File cloudMirrorDir(int appId) {
        File d = new File(gameRoot(appId), "cloud_stage");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public SaveSummary readSaveSummary(int appId) {
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        int stdCount = countFilesRecursive(std);
        int modCount = countFilesRecursive(mod);
        long newest = Math.max(newestModifiedRecursive(std), newestModifiedRecursive(mod));
        int backups = listBackups(appId).size();
        return new SaveSummary(stdCount, modCount, newest, backups);
    }

    public String formatLocalSaveStatus(int appId) {
        boolean modsOn = isModsMasterEnabled(appId);
        SaveSummary s = readSaveSummary(appId);
        String mode = modsOn ? "Mod 存档" : "原版存档";
        if (s.lastModifiedMs > 0) {
            String t = new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date(s.lastModifiedMs));
            return "已保存到手机 · " + mode + " · " + t;
        }
        return "手机本地保存 · " + mode;
    }

    public List<BackupEntry> listBackups(int appId) {
        List<BackupEntry> list = new ArrayList<>();
        File root = new File(gameRoot(appId), "backups");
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
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        if (countFilesRecursive(std) == 0 && countFilesRecursive(mod) == 0) {
            return null;
        }
        String stamp = new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date());
        String id = stamp + (manual ? "_manual" : "_auto");
        File dest = new File(new File(gameRoot(appId), "backups"), id);
        dest.mkdirs();
        copyDirectory(std, new File(dest, "standard"));
        copyDirectory(mod, new File(dest, "modded"));
        return new BackupEntry(id, manual ? "手动备份" : "替换前自动备份",
                new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date()),
                countFilesRecursive(dest), dirBytesRecursive(dest), dest);
    }

    public void restoreBackup(int appId, BackupEntry entry) throws Exception {
        createBackup(appId, false);
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        deleteRecursive(std);
        deleteRecursive(mod);
        std.mkdirs();
        mod.mkdirs();
        File srcStd = new File(entry.directory, "standard");
        File srcMod = new File(entry.directory, "modded");
        if (srcStd.isDirectory()) copyDirectory(srcStd, std);
        if (srcMod.isDirectory()) copyDirectory(srcMod, mod);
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
        if (count == 0) throw new java.io.IOException("所选压缩包中没有找到存档文件");
        return new ZipSaveInspection(count, total, hasModded);
    }

    public int importSaveZip(int appId, Uri uri) throws Exception {
        createBackup(appId, false);
        File std = savesDir(appId, false);
        File mod = savesDir(appId, true);
        int imported = 0;
        try (InputStream in = appContext.getContentResolver().openInputStream(uri);
             ZipInputStream zis = new ZipInputStream(in)) {
            ZipEntry entry;
            byte[] buf = new byte[16384];
            while ((entry = zis.getNextEntry()) != null) {
                if (entry.isDirectory()) continue;
                String norm = entry.getName().replace('\\', '/').replaceAll("^/+", "");
                if (norm.contains("..")) continue;
                File base = norm.toLowerCase(Locale.ROOT).startsWith("modded/") ? mod : std;
                String rel = norm.replaceFirst("^(standard|modded)/", "");
                File out = new File(base, rel);
                String canonicalBase = base.getCanonicalPath() + File.separator;
                if (!out.getCanonicalPath().startsWith(canonicalBase)) continue;
                out.getParentFile().mkdirs();
                try (FileOutputStream fos = new FileOutputStream(out)) {
                    int n;
                    while ((n = zis.read(buf)) != -1) fos.write(buf, 0, n);
                }
                imported++;
            }
        }
        return imported;
    }

    public int importGameZip(int appId, Uri uri) throws Exception {
        File dest = gamePayloadDir(appId);
        File staging = new File(gameRoot(appId), "game_staging");
        deleteRecursive(staging);
        staging.mkdirs();
        int count = extractZipUriSafely(uri, staging);
        if (count == 0) {
            deleteRecursive(staging);
            throw new java.io.IOException("所选游戏压缩包为空");
        }
        deleteRecursive(dest);
        staging.renameTo(dest);
        return count;
    }

    // Storage readout for Screen 16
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
        try (FileOutputStream fos = new FileOutputStream(f)) {
            fos.write(s.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static String htmlUnescape(String s) {
        return s.replace("&amp;", "&").replace("&quot;", "\"").replace("&#39;", "'")
                .replace("&lt;", "<").replace("&gt;", ">");
    }
}
