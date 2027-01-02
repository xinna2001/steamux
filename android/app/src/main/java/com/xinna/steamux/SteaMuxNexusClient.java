package com.xinna.steamux;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.Uri;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

/**
 * Native In-App Nexus Mods GraphQL v2 Search, Official API Key / NXM Auth & One-Tap ZIP Auto-Installer:
 * - Queries https://api.nexusmods.com/v2/graphql directly (zero API key needed to browse & search top mods!).
 * - Filters out SMAPI loader itself (modId == 2400) on Stardew Valley (413150).
 * - Supports encrypted Nexus API Key binding via SteaMuxKeystoreVault (validated at /v1/users/validate.json).
 * - Downloads Mod ZIP directly via Nexus CDN API (for Premium or nxm://?key=...&expires=...) or via
 *   in-app WebView stream capture, then atomically validates + extracts + auto-enables via SteaMuxCatalogAndStore!
 */
public final class SteaMuxNexusClient {

    private static final String GRAPHQL_V2_URL = "https://api.nexusmods.com/v2/graphql";
    private static final String API_V1_BASE = "https://api.nexusmods.com/v1";

    public static final int AUTH_SIGNED_OUT = 0;
    public static final int AUTH_SAVED_PERSISTENT = 1;
    public static final int AUTH_SESSION_ONLY = 2;
    public static final int AUTH_TEMPORARILY_LOCKED = 3;

    public static final int SORT_ENDORSEMENTS = 0;
    public static final int SORT_DOWNLOADS = 1;
    public static final int SORT_NEWEST = 2;
    public static final int SORT_LAST_UPDATED = 3;

    private static final Object SESSION_LOCK = new Object();
    private static String sessionOnlyApiKey = null;
    private static String sessionOnlyUserName = null;
    private static boolean sessionOnlyIsPremium = false;
    private static boolean persistenceFallbackWarning = false;

    public static final class HttpResponse {
        public final int code;
        public final String body;

        public HttpResponse(int code, String body) {
            this.code = code;
            this.body = body != null ? body : "";
        }
    }

    public interface HttpTransportOverride {
        HttpResponse executeGet(String urlStr, String apiKey) throws Exception;
    }

    private static volatile HttpTransportOverride transportOverrideForTests = null;

    public static void setTransportOverrideForTests(HttpTransportOverride override) {
        transportOverrideForTests = override;
    }

    public static void clearSessionStateForTests() {
        synchronized (SESSION_LOCK) {
            sessionOnlyApiKey = null;
            sessionOnlyUserName = null;
            sessionOnlyIsPremium = false;
            persistenceFallbackWarning = false;
        }
        transportOverrideForTests = null;
    }

    public static final class NexusModEntry {
        public final int modId;
        public final String name;
        public final String summary;
        public final String version;
        public final long downloads;
        public final String domainName;
        public final long endorsements;
        public final String pictureUrl;
        public final String author;
        public final long updatedEpochSeconds;

        public NexusModEntry(int modId, String name, String summary, String version, long downloads, String domainName) {
            this(modId, name, summary, version, downloads, domainName, 0L, "", "", 0L);
        }

        public NexusModEntry(
                int modId,
                String name,
                String summary,
                String version,
                long downloads,
                String domainName,
                long endorsements,
                String pictureUrl,
                String author,
                long updatedEpochSeconds
        ) {
            this.modId = modId;
            this.name = name;
            this.summary = summary;
            this.version = version;
            this.downloads = downloads;
            this.domainName = domainName;
            this.endorsements = endorsements;
            this.pictureUrl = pictureUrl != null ? pictureUrl : "";
            this.author = author != null ? author : "";
            this.updatedEpochSeconds = updatedEpochSeconds;
        }

        public String pageUrl() {
            return "https://www.nexusmods.com/" + domainName + "/mods/" + modId + "?tab=files";
        }
    }

    public static final class NexusSearchPage {
        public final int totalCount;
        public final int offset;
        public final List<NexusModEntry> items;

