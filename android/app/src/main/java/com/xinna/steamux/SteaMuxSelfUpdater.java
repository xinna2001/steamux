package com.xinna.steamux;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.math.BigInteger;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * ARMux-grade Dual-Origin Ed25519 + SHA-256 Fail-Closed Self-Updater for SteaMux Android:
 * - Probes CNB Domestic Mirror (https://cnb.cool/xinna2001/steamux),
 *   jsDelivr tag index (https://data.jsdelivr.com/v1/package/gh/xinna2001/steamux),
 *   and GitHub Releases API (https://api.github.com/repos/xinna2001/steamux/releases/latest).
 * - Fetches release-manifest.json and verifies its 64-byte Ed25519 signature against pinned
 *   public key b994000b25e8ccb38370c62287b5b4870acd7d66d99f8d01bb77abca4145febe using pure-Java
 *   RFC 8032 arithmetic (BigInteger + SHA-512) so every Android API 26..35 device works identically.
 * - Speed-probes CNB vs GitHub binary origins, downloads SteaMux-{ver}-android-arm64.apk with live
 *   percentage callbacks, verifies exact byte length + SHA-256 fail-closed, and launches Android's
 *   package installer via SteaMuxApkFileProvider (FLAG_GRANT_READ_URI_PERMISSION).
 */
public final class SteaMuxSelfUpdater {

    public static final String FALLBACK_VERSION = "1.0.3";
    public static final int FALLBACK_BUILD_NUMBER = 10003900;

    public static final String PINNED_ED25519_PUB_HEX =
            "b994000b25e8ccb38370c62287b5b4870acd7d66d99f8d01bb77abca4145febe";
    public static final String EXPECTED_APK_CERT_SHA256 =
            "8ecc96a98c19bca47e19607bab70631461a3cb4de0380a46930cd83a076a0bd5";

    public static final String CNB_REPO_URL = "https://cnb.cool/xinna2001/steamux";
    public static final String CNB_RELEASES_WEB = "https://cnb.cool/xinna2001/steamux/-/releases";
    public static final String CNB_DOWNLOAD_BASE = "https://cnb.cool/xinna2001/steamux/-/releases/download";
    public static final String JSDELIVR_API = "https://data.jsdelivr.com/v1/package/gh/xinna2001/steamux";
    public static final String GITHUB_LATEST_API = "https://api.github.com/repos/xinna2001/steamux/releases/latest";
    public static final String GITHUB_RELEASES_WEB = "https://github.com/xinna2001/steamux/releases";
    public static final String GITHUB_DOWNLOAD_BASE = "https://github.com/xinna2001/steamux/releases/download";

    private static final int PROBE_MAX_BYTES = 65536;
    private static final int PROBE_CONNECT_TIMEOUT_MS = 2600;
    private static final int PROBE_READ_TIMEOUT_MS = 3200;

    private static final AtomicBoolean DOWNLOAD_IN_FLIGHT = new AtomicBoolean(false);
    private static final AtomicBoolean DOWNLOAD_CANCELLED = new AtomicBoolean(false);
    private static final AtomicBoolean DEFER_AUTO_INSTALL = new AtomicBoolean(false);
    private static final AtomicLong CHECK_EPOCH = new AtomicLong(1L);
    private static volatile File pendingVerifiedApkFile = null;
    private static volatile String pendingVerifiedSha256 = "";
    private static volatile String pendingVerifiedVersion = "";

    private static final Pattern STABLE_TAG_PATTERN =
            Pattern.compile("(?<![0-9A-Za-z._-])v(\\d+\\.\\d+\\.\\d+)(?![0-9A-Za-z._-])");
    private static final Pattern PRERELEASE_STAGE_PATTERN =
            Pattern.compile("^(rc|beta|alpha)[._-]?(\\d*)$");

    // RFC 8032 Ed25519 Curve25519/Ed25519 constants
    private static final BigInteger FIELD_P = BigInteger.ONE.shiftLeft(255).subtract(BigInteger.valueOf(19));
    private static final BigInteger GROUP_L = BigInteger.ONE.shiftLeft(252)
            .add(new BigInteger("27742317777372353535851937790883648493"));
    private static final BigInteger CURVE_D = modP(BigInteger.valueOf(-121665)
            .multiply(modInverseP(BigInteger.valueOf(121666))));
    private static final BigInteger CURVE_2D = modP(CURVE_D.shiftLeft(1));
    private static final BigInteger SQRT_MINUS_ONE = BigInteger.valueOf(2)
            .modPow(FIELD_P.subtract(BigInteger.ONE).shiftRight(2), FIELD_P);
    private static final ExtPoint BASE_POINT = createBasePoint();

    private static final class ExtPoint {
        final BigInteger x;
        final BigInteger y;
        final BigInteger z;
        final BigInteger t;

        ExtPoint(BigInteger x, BigInteger y, BigInteger z, BigInteger t) {
            this.x = x;
            this.y = y;
            this.z = z;
            this.t = t;
        }

        static ExtPoint neutral() {
            return new ExtPoint(BigInteger.ZERO, BigInteger.ONE, BigInteger.ONE, BigInteger.ZERO);
        }
    }

    private static final class ProbeMetrics {
        final boolean ok;
        final long ttfbMs;
        final double bytesPerSec;

        ProbeMetrics(boolean ok, long ttfbMs, double bytesPerSec) {
            this.ok = ok;
            this.ttfbMs = ttfbMs;
            this.bytesPerSec = bytesPerSec;
        }
    }

    public static final class VerifiedManifest {
        public final String version;
        public final int buildNumber;
        public final String releaseTag;
        public final String apkCertSha256;
        public final String signatureHex;
        public final String apkName;
        public final long apkSizeBytes;
        public final String apkSha256;
        public final String ipaName;
        public final long ipaSizeBytes;
        public final String ipaSha256;
        public final String canonicalPayload;

        public VerifiedManifest(
                String version,
                int buildNumber,
                String releaseTag,
                String apkCertSha256,
                String signatureHex,
                String apkName,
                long apkSizeBytes,
                String apkSha256,
                String ipaName,
                long ipaSizeBytes,
                String ipaSha256,
                String canonicalPayload
        ) {
            this.version = version;
            this.buildNumber = buildNumber;
            this.releaseTag = releaseTag;
            this.apkCertSha256 = apkCertSha256;
            this.signatureHex = signatureHex;
            this.apkName = apkName;
            this.apkSizeBytes = apkSizeBytes;
            this.apkSha256 = apkSha256;
            this.ipaName = ipaName;
            this.ipaSizeBytes = ipaSizeBytes;
            this.ipaSha256 = ipaSha256;
            this.canonicalPayload = canonicalPayload;
        }
    }

    public static final class ReleaseInfo {
        public final boolean hasUpdate;
        public final String installedVersion;
        public final String latestVersion;
        public final int buildNumber;
        public final String releaseTag;
        public final String apkFileName;
        public final long apkSizeBytes;
        public final String expectedSha256;
        public final boolean ed25519Verified;
        public final String primaryApkUrl;
        public final List<String> fallbackApkUrls;
        public final String htmlReleaseUrl;
        public final String routeSummary;

        public ReleaseInfo(
                boolean hasUpdate,
                String installedVersion,
                String latestVersion,
                int buildNumber,
                String releaseTag,
                String apkFileName,
                long apkSizeBytes,
                String expectedSha256,
                boolean ed25519Verified,
                String primaryApkUrl,
                List<String> fallbackApkUrls,
                String htmlReleaseUrl,
                String routeSummary
        ) {
            this.hasUpdate = hasUpdate;
            this.installedVersion = installedVersion != null ? installedVersion : FALLBACK_VERSION;
            this.latestVersion = latestVersion != null ? latestVersion : FALLBACK_VERSION;
            this.buildNumber = buildNumber;
            this.releaseTag = releaseTag != null ? releaseTag : ("v" + this.latestVersion);
            this.apkFileName = apkFileName != null ? apkFileName : ("SteaMux-" + this.latestVersion + "-android-arm64.apk");
            this.apkSizeBytes = apkSizeBytes;
            this.expectedSha256 = normalizeSha256(expectedSha256);
            this.ed25519Verified = ed25519Verified;
            this.primaryApkUrl = primaryApkUrl != null ? primaryApkUrl : "";
            this.fallbackApkUrls = fallbackApkUrls != null
                    ? Collections.unmodifiableList(new ArrayList<>(fallbackApkUrls))
                    : Collections.<String>emptyList();
            this.htmlReleaseUrl = (htmlReleaseUrl != null && !htmlReleaseUrl.isEmpty()) ? htmlReleaseUrl : CNB_RELEASES_WEB;
            this.routeSummary = (routeSummary != null && !routeSummary.isEmpty())
                    ? routeSummary
                    : "CNB 国内极速源 + GitHub 官方源双路校验";
        }
    }

    public interface CheckCallback {
        void onResult(ReleaseInfo info, String error);
    }

    public interface DownloadCallback {
        void onProgress(int percent, long downloadedBytes, long totalBytes);
        void onFinished(boolean launchedInstaller, String message);
    }

    private SteaMuxSelfUpdater() {}

    public static String getInstalledVersionName(Context context) {
        if (context != null) {
            try {
                PackageInfo pi = context.getPackageManager().getPackageInfo(context.getPackageName(), 0);
                if (pi != null && pi.versionName != null && !pi.versionName.trim().isEmpty()) {
                    return pi.versionName.trim();
                }
            } catch (Throwable ignored) {}
        }
        return FALLBACK_VERSION;
    }

    public static long getInstalledVersionCode(Context context) {
        if (context != null) {
            try {
                PackageInfo pi = context.getPackageManager().getPackageInfo(context.getPackageName(), 0);
                if (pi != null) {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                        return pi.getLongVersionCode();
                    }
                    return pi.versionCode;
                }
            } catch (Throwable ignored) {}
        }
        return FALLBACK_BUILD_NUMBER;
    }

    public static boolean isDownloadInFlight() {
        return DOWNLOAD_IN_FLIGHT.get();
    }

    public static void cancelActiveDownload() {
        DOWNLOAD_CANCELLED.set(true);
        DEFER_AUTO_INSTALL.set(false);
    }

    public static void deferAutoInstallForActiveDownload() {
        DEFER_AUTO_INSTALL.set(true);
    }

    public static boolean hasVerifiedReadyApk() {
        File f = pendingVerifiedApkFile;
        return f != null && f.isFile() && verifyFileSha256(f, pendingVerifiedSha256);
    }

    public static boolean hasPendingPermissionInstall(Context context) {
        File f = pendingVerifiedApkFile;
        return f != null && f.isFile() && verifyFileSha256(f, pendingVerifiedSha256)
                && (Build.VERSION.SDK_INT < Build.VERSION_CODES.O
                || (context != null && context.getPackageManager().canRequestPackageInstalls()));
    }

    public static boolean resumePendingInstallIfPermitted(Activity activity) {
        if (activity == null || !hasPendingPermissionInstall(activity)) {
            return false;
        }
        File apk = pendingVerifiedApkFile;
        String sha = pendingVerifiedSha256;
        pendingVerifiedApkFile = null;
        pendingVerifiedSha256 = "";
        pendingVerifiedVersion = "";
        if (apk == null || !verifyFileSha256(apk, sha)) {
            return false;
        }
        launchPackageInstallerIntent(activity, apk);
        return true;
    }

    public static String buildCanonicalManifestString(
            String ver,
            int buildNum,
            String tag,
            String apkName,
            long apkSize,
            String apkSha256,
            String ipaName,
            long ipaSize,
            String ipaSha256
    ) {
        return "SteaMuxManifestV1|"
                + ver.trim() + "|"
                + buildNum + "|"
                + tag.trim() + "|"
                + apkName.trim() + "|"
                + apkSize + "|"
                + apkSha256.trim().toLowerCase(Locale.US) + "|"
                + ipaName.trim() + "|"
                + ipaSize + "|"
                + ipaSha256.trim().toLowerCase(Locale.US);
    }

    /**
     * Parses release-manifest.json and strictly verifies the 64-byte Ed25519 signature against
     * SteaMux's pinned root public key and pinned Android APK signing certificate SHA-256.
     */
    public static VerifiedManifest parseAndVerifyManifestJson(String manifestJson) {
        return parseAndVerifyManifestJson(manifestJson, PINNED_ED25519_PUB_HEX, EXPECTED_APK_CERT_SHA256);
    }

    public static VerifiedManifest parseAndVerifyManifestJson(
            String manifestJson,
            String expectedPubKeyHex,
            String expectedCertSha256
    ) {
        if (manifestJson == null || manifestJson.trim().isEmpty()) {
            throw new SecurityException("release-manifest.json 为空");
        }
        byte[] pubKey = decodeHexExact(expectedPubKeyHex, 32);
        if (pubKey == null) {
            throw new SecurityException("内置 Ed25519 公钥配置无效");
        }

        try {
            JSONObject root = new JSONObject(manifestJson);
            String ver = root.optString("version", "").trim();
            int buildNum = root.optInt("build_number", 0);
            String tag = root.optString("release_tag", "").trim();
            String certSha = normalizeSha256(root.optString("apk_cert_sha256", ""));
            String sigHex = root.optString("manifest_sig_ed25519", "").trim().toLowerCase(Locale.US);

            JSONObject assets = root.getJSONObject("assets");
            JSONObject apkObj = assets.getJSONObject("android_apk");
            JSONObject ipaObj = assets.getJSONObject("ios_ipa");

            String apkName = apkObj.optString("name", "").trim();
            long apkSize = apkObj.optLong("size_bytes", -1L);
            String apkSha = normalizeSha256(apkObj.optString("sha256", ""));

            String ipaName = ipaObj.optString("name", "").trim();
            long ipaSize = ipaObj.optLong("size_bytes", -1L);
            String ipaSha = normalizeSha256(ipaObj.optString("sha256", ""));

            if (ver.isEmpty() || buildNum <= 0 || tag.isEmpty()
                    || apkName.isEmpty() || apkSize <= 0 || apkSha.isEmpty()
                    || ipaName.isEmpty() || ipaSize <= 0 || ipaSha.isEmpty()) {
                throw new SecurityException("发布清单缺少关键版本或哈希字段");
            }

            if (expectedCertSha256 != null && !expectedCertSha256.trim().isEmpty()) {
                String normCert = normalizeSha256(expectedCertSha256);
                if (!certSha.equalsIgnoreCase(normCert)) {
                    throw new SecurityException("清单中 Android 签名证书指纹与固定证书不匹配");
                }
            }

            byte[] sigBytes = decodeHexExact(sigHex, 64);
            if (sigBytes == null) {
                throw new SecurityException("manifest_sig_ed25519 长度或十六进制格式非法");
            }

            String canonical = buildCanonicalManifestString(
                    ver, buildNum, tag, apkName, apkSize, apkSha, ipaName, ipaSize, ipaSha);
            byte[] msgBytes = canonical.getBytes(StandardCharsets.UTF_8);

            if (!verifyEd25519(msgBytes, sigBytes, pubKey)) {
                throw new SecurityException("release-manifest.json 的 Ed25519 数字签名校验失败，已拦截可疑更新");
            }

            return new VerifiedManifest(
                    ver, buildNum, tag, certSha, sigHex,
                    apkName, apkSize, apkSha, ipaName, ipaSize, ipaSha, canonical);
        } catch (SecurityException se) {
            throw se;
        } catch (Throwable t) {
            throw new SecurityException("解析或校验 release-manifest.json 失败: " + t.getMessage());
        }
    }

    /**
     * Pure-Java RFC 8032 Ed25519 signature verification using BigInteger + SHA-512.
     * Zero dependency on Android API 33+ EdEC JCA providers — works on all API 26..35 devices.
     */
    public static boolean verifyEd25519(byte[] message, byte[] signature64, byte[] publicKey32) {
        if (message == null || signature64 == null || publicKey32 == null) return false;
        if (signature64.length != 64 || publicKey32.length != 32) return false;

        try {
            BigInteger sScalar = fromUnsignedLittleEndian(signature64, 32, 32);
            if (sScalar.signum() < 0 || sScalar.compareTo(GROUP_L) >= 0) {
                return false;
            }

            ExtPoint pointA = decodePoint(publicKey32, 0);
            ExtPoint pointR = decodePoint(signature64, 0);
            if (pointA == null || pointR == null) {
                return false;
            }

            MessageDigest sha512 = MessageDigest.getInstance("SHA-512");
            sha512.update(signature64, 0, 32);
            sha512.update(publicKey32, 0, 32);
            sha512.update(message);
            byte[] h = sha512.digest();

            BigInteger kScalar = fromUnsignedLittleEndian(h, 0, 64).mod(GROUP_L);
            ExtPoint lhs = scalarMultiply(BASE_POINT, sScalar);
            ExtPoint rhs = pointAdd(pointR, scalarMultiply(pointA, kScalar));
            return pointsEqual(lhs, rhs);
        } catch (Throwable t) {
            return false;
        }
    }

    public static void checkForUpdates(final Context context, final CheckCallback cb) {
        final Context appCtx = context != null ? context.getApplicationContext() : null;
        final String installedVer = getInstalledVersionName(appCtx);
        final long installedCode = getInstalledVersionCode(appCtx);
        final long reqEpoch = CHECK_EPOCH.get();
        final Handler main = new Handler(Looper.getMainLooper());

        Thread t = new Thread(() -> {
            Throwable lastErr = null;
            List<String> candidateTags = new ArrayList<>();

            // 1. Probe CNB Domestic Mirror (cnb.cool/xinna2001/steamux)
            try {
                String cnbBest = discoverBestVersionFromCnb();
                if (!cnbBest.isEmpty()) addUniqueTag(candidateTags, "v" + cnbBest);
            } catch (Throwable e) {
                lastErr = e;
            }

            // 2. Probe jsDelivr global CDN tag index (data.jsdelivr.com/v1/package/gh/xinna2001/steamux)
            try {
                String jsdBest = discoverBestVersionFromJsDelivr();
                if (!jsdBest.isEmpty()) addUniqueTag(candidateTags, "v" + jsdBest);
            } catch (Throwable e) {
                lastErr = e;
            }

            // 3. Probe GitHub Releases API (api.github.com/repos/xinna2001/steamux/releases/latest)
            try {
                String ghBest = discoverBestVersionFromGitHubApi();
                if (!ghBest.isEmpty()) addUniqueTag(candidateTags, "v" + ghBest);
            } catch (Throwable e) {
                lastErr = e;
            }

            // Sort candidate tags highest SemVer first
            Collections.sort(candidateTags, (a, b) -> compareSemver(b, a));

            VerifiedManifest verified = null;
            for (String tag : candidateTags) {
                verified = fetchAndVerifyManifestForTag(tag);
                if (verified != null) {
                    break;
                }
            }

            if (CHECK_EPOCH.get() != reqEpoch) return;

            if (verified != null) {
                final ReleaseInfo routed = buildRoutedReleaseInfo(installedVer, installedCode, verified);
                main.post(() -> {
                    if (CHECK_EPOCH.get() != reqEpoch) return;
                    if (cb != null) cb.onResult(routed, null);
                });
            } else {
                final String errMsg = (lastErr instanceof SecurityException && lastErr.getMessage() != null)
                        ? lastErr.getMessage()
                        : "连不上更新源，请检查网络后重试";
                main.post(() -> {
                    if (CHECK_EPOCH.get() != reqEpoch) return;
                    if (cb != null) cb.onResult(null, errMsg);
                });
            }
        }, "SteaMux-SelfUpdateCheck");
        t.setDaemon(true);
        t.start();
    }

    private static void addUniqueTag(List<String> list, String tag) {
        if (tag != null && !tag.isEmpty() && !list.contains(tag)) {
            list.add(tag);
        }
    }

    private static String discoverBestVersionFromCnb() throws Exception {
        String best = "";
        String[] urls = new String[]{CNB_RELEASES_WEB, CNB_REPO_URL};
        for (String u : urls) {
            try {
                String html = httpGetUtf8(u, 4200, 5200, "text/html,application/xhtml+xml");
                Matcher m = STABLE_TAG_PATTERN.matcher(html);
                while (m.find()) {
                    String v = m.group(1);
                    if (v != null && !v.isEmpty() && !isPrereleaseVersion(v)) {
                        if (best.isEmpty() || compareSemver(v, best) > 0) {
                            best = v;
                        }
                    }
                }
                if (!best.isEmpty()) return best;
            } catch (Throwable ignored) {}
        }
        return best;
    }

    private static String discoverBestVersionFromJsDelivr() throws Exception {
        String raw = httpGetUtf8(JSDELIVR_API, 4200, 5200, "application/json");
        JSONObject pkg = new JSONObject(raw);
        List<String> items = new ArrayList<>();
        JSONArray versions = pkg.optJSONArray("versions");
        if (versions != null) {
            for (int i = 0; i < versions.length(); i++) {
                String v = versions.optString(i, "").trim();
                if (!v.isEmpty()) items.add(v);
            }
        }
        JSONObject tags = pkg.optJSONObject("tags");
        if (tags != null) {
            JSONArray names = tags.names();
            if (names != null) {
                for (int i = 0; i < names.length(); i++) {
                    String val = tags.optString(names.optString(i, ""), "").trim();
                    if (!val.isEmpty()) items.add(val);
                }
            }
        }
        String best = "";
        for (String item : items) {
            String stripped = item.startsWith("v") ? item.substring(1).trim() : item;
            if (!stripped.isEmpty() && Character.isDigit(stripped.charAt(0)) && !isPrereleaseVersion(stripped)) {
                if (best.isEmpty() || compareSemver(stripped, best) > 0) {
                    best = stripped;
                }
            }
        }
        return best;
    }

    private static String discoverBestVersionFromGitHubApi() throws Exception {
        String raw = httpGetUtf8(GITHUB_LATEST_API, 4500, 5800, "application/vnd.github+json");
        JSONObject rel = new JSONObject(raw);
        if (rel.optBoolean("draft", false) || rel.optBoolean("prerelease", false)) {
            return "";
        }
        String tag = rel.optString("tag_name", "").trim();
        if (tag.startsWith("v") && tag.length() > 1 && Character.isDigit(tag.charAt(1))) {
            String ver = tag.substring(1).trim();
            if (!isPrereleaseVersion(ver)) return ver;
        }
        return "";
    }

    private static VerifiedManifest fetchAndVerifyManifestForTag(String tag) {
        String[] manifestUrls = new String[]{
                CNB_DOWNLOAD_BASE + "/" + tag + "/release-manifest.json",
                GITHUB_DOWNLOAD_BASE + "/" + tag + "/release-manifest.json"
        };
        for (String url : manifestUrls) {
            try {
                String json = httpGetUtf8(url, 4500, 6000, "application/json, text/plain");
                return parseAndVerifyManifestJson(json);
            } catch (Throwable ignored) {}
        }
        return null;
    }

    public static boolean isManifestNewer(String installedVer, long installedBuildCode, VerifiedManifest m) {
        if (m == null) return false;
        int cmp = compareSemver(m.version, installedVer);
        if (cmp > 0) return true;
        return cmp == 0 && installedBuildCode > 0 && m.buildNumber > installedBuildCode;
    }

    private static ReleaseInfo buildRoutedReleaseInfo(String installedVer, long installedBuildCode, VerifiedManifest m) {
        boolean newer = isManifestNewer(installedVer, installedBuildCode, m);
        String cnbApk = CNB_DOWNLOAD_BASE + "/" + m.releaseTag + "/" + m.apkName;
        String ghApk = GITHUB_DOWNLOAD_BASE + "/" + m.releaseTag + "/" + m.apkName;

        if (!newer) {
            List<String> fb = new ArrayList<>();
            fb.add(ghApk);
            return new ReleaseInfo(
                    false,
                    installedVer,
                    m.version,
                    m.buildNumber,
                    m.releaseTag,
                    m.apkName,
                    m.apkSizeBytes,
                    m.apkSha256,
                    true,
                    cnbApk,
                    fb,
                    CNB_RELEASES_WEB,
                    "Ed25519 验签通过 · 当前已是最新版本");
        }

        ProbeMetrics cnbProbe = probeBinarySource(cnbApk);
        ProbeMetrics ghProbe = probeBinarySource(ghApk);

        boolean preferCnb;
        String summary;
        if (cnbProbe.ok && !ghProbe.ok) {
            preferCnb = true;
            summary = "已优选 CNB 国内极速源 · Ed25519 验签通过（GitHub 保底）";
        } else if (!cnbProbe.ok && ghProbe.ok) {
            preferCnb = false;
            summary = "已优选 GitHub 官方直连源 · Ed25519 验签通过（CNB 保底）";
        } else if (cnbProbe.ok && ghProbe.ok) {
            preferCnb = cnbProbe.bytesPerSec >= ghProbe.bytesPerSec * 0.90 || cnbProbe.ttfbMs < ghProbe.ttfbMs;
            summary = preferCnb
                    ? "已优选 CNB 国内极速源 · Ed25519 验签通过（GitHub 保底）"
                    : "已优选 GitHub 官方直连源 · Ed25519 验签通过（CNB 保底）";
        } else {
            preferCnb = true;
            summary = "Ed25519 验签通过 · 下载时自动轮询 CNB 与 GitHub 双源";
        }

        String primary = preferCnb ? cnbApk : ghApk;
        String secondary = preferCnb ? ghApk : cnbApk;
        String htmlUrl = preferCnb
                ? (CNB_REPO_URL + "/-/releases/tag/" + m.releaseTag)
                : (GITHUB_RELEASES_WEB + "/tag/" + m.releaseTag);

        return new ReleaseInfo(
                true,
                installedVer,
                m.version,
                m.buildNumber,
                m.releaseTag,
                m.apkName,
                m.apkSizeBytes,
                m.apkSha256,
                true,
                primary,
                Collections.singletonList(secondary),
                htmlUrl,
                summary);
    }

    public static void downloadAndInstall(
            final Activity activity,
            final ReleaseInfo info,
            final DownloadCallback cb
    ) {
        if (activity == null || info == null) return;

        final String normExpectedSha = normalizeSha256(info.expectedSha256);
        if (!info.ed25519Verified || normExpectedSha.isEmpty()) {
            if (cb != null) cb.onFinished(false, "缺少通过 Ed25519 验签的 SHA-256 摘要，已拒绝更新");
            return;
        }

        if (!DOWNLOAD_IN_FLIGHT.compareAndSet(false, true)) {
            if (cb != null) cb.onFinished(false, "SteaMux 更新包正在下载中，请稍候");
            return;
        }
        DOWNLOAD_CANCELLED.set(false);
        DEFER_AUTO_INSTALL.set(false);

        final long downloadEpoch = CHECK_EPOCH.get();
        final Handler main = new Handler(Looper.getMainLooper());

        Thread dlThread = new Thread(() -> {
            try {
                File sharedDir = SteaMuxApkFileProvider.sharedDir(activity);
                String safeName = "SteaMux-" + info.latestVersion.replaceAll("[^0-9A-Za-z._-]", "")
                        + "-b" + info.buildNumber + "-android-arm64.apk";
                final File outFile = new File(sharedDir, safeName);
                final File tmpFile = new File(sharedDir, safeName + ".part");

                // Reuse already-verified cached APK if exact size + SHA-256 match!
                if (outFile.isFile()
                        && (info.apkSizeBytes <= 0 || outFile.length() == info.apkSizeBytes)
                        && verifyFileSha256(outFile, normExpectedSha)) {
                    main.post(() -> {
                        if (cb != null) cb.onProgress(100, outFile.length(), outFile.length());
                        completeInstallOnMain(activity, outFile, normExpectedSha, info.latestVersion, downloadEpoch, cb);
                    });
                    return;
                }

                List<String> candidates = new ArrayList<>();
                if (!info.primaryApkUrl.isEmpty()) candidates.add(info.primaryApkUrl);
                for (String fb : info.fallbackApkUrls) {
                    if (fb != null && !fb.isEmpty() && !candidates.contains(fb)) {
                        candidates.add(fb);
                    }
                }

                Throwable lastFailure = null;
                boolean ok = false;
                for (String candidateUrl : candidates) {
                    if (DOWNLOAD_CANCELLED.get()) break;
                    try {
                        streamApkFailClosed(candidateUrl, tmpFile, info.apkSizeBytes, normExpectedSha, main, cb);
                        ok = true;
                        break;
                    } catch (InterruptedException cancelEx) {
                        if (tmpFile.exists()) tmpFile.delete();
                        lastFailure = cancelEx;
                        break;
                    } catch (Throwable err) {
                        if (tmpFile.exists()) tmpFile.delete();
                        lastFailure = err;
                    }
                }

                if (DOWNLOAD_CANCELLED.get()) {
                    if (tmpFile.exists()) tmpFile.delete();
                    main.post(() -> {
                        if (cb != null) cb.onFinished(false, "已取消更新下载");
                    });
                    return;
                }

                if (!ok) {
                    final String msg = (lastFailure != null && lastFailure.getMessage() != null)
                            ? lastFailure.getMessage()
                            : "下载更新包失败";
                    main.post(() -> {
                        if (cb != null) cb.onFinished(false, msg);
                    });
                    return;
                }

                if (outFile.exists()) outFile.delete();
                if (!tmpFile.renameTo(outFile) || !verifyFileSha256(outFile, normExpectedSha)) {
                    if (tmpFile.exists()) tmpFile.delete();
                    if (outFile.exists()) outFile.delete();
                    main.post(() -> {
                        if (cb != null) cb.onFinished(false, "保存校验后的安装包失败");
                    });
                    return;
                }

                main.post(() -> completeInstallOnMain(activity, outFile, normExpectedSha, info.latestVersion, downloadEpoch, cb));
            } finally {
                DOWNLOAD_IN_FLIGHT.set(false);
            }
        }, "SteaMux-SelfUpdateDownload");
        dlThread.setDaemon(true);
        dlThread.start();
    }

    private static void completeInstallOnMain(
            Activity activity,
            File verifiedApk,
            String expectedSha256,
            String targetVersion,
            long expectedEpoch,
            DownloadCallback cb
    ) {
        if (DOWNLOAD_CANCELLED.get()) {
            if (cb != null) cb.onFinished(false, "已取消更新");
            return;
        }
        if (!verifyFileSha256(verifiedApk, expectedSha256)) {
            verifiedApk.delete();
            if (cb != null) cb.onFinished(false, "安装前二次 SHA-256 核验未通过，已拦截");
            return;
        }
        if (DEFER_AUTO_INSTALL.get()) {
            pendingVerifiedApkFile = verifiedApk;
            pendingVerifiedSha256 = expectedSha256;
            pendingVerifiedVersion = targetVersion;
            if (cb != null) {
                cb.onFinished(false, "v" + targetVersion + " 更新包已在后台下载并校验完成，可随时点击安装");
            }
            return;
        }
        if (CHECK_EPOCH.get() != expectedEpoch || activity.isFinishing() || activity.isDestroyed()) {
            pendingVerifiedApkFile = verifiedApk;
            pendingVerifiedSha256 = expectedSha256;
            pendingVerifiedVersion = targetVersion;
            if (cb != null) cb.onFinished(false, "页面状态已变更，更新包已保留校验缓存");
            return;
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !activity.getPackageManager().canRequestPackageInstalls()) {
            pendingVerifiedApkFile = verifiedApk;
            pendingVerifiedSha256 = expectedSha256;
            pendingVerifiedVersion = targetVersion;
            Toast.makeText(activity, "请开启「允许安装未知应用」权限，返回后自动完成 SteaMux v" + targetVersion + " 升级", Toast.LENGTH_LONG).show();
            try {
                Intent perm = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:" + activity.getPackageName()));
                activity.startActivity(perm);
            } catch (Throwable ignored) {}
            if (cb != null) cb.onFinished(false, "开启安装权限后返回即可完成 v" + targetVersion + " 升级");
            return;
        }

        pendingVerifiedApkFile = null;
        pendingVerifiedSha256 = "";
        pendingVerifiedVersion = "";
        boolean launched = launchPackageInstallerIntent(activity, verifiedApk);
        if (cb != null) {
            cb.onFinished(launched, launched
                    ? ("Ed25519 + SHA-256 核验通过，正在安装 SteaMux v" + targetVersion)
                    : "无法拉起系统安装器，请重试");
        }
    }

    private static boolean launchPackageInstallerIntent(Activity activity, File apkFile) {
        try {
            Uri contentUri = SteaMuxApkFileProvider.uriForFile(activity, apkFile);
            Intent install = new Intent(Intent.ACTION_VIEW);
            install.setDataAndType(contentUri, "application/vnd.android.package-archive");
            install.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(install);
            return true;
        } catch (Throwable t) {
            return false;
        }
    }

    private static void streamApkFailClosed(
            String urlStr,
            File tmpFile,
            long expectedBytes,
            String normExpectedSha256,
            final Handler main,
            final DownloadCallback cb
    ) throws Exception {
        if (urlStr == null || !urlStr.toLowerCase(Locale.US).startsWith("https://")) {
            throw new SecurityException("拒绝非 HTTPS 下载通道");
        }
        HttpURLConnection conn = null;
        InputStream is = null;
        FileOutputStream fos = null;
        try {
            if (tmpFile.exists()) tmpFile.delete();
            conn = openHttpsFollowingRedirects(urlStr, 9000, 22000, "application/octet-stream");
            int code = conn.getResponseCode();
            if (code != 200) {
                throw new RuntimeException("HTTP " + code);
            }
            String ctype = conn.getContentType();
            if (ctype != null && ctype.toLowerCase(Locale.US).contains("text/html")) {
                throw new RuntimeException("下载节点返回了网页而非 APK 二进制包");
            }

            long total = expectedBytes > 0 ? expectedBytes : conn.getContentLengthLong();
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            is = conn.getInputStream();
            fos = new FileOutputStream(tmpFile, false);
            byte[] buf = new byte[32768];
            long read = 0L;
            int lastPct = -1;
            int n;
            while ((n = is.read(buf)) > 0) {
                if (DOWNLOAD_CANCELLED.get()) {
                    throw new InterruptedException("已取消更新下载");
                }
                fos.write(buf, 0, n);
                md.update(buf, 0, n);
                read += n;
                if (expectedBytes > 0 && read > expectedBytes) {
                    throw new SecurityException("下载体积超出签名清单声明大小，已中止");
                }
                if (total > 0) {
                    final int pct = (int) Math.min(99L, (read * 100L) / total);
                    final long doneSnap = read;
                    final long totalSnap = total;
                    if (pct != lastPct) {
                        lastPct = pct;
                        main.post(() -> {
                            if (cb != null) cb.onProgress(pct, doneSnap, totalSnap);
                        });
                    }
                }
            }
            fos.flush();
            fos.close();
            fos = null;
            is.close();
            is = null;

            if (expectedBytes > 0 && tmpFile.length() != expectedBytes) {
                tmpFile.delete();
                throw new SecurityException("APK 字节长度与 Ed25519 清单不一致");
            }
            if (tmpFile.length() < 16384) {
                tmpFile.delete();
                throw new RuntimeException("APK 下载不完整");
            }

            String actualSha = toHexLower(md.digest());
            if (!actualSha.equalsIgnoreCase(normExpectedSha256) || !verifyFileSha256(tmpFile, normExpectedSha256)) {
                tmpFile.delete();
                throw new SecurityException("APK SHA-256 校验未通过，已拦截损坏或篡改文件");
            }
            final long finalLen = tmpFile.length();
            main.post(() -> {
                if (cb != null) cb.onProgress(100, finalLen, finalLen);
            });
        } finally {
            if (fos != null) try { fos.close(); } catch (Throwable ignored) {}
            if (is != null) try { is.close(); } catch (Throwable ignored) {}
            if (conn != null) conn.disconnect();
        }
    }

    private static HttpURLConnection openHttpsFollowingRedirects(
            String urlStr,
            int connectTimeoutMs,
            int readTimeoutMs,
            String acceptHeader
    ) throws Exception {
        String current = urlStr;
        for (int hop = 0; hop < 7; hop++) {
            if (!current.toLowerCase(Locale.US).startsWith("https://")) {
                throw new SecurityException("拒绝重定向至非 HTTPS 地址");
            }
            HttpURLConnection c = (HttpURLConnection) new URL(current).openConnection();
            c.setInstanceFollowRedirects(false);
            c.setConnectTimeout(connectTimeoutMs);
            c.setReadTimeout(readTimeoutMs);
            if (acceptHeader != null && !acceptHeader.isEmpty()) {
                c.setRequestProperty("Accept", acceptHeader);
            }
            c.setRequestProperty("User-Agent", "SteaMux-Android-Updater/" + FALLBACK_VERSION);
            int code = c.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = c.getHeaderField("Location");
                c.disconnect();
                if (loc == null || loc.isEmpty()) throw new RuntimeException("重定向缺少 Location");
                current = new URL(new URL(current), loc).toString();
                continue;
            }
            return c;
        }
        throw new RuntimeException("重定向层级过多");
    }

    private static String httpGetUtf8(String urlStr, int connectTimeoutMs, int readTimeoutMs, String accept) throws Exception {
        HttpURLConnection conn = null;
        InputStream is = null;
        try {
            conn = openHttpsFollowingRedirects(urlStr, connectTimeoutMs, readTimeoutMs, accept);
            int code = conn.getResponseCode();
            if (code != 200) throw new RuntimeException("HTTP " + code);
            is = conn.getInputStream();
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            byte[] buf = new byte[4096];
            int total = 0;
            int n;
            while ((n = is.read(buf)) > 0) {
                total += n;
                if (total > 2 * 1024 * 1024) throw new RuntimeException("元数据超过 2 MiB 限制");
                bos.write(buf, 0, n);
            }
            return new String(bos.toByteArray(), StandardCharsets.UTF_8);
        } finally {
            if (is != null) try { is.close(); } catch (Throwable ignored) {}
            if (conn != null) conn.disconnect();
        }
    }

    private static ProbeMetrics probeBinarySource(String urlStr) {
        HttpURLConnection conn = null;
        InputStream is = null;
        long startNs = System.nanoTime();
        try {
            conn = openHttpsFollowingRedirects(urlStr, PROBE_CONNECT_TIMEOUT_MS, PROBE_READ_TIMEOUT_MS, "application/octet-stream");
            conn.setRequestProperty("Range", "bytes=0-" + (PROBE_MAX_BYTES - 1));
            int code = conn.getResponseCode();
            if (code != 200 && code != 206) {
                return new ProbeMetrics(false, Long.MAX_VALUE, 0.0);
            }
            String ctype = conn.getContentType();
            if (ctype != null && ctype.toLowerCase(Locale.US).contains("text/html")) {
                return new ProbeMetrics(false, Long.MAX_VALUE, 0.0);
            }
            is = conn.getInputStream();
            byte[] buf = new byte[8192];
            int totalRead = 0;
            long ttfbMs = -1L;
            long deadlineNs = startNs + 3500_000_000L;
            while (totalRead < PROBE_MAX_BYTES && System.nanoTime() < deadlineNs) {
                int want = Math.min(buf.length, PROBE_MAX_BYTES - totalRead);
                int n = is.read(buf, 0, want);
                if (n < 0) break;
                if (n > 0 && ttfbMs < 0L) {
                    ttfbMs = Math.max(1L, (System.nanoTime() - startNs) / 1_000_000L);
                }
                totalRead += n;
            }
            if (totalRead < 1024) {
                return new ProbeMetrics(false, Long.MAX_VALUE, 0.0);
            }
            long elapsedMs = Math.max(1L, (System.nanoTime() - startNs) / 1_000_000L);
            double bps = (totalRead * 1000.0) / elapsedMs;
            return new ProbeMetrics(true, ttfbMs > 0 ? ttfbMs : elapsedMs, bps);
        } catch (Throwable ignored) {
            return new ProbeMetrics(false, Long.MAX_VALUE, 0.0);
        } finally {
            if (is != null) try { is.close(); } catch (Throwable ignored) {}
            if (conn != null) conn.disconnect();
        }
    }

    public static String normalizeSha256(String raw) {
        if (raw == null) return "";
        String clean = raw.trim().toLowerCase(Locale.US);
        if (clean.startsWith("sha256:")) {
            clean = clean.substring("sha256:".length()).trim();
        }
        if (clean.length() != 64) return "";
        for (int i = 0; i < 64; i++) {
            char c = clean.charAt(i);
            boolean hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!hex) return "";
        }
        return clean;
    }

    public static String sha256HexOfFile(File file) {
        if (file == null || !file.isFile()) return "";
        try (FileInputStream fis = new FileInputStream(file)) {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            byte[] buf = new byte[16384];
            int n;
            while ((n = fis.read(buf)) > 0) {
                md.update(buf, 0, n);
            }
            return toHexLower(md.digest());
        } catch (Throwable t) {
            return "";
        }
    }

    public static boolean verifyFileSha256(File file, String expectedSha256) {
        String norm = normalizeSha256(expectedSha256);
        if (norm.isEmpty()) return false;
        String actual = sha256HexOfFile(file);
        return !actual.isEmpty() && MessageDigest.isEqual(
                actual.getBytes(StandardCharsets.US_ASCII),
                norm.getBytes(StandardCharsets.US_ASCII));
    }

    public static int compareSemver(String a, String b) {
        if (a == null || b == null) return 0;
        String cleanA = stripVersionPrefix(a);
        String cleanB = stripVersionPrefix(b);
        int dashA = cleanA.indexOf('-');
        int dashB = cleanB.indexOf('-');
        String coreA = dashA >= 0 ? cleanA.substring(0, dashA) : cleanA;
        String coreB = dashB >= 0 ? cleanB.substring(0, dashB) : cleanB;
        String preA = dashA >= 0 ? cleanA.substring(dashA + 1) : "";
        String preB = dashB >= 0 ? cleanB.substring(dashB + 1) : "";

        String[] pa = coreA.split("\\.");
        String[] pb = coreB.split("\\.");
        int len = Math.max(pa.length, pb.length);
        for (int i = 0; i < len; i++) {
            int va = 0;
            int vb = 0;
            try { if (i < pa.length && !pa[i].isEmpty()) va = Integer.parseInt(pa[i].replaceAll("[^0-9]", "")); } catch (Throwable ignored) {}
            try { if (i < pb.length && !pb[i].isEmpty()) vb = Integer.parseInt(pb[i].replaceAll("[^0-9]", "")); } catch (Throwable ignored) {}
            if (va != vb) return va > vb ? 1 : -1;
        }
        return comparePrerelease(preA, preB);
    }

    public static boolean isPrereleaseVersion(String raw) {
        String s = stripVersionPrefix(raw);
        int dash = s.indexOf('-');
        return dash >= 0 && dash + 1 < s.length();
    }

    private static String stripVersionPrefix(String raw) {
        if (raw == null) return "";
        String s = raw.trim().replaceFirst("(?i)^v", "");
        int plus = s.indexOf('+');
        if (plus >= 0) s = s.substring(0, plus);
        return s.trim();
    }

    private static int comparePrerelease(String preA, String preB) {
        boolean emptyA = preA == null || preA.isEmpty();
        boolean emptyB = preB == null || preB.isEmpty();
        if (emptyA && emptyB) return 0;
        if (emptyA) return 1;
        if (emptyB) return -1;
        String a = preA.trim().toLowerCase(Locale.US);
        String b = preB.trim().toLowerCase(Locale.US);
        if (a.equals(b)) return 0;
        Matcher ma = PRERELEASE_STAGE_PATTERN.matcher(a);
        Matcher mb = PRERELEASE_STAGE_PATTERN.matcher(b);
        int rA = ma.matches() ? stageRank(ma.group(1)) : 0;
        int rB = mb.matches() ? stageRank(mb.group(1)) : 0;
        if (rA != rB) return rA > rB ? 1 : -1;
        if (rA > 0 && ma.matches() && mb.matches()) {
            int nA = parseOrZero(ma.group(2));
            int nB = parseOrZero(mb.group(2));
            if (nA != nB) return nA > nB ? 1 : -1;
        }
        int cmp = a.compareTo(b);
        return cmp == 0 ? 0 : (cmp > 0 ? 1 : -1);
    }

    private static int stageRank(String s) {
        if ("rc".equals(s)) return 3;
        if ("beta".equals(s)) return 2;
        if ("alpha".equals(s)) return 1;
        return 0;
    }

    private static int parseOrZero(String s) {
        if (s == null || s.isEmpty()) return 0;
        try { return Integer.parseInt(s); } catch (Throwable ignored) { return 0; }
    }

    // =========================================================================
    // Pure-Java RFC 8032 Ed25519 Arithmetic Helpers
    // =========================================================================
    private static ExtPoint createBasePoint() {
        BigInteger by = modP(BigInteger.valueOf(4).multiply(modInverseP(BigInteger.valueOf(5))));
        BigInteger bx = recoverX(by, 0);
        if (bx == null) {
            throw new IllegalStateException("Ed25519 base point recovery failed");
        }
        return new ExtPoint(bx, by, BigInteger.ONE, modP(bx.multiply(by)));
    }

    private static ExtPoint decodePoint(byte[] src, int offset) {
        byte[] copy = new byte[32];
        System.arraycopy(src, offset, copy, 0, 32);
        int signBit = (copy[31] >>> 7) & 1;
        copy[31] &= 0x7F;
        BigInteger y = fromUnsignedLittleEndian(copy, 0, 32);
        if (y.compareTo(FIELD_P) >= 0) {
            return null;
        }
        BigInteger x = recoverX(y, signBit);
        if (x == null) {
            return null;
        }
        return new ExtPoint(x, y, BigInteger.ONE, modP(x.multiply(y)));
    }

    private static BigInteger recoverX(BigInteger y, int signBit) {
        BigInteger y2 = modP(y.multiply(y));
        BigInteger u = modP(y2.subtract(BigInteger.ONE));
        BigInteger v = modP(CURVE_D.multiply(y2).add(BigInteger.ONE));
        BigInteger x2 = modP(u.multiply(modInverseP(v)));

        if (x2.signum() == 0) {
            return signBit == 0 ? BigInteger.ZERO : null;
        }

        BigInteger x = x2.modPow(FIELD_P.add(BigInteger.valueOf(3)).shiftRight(3), FIELD_P);
        if (modP(x.multiply(x).subtract(x2)).signum() != 0) {
            x = modP(x.multiply(SQRT_MINUS_ONE));
            if (modP(x.multiply(x).subtract(x2)).signum() != 0) {
                return null;
            }
        }

        if ((x.testBit(0) ? 1 : 0) != signBit) {
            x = FIELD_P.subtract(x);
        }
        return x;
    }

    private static ExtPoint pointAdd(ExtPoint p1, ExtPoint p2) {
        BigInteger a = modP(p1.y.subtract(p1.x).multiply(p2.y.subtract(p2.x)));
        BigInteger b = modP(p1.y.add(p1.x).multiply(p2.y.add(p2.x)));
        BigInteger c = modP(p1.t.multiply(CURVE_2D).multiply(p2.t));
        BigInteger d = modP(p1.z.shiftLeft(1).multiply(p2.z));
        BigInteger e = modP(b.subtract(a));
        BigInteger f = modP(d.subtract(c));
        BigInteger g = modP(d.add(c));
        BigInteger h = modP(b.add(a));
        return new ExtPoint(
                modP(e.multiply(f)),
                modP(g.multiply(h)),
                modP(f.multiply(g)),
                modP(e.multiply(h)));
    }

    private static ExtPoint scalarMultiply(ExtPoint point, BigInteger scalar) {
        ExtPoint result = ExtPoint.neutral();
        ExtPoint addend = point;
        BigInteger k = scalar;
        while (k.signum() > 0) {
            if (k.testBit(0)) {
                result = pointAdd(result, addend);
            }
            addend = pointAdd(addend, addend);
            k = k.shiftRight(1);
        }
        return result;
    }

    private static boolean pointsEqual(ExtPoint p1, ExtPoint p2) {
        return modP(p1.x.multiply(p2.z).subtract(p2.x.multiply(p1.z))).signum() == 0
                && modP(p1.y.multiply(p2.z).subtract(p2.y.multiply(p1.z))).signum() == 0;
    }

    private static BigInteger modP(BigInteger v) {
        return v.mod(FIELD_P);
    }

    private static BigInteger modInverseP(BigInteger v) {
        return modP(v).modPow(FIELD_P.subtract(BigInteger.valueOf(2)), FIELD_P);
    }

    private static BigInteger fromUnsignedLittleEndian(byte[] src, int offset, int len) {
        byte[] be = new byte[len];
        for (int i = 0; i < len; i++) {
            be[i] = src[offset + len - 1 - i];
        }
        return new BigInteger(1, be);
    }

    private static byte[] decodeHexExact(String hex, int expectedBytes) {
        if (hex == null) return null;
        String clean = hex.trim();
        if (clean.length() != expectedBytes * 2) return null;
        byte[] out = new byte[expectedBytes];
        for (int i = 0; i < expectedBytes; i++) {
            int hi = Character.digit(clean.charAt(i * 2), 16);
            int lo = Character.digit(clean.charAt(i * 2 + 1), 16);
            if (hi < 0 || lo < 0) return null;
            out[i] = (byte) ((hi << 4) | lo);
        }
        return out;
    }

    private static String toHexLower(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) {
            sb.append(String.format(Locale.US, "%02x", b & 0xFF));
        }
        return sb.toString();
    }
}
