package com.xinna.steamux;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.math.BigInteger;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.KeyFactory;
import java.security.PublicKey;
import java.security.spec.RSAPublicKeySpec;
import java.util.Locale;

import javax.crypto.Cipher;

/**
 * Official Valve Steam Authentication & Pre-Auth Route Prober for SteaMux Android:
 * - Zero QR code challenge (mobile-first account + password + on-demand Steam Guard code only).
 * - Probes official Valve endpoints + HK/APAC CM gateways strictly BEFORE encrypting or sending
 *   the user's password so unreachable/offline states fail cleanly with "连不上 Steam，请检查网络"
 *   without ever popping raw English WebView error pages or re-submitting credentials across nodes.
 * - Uses official IAuthenticationService RSA-PKCS1-v1.5 encryption -> BeginAuthSessionViaCredentials
 *   -> UpdateAuthSessionWithSteamGuardCode -> PollAuthSessionStatus -> verified 17-digit SteamID64.
 */
public final class SteaMuxAndroidSteamAuth {

    private static final String[] OFFICIAL_API_ORIGINS = new String[]{
            "https://api.steampowered.com"
    };

    private static final String OFFICIAL_BACKUP_AUTH_ORIGIN = "https://login.steampowered.com";

    // Official Valve Hong Kong / Tokyo / Singapore WebSocket CM gateways for mainland reachability check
    private static final String[][] OFFICIAL_CM_SEEDS = new String[][]{
            {"cmp1-hkg1.steamserver.net", "27019"},
            {"cmp1-tyo1.steamserver.net", "27019"},
            {"cmp1-sgp1.steamserver.net", "27019"}
    };

    public static final class RouteProbe {
        public final boolean reachable;
        public final long bestRttMs;
        public final String activeApiOrigin;
        public final String userHint;
        public final String networkKey;
        public final long probedAtMs;

        public RouteProbe(boolean reachable, long bestRttMs, String activeApiOrigin, String userHint) {
            this(reachable, bestRttMs, activeApiOrigin, userHint, "default", System.currentTimeMillis());
        }

        public RouteProbe(boolean reachable, long bestRttMs, String activeApiOrigin, String userHint, String networkKey, long probedAtMs) {
            this.reachable = reachable;
            this.bestRttMs = bestRttMs;
            this.activeApiOrigin = activeApiOrigin;
            this.userHint = userHint;
            this.networkKey = networkKey != null ? networkKey : "default";
            this.probedAtMs = probedAtMs;
        }
    }

    public static final class AuthOutcome {
        public static final int STATUS_SUCCESS = 0;
        public static final int STATUS_NEEDS_GUARD = 1;
        public static final int STATUS_NETWORK_ERROR = 2;
        public static final int STATUS_AUTH_ERROR = 3;
        public static final int STATUS_GUARD_RETRYABLE = 4;

        public final int status;
        public final String message;
        public final String apiOrigin;
        public final String clientId;
        public final String requestId;
        public final String steamId64;
        public final int guardCodeType; // 3 = device_code (2FA), 2 = email_code
        public final String guardPrompt;
        public final String accessToken;
        public final String refreshToken;
        public final String accountName;

        private AuthOutcome(
                int status,
                String message,
                String apiOrigin,
                String clientId,
                String requestId,
                String steamId64,
                int guardCodeType,
                String guardPrompt,
                String accessToken,
                String refreshToken,
                String accountName
        ) {
            this.status = status;
            this.message = message;
            this.apiOrigin = apiOrigin;
            this.clientId = clientId;
            this.requestId = requestId;
            this.steamId64 = steamId64;
            this.guardCodeType = guardCodeType;
            this.guardPrompt = guardPrompt;
            this.accessToken = accessToken;
            this.refreshToken = refreshToken;
            this.accountName = accountName;
        }

        public static AuthOutcome networkError(String msg) {
            return new AuthOutcome(STATUS_NETWORK_ERROR, msg, null, null, null, null, 0, null, null, null, null);
        }

        public static AuthOutcome authError(String msg) {
            return new AuthOutcome(STATUS_AUTH_ERROR, msg, null, null, null, null, 0, null, null, null, null);
        }

        public static AuthOutcome guardRetryableError(String msg) {
            return new AuthOutcome(STATUS_GUARD_RETRYABLE, msg, null, null, null, null, 0, null, null, null, null);
        }

        public static AuthOutcome needsGuard(
                String apiOrigin,
                String clientId,
                String requestId,
                String steamId64,
                int codeType,
                String prompt,
                String accountName
        ) {
            return new AuthOutcome(STATUS_NEEDS_GUARD, prompt, apiOrigin, clientId, requestId, steamId64, codeType, prompt, null, null, accountName);
        }

        public static AuthOutcome success(String steamId64, String accountName, String accessToken, String refreshToken) {
            return new AuthOutcome(STATUS_SUCCESS, "登录成功", null, null, null, steamId64, 0, null, accessToken, refreshToken, accountName);
        }
    }