        public NexusSearchPage(int totalCount, int offset, List<NexusModEntry> items) {
            this.totalCount = totalCount;
            this.offset = offset;
            this.items = items != null ? items : Collections.<NexusModEntry>emptyList();
        }
    }

    public static final class AccountStatus {
        public final boolean authorized;
        public final String userName;
        public final boolean isPremium;
        public final int authState;
        public final boolean persistenceFallback;
        public final boolean oldAuthSurvived;

        public AccountStatus(boolean authorized, String userName, boolean isPremium) {
            this(authorized, userName, isPremium, authorized ? AUTH_SAVED_PERSISTENT : AUTH_SIGNED_OUT, false, false);
        }

        public AccountStatus(boolean authorized, String userName, boolean isPremium, int authState, boolean persistenceFallback) {
            this(authorized, userName, isPremium, authState, persistenceFallback, false);
        }

        public AccountStatus(
                boolean authorized,
                String userName,
                boolean isPremium,
                int authState,
                boolean persistenceFallback,
                boolean oldAuthSurvived
        ) {
            this.authorized = authorized;
            this.userName = userName;
            this.isPremium = isPremium;
            this.authState = authState;
            this.persistenceFallback = persistenceFallback;
            this.oldAuthSurvived = oldAuthSurvived;
        }
    }

    private final Context appContext;
    private final SteaMuxKeystoreVault vault;
    private final SharedPreferences prefs;

    public SteaMuxNexusClient(Context context) {
        this.appContext = context.getApplicationContext();
        this.vault = new SteaMuxKeystoreVault(appContext);
        this.prefs = appContext.getSharedPreferences("steamux_clean_prefs_v2", Context.MODE_PRIVATE);
    }

    public static String domainForApp(int appId) {
        switch (appId) {
            case SteaMuxCatalogAndStore.APP_STARDEW:
                return "stardewvalley";
            case SteaMuxCatalogAndStore.APP_CARD_SURVIVAL:
                return "cardsurvivalfantasyforest";
            case SteaMuxCatalogAndStore.APP_BROTATO:
                return "brotato";
            case SteaMuxCatalogAndStore.APP_DST:
                return "dontstarvetogether";
            default:
                return "slaythespire2";
        }
    }

    private static final String AUTH_RECORD_KEY = "nexus_auth_v2";
    private static final String LEGACY_API_KEY = "nexus_api_key";

    private static String encodeAuthRecordJson(String key, String name, boolean isPremium) {
        try {
            JSONObject obj = new JSONObject();
            obj.put("v", 2);
            obj.put("apiKey", key);
            obj.put("name", name);
            obj.put("premium", isPremium);
            return obj.toString();
        } catch (Exception e) {
            return "";
        }
    }

    private static String[] tryParseAuthRecordJson(String raw) {
        if (raw == null || raw.trim().length() < 8) return null;
        try {
            JSONObject obj = new JSONObject(raw);
            String k = obj.optString("apiKey", "").trim();
            String n = obj.optString("name", "").trim();
            if (k.isEmpty() || !obj.has("premium")) return null;
            if (n.isEmpty()) n = "Nexus 用户";
            boolean p = obj.optBoolean("premium", false);
            return new String[]{k, n, p ? "1" : "0"};
        } catch (Exception e) {
            return null;
        }
    }

    public AccountStatus getAccountStatus() {
        synchronized (SESSION_LOCK) {
            if (sessionOnlyApiKey != null && !sessionOnlyApiKey.trim().isEmpty()) {
                String sUser = (sessionOnlyUserName != null && !sessionOnlyUserName.isEmpty())
                        ? sessionOnlyUserName
                        : "Nexus 用户";
                return new AccountStatus(true, sUser, sessionOnlyIsPremium, AUTH_SESSION_ONLY, persistenceFallbackWarning);
            }
        }

        // 1. Atomic v2 record (apiKey + userName + isPremium stored & verified together)
        SteaMuxKeystoreVault.ReadResult v2Res = vault.readSecretWithStatus(AUTH_RECORD_KEY);
        if (v2Res.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR) {
            return new AccountStatus(false, "钥匙串待解锁", false, AUTH_TEMPORARILY_LOCKED, false);
        }
        if (v2Res.status == SteaMuxKeystoreVault.ReadStatus.FOUND) {
            String[] parsed = tryParseAuthRecordJson(v2Res.value);
            if (parsed != null) {
                return new AccountStatus(true, parsed[1], "1".equals(parsed[2]), AUTH_SAVED_PERSISTENT, false);
            }
        }

        // 2. Legacy v1 migration (nexus_api_key + SharedPreferences)
        SteaMuxKeystoreVault.ReadResult res = vault.readSecretWithStatus(LEGACY_API_KEY);
        String user = prefs.getString("nexus_user_name", "");
        boolean prem = prefs.getBoolean("nexus_is_premium", false);
        if (res.status == SteaMuxKeystoreVault.ReadStatus.LOCKED_OR_ERROR) {
            return new AccountStatus(
                    false,
                    (user != null && !user.isEmpty()) ? user : "钥匙串待解锁",
                    prem,
                    AUTH_TEMPORARILY_LOCKED,
                    false);
        }
        boolean ok = res.status == SteaMuxKeystoreVault.ReadStatus.FOUND
                && res.value != null && !res.value.trim().isEmpty();
        if (ok) {
            String cleanKey = res.value.trim();
            String cleanUser = (user != null && !user.isEmpty()) ? user : "Nexus 用户";
            String migrated = encodeAuthRecordJson(cleanKey, cleanUser, prem);
            if (!migrated.isEmpty() && vault.putSecret(AUTH_RECORD_KEY, migrated)) {
                SteaMuxKeystoreVault.ReadResult check = vault.readSecretWithStatus(AUTH_RECORD_KEY);
                String[] checkParsed = check.status == SteaMuxKeystoreVault.ReadStatus.FOUND ? tryParseAuthRecordJson(check.value) : null;
                if (checkParsed != null && cleanKey.equals(checkParsed[0]) && cleanUser.equals(checkParsed[1]) && (prem == "1".equals(checkParsed[2]))) {
                    vault.removeSecret(LEGACY_API_KEY);
                    prefs.edit().remove("nexus_user_name").remove("nexus_is_premium").commit();
                }
            }
            return new AccountStatus(true, cleanUser, prem, AUTH_SAVED_PERSISTENT, false);
        }
        return new AccountStatus(false, "", false, AUTH_SIGNED_OUT, false);
    }

    private String getEffectiveApiKey() {
        synchronized (SESSION_LOCK) {
            if (sessionOnlyApiKey != null && !sessionOnlyApiKey.trim().isEmpty()) {
                return sessionOnlyApiKey;
            }
        }
        String v2 = vault.getSecret(AUTH_RECORD_KEY);
        String[] parsed = tryParseAuthRecordJson(v2);
        if (parsed != null) return parsed[0];
        return vault.getSecret(LEGACY_API_KEY);
    }

    private boolean hasSurvivingPersistedAuth() {
        SteaMuxKeystoreVault.ReadResult r1 = vault.readSecretWithStatus(AUTH_RECORD_KEY);
        if (r1.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND) return true;
        SteaMuxKeystoreVault.ReadResult r2 = vault.readSecretWithStatus(LEGACY_API_KEY);
        return r2.status != SteaMuxKeystoreVault.ReadStatus.NOT_FOUND;
    }

    public boolean signOut() {
        synchronized (SESSION_LOCK) {
            sessionOnlyApiKey = null;
            sessionOnlyUserName = null;
            sessionOnlyIsPremium = false;
            persistenceFallbackWarning = false;
        }
        vault.removeSecret(AUTH_RECORD_KEY);
        vault.removeSecret(LEGACY_API_KEY);
        prefs.edit().remove("nexus_user_name").remove("nexus_is_premium").commit();
        return !hasSurvivingPersistedAuth();
    }