    private SteaMuxAndroidSteamAuth() {}

    public static boolean hasActiveNetwork(Context context) {
        if (context == null) return true;
        try {
            ConnectivityManager cm = (ConnectivityManager) context.getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return false;
            Network active = cm.getActiveNetwork();
            if (active == null) return false;
            NetworkCapabilities caps = cm.getNetworkCapabilities(active);
            return caps != null && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET);
        } catch (Throwable ignored) {
            return false;
        }
    }

    /**
     * Probes official Steam directory / WebAPI reachability strictly BEFORE any credential submission.
     * Disables auto-redirects and verifies authentic Valve WebAPI JSON payload before reporting healthy!
     */
    public static RouteProbe probeOfficialRoutes(Context context) {
        if (!hasActiveNetwork(context)) {
            return new RouteProbe(false, -1L, null, "连不上 Steam，请检查网络", "none", System.currentTimeMillis());
        }

        String netKey = activeNetworkKey(context);
        long bestMs = Long.MAX_VALUE;
        String healthyOrigin = null;
        int lastHttpCode = 0;
        boolean sawPortalOrHtml = false;
        for (String origin : OFFICIAL_API_ORIGINS) {
            long t0 = System.currentTimeMillis();
            HttpURLConnection conn = null;
            try {
                URL url = new URL(origin + "/ISteamDirectory/GetCMListForConnect/v1/?cmtype=websockets&maxcount=6&format=json");
                conn = (HttpURLConnection) url.openConnection();
                conn.setInstanceFollowRedirects(false);
                conn.setConnectTimeout(3200);
                conn.setReadTimeout(3800);
                conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.2");
                int code = conn.getResponseCode();
                lastHttpCode = code;
                if (code == 200) {
                    String body = readProbeStreamSnippet(conn.getInputStream());
                    if (isValidSteamDirectoryPayload(body)) {
                        long dt = Math.max(1L, System.currentTimeMillis() - t0);
                        if (dt < bestMs) {
                            bestMs = dt;
                            healthyOrigin = origin;
                        }
                    } else {
                        sawPortalOrHtml = true;
                    }
                }
            } catch (Throwable ignored) {
            } finally {
                if (conn != null) conn.disconnect();
            }
        }

        if (healthyOrigin != null) {
            return new RouteProbe(true, bestMs, healthyOrigin, "", netKey, System.currentTimeMillis());
        }

        if (sawPortalOrHtml) {
            return new RouteProbe(false, -1L, null, "当前网络被重定向或需要门户认证，请检查网络", netKey, System.currentTimeMillis());
        }
        if (lastHttpCode == 403) {
            return new RouteProbe(false, -1L, null, "当前网络访问 Steam 登录接口受限 (HTTP 403)，请切换网络后重试", netKey, System.currentTimeMillis());
        }
        if (lastHttpCode == 429) {
            return new RouteProbe(false, -1L, null, "Steam 请求过于频繁 (HTTP 429)，请稍后再试", netKey, System.currentTimeMillis());
        }
        if (lastHttpCode >= 300 && lastHttpCode < 400) {
            return new RouteProbe(false, -1L, null, "当前网络被重定向或需要门户认证，请检查网络", netKey, System.currentTimeMillis());
        }
        if (lastHttpCode >= 400 && lastHttpCode < 500) {
            return new RouteProbe(false, -1L, null, "Steam 登录服务接口异常 (HTTP " + lastHttpCode + ")，请稍后点重试", netKey, System.currentTimeMillis());
        }
        if (lastHttpCode == 204 || (lastHttpCode > 0 && lastHttpCode < 300)) {
            return new RouteProbe(false, -1L, null, "Steam 登录服务响应异常，请检查网络后重试", netKey, System.currentTimeMillis());
        }

        // Only when primary WebAPI timed out or returned 5xx: directly verify the backup official auth service
        // via HTTP 200 + authentic RSA JSON payload BEFORE ever reporting it reachable or switching away from primary!
        HttpURLConnection backupConn = null;
        try {
            long t1 = System.currentTimeMillis();
            URL backupUrl = new URL(OFFICIAL_BACKUP_AUTH_ORIGIN + "/IAuthenticationService/GetPasswordRSAPublicKey/v1/?account_name=steam");
            backupConn = (HttpURLConnection) backupUrl.openConnection();
            backupConn.setInstanceFollowRedirects(false);
            backupConn.setConnectTimeout(3200);
            backupConn.setReadTimeout(3800);
            backupConn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.2");
            int backupCode = backupConn.getResponseCode();
            if (backupCode == 200) {
                String backupBody = readProbeStreamSnippet(backupConn.getInputStream());
                if (isValidSteamRsaKeyPayload(backupBody)) {
                    long backupDt = Math.max(1L, System.currentTimeMillis() - t1);
                    return new RouteProbe(true, backupDt, OFFICIAL_BACKUP_AUTH_ORIGIN, "主线路繁忙，已验证并切换 Steam 官方备用登录线路", netKey, System.currentTimeMillis());
                }
            }
        } catch (Throwable ignored) {
        } finally {
            if (backupConn != null) backupConn.disconnect();
        }

        String failMsg = lastHttpCode >= 500
                ? ("Steam 登录服务暂时繁忙 (HTTP " + lastHttpCode + ")，请稍后点重试")
                : "连不上 Steam，请检查网络";
        return new RouteProbe(false, -1L, null, failMsg, netKey, System.currentTimeMillis());
    }

    private static String readProbeStreamSnippet(java.io.InputStream in) throws Exception {
        if (in == null) return "";
        try {
            java.io.ByteArrayOutputStream bos = new java.io.ByteArrayOutputStream();
            byte[] buf = new byte[4096];
            int total = 0;
            int n;
            while ((n = in.read(buf)) != -1) {
                total += n;
                if (total > 32768) break;
                bos.write(buf, 0, n);
            }
            return new String(bos.toByteArray(), java.nio.charset.StandardCharsets.UTF_8);
        } finally {
            try { in.close(); } catch (Throwable ignored) {}
        }
    }

    private static String readProbeStreamSnippet(CharSequence cs) {
        return cs != null ? cs.toString() : "";
    }

    private static boolean isValidSteamDirectoryPayload(String raw) {
        if (raw == null) return false;
        String s = raw.trim();
        int[] p = new int[]{0};
        java.util.Map<String, Object> root = parseStrictJsonObject(s, p);
        if (root == null) return false;
        skipJsonWs(s, p);
        if (p[0] != s.length()) return false;
        Object respObj = root.get("response");
        if (!(respObj instanceof java.util.Map)) return false;
        Object serverList = ((java.util.Map<?, ?>) respObj).get("serverlist");
        if (!(serverList instanceof java.util.List) || ((java.util.List<?>) serverList).isEmpty()) {
            return false;
        }
        for (Object item : (java.util.List<?>) serverList) {
            if (item instanceof String && !((String) item).trim().isEmpty()) {
                return true;
            }
            if (item instanceof java.util.Map) {
                java.util.Map<?, ?> entry = (java.util.Map<?, ?>) item;
                Object ep = entry.get("endpoint");
                if (ep instanceof String && !((String) ep).trim().isEmpty()) return true;
                Object host = entry.get("host");
                if (host instanceof String && !((String) host).trim().isEmpty()) return true;
            }
        }
        return false;
    }

    private static boolean isValidSteamRsaKeyPayload(String raw) {
        if (raw == null) return false;
        String s = raw.trim();
        int[] p = new int[]{0};
        java.util.Map<String, Object> root = parseStrictJsonObject(s, p);
        if (root == null) return false;
        skipJsonWs(s, p);
        if (p[0] != s.length()) return false;
        Object respObj = root.get("response");
        if (!(respObj instanceof java.util.Map)) return false;
        java.util.Map<?, ?> resp = (java.util.Map<?, ?>) respObj;
        Object mod = resp.get("publickey_mod");
        Object exp = resp.get("publickey_exp");
        Object ts = resp.get("timestamp");
        return (mod instanceof String) && !((String) mod).trim().isEmpty()
                && (exp instanceof String) && !((String) exp).trim().isEmpty()
                && (ts instanceof String) && !((String) ts).trim().isEmpty();
    }

    private static void skipJsonWs(String s, int[] p) {
        int n = s.length();
        while (p[0] < n) {
            char c = s.charAt(p[0]);
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n') p[0]++;
            else break;
        }
    }

    private static Object parseStrictJsonValue(String s, int[] p, int depth) {
        if (depth > 24) return null;
        skipJsonWs(s, p);
        if (p[0] >= s.length()) return null;
        char c = s.charAt(p[0]);
        if (c == '{') return parseStrictJsonObject(s, p, depth + 1);
        if (c == '[') return parseStrictJsonArray(s, p, depth + 1);
        if (c == '"') return parseStrictJsonString(s, p);
        if (c == 't' && s.startsWith("true", p[0])) { p[0] += 4; return Boolean.TRUE; }
        if (c == 'f' && s.startsWith("false", p[0])) { p[0] += 5; return Boolean.FALSE; }
        if (c == 'n' && s.startsWith("null", p[0])) { p[0] += 4; return Void.TYPE; }
        if (c == '-' || (c >= '0' && c <= '9')) return parseStrictJsonNumber(s, p);
        return null;
    }

    private static java.util.Map<String, Object> parseStrictJsonObject(String s, int[] p) {
        return parseStrictJsonObject(s, p, 0);
    }

    private static java.util.Map<String, Object> parseStrictJsonObject(String s, int[] p, int depth) {
        skipJsonWs(s, p);
        if (p[0] >= s.length() || s.charAt(p[0]) != '{') return null;
        p[0]++;
        java.util.Map<String, Object> map = new java.util.HashMap<>();
        skipJsonWs(s, p);
        if (p[0] < s.length() && s.charAt(p[0]) == '}') {
            p[0]++;
            return map;
        }
        while (p[0] < s.length()) {
            skipJsonWs(s, p);
            String key = parseStrictJsonString(s, p);
            if (key == null) return null;
            skipJsonWs(s, p);
            if (p[0] >= s.length() || s.charAt(p[0]) != ':') return null;
            p[0]++;
            Object val = parseStrictJsonValue(s, p, depth);
            if (val == null) return null;
            if (val != Void.TYPE) map.put(key, val);
            skipJsonWs(s, p);
            if (p[0] >= s.length()) return null;
            char sep = s.charAt(p[0]);
            if (sep == '}') {
                p[0]++;
                return map;
            }
            if (sep != ',') return null;
            p[0]++;
        }
        return null;
    }

    private static java.util.List<Object> parseStrictJsonArray(String s, int[] p, int depth) {
        if (p[0] >= s.length() || s.charAt(p[0]) != '[') return null;
        p[0]++;
        java.util.List<Object> list = new java.util.ArrayList<>();
        skipJsonWs(s, p);
        if (p[0] < s.length() && s.charAt(p[0]) == ']') {
            p[0]++;
            return list;
        }
        while (p[0] < s.length()) {
            Object val = parseStrictJsonValue(s, p, depth);
            if (val == null) return null;
            list.add(val);
            skipJsonWs(s, p);
            if (p[0] >= s.length()) return null;
            char sep = s.charAt(p[0]);
            if (sep == ']') {
                p[0]++;
                return list;
            }
            if (sep != ',') return null;
            p[0]++;
        }
        return null;
    }

    private static String parseStrictJsonString(String s, int[] p) {
        if (p[0] >= s.length() || s.charAt(p[0]) != '"') return null;
        p[0]++;
        StringBuilder sb = new StringBuilder();
        while (p[0] < s.length()) {
            char c = s.charAt(p[0]++);
            if (c == '"') return sb.toString();
            if (c < 0x20) return null;
            if (c == '\\') {
                if (p[0] >= s.length()) return null;
                char esc = s.charAt(p[0]++);
                if (esc == 'u') {
                    if (p[0] + 4 > s.length()) return null;
                    for (int k = 0; k < 4; k++) {
                        char h = s.charAt(p[0] + k);
                        if (!((h >= '0' && h <= '9') || (h >= 'a' && h <= 'f') || (h >= 'A' && h <= 'F'))) return null;
                    }
                    sb.append((char) Integer.parseInt(s.substring(p[0], p[0] + 4), 16));
                    p[0] += 4;
                } else if (esc == '"' || esc == '\\' || esc == '/') {
                    sb.append(esc);
                } else if (esc == 'b') {
                    sb.append('\b');
                } else if (esc == 'f') {
                    sb.append('\f');
                } else if (esc == 'n') {
                    sb.append('\n');
                } else if (esc == 'r') {
                    sb.append('\r');
                } else if (esc == 't') {
                    sb.append('\t');
                } else {
                    return null;
                }
            } else {
                sb.append(c);
            }
        }
        return null;
    }

    private static Number parseStrictJsonNumber(String s, int[] p) {
        int start = p[0];
        if (s.charAt(p[0]) == '-') p[0]++;
        if (p[0] >= s.length()) return null;
        char d = s.charAt(p[0]);
        if (d == '0') {
            p[0]++;
        } else if (d >= '1' && d <= '9') {
            while (p[0] < s.length() && s.charAt(p[0]) >= '0' && s.charAt(p[0]) <= '9') p[0]++;
        } else {
            return null;
        }
        if (p[0] < s.length() && s.charAt(p[0]) == '.') {
            p[0]++;
            if (p[0] >= s.length() || s.charAt(p[0]) < '0' || s.charAt(p[0]) > '9') return null;
            while (p[0] < s.length() && s.charAt(p[0]) >= '0' && s.charAt(p[0]) <= '9') p[0]++;
        }
        if (p[0] < s.length() && (s.charAt(p[0]) == 'e' || s.charAt(p[0]) == 'E')) {
            p[0]++;
            if (p[0] < s.length() && (s.charAt(p[0]) == '+' || s.charAt(p[0]) == '-')) p[0]++;
            if (p[0] >= s.length() || s.charAt(p[0]) < '0' || s.charAt(p[0]) > '9') return null;
            while (p[0] < s.length() && s.charAt(p[0]) >= '0' && s.charAt(p[0]) <= '9') p[0]++;
        }
        return p[0] > start ? 1 : null;
    }

    private static boolean isTrustedNetworkKey(String key) {
        return key != null && !key.isEmpty() && !"default".equals(key) && !"none".equals(key);
    }

    public static String activeNetworkKey(Object context) {
        if (context == null) return "default";
        try {
            Object cm = context.getClass().getMethod("getSystemService", String.class).invoke(context, "connectivity");
            if (cm == null) return "none";
            Object active = cm.getClass().getMethod("getActiveNetwork").invoke(cm);
            if (active == null) return "none";
            Object handle = active.getClass().getMethod("getNetworkHandle").invoke(active);
            return handle != null ? String.valueOf(handle) : "default";
        } catch (Throwable ignored) {
            return "default";
        }
    }

    private static long probeFastestCmTcpSeed() {
        long best = -1L;
        for (String[] seed : OFFICIAL_CM_SEEDS) {
            long t0 = System.currentTimeMillis();
            try (Socket s = new Socket()) {
                s.connect(new InetSocketAddress(seed[0], Integer.parseInt(seed[1])), 2000);
                long dt = Math.max(1L, System.currentTimeMillis() - t0);
                if (best < 0 || dt < best) best = dt;
            } catch (Throwable ignored) {}
        }
        return best;
    }

    /**
     * Begins an official Steam credential login session after pre-auth route verification.
     * Never re-submits password across multiple nodes if auth responds with an error.
     */
    public static AuthOutcome beginSignIn(Context context, String rawAccount, String rawPassword) {
        return beginSignIn(context, rawAccount, rawPassword, null, true);
    }

    public static AuthOutcome beginSignIn(Context context, String rawAccount, String rawPassword, RouteProbe preverifiedProbe) {
        return beginSignIn(context, rawAccount, rawPassword, preverifiedProbe, true);
    }

    public static AuthOutcome beginSignIn(
            Context context,
            String rawAccount,
            String rawPassword,
            RouteProbe preverifiedProbe,
            boolean rememberLogin
    ) {
        String account = rawAccount != null ? rawAccount.trim() : "";
        String password = rawPassword != null ? rawPassword : "";
        if (account.isEmpty() || password.isEmpty()) {
            return AuthOutcome.authError("请输入 Steam 账号和密码");
        }

        RouteProbe probe = (preverifiedProbe != null
                && preverifiedProbe.reachable
                && OFFICIAL_API_ORIGINS[0].equals(preverifiedProbe.activeApiOrigin)
                && hasActiveNetwork(context)
                && isTrustedNetworkKey(preverifiedProbe.networkKey)
                && activeNetworkKey(context).equals(preverifiedProbe.networkKey)
                && (System.currentTimeMillis() - preverifiedProbe.probedAtMs) <= 8000L)
                ? preverifiedProbe
                : probeOfficialRoutes(context);
        if (!probe.reachable || probe.activeApiOrigin == null) {
            return AuthOutcome.networkError(probe.userHint);
        }

        final String origin = probe.activeApiOrigin;
        try {
            // 1. Fetch official RSA public key for account_name
            String rsaUrl = origin + "/IAuthenticationService/GetPasswordRSAPublicKey/v1/?account_name="
                    + URLEncoder.encode(account, "UTF-8");
            HttpResponse rsaResp = httpRequest("GET", rsaUrl, null);
            if (rsaResp.code != 200) {
                return AuthOutcome.networkError("连不上 Steam，请检查网络");
            }
            JSONObject rsaJson = new JSONObject(rsaResp.body).optJSONObject("response");
            if (rsaJson == null) {
                return AuthOutcome.authError("无法获取 Steam 加密公钥，请稍后重试");
            }
            String modHex = rsaJson.optString("publickey_mod", "").trim();
            String expHex = rsaJson.optString("publickey_exp", "").trim();
            String timestamp = rsaJson.optString("timestamp", "").trim();
            if (modHex.isEmpty() || expHex.isEmpty() || timestamp.isEmpty()) {
                return AuthOutcome.authError("Steam 登录公钥返回异常，请检查账号名称");
            }

            // 2. Encrypt password locally with RSA/ECB/PKCS1Padding
            BigInteger modulus = new BigInteger(modHex, 16);
            BigInteger exponent = new BigInteger(expHex, 16);
            PublicKey pubKey = KeyFactory.getInstance("RSA").generatePublic(new RSAPublicKeySpec(modulus, exponent));
            Cipher cipher = Cipher.getInstance("RSA/ECB/PKCS1Padding");
            cipher.init(Cipher.ENCRYPT_MODE, pubKey);
            String encryptedB64 = Base64.encodeToString(cipher.doFinal(password.getBytes(StandardCharsets.UTF_8)), Base64.NO_WRAP);

            // 3. Submit BeginAuthSessionViaCredentials ONCE on the verified official endpoint
            String form = "account_name=" + URLEncoder.encode(account, "UTF-8")
                    + "&encrypted_password=" + URLEncoder.encode(encryptedB64, "UTF-8")
                    + "&encryption_timestamp=" + URLEncoder.encode(timestamp, "UTF-8")
                    + "&remember_login=" + (rememberLogin ? "true" : "false")
                    + "&platform_type=3"
                    + "&persistence=" + (rememberLogin ? "1" : "0")
                    + "&website_id=Mobile";
            HttpResponse beginResp = httpRequest("POST", origin + "/IAuthenticationService/BeginAuthSessionViaCredentials/v1/", form);
            if (beginResp.eresult != 1 && beginResp.eresult > 0) {
                return AuthOutcome.authError(describeSteamEResult(beginResp.eresult));
            }
            JSONObject respObj = new JSONObject(beginResp.body).optJSONObject("response");
            if (respObj == null) {
                return AuthOutcome.authError("Steam 登录响应为空，请重试");
            }
            String clientId = respObj.optString("client_id", "").trim();
            String requestId = respObj.optString("request_id", "").trim();
            String steamId = respObj.optString("steamid", "").trim();
            if (clientId.isEmpty() || requestId.isEmpty()) {
                return AuthOutcome.authError("账号或密码不正确，请核对后重试");
            }

            JSONArray confs = respObj.optJSONArray("allowed_confirmations");
            int chosenGuardType = 0;
            String guardHint = "请输入 Steam 令牌验证码";
            if (confs != null) {
                for (int i = 0; i < confs.length(); i++) {
                    JSONObject c = confs.optJSONObject(i);
                    if (c == null) continue;
                    int ct = c.optInt("confirmation_type", 0);
                    String assoc = c.optString("associated_message", "").trim();
                    if (ct == 3) {
                        chosenGuardType = 3;
                        guardHint = "请输入手机 Steam 令牌 5 位验证码";
                        break;
                    } else if (ct == 2 && chosenGuardType == 0) {
                        chosenGuardType = 2;
                        guardHint = assoc.isEmpty() ? "请输入发送到绑定邮箱的 Steam 验证码" : ("请输入发往 " + assoc + " 的邮箱验证码");
                    }
                }
            }

            if (chosenGuardType != 0) {
                return AuthOutcome.needsGuard(origin, clientId, requestId, steamId, chosenGuardType, guardHint, account);
            }

            AuthOutcome initialPoll = pollForTokens(origin, clientId, requestId, steamId, account);
            if (initialPoll.status == AuthOutcome.STATUS_GUARD_RETRYABLE) {
                return AuthOutcome.needsGuard(origin, clientId, requestId, steamId, 3, "请在手机 Steam 令牌确认，或输入 5 位安全令验证码", account);
            }
            return initialPoll;
        } catch (java.io.IOException netEx) {
            return AuthOutcome.networkError("连不上 Steam，请检查网络");
        } catch (Throwable t) {
            return AuthOutcome.authError("登录未完成，请检查账号密码或稍后重试");
        }
    }

    public static AuthOutcome submitGuardCode(
            Context context,
            String apiOrigin,
            String clientId,
            String requestId,
            String steamId64,
            int guardCodeType,
            String rawCode,
            String accountName
    ) {
        String code = rawCode != null ? rawCode.trim().toUpperCase(Locale.US) : "";
        if (code.isEmpty()) {
            return AuthOutcome.guardRetryableError("请输入 Steam 令牌验证码");
        }
        if (!hasActiveNetwork(context)) {
            return AuthOutcome.networkError("连不上 Steam，请检查网络");
        }
        String origin = (apiOrigin != null && !apiOrigin.isEmpty()) ? apiOrigin : OFFICIAL_API_ORIGINS[0];
        try {
            String form = "client_id=" + URLEncoder.encode(clientId, "UTF-8")
                    + "&steamid=" + URLEncoder.encode(steamId64 != null ? steamId64 : "", "UTF-8")
                    + "&code=" + URLEncoder.encode(code, "UTF-8")
                    + "&code_type=" + guardCodeType;
            HttpResponse upd = httpRequest("POST", origin + "/IAuthenticationService/UpdateAuthSessionWithSteamGuardCode/v1/", form);
            if (upd.eresult != 1 && upd.eresult > 0) {
                if (upd.eresult == 27 || upd.eresult == 9 || upd.eresult == 15) {
                    return AuthOutcome.authError("本次登录验证会话已过期，请重新输入密码登录");
                }
                return AuthOutcome.guardRetryableError(describeSteamEResult(upd.eresult));
            }
            return pollForTokens(origin, clientId, requestId, steamId64, accountName);
        } catch (java.io.IOException netEx) {
            return AuthOutcome.networkError("连不上 Steam，请检查网络");
        } catch (Throwable t) {
            return AuthOutcome.guardRetryableError("验证码校验未通过，请重新输入验证码重试");
        }
    }

    private static AuthOutcome pollForTokens(String origin, String clientId, String requestId, String steamIdHint, String accountName) throws Exception {
        String form = "client_id=" + URLEncoder.encode(clientId, "UTF-8")
                + "&request_id=" + URLEncoder.encode(requestId, "UTF-8");
        for (int attempt = 0; attempt < 3; attempt++) {
            HttpResponse poll = httpRequest("POST", origin + "/IAuthenticationService/PollAuthSessionStatus/v1/", form);
            if (poll.eresult != 1 && poll.eresult > 0) {
                return AuthOutcome.authError(describeSteamEResult(poll.eresult));
            }
            JSONObject resp = new JSONObject(poll.body).optJSONObject("response");
            if (resp != null) {
                String refresh = resp.optString("refresh_token", "").trim();
                String access = resp.optString("access_token", "").trim();
                String acctOut = resp.optString("account_name", accountName).trim();
                if (!refresh.isEmpty()) {
                    String sid = (steamIdHint != null && steamIdHint.length() >= 15)
                            ? steamIdHint
                            : extractSubFromJwt(access.isEmpty() ? refresh : access);
                    if (sid == null || sid.length() < 15) {
                        return AuthOutcome.authError("未能解析 Steam 账号标识，请重试");
                    }
                    String tokenForCookie = !access.isEmpty() ? access : refresh;
                    return AuthOutcome.success(sid, acctOut.isEmpty() ? accountName : acctOut, tokenForCookie, refresh);
                }
            }
            Thread.sleep(700L);
        }
        return AuthOutcome.guardRetryableError("正在等待 Steam 令牌确认，请检查验证码后点击「验证并登录」重试");
    }

    public static final class TokenRenewalResult {
        public static final int STATUS_RENEWED = 0;
        public static final int STATUS_EXPIRED_OR_REVOKED = 1;
        public static final int STATUS_TRANSIENT_ERROR = 2;

        public final int status;
        public final String accessToken;
        public final String message;

        public TokenRenewalResult(int status, String accessToken, String message) {
            this.status = status;
            this.accessToken = accessToken;
            this.message = message;
        }
    }

    public interface HttpTransport {
        HttpResponse execute(String method, String urlStr, String formBody) throws Exception;
    }

    private static volatile HttpTransport transportOverride = null;

    public static void setTransportOverrideForTests(HttpTransport override) {
        transportOverride = override;
    }

    private static String decodeJwtPayloadUtf8(String jwt) {
        if (jwt == null) return null;
        String[] parts = jwt.trim().split("\\.");
        if (parts.length < 2) return null;
        try {
            String seg = parts[1].trim();
            int rem = seg.length() % 4;
            if (rem == 2) seg += "==";
            else if (rem == 3) seg += "=";
            else if (rem == 1) return null;
            byte[] decoded = java.util.Base64.getUrlDecoder().decode(seg);
            return new String(decoded, StandardCharsets.UTF_8);
        } catch (Throwable ignored) {
            return null;
        }
    }

    public static String extractSubFromJwt(String jwt) {
        String raw = decodeJwtPayloadUtf8(jwt);
        if (raw == null) return null;
        try {
            JSONObject obj = new JSONObject(raw);
            String sub = obj.optString("sub", "").trim();
            if (sub.length() >= 15 && sub.matches("[0-9]+")) {
                return sub;
            }
        } catch (Throwable ignored) {}
        return null;
    }

    public static long extractExpEpochSecondsFromJwt(String jwt) {
        String raw = decodeJwtPayloadUtf8(jwt);
        if (raw == null) return 0L;
        try {
            java.util.regex.Matcher m = java.util.regex.Pattern
                    .compile("\"exp\"\\s*:\\s*([0-9]{8,14})")
                    .matcher(raw);
            if (m.find()) {
                return Long.parseLong(m.group(1));
            }
        } catch (Throwable ignored) {}
        return 0L;
    }

    public static boolean isJwtExpiredOrNearExpiry(String jwt, long leewaySeconds) {
        return isJwtExpiredOrNearExpiry(jwt, System.currentTimeMillis() / 1000L, leewaySeconds);
    }

    public static boolean isJwtExpiredOrNearExpiry(String jwt, long nowEpochSeconds, long leewaySeconds) {
        if (jwt == null || jwt.trim().isEmpty()) return true;
        long exp = extractExpEpochSecondsFromJwt(jwt);
        if (exp <= 0L) return true;
        return (nowEpochSeconds + Math.max(0L, leewaySeconds)) >= exp;
    }

    /**
     * Renews short-lived Steam WebAPI AccessToken from stored ~200-day RefreshToken via
     * official IAuthenticationService/GenerateAccessTokenForApp/v1/ without asking for password again.
     */
    public static TokenRenewalResult renewAccessToken(Context context, String refreshToken, String steamId64) {
        String rt = refreshToken != null ? refreshToken.trim() : "";
        String sid = steamId64 != null ? steamId64.trim() : "";
        if (rt.isEmpty()) {
            return new TokenRenewalResult(TokenRenewalResult.STATUS_EXPIRED_OR_REVOKED, null, "Steam 登录凭证已失效，请重新登录");
        }
        long rtExp = extractExpEpochSecondsFromJwt(rt);
        if (rtExp > 0L && (System.currentTimeMillis() / 1000L) >= rtExp) {
            return new TokenRenewalResult(TokenRenewalResult.STATUS_EXPIRED_OR_REVOKED, null, "Steam 登录状态已过期，请重新登录");
        }
        if (transportOverride == null && !hasActiveNetwork(context)) {
            return new TokenRenewalResult(TokenRenewalResult.STATUS_TRANSIENT_ERROR, null, "连不上 Steam，请检查网络");
        }
        try {
            StringBuilder form = new StringBuilder();
            form.append("refresh_token=").append(URLEncoder.encode(rt, "UTF-8"));
            if (!sid.isEmpty()) {
                form.append("&steamid=").append(URLEncoder.encode(sid, "UTF-8"));
            }
            form.append("&renewal_type=0");
            HttpResponse resp = httpRequest(
                    "POST",
                    OFFICIAL_API_ORIGINS[0] + "/IAuthenticationService/GenerateAccessTokenForApp/v1/",
                    form.toString());
            if (resp.code == 200 && (resp.eresult <= 0 || resp.eresult == 1)) {
                JSONObject root = new JSONObject(resp.body);
                JSONObject r = root.optJSONObject("response");
                String nextAccess = r != null ? r.optString("access_token", "").trim() : "";
                if (nextAccess.isEmpty()) {
                    java.util.regex.Matcher m = java.util.regex.Pattern
                            .compile("\"access_token\"\\s*:\\s*\"([^\"]+)\"")
                            .matcher(resp.body != null ? resp.body : "");
                    if (m.find()) nextAccess = m.group(1).trim();
                }
                if (!nextAccess.isEmpty()) {
                    return new TokenRenewalResult(TokenRenewalResult.STATUS_RENEWED, nextAccess, "已自动续期 Steam 会话");
                }
            }
            if (resp.code == 401 || resp.code == 403
                    || resp.eresult == 5 || resp.eresult == 9 || resp.eresult == 15
                    || resp.eresult == 16 || resp.eresult == 27) {
                return new TokenRenewalResult(
                        TokenRenewalResult.STATUS_EXPIRED_OR_REVOKED,
                        null,
                        "Steam 登录状态已过期或已在其他设备注销，请重新登录");
            }
            return new TokenRenewalResult(
                    TokenRenewalResult.STATUS_TRANSIENT_ERROR,
                    null,
                    "暂时无法刷新 Steam 会话，请检查网络后重试");
        } catch (Throwable t) {
            return new TokenRenewalResult(
                    TokenRenewalResult.STATUS_TRANSIENT_ERROR,
                    null,
                    "连不上 Steam，请检查网络");
        }
    }

    private static String describeSteamEResult(int eresult) {
        switch (eresult) {
            case 5:
            case 18:
                return "账号或密码不正确，请核对后重试";
            case 63:
            case 85:
                return "需要输入 Steam 令牌验证码";
            case 65:
            case 88:
                return "Steam 验证码不正确或已过期，请重新输入";
            case 84:
            case 87:
                return "登录请求过于频繁，请稍等片刻再试";
            default:
                return "Steam 登录未通过（错误码 " + eresult + "），请核对后重试";
        }
    }

    public static final class HttpResponse {
        public final int code;
        public final int eresult;
        public final String body;

        public HttpResponse(int code, int eresult, String body) {
            this.code = code;
            this.eresult = eresult;
            this.body = body;
        }
    }

    private static HttpResponse httpRequest(String method, String urlStr, String formBody) throws Exception {
        HttpTransport override = transportOverride;
        if (override != null) {
            return override.execute(method, urlStr, formBody);
        }
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(urlStr).openConnection();
            conn.setRequestMethod(method);
            conn.setConnectTimeout(6000);
            conn.setReadTimeout(9000);
            conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.2");
            conn.setRequestProperty("Accept", "application/json");
            if (formBody != null) {
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/x-www-form-urlencoded; charset=UTF-8");
                byte[] out = formBody.getBytes(StandardCharsets.UTF_8);
                try (OutputStream os = conn.getOutputStream()) {
                    os.write(out);
                }
            }
            int code = conn.getResponseCode();
            int eresult = -1;
            String erHdr = conn.getHeaderField("X-eresult");
            if (erHdr == null) erHdr = conn.getHeaderField("x-eresult");
            if (erHdr != null) {
                try { eresult = Integer.parseInt(erHdr.trim()); } catch (NumberFormatException ignored) {}
            }
            InputStream in = (code >= 200 && code < 400) ? conn.getInputStream() : conn.getErrorStream();
            String body = in != null ? readUtf8Bounded(in, 256 * 1024) : "{}";
            return new HttpResponse(code, eresult, body);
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