    public AccountStatus saveValidatedCredentials(String rawKey, String userName, boolean isPremium, boolean keepSignedIn) {
        String key = rawKey != null ? rawKey.trim() : "";
        String cleanUser = (userName != null && !userName.trim().isEmpty()) ? userName.trim() : "Nexus 用户";
        if (!keepSignedIn) {
            vault.removeSecret(AUTH_RECORD_KEY);
            vault.removeSecret(LEGACY_API_KEY);
            prefs.edit().remove("nexus_user_name").remove("nexus_is_premium").commit();
            if (hasSurvivingPersistedAuth()) {
                synchronized (SESSION_LOCK) {
                    sessionOnlyApiKey = null;
                    sessionOnlyUserName = null;
                    sessionOnlyIsPremium = false;
                    persistenceFallbackWarning = false;
                }
                AccountStatus surviving = getAccountStatus();
                return new AccountStatus(surviving.authorized, surviving.userName, surviving.isPremium, surviving.authState, false, true);
            }
            synchronized (SESSION_LOCK) {
                sessionOnlyApiKey = key;
                sessionOnlyUserName = cleanUser;
                sessionOnlyIsPremium = isPremium;
                persistenceFallbackWarning = false;
            }
            return new AccountStatus(true, cleanUser, isPremium, AUTH_SESSION_ONLY, false, false);
        }

        String recordJson = encodeAuthRecordJson(key, cleanUser, isPremium);
        boolean persisted = !recordJson.isEmpty() && vault.putSecret(AUTH_RECORD_KEY, recordJson);
        if (persisted) {
            SteaMuxKeystoreVault.ReadResult verify = vault.readSecretWithStatus(AUTH_RECORD_KEY);
            String[] vp = verify.status == SteaMuxKeystoreVault.ReadStatus.FOUND ? tryParseAuthRecordJson(verify.value) : null;
            persisted = vp != null
                    && key.equals(vp[0])
                    && cleanUser.equals(vp[1])
                    && (isPremium == "1".equals(vp[2]));
        }

        if (!persisted) {
            vault.removeSecret(AUTH_RECORD_KEY);
            vault.removeSecret(LEGACY_API_KEY);
            prefs.edit().remove("nexus_user_name").remove("nexus_is_premium").commit();
            if (hasSurvivingPersistedAuth()) {
                synchronized (SESSION_LOCK) {
                    sessionOnlyApiKey = null;
                    sessionOnlyUserName = null;
                    sessionOnlyIsPremium = false;
                    persistenceFallbackWarning = true;
                }
                AccountStatus surviving = getAccountStatus();
                return new AccountStatus(surviving.authorized, surviving.userName, surviving.isPremium, surviving.authState, true, true);
            }
            synchronized (SESSION_LOCK) {
                sessionOnlyApiKey = key;
                sessionOnlyUserName = cleanUser;
                sessionOnlyIsPremium = isPremium;
                persistenceFallbackWarning = true;
            }
            return new AccountStatus(true, cleanUser, isPremium, AUTH_SESSION_ONLY, true, false);
        }

        vault.removeSecret(LEGACY_API_KEY);
        prefs.edit().remove("nexus_user_name").remove("nexus_is_premium").commit();
        synchronized (SESSION_LOCK) {
            sessionOnlyApiKey = null;
            sessionOnlyUserName = null;
            sessionOnlyIsPremium = false;
            persistenceFallbackWarning = false;
        }
        return new AccountStatus(true, cleanUser, isPremium, AUTH_SAVED_PERSISTENT, false);
    }

    public AccountStatus validateAndSaveApiKey(String rawKey) throws Exception {
        return validateAndSaveApiKey(rawKey, true);
    }

    public AccountStatus validateAndSaveApiKey(String rawKey, boolean keepSignedIn) throws Exception {
        String key = rawKey != null ? rawKey.trim() : "";
        if (key.isEmpty()) {
            throw new java.io.IOException("请输入有效的 Nexus Mods API Key");
        }
        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(appContext) && transportOverrideForTests == null) {
            throw new java.io.IOException("连不上 Nexus Mods，请检查网络");
        }
        String previousKey = getEffectiveApiKey();
        String validateUrl = API_V1_BASE + "/users/validate.json";
        HttpTransportOverride override = transportOverrideForTests;
        if (override != null) {
            HttpResponse mockResp = override.executeGet(validateUrl, key);
            int code = mockResp != null ? mockResp.code : 500;
            if (code == 401 || code == 403) {
                synchronized (SESSION_LOCK) {
                    String currentKey = getEffectiveApiKey();
                    if (previousKey != null && previousKey.trim().equals(key)
                            && currentKey != null && currentKey.trim().equals(key)) {
                        signOut();
                    }
                }
                throw new java.io.IOException("API Key 无效或已失效，请重新复制");
            }
            if (code != 200) {
                throw new java.io.IOException("Nexus Mods 验证失败 (HTTP " + code + ")");
            }
            JSONObject obj = new JSONObject(mockResp.body);
            String name = obj.optString("name", "Nexus 用户").trim();
            boolean isPrem = obj.optBoolean("is_premium", false);
            return saveValidatedCredentials(key, name, isPrem, keepSignedIn);
        }

        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(validateUrl).openConnection();
            conn.setConnectTimeout(7000);
            conn.setReadTimeout(9000);
            conn.setRequestProperty("apikey", key);
            conn.setRequestProperty("Accept", "application/json");
            conn.setRequestProperty("Application-Name", "SteaMux");
            conn.setRequestProperty("Application-Version", "1.0.5");
            conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
            int code = conn.getResponseCode();
            if (code == 401 || code == 403) {
                // Only clear local binding if the rejected API key is STILL the active stored key!
                synchronized (SESSION_LOCK) {
                    String currentKey = getEffectiveApiKey();
                    if (previousKey != null && previousKey.trim().equals(key)
                            && currentKey != null && currentKey.trim().equals(key)) {
                        signOut();
                    }
                }
                throw new java.io.IOException("API Key 无效或已失效，请重新复制");
            }
            if (code != 200) {
                throw new java.io.IOException("Nexus Mods 验证失败 (HTTP " + code + ")");
            }
            JSONObject obj = new JSONObject(readUtf8Bounded(conn.getInputStream(), 65536));
            String name = obj.optString("name", "Nexus 用户").trim();
            boolean isPrem = obj.optBoolean("is_premium", false);
            return saveValidatedCredentials(key, name, isPrem, keepSignedIn);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    /**
     * Searches Nexus Mods GraphQL v2 directly for top/matching mods.
     * Throws IOException with clean Chinese message when offline.
     */
    public List<NexusModEntry> searchMods(int appId, String rawQuery) throws Exception {
        return searchModsPage(appId, rawQuery, SORT_ENDORSEMENTS, 0, 24).items;
    }

    public NexusSearchPage searchModsPage(int appId, String rawQuery, int sortMode, int offset, int count) throws Exception {
        if (!SteaMuxAndroidSteamAuth.hasActiveNetwork(appContext)) {
            throw new java.io.IOException("连不上 Nexus Mods，请检查网络");
        }
        String domain = domainForApp(appId);
        String q = rawQuery != null ? rawQuery.trim() : "";
        int safeOffset = Math.max(0, offset);
        int safeCount = Math.max(1, Math.min(40, count));

        JSONObject filter = new JSONObject();
        JSONArray domArr = new JSONArray();
        domArr.put(new JSONObject().put("value", domain).put("op", "EQUALS"));
        filter.put("gameDomainName", domArr);
        if (!q.isEmpty()) {
            JSONArray nameArr = new JSONArray();
            nameArr.put(new JSONObject().put("value", q).put("op", "WILDCARD"));
            filter.put("name", nameArr);
        }

        String sortField;
        switch (sortMode) {
            case SORT_DOWNLOADS:
                sortField = "downloads";
                break;
            case SORT_NEWEST:
                sortField = "createdAt";
                break;
            case SORT_LAST_UPDATED:
                sortField = "updatedAt";
                break;
            default:
                sortField = "endorsements";
                break;
        }
        JSONArray sortArr = new JSONArray();
        sortArr.put(new JSONObject().put(sortField, new JSONObject().put("direction", "DESC")));

        String gql = "query($filter: ModsFilter!, $sort: [ModsSort!], $offset: Int, $count: Int) { "
                + "mods(filter: $filter, sort: $sort, offset: $offset, count: $count) { "
                + "totalCount nodes { modId name summary version downloads endorsements pictureUrl thumbnailUrl updatedAt uploader { name } } } }";
        JSONObject vars = new JSONObject()
                .put("filter", filter)
                .put("sort", sortArr)
                .put("offset", safeOffset)
                .put("count", safeCount);
        JSONObject payload = new JSONObject();
        payload.put("query", gql);
        payload.put("variables", vars);

        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(GRAPHQL_V2_URL).openConnection();
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(8000);
            conn.setReadTimeout(10000);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json; charset=UTF-8");
            conn.setRequestProperty("Accept", "application/json");
            conn.setRequestProperty("Application-Name", "SteaMux");
            conn.setRequestProperty("Application-Version", "1.0.5");
            conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.5");
            String apiKey = getEffectiveApiKey();
            if (apiKey != null && !apiKey.trim().isEmpty()) {
                conn.setRequestProperty("apikey", apiKey.trim());
            }
            byte[] bodyBytes = payload.toString().getBytes(StandardCharsets.UTF_8);
            try (OutputStream os = conn.getOutputStream()) {
                os.write(bodyBytes);
            }
            int code = conn.getResponseCode();
            if (code != 200) {
                throw new java.io.IOException("连不上 Nexus Mods，请检查网络");
            }
            JSONObject root = new JSONObject(readUtf8Bounded(conn.getInputStream(), 768 * 1024));
            JSONObject data = root.optJSONObject("data");
            JSONObject mods = data != null ? data.optJSONObject("mods") : null;
            int totalCount = mods != null ? mods.optInt("totalCount", 0) : 0;
            JSONArray nodes = mods != null ? mods.optJSONArray("nodes") : null;
            if (nodes == null) return new NexusSearchPage(0, safeOffset, Collections.<NexusModEntry>emptyList());

            List<NexusModEntry> list = new ArrayList<>();
            for (int i = 0; i < nodes.length(); i++) {
                JSONObject n = nodes.optJSONObject(i);
                if (n == null) continue;
                int mid = n.optInt("modId", 0);
                if (mid <= 0) continue;
                // Filter out SMAPI loader itself (2400) on Stardew Valley
                if (appId == SteaMuxCatalogAndStore.APP_STARDEW && mid == 2400) continue;
                String nm = n.optString("name", "").trim();
                if (nm.isEmpty()) continue;
                String sum = n.optString("summary", "").replaceAll("\\s+", " ").trim();
                String ver = n.optString("version", "1.0.0").trim();
                long dl = n.optLong("downloads", 0L);
                long end = n.optLong("endorsements", 0L);
                String thumb = n.optString("thumbnailUrl", "").trim();
                if (thumb.isEmpty()) thumb = n.optString("pictureUrl", "").trim();
                JSONObject uploader = n.optJSONObject("uploader");
                String author = uploader != null ? uploader.optString("name", "").trim() : "";
                long updatedEpoch = 0L;
                String ua = n.optString("updatedAt", "").trim();
                if (!ua.isEmpty()) {
                    try { updatedEpoch = java.time.Instant.parse(ua).getEpochSecond(); } catch (Throwable ignored) {}
                }
                list.add(new NexusModEntry(mid, nm, sum, ver, dl, domain, end, thumb, author, updatedEpoch));
            }
            return new NexusSearchPage(Math.max(totalCount, safeOffset + list.size()), safeOffset, list);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    /**
     * Resolves and downloads a direct Nexus CDN ZIP when either:
     * 1) User has a Premium API Key (direct download without nxm key), OR
     * 2) An nxm://<domain>/mods/<modId>/files/<fileId>?key=...&expires=... link was captured!
     */
    public File downloadViaNexusApiIfPossible(int appId, int modId, Uri optionalNxmUri) throws Exception {
        String apiKey = getEffectiveApiKey();
        if (apiKey == null || apiKey.trim().isEmpty()) {
            return null;
        }
        String domain = domainForApp(appId);
        int targetModId = modId;
        int targetFileId = 0;
        String nxmKey = null;
        String nxmExpires = null;

        if (optionalNxmUri != null && "nxm".equalsIgnoreCase(optionalNxmUri.getScheme())) {
            String host = optionalNxmUri.getHost();
            if (host != null && !host.isEmpty()) domain = host;
            List<String> segs = optionalNxmUri.getPathSegments();
            // Expected: /mods/{modId}/files/{fileId}
            if (segs != null && segs.size() >= 4
                    && "mods".equalsIgnoreCase(segs.get(0))
                    && "files".equalsIgnoreCase(segs.get(2))) {
                try {
                    targetModId = Integer.parseInt(segs.get(1));
                    targetFileId = Integer.parseInt(segs.get(3));
                } catch (NumberFormatException ignored) {}
            }
            nxmKey = optionalNxmUri.getQueryParameter("key");
            nxmExpires = optionalNxmUri.getQueryParameter("expires");
        }

        if (targetFileId <= 0) {
            AccountStatus st = getAccountStatus();
            if (!st.isPremium && (nxmKey == null || nxmKey.isEmpty())) {
                return null; // Free accounts require nxm:// key/expires or in-app WebView download
            }
            targetFileId = pickPrimaryFileId(domain, targetModId, apiKey);
            if (targetFileId <= 0) return null;
        }

        StringBuilder dlApi = new StringBuilder();
        dlApi.append(API_V1_BASE).append("/games/").append(domain)
                .append("/mods/").append(targetModId)
                .append("/files/").append(targetFileId)
                .append("/download_link.json");
        if (nxmKey != null && !nxmKey.isEmpty() && nxmExpires != null && !nxmExpires.isEmpty()) {
            dlApi.append("?key=").append(URLEncoder.encode(nxmKey, "UTF-8"))
                    .append("&expires=").append(URLEncoder.encode(nxmExpires, "UTF-8"));
        }

        String cdnUrl = fetchFirstDownloadCdnUrl(dlApi.toString(), apiKey);
        if (cdnUrl == null || cdnUrl.isEmpty()) return null;
        return downloadZipStreamToTemp(cdnUrl, null, null, "nexus_" + targetModId + "_" + targetFileId + ".zip");
    }

    public File downloadZipStreamToTemp(String urlStr, String cookieHeader, String userAgent, String fileNameHint) throws Exception {
        File cacheDir = new File(appContext.getCacheDir(), "nexus_downloads");
        if (!cacheDir.exists()) cacheDir.mkdirs();
        String safeName = (fileNameHint != null && !fileNameHint.isEmpty())
                ? fileNameHint.replaceAll("[^A-Za-z0-9._\\-]", "_")
                : ("nexus_mod_" + System.currentTimeMillis() + ".zip");
        if (!safeName.toLowerCase(Locale.US).endsWith(".zip")) safeName += ".zip";
        File out = new File(cacheDir, safeName);
        File part = new File(cacheDir, safeName + ".part");
        if (part.exists()) part.delete();

        String current = urlStr;
        for (int hop = 0; hop < 6; hop++) {
            HttpURLConnection conn = (HttpURLConnection) new URL(current).openConnection();
            conn.setInstanceFollowRedirects(false);
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(25000);
            conn.setRequestProperty("User-Agent", (userAgent != null && !userAgent.isEmpty()) ? userAgent : "SteaMux-Android/1.0.5");
            if (cookieHeader != null && !cookieHeader.isEmpty()) {
                conn.setRequestProperty("Cookie", cookieHeader);
            }
            int code = conn.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = conn.getHeaderField("Location");
                conn.disconnect();
                if (loc == null) throw new java.io.IOException("下载重定向缺失目标地址");
                current = new URL(new URL(current), loc).toString();
                continue;
            }
            if (code != 200) {
                conn.disconnect();
                throw new java.io.IOException("下载模组压缩包失败 (HTTP " + code + ")");
            }
            try (InputStream in = conn.getInputStream();
                 FileOutputStream fos = new FileOutputStream(part)) {
                byte[] buf = new byte[32768];
                long total = 0L;
                int n;
                while ((n = in.read(buf)) != -1) {
                    total += n;
                    if (total > 256L * 1024L * 1024L) {
                        throw new java.io.IOException("模组压缩包超出 256MB 安全上限");
                    }
                    fos.write(buf, 0, n);
                }
            } finally {
                conn.disconnect();
            }
            if (part.length() < 32) {
                part.delete();
                throw new java.io.IOException("下载到的模组压缩包为空或未完整返回");
            }
            if (out.exists()) out.delete();
            if (!part.renameTo(out)) {
                part.delete();
                throw new java.io.IOException("保存模组临时压缩包失败");
            }
            return out;
        }
        throw new java.io.IOException("下载模组重定向次数过多");
    }

    private int pickPrimaryFileId(String domain, int modId, String apiKey) throws Exception {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(API_V1_BASE + "/games/" + domain + "/mods/" + modId + "/files.json").openConnection();
            conn.setConnectTimeout(7000);
            conn.setReadTimeout(9000);
            conn.setRequestProperty("apikey", apiKey);
            conn.setRequestProperty("Accept", "application/json");
            int code = conn.getResponseCode();
            if (code == 401) {
                signOut();
                return 0;
            }
            if (code != 200) return 0;
            JSONObject obj = new JSONObject(readUtf8Bounded(conn.getInputStream(), 256 * 1024));
            JSONArray files = obj.optJSONArray("files");
            if (files == null || files.length() == 0) return 0;
            int fallbackId = 0;
            for (int i = files.length() - 1; i >= 0; i--) {
                JSONObject f = files.optJSONObject(i);
                if (f == null) continue;
                int fid = f.optInt("file_id", 0);
                String name = f.optString("file_name", "").toLowerCase(Locale.US);
                if (fid <= 0 || (!name.isEmpty() && !name.endsWith(".zip"))) continue;
                if (fallbackId == 0) fallbackId = fid;
                if (f.optBoolean("is_primary", false) || "MAIN".equalsIgnoreCase(f.optString("category_name", ""))) {
                    return fid;
                }
            }
            return fallbackId;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private String fetchFirstDownloadCdnUrl(String urlStr, String apiKey) throws Exception {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(urlStr).openConnection();
            conn.setConnectTimeout(7000);
            conn.setReadTimeout(9000);
            conn.setRequestProperty("apikey", apiKey);
            conn.setRequestProperty("Accept", "application/json");
            int code = conn.getResponseCode();
            if (code == 401) {
                signOut();
                return null;
            }
            if (code != 200) return null;
            JSONArray arr = new JSONArray(readUtf8Bounded(conn.getInputStream(), 65536));
            if (arr.length() == 0) return null;
            JSONObject first = arr.optJSONObject(0);
            return first != null ? first.optString("URI", null) : null;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private static String readUtf8Bounded(InputStream in, int maxBytes) throws Exception {
        ByteArrayOutputStream bos = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int total = 0;
        int n;
        while ((n = in.read(buf)) != -1) {
            total += n;
            if (total > maxBytes) break;
            bos.write(buf, 0, n);
        }
        return new String(bos.toByteArray(), StandardCharsets.UTF_8);
    }
}
