package com.xinna.steamux;

import android.content.Context;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.RandomAccessFile;
import java.lang.reflect.Constructor;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.zip.GZIPInputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import java.util.zip.ZipOutputStream;

import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * Pure-Java Official Steam Workshop Direct Downloader & Atomic Mod Installer for SteaMux Android:
 * - Zero native .so dependencies and zero compile-time third-party imports (compiles cleanly under standalone javac).
 * - Supports BOTH official Steam UGC direct file_url downloads AND SteamPipe Workshop Depot manifests/chunks
 *   over TLS 1.2/1.3 CM WebSockets + HTTPS *.steamcontent.com with APAC/global cell fallback (33/32/45/94/65/14).
 * - Enforces strict host allowlists, AES-256 depot decryption, Steam zero-seed Adler32 chunk verification,
 *   20-byte SHA-1 whole-file verification, prerequisite topological ordering, and atomic transactional install.
 */
public final class SteaMuxAndroidWorkshopDownloader {

    public static final int MAX_ITEMS_PER_INSTALL = 25;
    public static final int MAX_FILES_PER_ITEM = 1024;
    public static final long MAX_BYTES_PER_ITEM = 1L << 30; // 1 GiB
    public static final int[] FALLBACK_CELL_IDS = new int[]{33, 32, 45, 94, 65, 14};

    private static final int PROTO_MASK = 0x80000000;
    private static final int EMSG_MULTI = 1;
    private static final int EMSG_SERVICE_METHOD_RESPONSE = 147;
    private static final int EMSG_SERVICE_METHOD_CALL_FROM_CLIENT = 151;
    private static final int EMSG_CLIENT_LOGON_RESPONSE = 751;
    private static final int EMSG_CLIENT_LOGGED_OFF = 757;
    private static final int EMSG_CLIENT_GET_DEPOT_DECRYPTION_KEY = 5438;
    private static final int EMSG_CLIENT_GET_DEPOT_DECRYPTION_KEY_RESPONSE = 5439;
    private static final int EMSG_CLIENT_LOGON = 5514;
    private static final int EMSG_CLIENT_HELLO = 9805;
    private static final int CLIENT_LOGON_PROTOCOL = 65581;

    private static final int MANIFEST_PAYLOAD_MAGIC = 0x71F617D0;
    private static final int MANIFEST_METADATA_MAGIC = 0x1F4812BE;
    private static final int EDEPOT_FILE_FLAG_DIRECTORY = 64;
    private static final int EDEPOT_FILE_FLAG_SYMLINK = 512;

    public static final class WorkshopOwnershipException extends IOException {
        public WorkshopOwnershipException(String message) {
            super(message);
        }
    }

    public static final class ResolvedItemMeta {
        public final String publishedFileId;
        public final int consumerAppId;
        public final String title;
        public final String fileUrl;
        public final long manifestId;
        public final List<String> requiredChildIds;

        public ResolvedItemMeta(
                String publishedFileId,
                int consumerAppId,
                String title,
                String fileUrl,
                long manifestId,
                List<String> requiredChildIds
        ) {
            this.publishedFileId = publishedFileId != null ? publishedFileId.trim() : "";
            this.consumerAppId = consumerAppId;
            this.title = (title != null && !title.trim().isEmpty()) ? title.trim() : ("创意工坊 #" + this.publishedFileId);
            this.fileUrl = fileUrl != null ? fileUrl.trim() : "";
            this.manifestId = manifestId;
            this.requiredChildIds = requiredChildIds != null ? requiredChildIds : Collections.<String>emptyList();
        }
    }

    public static final class CdnServerCandidate {
        public final String host;
        public final boolean https;
        public final int port;
        public final boolean useAsProxy;
        public final boolean steamChinaOnly;
        public final float weightedLoad;
        public final List<Integer> allowedAppIds;

        public CdnServerCandidate(
                String host,
                boolean https,
                int port,
                boolean useAsProxy,
                boolean steamChinaOnly,
                float weightedLoad,
                List<Integer> allowedAppIds
        ) {
            this.host = host != null ? host.trim() : "";
            this.https = https;
            this.port = port;
            this.useAsProxy = useAsProxy;
            this.steamChinaOnly = steamChinaOnly;
            this.weightedLoad = weightedLoad;
            this.allowedAppIds = allowedAppIds != null ? allowedAppIds : Collections.<Integer>emptyList();
        }
    }

    public static final class ManifestChunkSpec {
        public final byte[] shaId; // 20-byte chunk ID
        public final int crcAdler; // Steam zero-seed Adler32
        public final long offset;
        public final int uncompressedLength;
        public final int compressedLength;

        public ManifestChunkSpec(byte[] shaId, int crcAdler, long offset, int uncompressedLength, int compressedLength) {
            this.shaId = shaId;
            this.crcAdler = crcAdler;
            this.offset = offset;
            this.uncompressedLength = uncompressedLength;
            this.compressedLength = compressedLength;
        }
    }

    public static final class ManifestFileSpec {
        public final String rawFilename;
        public final long totalSize;
        public final int flags;
        public final byte[] shaContent;
        public final String linkTarget;
        public final List<ManifestChunkSpec> chunks;

        public ManifestFileSpec(
                String rawFilename,
                long totalSize,
                int flags,
                byte[] shaContent,
                String linkTarget,
                List<ManifestChunkSpec> chunks
        ) {
            this.rawFilename = rawFilename != null ? rawFilename : "";
            this.totalSize = totalSize;
            this.flags = flags;
            this.shaContent = shaContent;
            this.linkTarget = linkTarget != null ? linkTarget : "";
            this.chunks = chunks != null ? chunks : Collections.<ManifestChunkSpec>emptyList();
        }
    }

    public static final class ParsedDepotManifest {
        public final boolean filenamesEncrypted;
        public final List<ManifestFileSpec> files;

        public ParsedDepotManifest(boolean filenamesEncrypted, List<ManifestFileSpec> files) {
            this.filenamesEncrypted = filenamesEncrypted;
            this.files = files != null ? files : Collections.<ManifestFileSpec>emptyList();
        }
    }

    public interface ProgressListener {
        void onProgress(int percent, String statusText);
    }

    public interface WorkshopTransport extends AutoCloseable {
        List<ResolvedItemMeta> fetchPublishedDetails(int appId, List<String> publishedFileIds) throws Exception;
        byte[] downloadDirectUgcUrl(String fileUrl) throws Exception;
        byte[] requestDepotDecryptionKey(int appId, int depotId, String gameTitleZh) throws Exception;
        List<CdnServerCandidate> fetchSteamPipeServers(Integer cellId) throws Exception;
        long requestManifestCode(int appId, int depotId, long manifestId, String branch) throws Exception;
        String requestCdnAuthToken(int appId, int depotId, String hostName) throws Exception;
        byte[] downloadCdnBytes(String httpsUrl) throws Exception;
        @Override
        void close();
    }

    public interface TransportFactory {
        WorkshopTransport open(
                Context context,
                String steamId64,
                String accountName,
                String accessToken,
                String refreshToken
        ) throws Exception;
    }

    private static volatile TransportFactory testTransportFactory = null;

    public static void setTestTransportFactory(TransportFactory factory) {
        testTransportFactory = factory;
    }

    private SteaMuxAndroidWorkshopDownloader() {}

    public static boolean isUsableContentServer(CdnServerCandidate s, int appId) {
        if (s == null || !s.https || s.port != 443 || s.useAsProxy || s.steamChinaOnly) {
            return false;
        }
        String h = s.host.toLowerCase(Locale.US);
        if (h.isEmpty() || h.length() > 253 || (!h.equals("steamcontent.com") && !h.endsWith(".steamcontent.com"))) {
            return false;
        }
        for (int i = 0; i < h.length(); i++) {
            char c = h.charAt(i);
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-')) {
                return false;
            }
        }
        if (!s.allowedAppIds.isEmpty() && !s.allowedAppIds.contains(appId)) {
            return false;
        }
        return true;
    }

    public static boolean isAllowedDirectUgcUrl(String rawUrl) {
        if (rawUrl == null) return false;
        String trimmed = rawUrl.trim();
        try {
            URL u = new URL(trimmed);
            if (!"https".equalsIgnoreCase(u.getProtocol())) return false;
            int p = u.getPort();
            if (p != -1 && p != 443) return false;
            String host = u.getHost() != null ? u.getHost().toLowerCase(Locale.US) : "";
            return host.equals("steamcontent.com")
                    || host.endsWith(".steamcontent.com")
                    || host.equals("steamusercontent-a.akamaihd.net")
                    || host.equals("steamuserimages-a.akamaihd.net")
                    || host.equals("images.steamusercontent.com")
                    || host.equals("images.akamai.steamusercontent.com");
        } catch (Exception e) {
            return false;
        }
    }

    public static int computeSteamAdlerHash(byte[] data, int offset, int length) {
        long a = 0L;
        long b = 0L;
        int end = offset + length;
        for (int i = offset; i < end; i++) {
            a = (a + (data[i] & 0xFFL)) % 65521L;
            b = (b + a) % 65521L;
        }
        return (int) ((b << 16) | a);
    }

    public static byte[] symmetricDecryptSteam(byte[] input, byte[] key32) throws Exception {
        if (input == null || input.length < 32 || (input.length % 16) != 0) {
            throw new IOException("Steam 加密数据块长度无效");
        }
        if (key32 == null || key32.length != 32) {
            throw new IOException("Steam 仓库解密密钥长度无效");
        }
        SecretKeySpec keySpec = new SecretKeySpec(key32, "AES");
        Cipher ecb = Cipher.getInstance("AES/ECB/NoPadding");
        ecb.init(Cipher.DECRYPT_MODE, keySpec);
        byte[] iv = ecb.doFinal(input, 0, 16);

        Cipher cbc = Cipher.getInstance("AES/CBC/PKCS5Padding");
        cbc.init(Cipher.DECRYPT_MODE, keySpec, new IvParameterSpec(iv));
        return cbc.doFinal(input, 16, input.length - 16);
    }

    public static byte[] decryptAndDecompressChunk(byte[] encryptedChunk, byte[] depotKey32, int expectedOriginalLen, int expectedAdler) throws Exception {
        byte[] plainEnvelope = symmetricDecryptSteam(encryptedChunk, depotKey32);
        byte[] raw;
        if (plainEnvelope.length >= 4
                && (plainEnvelope[0] & 0xFF) == 0x50
                && (plainEnvelope[1] & 0xFF) == 0x4B
                && (plainEnvelope[2] & 0xFF) == 0x03
                && (plainEnvelope[3] & 0xFF) == 0x04) {
            try (ZipInputStream zis = new ZipInputStream(new ByteArrayInputStream(plainEnvelope))) {
                ZipEntry entry = zis.getNextEntry();
                if (entry == null) throw new IOException("Steam 分块 ZIP 为空");
                raw = readExactOrBounded(zis, expectedOriginalLen);
            }
        } else if (plainEnvelope.length >= 8
                && plainEnvelope[0] == 'V'
                && plainEnvelope[1] == 'S'
                && plainEnvelope[2] == 'Z'
                && plainEnvelope[3] == 'a') {
            // VSZa Zstandard frame: 8-byte header [VSZa + 4B crc] + zstd frame + 15-byte footer
            if (plainEnvelope.length < 23) throw new IOException("VSZa 分块长度不足");
            int zstdLen = plainEnvelope.length - 8 - 15;
            raw = decompressZstdReflective(plainEnvelope, 8, zstdLen, expectedOriginalLen);
        } else if (plainEnvelope.length >= 12
                && plainEnvelope[0] == 'V'
                && plainEnvelope[1] == 'Z'
                && plainEnvelope[2] == 'a') {
            // VZa LZMA1 frame: 7-byte header [VZa + 4B timestamp] + 5B props + payload + 10B footer [4B crc + 4B size + zv]
            if (plainEnvelope.length < 22) throw new IOException("VZa 分块长度不足");
            byte propByte = plainEnvelope[7];
            int dictSize = ByteBuffer.wrap(plainEnvelope, 8, 4).order(ByteOrder.LITTLE_ENDIAN).getInt();
            int payloadOffset = 12;
            int payloadLen = plainEnvelope.length - 12 - 10;
            raw = decompressLzmaReflective(propByte, dictSize, plainEnvelope, payloadOffset, payloadLen, expectedOriginalLen);
        } else if (plainEnvelope.length == expectedOriginalLen) {
            raw = plainEnvelope;
        } else {
            throw new IOException("未知的 Steam 创意工坊分块压缩格式");
        }

        if (raw.length != expectedOriginalLen) {
            throw new IOException("创意工坊分块解压大小不匹配（预期 " + expectedOriginalLen + "，实际 " + raw.length + "）");
        }
        int actualAdler = computeSteamAdlerHash(raw, 0, raw.length);
        if (actualAdler != expectedAdler) {
            throw new IOException("创意工坊分块校验和不一致，已拒绝损坏数据");
        }
        return raw;
    }

    private static byte[] decompressZstdReflective(byte[] buf, int offset, int length, int expectedLen) throws Exception {
        try {
            Class<?> zstdStreamCls = Class.forName("io.airlift.compress.zstd.ZstdInputStream");
            Constructor<?> ctor = zstdStreamCls.getConstructor(InputStream.class);
            try (InputStream zis = (InputStream) ctor.newInstance(new ByteArrayInputStream(buf, offset, length))) {
                return readExactOrBounded(zis, expectedLen);
            }
        } catch (ClassNotFoundException e) {
            throw new IOException("当前运行环境缺少 Zstd 解压组件", e);
        }
    }

    private static byte[] decompressLzmaReflective(byte propByte, int dictSize, byte[] buf, int offset, int length, int expectedLen) throws Exception {
        try {
            Class<?> lzmaCls = Class.forName("org.tukaani.xz.LZMAInputStream");
            Constructor<?> ctor = lzmaCls.getConstructor(InputStream.class, long.class, byte.class, int.class);
            try (InputStream lis = (InputStream) ctor.newInstance(
                    new ByteArrayInputStream(buf, offset, length),
                    (long) expectedLen,
                    propByte,
                    dictSize)) {
                return readExactOrBounded(lis, expectedLen);
            }
        } catch (ClassNotFoundException e) {
            throw new IOException("当前运行环境缺少 LZMA 解压组件", e);
        }
    }

    /**
     * Downloads and atomically installs the requested Workshop item (plus any required Workshop prerequisites in
     * topological order) into SteaMuxCatalogAndStore. Returns the list of installed mod display names.
     */
    public static List<String> downloadAndInstallWorkshopMod(
            Context context,
            SteaMuxCatalogAndStore store,
            int appId,
            String targetPublishedFileId,
            ProgressListener progress
    ) throws Exception {
        if (store == null || !store.isSteamSignedIn()) {
            throw new IOException("请先登录 Steam 账号后再安装创意工坊模组");
        }
        String cleanTargetId = targetPublishedFileId != null ? targetPublishedFileId.trim() : "";
        if (!cleanTargetId.matches("[1-9][0-9]{3,19}")) {
            throw new IOException("创意工坊编号格式无效");
        }

        String accessToken = store.ensureFreshSteamAccessToken();
        String steamId64 = store.getSteamId64();
        String refreshToken = store.getSteamRefreshTokenForWorkshop();
        String accountName = store.getLastSteamAccountName();
        if (steamId64 == null || steamId64.length() < 15 ||
                ((accessToken == null || accessToken.isEmpty()) && (refreshToken == null || refreshToken.isEmpty()))) {
            throw new IOException("Steam 登录凭证已过期，请重新登录后再试");
        }

        SteaMuxCatalogAndStore.GameSpec game = store.findGame(appId);
        TransportFactory factory = testTransportFactory != null ? testTransportFactory : DefaultCmAndWebTransport::open;

        File tempRoot = new File(context.getCacheDir(), "workshop_dl_" + System.nanoTime());
        if (!tempRoot.exists()) tempRoot.mkdirs();

        try (WorkshopTransport transport = factory.open(context, steamId64, accountName, accessToken, refreshToken)) {
            if (progress != null) progress.onProgress(5, "正在解析创意工坊模组与前置依赖...");
            List<ResolvedItemMeta> orderedChain = resolveTopologicalChain(transport, appId, cleanTargetId);

            boolean anyDepotItem = false;
            for (ResolvedItemMeta item : orderedChain) {
                if (!item.fileUrl.isEmpty()) {
                    if (!isAllowedDirectUgcUrl(item.fileUrl)) {
                        throw new IOException("拒绝从非 Steam 官方域名下载模组文件");
                    }
                } else if (item.manifestId != 0L) {
                    anyDepotItem = true;
                } else {
                    throw new IOException("Steam 未提供《" + item.title + "》的下载文件清单，请确认当前账号已拥有游戏");
                }
            }

            byte[] cachedDepotKey = null;
            List<CdnServerCandidate> cachedServers = null;
            if (anyDepotItem) {
                cachedDepotKey = transport.requestDepotDecryptionKey(appId, appId, game.titleZh);
                cachedServers = selectUsableServersWithCellFallback(transport, appId);
            }

            List<SteaMuxCatalogAndStore.WorkshopBatchItem> stagedBatch = new ArrayList<>();
            int chainCount = Math.max(1, orderedChain.size());

            for (int idx = 0; idx < orderedChain.size(); idx++) {
                ResolvedItemMeta item = orderedChain.get(idx);
                int basePct = 10 + (idx * 80) / chainCount;
                int spanPct = Math.max(1, 80 / chainCount);
                String prefix = orderedChain.size() > 1
                        ? ("(" + (idx + 1) + "/" + orderedChain.size() + ") " + item.title)
                        : item.title;
                if (progress != null) progress.onProgress(basePct, "正在下载 " + prefix + "...");

                File itemZip = new File(tempRoot, "ws_" + item.publishedFileId + ".zip");
                if (!item.fileUrl.isEmpty()) {
                    byte[] rawUgc = transport.downloadDirectUgcUrl(item.fileUrl);
                    if (rawUgc == null || rawUgc.length == 0) {
                        throw new IOException("Steam 未返回模组文件内容：" + item.title);
                    }
                    if (rawUgc.length > MAX_BYTES_PER_ITEM) {
                        throw new IOException("模组体积超过 1 GB 安全上限");
                    }
                    packageDirectUgcPayloadToZip(rawUgc, item.publishedFileId, item.title, itemZip);
                } else {
                    final int itemBasePct = basePct;
                    final int itemSpanPct = spanPct;
                    downloadDepotManifestItemToZip(
                            transport,
                            appId,
                            appId,
                            item,
                            cachedDepotKey,
                            cachedServers,
                            tempRoot,
                            itemZip,
                            (subPct, msg) -> {
                                if (progress != null) {
                                    int mapped = itemBasePct + (Math.max(0, Math.min(100, subPct)) * itemSpanPct) / 100;
                                    progress.onProgress(Math.min(92, mapped), msg);
                                }
                            });
                }
                stagedBatch.add(new SteaMuxCatalogAndStore.WorkshopBatchItem(
                        itemZip,
                        item.publishedFileId,
                        item.title,
                        item.requiredChildIds));
            }

            if (progress != null) progress.onProgress(95, "正在原子校验并提交模组文件...");
            List<String> installedNames = store.importWorkshopZipBatch(appId, stagedBatch);
            if (progress != null) progress.onProgress(100, "安装完成");
            return installedNames;
        } finally {
            SteaMuxCatalogAndStore.deleteRecursive(tempRoot);
        }
    }

    public static List<ResolvedItemMeta> resolveTopologicalChain(
            WorkshopTransport transport,
            int appId,
            String rootId
    ) throws Exception {
        Map<String, ResolvedItemMeta> found = new LinkedHashMap<>();
        Set<String> asked = new HashSet<>();
        List<String> wanted = Collections.singletonList(rootId);

        while (!wanted.isEmpty()) {
            if (asked.size() + wanted.size() > MAX_ITEMS_PER_INSTALL) {
                throw new IOException("该模组关联超过 " + (MAX_ITEMS_PER_INSTALL - 1) + " 项前置依赖，已中止下载");
            }
            asked.addAll(wanted);
            List<ResolvedItemMeta> batch = transport.fetchPublishedDetails(appId, wanted);
            for (ResolvedItemMeta m : batch) {
                if (m != null && !m.publishedFileId.isEmpty() && !found.containsKey(m.publishedFileId)) {
                    if (m.consumerAppId != 0 && m.consumerAppId != appId) {
                        throw new IOException("创意工坊条目 #" + m.publishedFileId + " 不属于当前游戏");
                    }
                    found.put(m.publishedFileId, m);
                }
            }
            for (String w : wanted) {
                if (!found.containsKey(w)) {
                    throw new IOException("Steam 未返回创意工坊条目 #" + w + " 的有效数据");
                }
            }
            Set<String> nextSet = new LinkedHashSet<>();
            for (ResolvedItemMeta m : found.values()) {
                for (String reqId : m.requiredChildIds) {
                    if (reqId != null && !reqId.isEmpty() && !asked.contains(reqId)) {
                        nextSet.add(reqId);
                    }
                }
            }
            wanted = new ArrayList<>(nextSet);
        }

        List<ResolvedItemMeta> ordered = new ArrayList<>();
        Map<String, Integer> visitState = new HashMap<>();
        placeTopological(rootId, found, visitState, ordered);
        return ordered;
    }

    private static void placeTopological(
            String id,
            Map<String, ResolvedItemMeta> found,
            Map<String, Integer> visitState,
            List<ResolvedItemMeta> ordered
    ) throws IOException {
        Integer state = visitState.get(id);
        if (state != null) {
            if (state == 1) {
                throw new IOException("检测到创意工坊模组存在循环前置依赖，已中止下载");
            }
            return;
        }
        visitState.put(id, 1);
        ResolvedItemMeta item = found.get(id);
        if (item != null) {
            for (String child : item.requiredChildIds) {
                if (child != null && !child.isEmpty()) {
                    placeTopological(child, found, visitState, ordered);
                }
            }
            ordered.add(item);
        }
        visitState.put(id, 2);
    }

    public static List<CdnServerCandidate> selectUsableServersWithCellFallback(
            WorkshopTransport transport,
            int appId
    ) throws Exception {
        List<CdnServerCandidate> collected = new ArrayList<>();
        Set<String> seenHosts = new HashSet<>();
        int rawCount = 0;

        for (int attempt = 0; attempt < 2 && collected.isEmpty(); attempt++) {
            try {
                List<CdnServerCandidate> def = transport.fetchSteamPipeServers(null);
                if (def != null) {
                    rawCount += def.size();
                    mergeUsableServers(def, appId, seenHosts, collected, 8);
                    if (!def.isEmpty()) break;
                }
            } catch (Exception ignored) {
            }
        }

        if (collected.size() < 2) {
            for (int cid : FALLBACK_CELL_IDS) {
                if (collected.size() >= 6) break;
                try {
                    List<CdnServerCandidate> alt = transport.fetchSteamPipeServers(cid);
                    if (alt != null) {
                        rawCount += alt.size();
                        mergeUsableServers(alt, appId, seenHosts, collected, 8);
                    }
                } catch (Exception ignored) {
                }
            }
        }

        if (collected.isEmpty()) {
            throw new IOException(rawCount == 0
                    ? "暂时未获取到 Steam 创意工坊下载节点，请检查网络后重试"
                    : "Steam 当前未返回适用于本游戏的安全直连下载节点，请稍后重试");
        }
        return collected;
    }

    private static void mergeUsableServers(
            List<CdnServerCandidate> batch,
            int appId,
            Set<String> seenHosts,
            List<CdnServerCandidate> out,
            int maxCount
    ) {
        List<CdnServerCandidate> filtered = new ArrayList<>();
        for (CdnServerCandidate s : batch) {
            if (isUsableContentServer(s, appId)) {
                filtered.add(s);
            }
        }
        Collections.sort(filtered, (a, b) -> Float.compare(a.weightedLoad, b.weightedLoad));
        for (CdnServerCandidate s : filtered) {
            String key = s.host.toLowerCase(Locale.US);
            if (seenHosts.add(key)) {
                out.add(s);
                if (out.size() >= maxCount) break;
            }
        }
    }

    private static void packageDirectUgcPayloadToZip(byte[] raw, String itemId, String title, File outZip) throws Exception {
        if (raw.length >= 4
                && (raw[0] & 0xFF) == 0x50
                && (raw[1] & 0xFF) == 0x4B
                && (raw[2] & 0xFF) == 0x03
                && (raw[3] & 0xFF) == 0x04) {
            try (FileOutputStream fos = new FileOutputStream(outZip)) {
                fos.write(raw);
            }
            return;
        }
        if (raw.length < 108 || raw[0] != 'G' || raw[1] != 'D' || raw[2] != 'P' || raw[3] != 'C') {
            throw new IOException("创意工坊模组文件不是有效的压缩包或资源包");
        }
        String entryName = "workshop_" + itemId + ".pck";
        try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(outZip))) {
            zos.putNextEntry(new ZipEntry(entryName));
            zos.write(raw);
            zos.closeEntry();
            JSONObject manifest = new JSONObject();
            manifest.put("id", "ws_" + itemId);
            manifest.put("name", title);
            manifest.put("version", "1.0.0");
            byte[] mfBytes = manifest.toString(2).getBytes(StandardCharsets.UTF_8);
            zos.putNextEntry(new ZipEntry("mod_manifest.json"));
            zos.write(mfBytes);
            zos.closeEntry();
        }
    }

    private static void downloadDepotManifestItemToZip(
            WorkshopTransport transport,
            int appId,
            int depotId,
            ResolvedItemMeta item,
            byte[] depotKey32,
            List<CdnServerCandidate> servers,
            File workDir,
            File outZip,
            ProgressListener subProgress
    ) throws Exception {
        long code = transport.requestManifestCode(appId, depotId, item.manifestId, "public");
        if (code == 0L) {
            throw new IOException("Steam 暂未下发创意工坊清单授权码，请稍后重试");
        }

        String manifestIdUnsigned = Long.toUnsignedString(item.manifestId);
        String codeUnsigned = Long.toUnsignedString(code);
        Map<String, String> cdnTokens = new HashMap<>();

        byte[] manifestZipBytes = null;
        IOException lastErr = null;
        for (CdnServerCandidate srv : servers) {
            try {
                String path = "https://" + srv.host + "/depot/" + depotId + "/manifest/" + manifestIdUnsigned + "/5/" + codeUnsigned;
                manifestZipBytes = fetchWithOptionalCdnToken(transport, appId, depotId, srv.host, path, cdnTokens);
                if (manifestZipBytes != null && manifestZipBytes.length > 0) break;
            } catch (Exception e) {
                lastErr = (e instanceof IOException) ? (IOException) e : new IOException(e.getMessage(), e);
            }
        }
        if (manifestZipBytes == null || manifestZipBytes.length == 0) {
            throw lastErr != null ? lastErr : new IOException("无法从 Steam 内容节点下载创意工坊清单");
        }

        ParsedDepotManifest manifest = parseDepotManifestZip(manifestZipBytes);
        File itemStage = new File(workDir, "stage_" + item.publishedFileId);
        if (itemStage.exists()) SteaMuxCatalogAndStore.deleteRecursive(itemStage);
        itemStage.mkdirs();

        if (manifest.files.size() > MAX_FILES_PER_ITEM) {
            throw new IOException("创意工坊模组文件数量超过安全上限 (" + MAX_FILES_PER_ITEM + ")");
        }

        long totalBytes = 0L;
        List<ValidatedFilePlan> plans = new ArrayList<>();
        for (ManifestFileSpec mf : manifest.files) {
            String decodedPath = manifest.filenamesEncrypted
                    ? decryptManifestFilename(mf.rawFilename, depotKey32)
                    : mf.rawFilename;
            String norm = decodedPath.replace('\\', '/').trim();
            if ((mf.flags & EDEPOT_FILE_FLAG_SYMLINK) != 0 || !mf.linkTarget.isEmpty()) {
                throw new IOException("拒绝包含符号链接的模组文件：" + norm);
            }
            validateSafeRelativePath(norm);
            if ((mf.flags & EDEPOT_FILE_FLAG_DIRECTORY) != 0) {
                continue;
            }
            if (mf.totalSize < 0L || mf.totalSize > MAX_BYTES_PER_ITEM - totalBytes) {
                throw new IOException("创意工坊模组总大小超过 1 GB 安全上限");
            }
            totalBytes += mf.totalSize;
            plans.add(new ValidatedFilePlan(norm, mf));
        }

        long writtenBytes = 0L;
        int serverCursor = 0;
        for (ValidatedFilePlan plan : plans) {
            File targetFile = new File(itemStage, plan.relativePath);
            if (targetFile.getParentFile() != null) targetFile.getParentFile().mkdirs();
            try (RandomAccessFile raf = new RandomAccessFile(targetFile, "rw")) {
                raf.setLength(plan.spec.totalSize);
                for (ManifestChunkSpec chunk : plan.spec.chunks) {
                    if (chunk.shaId == null || chunk.shaId.length != 20) {
                        throw new IOException("创意工坊清单包含无效分块哈希");
                    }
                    String shaHex = bytesToHexLower(chunk.shaId);
                    byte[] plainChunk = null;
                    Exception chunkErr = null;
                    for (int attempt = 0; attempt < Math.min(4, Math.max(1, servers.size())); attempt++) {
                        CdnServerCandidate srv = servers.get((serverCursor++) % servers.size());
                        try {
                            String chunkUrl = "https://" + srv.host + "/depot/" + depotId + "/chunk/" + shaHex;
                            byte[] enc = fetchWithOptionalCdnToken(transport, appId, depotId, srv.host, chunkUrl, cdnTokens);
                            plainChunk = decryptAndDecompressChunk(enc, depotKey32, chunk.uncompressedLength, chunk.crcAdler);
                            break;
                        } catch (Exception ce) {
                            chunkErr = ce;
                        }
                    }
                    if (plainChunk == null) {
                        throw (chunkErr instanceof IOException)
                                ? (IOException) chunkErr
                                : new IOException("下载创意工坊分块失败", chunkErr);
                    }
                    raf.seek(chunk.offset);
                    raf.write(plainChunk);
                    writtenBytes += plainChunk.length;
                    if (subProgress != null && totalBytes > 0L) {
                        int pct = (int) Math.min(99L, (writtenBytes * 100L) / totalBytes);
                        subProgress.onProgress(pct, "正在下载 " + item.title + " (" + pct + "%)");
                    }
                }
            }
            verifyWholeFileSha1IfPresent(targetFile, plan.spec.shaContent);
        }

        // Ensure STS2 / generic Workshop folder carries mod_manifest.json with real Workshop title if author omitted one
        File existingStsMf = new File(itemStage, "mod_manifest.json");
        File existingSmapiMf = new File(itemStage, "manifest.json");
        File existingLuaMf = new File(itemStage, "modinfo.lua");
        if (!existingStsMf.isFile() && !existingSmapiMf.isFile() && !existingLuaMf.isFile()) {
            JSONObject synth = new JSONObject();
            synth.put("id", "ws_" + item.publishedFileId);
            synth.put("name", item.title);
            synth.put("version", "1.0.0");
            try (FileOutputStream fos = new FileOutputStream(existingStsMf)) {
                fos.write(synth.toString(2).getBytes(StandardCharsets.UTF_8));
            }
        }

        zipDirectoryRecursive(itemStage, outZip);
    }

    private static final class ValidatedFilePlan {
        final String relativePath;
        final ManifestFileSpec spec;

        ValidatedFilePlan(String relativePath, ManifestFileSpec spec) {
            this.relativePath = relativePath;
            this.spec = spec;
        }
    }

    private static byte[] fetchWithOptionalCdnToken(
            WorkshopTransport transport,
            int appId,
            int depotId,
            String host,
            String baseUrl,
            Map<String, String> tokenCache
    ) throws Exception {
        String cachedTok = tokenCache.get(host);
        String firstUrl = appendAuthTokenQuery(baseUrl, cachedTok);
        try {
            return transport.downloadCdnBytes(firstUrl);
        } catch (IOException firstEx) {
            if (cachedTok != null) throw firstEx;
            String freshTok = transport.requestCdnAuthToken(appId, depotId, host);
            if (freshTok != null && !freshTok.isEmpty()) {
                tokenCache.put(host, freshTok);
                return transport.downloadCdnBytes(appendAuthTokenQuery(baseUrl, freshTok));
            }
            throw firstEx;
        }
    }

    private static String appendAuthTokenQuery(String baseUrl, String token) {
        if (token == null || token.isEmpty()) return baseUrl;
        if (token.startsWith("?")) return baseUrl + token;
        return baseUrl + (baseUrl.contains("?") ? "&" : "?") + token;
    }

    private static String decryptManifestFilename(String base64Raw, byte[] key32) throws Exception {
        byte[] decoded = Base64.decode(base64Raw.trim(), Base64.DEFAULT);
        byte[] plain = symmetricDecryptSteam(decoded, key32);
        int len = plain.length;
        while (len > 0 && plain[len - 1] == 0) {
            len--;
        }
        return new String(plain, 0, len, StandardCharsets.UTF_8);
    }

    private static void validateSafeRelativePath(String path) throws IOException {
        if (path.isEmpty() || path.startsWith("/") || path.contains(":") || path.indexOf('\0') >= 0) {
            throw new IOException("模组文件路径不安全：" + path);
        }
        for (String part : path.split("/")) {
            if (part.isEmpty() || ".".equals(part) || "..".equals(part)) {
                throw new IOException("模组文件路径越界：" + path);
            }
        }
    }

    private static void verifyWholeFileSha1IfPresent(File file, byte[] expectedSha1) throws Exception {
        if (expectedSha1 == null || expectedSha1.length != 20) return;
        boolean allZero = true;
        for (byte b : expectedSha1) {
            if (b != 0) {
                allZero = false;
                break;
            }
        }
        if (allZero) return;
        MessageDigest sha1 = MessageDigest.getInstance("SHA-1");
        try (FileInputStream fis = new FileInputStream(file)) {
            byte[] buf = new byte[16384];
            int n;
            while ((n = fis.read(buf)) != -1) {
                sha1.update(buf, 0, n);
            }
        }
        if (!Arrays.equals(sha1.digest(), expectedSha1)) {
            file.delete();
            throw new IOException("创意工坊文件 SHA-1 完整性校验失败：" + file.getName());
        }
    }

    private static void zipDirectoryRecursive(File rootDir, File outZip) throws Exception {
        try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(outZip))) {
            addDirToZip(rootDir, "", zos);
        }
    }

    private static void addDirToZip(File dir, String prefix, ZipOutputStream zos) throws Exception {
        File[] list = dir.listFiles();
        if (list == null) return;
        Arrays.sort(list, (a, b) -> a.getName().compareTo(b.getName()));
        byte[] buf = new byte[16384];
        for (File f : list) {
            String rel = prefix.isEmpty() ? f.getName() : (prefix + "/" + f.getName());
            if (f.isDirectory()) {
                addDirToZip(f, rel, zos);
            } else if (f.isFile()) {
                zos.putNextEntry(new ZipEntry(rel));
                try (FileInputStream fis = new FileInputStream(f)) {
                    int n;
                    while ((n = fis.read(buf)) != -1) {
                        zos.write(buf, 0, n);
                    }
                }
                zos.closeEntry();
            }
        }
    }

    // =========================================================================
    // Pure-Java SteamPipe DepotManifest ZIP + Protobuf Binary Parser
    // =========================================================================
    public static ParsedDepotManifest parseDepotManifestZip(byte[] zipBytes) throws Exception {
        byte[] rawStream = null;
        try (ZipInputStream zis = new ZipInputStream(new ByteArrayInputStream(zipBytes))) {
            ZipEntry entry;
            while ((entry = zis.getNextEntry()) != null) {
                if ("z".equals(entry.getName()) || rawStream == null) {
                    rawStream = readExactOrBounded(zis, 64 * 1024 * 1024);
                    if ("z".equals(entry.getName())) break;
                }
            }
        }
        if (rawStream == null || rawStream.length < 8) {
            throw new IOException("Steam 仓库清单格式无效");
        }

        ByteBuffer bb = ByteBuffer.wrap(rawStream).order(ByteOrder.LITTLE_ENDIAN);
        List<ManifestFileSpec> files = new ArrayList<>();
        boolean filenamesEncrypted = false;

        while (bb.remaining() >= 8) {
            int magic = bb.getInt();
            int len = bb.getInt();
            if (magic == 0x16349781) { // End-of-manifest marker
                break;
            }
            if (len < 0 || len > bb.remaining()) {
                throw new IOException("Steam 仓库清单区段长度损坏");
            }
            byte[] sec = new byte[len];
            bb.get(sec);
            if (magic == MANIFEST_PAYLOAD_MAGIC) {
                files.addAll(parseManifestPayloadProto(sec));
            } else if (magic == MANIFEST_METADATA_MAGIC) {
                filenamesEncrypted = parseManifestMetadataEncryptedFlag(sec);
            }
        }
        return new ParsedDepotManifest(filenamesEncrypted, files);
    }

    private static List<ManifestFileSpec> parseManifestPayloadProto(byte[] data) throws IOException {
        List<ManifestFileSpec> out = new ArrayList<>();
        ProtoReader r = new ProtoReader(data);
        while (!r.eof()) {
            int tag = r.readVarint32();
            int field = tag >>> 3;
            int wire = tag & 7;
            if (field == 1 && wire == 2) {
                out.add(parseFileMappingProto(r.readBytes()));
            } else {
                r.skip(wire);
            }
        }
        return out;
    }

    private static ManifestFileSpec parseFileMappingProto(byte[] data) throws IOException {
        String filename = "";
        long size = 0L;
        int flags = 0;
        byte[] shaContent = null;
        String linkTarget = "";
        List<ManifestChunkSpec> chunks = new ArrayList<>();

        ProtoReader r = new ProtoReader(data);
        while (!r.eof()) {
            int tag = r.readVarint32();
            int field = tag >>> 3;
            int wire = tag & 7;
            switch (field) {
                case 1:
                    filename = r.readString();
                    break;
                case 2:
                    size = r.readVarint64();
                    break;
                case 3:
                    flags = r.readVarint32();
                    break;
                case 5:
                    shaContent = r.readBytes();
                    break;
                case 6:
                    chunks.add(parseChunkDataProto(r.readBytes()));
                    break;
                case 7:
                    linkTarget = r.readString();
                    break;
                default:
                    r.skip(wire);
                    break;
            }
        }
        return new ManifestFileSpec(filename, size, flags, shaContent, linkTarget, chunks);
    }

    private static ManifestChunkSpec parseChunkDataProto(byte[] data) throws IOException {
        byte[] sha = null;
        int crc = 0;
        long offset = 0L;
        int cbOrig = 0;
        int cbComp = 0;
        ProtoReader r = new ProtoReader(data);
        while (!r.eof()) {
            int tag = r.readVarint32();
            int field = tag >>> 3;
            int wire = tag & 7;
            switch (field) {
                case 1:
                    sha = r.readBytes();
                    break;
                case 2:
                    crc = (wire == 5) ? r.readFixed32() : r.readVarint32();
                    break;
                case 3:
                    offset = r.readVarint64();
                    break;
                case 4:
                    cbOrig = r.readVarint32();
                    break;
                case 5:
                    cbComp = r.readVarint32();
                    break;
                default:
                    r.skip(wire);
                    break;
            }
        }
        return new ManifestChunkSpec(sha, crc, offset, cbOrig, cbComp);
    }

    private static boolean parseManifestMetadataEncryptedFlag(byte[] data) throws IOException {
        ProtoReader r = new ProtoReader(data);
        while (!r.eof()) {
            int tag = r.readVarint32();
            int field = tag >>> 3;
            int wire = tag & 7;
            if (field == 4 && wire == 0) {
                return r.readVarint32() != 0;
            }
            r.skip(wire);
        }
        return false;
    }

    // =========================================================================
    // Default Production Transport (api.steampowered.com + Official CM WebSocket)
    // =========================================================================
    private static final class DefaultCmAndWebTransport implements WorkshopTransport {
        private final String steamId64;
        private final String accountName;
        private final String accessToken;
        private final String refreshToken;
        private SSLSocket wsSocket;
        private InputStream wsIn;
        private OutputStream wsOut;
        private int clientSessionId;
        private long loggedOnSteamId;
        private long nextJobId = 1L;

        private DefaultCmAndWebTransport(String steamId64, String accountName, String accessToken, String refreshToken) {
            this.steamId64 = steamId64;
            this.accountName = accountName != null ? accountName : "";
            this.accessToken = accessToken != null ? accessToken : "";
            this.refreshToken = refreshToken != null ? refreshToken : "";
        }

        static WorkshopTransport open(
                Context ctx,
                String steamId64,
                String accountName,
                String accessToken,
                String refreshToken
        ) {
            return new DefaultCmAndWebTransport(steamId64, accountName, accessToken, refreshToken);
        }

        @Override
        public List<ResolvedItemMeta> fetchPublishedDetails(int appId, List<String> ids) throws Exception {
            if (ids == null || ids.isEmpty()) return Collections.emptyList();
            // 1. Prefer authenticated IPublishedFileService/GetDetails/v1/ (returns file_url, hcontent_file, children!)
            if (!accessToken.isEmpty()) {
                HttpURLConnection conn = null;
                try {
                    StringBuilder sb = new StringBuilder("https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?access_token=")
                            .append(URLEncoder.encode(accessToken, "UTF-8"))
                            .append("&appid=").append(appId)
                            .append("&includechildren=true&language=6");
                    for (int i = 0; i < ids.size(); i++) {
                        sb.append("&publishedfileids%5B").append(i).append("%5D=").append(URLEncoder.encode(ids.get(i), "UTF-8"));
                    }
                    conn = (HttpURLConnection) new URL(sb.toString()).openConnection();
                    conn.setConnectTimeout(8000);
                    conn.setReadTimeout(10000);
                    conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.2");
                    if (conn.getResponseCode() == 200) {
                        List<ResolvedItemMeta> parsed = parseWebApiDetailsResponse(readUtf8(conn.getInputStream()), appId);
                        if (!parsed.isEmpty()) return parsed;
                    }
                } catch (Exception ignored) {
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }

            // 2. Fallback to official ISteamRemoteStorage/GetPublishedFileDetails/v1/
            HttpURLConnection fb = null;
            try {
                fb = (HttpURLConnection) new URL("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/").openConnection();
                fb.setRequestMethod("POST");
                fb.setConnectTimeout(8000);
                fb.setReadTimeout(10000);
                fb.setDoOutput(true);
                fb.setRequestProperty("Content-Type", "application/x-www-form-urlencoded; charset=UTF-8");
                StringBuilder body = new StringBuilder("itemcount=").append(ids.size());
                for (int i = 0; i < ids.size(); i++) {
                    body.append("&publishedfileids%5B").append(i).append("%5D=").append(URLEncoder.encode(ids.get(i), "UTF-8"));
                }
                fb.getOutputStream().write(body.toString().getBytes(StandardCharsets.UTF_8));
                if (fb.getResponseCode() == 200) {
                    return parseWebApiDetailsResponse(readUtf8(fb.getInputStream()), appId);
                }
            } finally {
                if (fb != null) fb.disconnect();
            }
            return Collections.emptyList();
        }

        private static List<ResolvedItemMeta> parseWebApiDetailsResponse(String jsonText, int fallbackAppId) throws Exception {
            JSONObject root = new JSONObject(jsonText);
            JSONObject resp = root.optJSONObject("response");
            JSONArray arr = resp != null ? resp.optJSONArray("publishedfiledetails") : null;
            if (arr == null) return Collections.emptyList();
            List<ResolvedItemMeta> out = new ArrayList<>();
            for (int i = 0; i < arr.length(); i++) {
                JSONObject d = arr.optJSONObject(i);
                if (d == null || d.optInt("result", 1) != 1) continue;
                String id = d.optString("publishedfileid", "").trim();
                if (id.isEmpty()) continue;
                int consumerApp = d.optInt("consumer_appid", fallbackAppId);
                String title = d.optString("title", "创意工坊 #" + id);
                String fileUrl = d.optString("file_url", "");
                long hcontent = parseUnsignedLongSafe(d.optString("hcontent_file", "0"));
                List<String> children = new ArrayList<>();
                JSONArray ch = d.optJSONArray("children");
                if (ch != null) {
                    for (int c = 0; c < ch.length(); c++) {
                        JSONObject co = ch.optJSONObject(c);
                        if (co == null) continue;
                        String cid = co.optString("publishedfileid", "").trim();
                        if (!cid.isEmpty()) children.add(cid);
                    }
                }
                out.add(new ResolvedItemMeta(id, consumerApp, title, fileUrl, hcontent, children));
            }
            return out;
        }

        private void ensureCmSessionLoggedOn() throws Exception {
            if (wsSocket != null && !wsSocket.isClosed() && loggedOnSteamId != 0L) {
                return;
            }
            if (refreshToken.isEmpty()) {
                throw new IOException("当前会话缺少刷新令牌，请退出并重新登录 Steam 后再直接下载工坊模组");
            }
            List<String> endpoints = discoverCmEndpoints();
            Exception lastErr = null;
            for (String ep : endpoints) {
                int colon = ep.lastIndexOf(':');
                if (colon <= 0) continue;
                String host = ep.substring(0, colon);
                int port;
                try {
                    port = Integer.parseInt(ep.substring(colon + 1));
                } catch (NumberFormatException e) {
                    continue;
                }
                try {
                    openWebSocketAndLogon(host, port);
                    return;
                } catch (WorkshopOwnershipException ownEx) {
                    throw ownEx;
                } catch (Exception e) {
                    lastErr = e;
                    closeQuietly();
                }
            }
            throw new IOException("连不上 Steam 内容网关，请检查网络后重试", lastErr);
        }

        private List<String> discoverCmEndpoints() {
            List<String> out = new ArrayList<>();
            HttpURLConnection conn = null;
            try {
                conn = (HttpURLConnection) new URL("https://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/?cmtype=websockets&maxcount=8").openConnection();
                conn.setConnectTimeout(5000);
                conn.setReadTimeout(6000);
                if (conn.getResponseCode() == 200) {
                    JSONObject root = new JSONObject(readUtf8(conn.getInputStream()));
                    JSONObject resp = root.optJSONObject("response");
                    JSONArray list = resp != null ? resp.optJSONArray("serverlist") : null;
                    if (list != null) {
                        for (int i = 0; i < list.length(); i++) {
                            JSONObject item = list.optJSONObject(i);
                            if (item == null) continue;
                            String ep = item.optString("endpoint", "").trim();
                            if (!ep.isEmpty() && ep.contains(".steamserver.net:")) {
                                out.add(ep);
                            }
                        }
                    }
                }
            } catch (Exception ignored) {
            } finally {
                if (conn != null) conn.disconnect();
            }
            out.add("cmp1-hkg1.steamserver.net:27019");
            out.add("cmp1-tyo1.steamserver.net:27019");
            out.add("cmp1-sgp1.steamserver.net:27019");
            return out;
        }

        private void openWebSocketAndLogon(String host, int port) throws Exception {
            SSLSocket sock = (SSLSocket) SSLSocketFactory.getDefault().createSocket();
            sock.connect(new InetSocketAddress(host, port), 5000);
            sock.setSoTimeout(12000);
            sock.startHandshake();

            byte[] keyNonce = new byte[16];
            new SecureRandom().nextBytes(keyNonce);
            String secKey = Base64.encodeToString(keyNonce, Base64.NO_WRAP);
            String req = "GET /cmsocket/ HTTP/1.1\r\n"
                    + "Host: " + host + ":" + port + "\r\n"
                    + "Upgrade: websocket\r\n"
                    + "Connection: Upgrade\r\n"
                    + "Sec-WebSocket-Key: " + secKey + "\r\n"
                    + "Sec-WebSocket-Version: 13\r\n\r\n";

            OutputStream out = sock.getOutputStream();
            InputStream in = sock.getInputStream();
            out.write(req.getBytes(StandardCharsets.US_ASCII));
            out.flush();

            String statusLine = readHttpLine(in);
            if (statusLine == null || !statusLine.contains("101")) {
                sock.close();
                throw new IOException("Steam CM WebSocket 握手被拒绝");
            }
            while (true) {
                String hdr = readHttpLine(in);
                if (hdr == null || hdr.isEmpty()) break;
            }

            this.wsSocket = sock;
            this.wsIn = in;
            this.wsOut = out;

            // 1. ClientHello
            ProtoWriter helloBody = new ProtoWriter().writeVarintField(1, CLIENT_LOGON_PROTOCOL);
            sendCmPacket(EMSG_CLIENT_HELLO, new byte[0], helloBody.toByteArray());

            // 2. ClientLogon with refreshToken
            long sidLong = Long.parseUnsignedLong(steamId64);
            ProtoWriter logonHdr = new ProtoWriter()
                    .writeFixed64Field(1, sidLong)
                    .writeVarintField(2, 0);
            ProtoWriter logonBody = new ProtoWriter()
                    .writeVarintField(1, CLIENT_LOGON_PROTOCOL)
                    .writeVarintField(3, 0)
                    .writeVarintField(5, 1771)
                    .writeStringField(6, "schinese")
                    .writeVarintField(7, 16)
                    .writeVarintField(8, 1)
                    .writeStringField(96, "SteaMux-Android")
                    .writeVarintField(102, 1)
                    .writeStringField(108, refreshToken);
            if (!accountName.isEmpty()) {
                logonBody.writeStringField(50, accountName);
            }
            sendCmPacket(EMSG_CLIENT_LOGON, logonHdr.toByteArray(), logonBody.toByteArray());

            CmPacket resp = awaitCmPacket(EMSG_CLIENT_LOGON_RESPONSE, -1L);
            int eresult = readFirstVarintField(resp.body, 1, 2);
            if (eresult != 1) {
                throw new IOException("Steam 会话登录未通过 (状态码 " + eresult + ")，请重新登录 Steam");
            }
            this.clientSessionId = resp.clientSessionId;
            this.loggedOnSteamId = resp.steamId != 0L ? resp.steamId : sidLong;
        }

        @Override
        public byte[] requestDepotDecryptionKey(int appId, int depotId, String gameTitleZh) throws Exception {
            ensureCmSessionLoggedOn();
            long jobId = nextJobId++;
            byte[] hdr = new ProtoWriter()
                    .writeFixed64Field(1, loggedOnSteamId)
                    .writeVarintField(2, clientSessionId)
                    .writeFixed64Field(10, jobId)
                    .toByteArray();
            byte[] body = new ProtoWriter()
                    .writeVarintField(1, depotId)
                    .writeVarintField(2, appId)
                    .toByteArray();
            sendCmPacket(EMSG_CLIENT_GET_DEPOT_DECRYPTION_KEY, hdr, body);

            CmPacket resp = awaitCmPacket(EMSG_CLIENT_GET_DEPOT_DECRYPTION_KEY_RESPONSE, jobId);
            int eresult = 2;
            byte[] key = null;
            ProtoReader r = new ProtoReader(resp.body);
            while (!r.eof()) {
                int tag = r.readVarint32();
                int f = tag >>> 3;
                int w = tag & 7;
                if (f == 1 && w == 0) eresult = r.readVarint32();
                else if (f == 3 && w == 2) key = r.readBytes();
                else r.skip(w);
            }
            if (eresult == 15 || eresult == 9 || eresult == 24) {
                throw new WorkshopOwnershipException("当前 Steam 账号未拥有《" + gameTitleZh + "》，无法下载该创意工坊模组");
            }
            if (eresult != 1 || key == null || key.length != 32) {
                throw new IOException("Steam 未返回创意工坊解密密钥 (状态码 " + eresult + ")");
            }
            return key;
        }

        @Override
        public List<CdnServerCandidate> fetchSteamPipeServers(Integer cellId) throws Exception {
            // Official HTTPS WebAPI directory endpoint works directly even before/without CM roundtrips!
            HttpURLConnection conn = null;
            try {
                String url = "https://api.steampowered.com/IContentServerDirectoryService/GetServersForSteamPipe/v1/?max_servers=20"
                        + (cellId != null ? ("&cell_id=" + cellId) : "&cell_id=0");
                conn = (HttpURLConnection) new URL(url).openConnection();
                conn.setConnectTimeout(6000);
                conn.setReadTimeout(8000);
                if (conn.getResponseCode() == 200) {
                    JSONObject root = new JSONObject(readUtf8(conn.getInputStream()));
                    JSONObject resp = root.optJSONObject("response");
                    JSONArray servers = resp != null ? resp.optJSONArray("servers") : null;
                    if (servers != null) {
                        List<CdnServerCandidate> list = new ArrayList<>();
                        for (int i = 0; i < servers.length(); i++) {
                            JSONObject s = servers.optJSONObject(i);
                            if (s == null) continue;
                            String host = s.optString("vhost", s.optString("host", "")).trim();
                            String httpsSup = s.optString("https_support", "");
                            boolean https = "mandatory".equalsIgnoreCase(httpsSup) || "optional".equalsIgnoreCase(httpsSup);
                            boolean proxy = s.optBoolean("use_as_proxy", false);
                            boolean cnOnly = s.optBoolean("steam_china_only", false);
                            float wload = (float) s.optDouble("weighted_load", s.optDouble("load", 50.0));
                            List<Integer> allowed = new ArrayList<>();
                            JSONArray appArr = s.optJSONArray("allowed_app_ids");
                            if (appArr != null) {
                                for (int a = 0; a < appArr.length(); a++) allowed.add(appArr.optInt(a));
                            }
                            list.add(new CdnServerCandidate(host, https, https ? 443 : 80, proxy, cnOnly, wload, allowed));
                        }
                        return list;
                    }
                }
            } finally {
                if (conn != null) conn.disconnect();
            }
            return Collections.emptyList();
        }

        @Override
        public long requestManifestCode(int appId, int depotId, long manifestId, String branch) throws Exception {
            ensureCmSessionLoggedOn();
            byte[] req = new ProtoWriter()
                    .writeVarintField(1, appId)
                    .writeVarintField(2, depotId)
                    .writeVarint64Field(3, manifestId)
                    .writeStringField(4, branch != null ? branch : "public")
                    .toByteArray();
            byte[] resp = callServiceMethod("ContentServerDirectory.GetManifestRequestCode#1", req);
            ProtoReader r = new ProtoReader(resp);
            while (!r.eof()) {
                int tag = r.readVarint32();
                if ((tag >>> 3) == 1 && (tag & 7) == 0) {
                    return r.readVarint64();
                }
                r.skip(tag & 7);
            }
            return 0L;
        }

        @Override
        public String requestCdnAuthToken(int appId, int depotId, String hostName) throws Exception {
            ensureCmSessionLoggedOn();
            byte[] req = new ProtoWriter()
                    .writeVarintField(1, depotId)
                    .writeStringField(2, hostName)
                    .writeVarintField(3, appId)
                    .toByteArray();
            byte[] resp = callServiceMethod("ContentServerDirectory.GetCDNAuthToken#1", req);
            ProtoReader r = new ProtoReader(resp);
            while (!r.eof()) {
                int tag = r.readVarint32();
                if ((tag >>> 3) == 1 && (tag & 7) == 2) {
                    return r.readString();
                }
                r.skip(tag & 7);
            }
            return "";
        }

        private byte[] callServiceMethod(String methodName, byte[] requestBody) throws Exception {
            long jobId = nextJobId++;
            byte[] hdr = new ProtoWriter()
                    .writeFixed64Field(1, loggedOnSteamId)
                    .writeVarintField(2, clientSessionId)
                    .writeFixed64Field(10, jobId)
                    .writeStringField(12, methodName)
                    .toByteArray();
            sendCmPacket(EMSG_SERVICE_METHOD_CALL_FROM_CLIENT, hdr, requestBody);
            CmPacket pkt = awaitCmPacket(EMSG_SERVICE_METHOD_RESPONSE, jobId);
            return pkt.body;
        }

        @Override
        public byte[] downloadDirectUgcUrl(String fileUrl) throws Exception {
            if (!isAllowedDirectUgcUrl(fileUrl)) {
                throw new IOException("非官方 UGC 节点已拦截");
            }
            return httpGetStrict(fileUrl, (int) Math.min(256 * 1024 * 1024L, MAX_BYTES_PER_ITEM));
        }

        @Override
        public byte[] downloadCdnBytes(String httpsUrl) throws Exception {
            URL u = new URL(httpsUrl);
            String h = u.getHost() != null ? u.getHost().toLowerCase(Locale.US) : "";
            if (!"https".equalsIgnoreCase(u.getProtocol()) || (!h.equals("steamcontent.com") && !h.endsWith(".steamcontent.com"))) {
                throw new IOException("非官方内容节点已拦截");
            }
            return httpGetStrict(httpsUrl, 32 * 1024 * 1024);
        }

        private static byte[] httpGetStrict(String urlStr, int maxBytes) throws Exception {
            HttpURLConnection conn = null;
            try {
                conn = (HttpURLConnection) new URL(urlStr).openConnection();
                conn.setInstanceFollowRedirects(false);
                conn.setConnectTimeout(8000);
                conn.setReadTimeout(20000);
                conn.setRequestProperty("User-Agent", "Valve/Steam HTTP Client 1.0");
                int code = conn.getResponseCode();
                if (code != 200) {
                    throw new IOException("Steam 内容节点返回 HTTP " + code);
                }
                return readExactOrBounded(conn.getInputStream(), maxBytes);
            } finally {
                if (conn != null) conn.disconnect();
            }
        }

        private void sendCmPacket(int emsg, byte[] protoHdr, byte[] body) throws IOException {
            ByteBuffer pkt = ByteBuffer.allocate(8 + protoHdr.length + body.length).order(ByteOrder.LITTLE_ENDIAN);
            pkt.putInt(emsg | PROTO_MASK);
            pkt.putInt(protoHdr.length);
            pkt.put(protoHdr);
            pkt.put(body);
            writeWebSocketBinaryFrame(wsOut, pkt.array());
        }

        private final List<CmPacket> packetQueue = new ArrayList<>();

        private CmPacket awaitCmPacket(int expectedEmsg, long expectedJobId) throws Exception {
            while (true) {
                for (int i = 0; i < packetQueue.size(); i++) {
                    CmPacket p = packetQueue.get(i);
                    if (p.emsg == EMSG_CLIENT_LOGGED_OFF) {
                        packetQueue.remove(i);
                        throw new IOException("Steam 会话已断开连接");
                    }
                    if (p.emsg == expectedEmsg && (expectedJobId < 0L || p.jobIdTarget == expectedJobId)) {
                        return packetQueue.remove(i);
                    }
                }
                byte[] frame = readWebSocketBinaryFrame(wsIn);
                decodeIncomingCmRaw(frame, packetQueue);
            }
        }

        private static void decodeIncomingCmRaw(byte[] raw, List<CmPacket> out) throws Exception {
            if (raw == null || raw.length < 8) return;
            ByteBuffer bb = ByteBuffer.wrap(raw).order(ByteOrder.LITTLE_ENDIAN);
            int rawId = bb.getInt();
            int emsg = rawId & 0x7FFFFFFF;
            if ((rawId & PROTO_MASK) == 0) return;
            int hdrLen = bb.getInt();
            if (hdrLen < 0 || hdrLen > bb.remaining()) return;
            byte[] hdrBytes = new byte[hdrLen];
            bb.get(hdrBytes);
            byte[] body = new byte[bb.remaining()];
            bb.get(body);

            if (emsg == EMSG_MULTI) {
                int unzippedSize = 0;
                byte[] multiPayload = null;
                ProtoReader r = new ProtoReader(body);
                while (!r.eof()) {
                    int tag = r.readVarint32();
                    int f = tag >>> 3;
                    int w = tag & 7;
                    if (f == 1 && w == 0) unzippedSize = r.readVarint32();
                    else if (f == 2 && w == 2) multiPayload = r.readBytes();
                    else r.skip(w);
                }
                if (multiPayload != null) {
                    InputStream subIn = unzippedSize > 0
                            ? new GZIPInputStream(new ByteArrayInputStream(multiPayload))
                            : new ByteArrayInputStream(multiPayload);
                    byte[] lenBuf = new byte[4];
                    while (readFullyOrEof(subIn, lenBuf)) {
                        int subLen = ByteBuffer.wrap(lenBuf).order(ByteOrder.LITTLE_ENDIAN).getInt();
                        if (subLen <= 0 || subLen > 16 * 1024 * 1024) break;
                        byte[] subPkt = readExactBytes(subIn, subLen);
                        decodeIncomingCmRaw(subPkt, out);
                    }
                }
                return;
            }

            long sid = 0L;
            int sessId = 0;
            long jobTarget = -1L;
            ProtoReader hr = new ProtoReader(hdrBytes);
            while (!hr.eof()) {
                int tag = hr.readVarint32();
                int f = tag >>> 3;
                int w = tag & 7;
                if (f == 1 && w == 1) sid = hr.readFixed64();
                else if (f == 2 && w == 0) sessId = hr.readVarint32();
                else if (f == 11 && w == 1) jobTarget = hr.readFixed64();
                else hr.skip(w);
            }
            out.add(new CmPacket(emsg, sid, sessId, jobTarget, body));
        }

        private void closeQuietly() {
            try {
                if (wsSocket != null) wsSocket.close();
            } catch (Exception ignored) {
            }
            wsSocket = null;
            wsIn = null;
            wsOut = null;
            loggedOnSteamId = 0L;
        }

        @Override
        public void close() {
            closeQuietly();
        }
    }

    private static final class CmPacket {
        final int emsg;
        final long steamId;
        final int clientSessionId;
        final long jobIdTarget;
        final byte[] body;

        CmPacket(int emsg, long steamId, int clientSessionId, long jobIdTarget, byte[] body) {
            this.emsg = emsg;
            this.steamId = steamId;
            this.clientSessionId = clientSessionId;
            this.jobIdTarget = jobIdTarget;
            this.body = body;
        }
    }

    // =========================================================================
    // Minimal RFC-6455 Client Binary WebSocket Framing & Protobuf Wire Helpers
    // =========================================================================
    private static void writeWebSocketBinaryFrame(OutputStream out, byte[] payload) throws IOException {
        byte[] mask = new byte[4];
        new SecureRandom().nextBytes(mask);
        ByteArrayOutputStream frame = new ByteArrayOutputStream(14 + payload.length);
        frame.write(0x82); // FIN + Binary opcode
        if (payload.length <= 125) {
            frame.write(0x80 | payload.length);
        } else if (payload.length <= 65535) {
            frame.write(0x80 | 126);
            frame.write((payload.length >>> 8) & 0xFF);
            frame.write(payload.length & 0xFF);
        } else {
            frame.write(0x80 | 127);
            long l = payload.length;
            for (int shift = 56; shift >= 0; shift -= 8) {
                frame.write((int) ((l >>> shift) & 0xFF));
            }
        }
        frame.write(mask);
        byte[] masked = new byte[payload.length];
        for (int i = 0; i < payload.length; i++) {
            masked[i] = (byte) (payload[i] ^ mask[i & 3]);
        }
        frame.write(masked);
        out.write(frame.toByteArray());
        out.flush();
    }

    private static byte[] readWebSocketBinaryFrame(InputStream in) throws IOException {
        ByteArrayOutputStream messageBuf = new ByteArrayOutputStream();
        while (true) {
            int b0 = in.read();
            int b1 = in.read();
            if (b0 < 0 || b1 < 0) throw new EOFException("Steam WebSocket 连接已关闭");
            boolean fin = (b0 & 0x80) != 0;
            int opcode = b0 & 0x0F;
            boolean masked = (b1 & 0x80) != 0;
            long len = b1 & 0x7F;
            if (len == 126) {
                byte[] ext = readExactBytes(in, 2);
                len = ((ext[0] & 0xFF) << 8) | (ext[1] & 0xFF);
            } else if (len == 127) {
                byte[] ext = readExactBytes(in, 8);
                len = ByteBuffer.wrap(ext).order(ByteOrder.BIG_ENDIAN).getLong();
            }
            if (len < 0 || len > 32 * 1024 * 1024L) {
                throw new IOException("Steam WebSocket 帧大小异常");
            }
            byte[] maskKey = masked ? readExactBytes(in, 4) : null;
            byte[] payload = readExactBytes(in, (int) len);
            if (maskKey != null) {
                for (int i = 0; i < payload.length; i++) payload[i] ^= maskKey[i & 3];
            }
            if (opcode == 8) { // Close
                throw new EOFException("Steam 网关主动结束会话");
            }
            if (opcode == 9) { // Ping -> ignore or continue reading
                continue;
            }
            if (opcode == 2 || opcode == 0) {
                messageBuf.write(payload);
                if (fin) return messageBuf.toByteArray();
            }
        }
    }

    private static String readHttpLine(InputStream in) throws IOException {
        ByteArrayOutputStream bos = new ByteArrayOutputStream(128);
        while (true) {
            int b = in.read();
            if (b < 0) return bos.size() == 0 ? null : bos.toString("US-ASCII");
            if (b == '\n') {
                byte[] arr = bos.toByteArray();
                int len = arr.length;
                if (len > 0 && arr[len - 1] == '\r') len--;
                return new String(arr, 0, len, StandardCharsets.US_ASCII);
            }
            bos.write(b);
        }
    }

    private static boolean readFullyOrEof(InputStream in, byte[] buf) throws IOException {
        int off = 0;
        while (off < buf.length) {
            int n = in.read(buf, off, buf.length - off);
            if (n < 0) {
                if (off == 0) return false;
                throw new EOFException("流意外结束");
            }
            off += n;
        }
        return true;
    }

    private static byte[] readExactBytes(InputStream in, int len) throws IOException {
        byte[] out = new byte[len];
        int off = 0;
        while (off < len) {
            int n = in.read(out, off, len - off);
            if (n < 0) throw new EOFException("读取数据未完成");
            off += n;
        }
        return out;
    }

    private static byte[] readExactOrBounded(InputStream in, int maxBytes) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[16384];
        int total = 0;
        int n;
        while ((n = in.read(buf)) != -1) {
            total += n;
            if (total > maxBytes) {
                throw new IOException("数据超过安全大小上限");
            }
            out.write(buf, 0, n);
        }
        return out.toByteArray();
    }

    private static String readUtf8(InputStream in) throws IOException {
        return new String(readExactOrBounded(in, 4 * 1024 * 1024), StandardCharsets.UTF_8);
    }

    private static long parseUnsignedLongSafe(String raw) {
        if (raw == null) return 0L;
        String s = raw.trim();
        if (s.isEmpty() || "0".equals(s)) return 0L;
        try {
            return Long.parseUnsignedLong(s);
        } catch (NumberFormatException e) {
            return 0L;
        }
    }

    private static String bytesToHexLower(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) {
            sb.append(String.format(Locale.US, "%02x", b & 0xFF));
        }
        return sb.toString();
    }

    private static int readFirstVarintField(byte[] body, int targetField, int defaultValue) throws IOException {
        ProtoReader r = new ProtoReader(body);
        while (!r.eof()) {
            int tag = r.readVarint32();
            int f = tag >>> 3;
            int w = tag & 7;
            if (f == targetField && w == 0) return r.readVarint32();
            r.skip(w);
        }
        return defaultValue;
    }

    public static final class ProtoWriter {
        private final ByteArrayOutputStream out = new ByteArrayOutputStream();

        public ProtoWriter writeVarintField(int field, int value) {
            writeVarint64((field << 3) | 0);
            writeVarint64(value & 0xFFFFFFFFL);
            return this;
        }

        public ProtoWriter writeVarint64Field(int field, long value) {
            writeVarint64((field << 3) | 0);
            writeVarint64(value);
            return this;
        }

        public ProtoWriter writeFixed32Field(int field, int value) {
            writeVarint64((field << 3) | 5);
            out.write(value & 0xFF);
            out.write((value >>> 8) & 0xFF);
            out.write((value >>> 16) & 0xFF);
            out.write((value >>> 24) & 0xFF);
            return this;
        }

        public ProtoWriter writeFixed64Field(int field, long value) {
            writeVarint64((field << 3) | 1);
            for (int s = 0; s < 64; s += 8) {
                out.write((int) ((value >>> s) & 0xFF));
            }
            return this;
        }

        public ProtoWriter writeBytesField(int field, byte[] bytes) {
            if (bytes == null) return this;
            writeVarint64((field << 3) | 2);
            writeVarint64(bytes.length);
            out.write(bytes, 0, bytes.length);
            return this;
        }

        public ProtoWriter writeStringField(int field, String str) {
            if (str == null) return this;
            return writeBytesField(field, str.getBytes(StandardCharsets.UTF_8));
        }

        private void writeVarint64(long v) {
            long u = v;
            while ((u & ~0x7FL) != 0L) {
                out.write((int) ((u & 0x7FL) | 0x80L));
                u >>>= 7;
            }
            out.write((int) u);
        }

        public byte[] toByteArray() {
            return out.toByteArray();
        }
    }

    private static final class ProtoReader {
        private final byte[] buf;
        private int pos = 0;

        ProtoReader(byte[] buf) {
            this.buf = buf != null ? buf : new byte[0];
        }

        boolean eof() {
            return pos >= buf.length;
        }

        int readVarint32() throws IOException {
            return (int) readVarint64();
        }

        long readVarint64() throws IOException {
            long result = 0L;
            int shift = 0;
            while (shift < 64) {
                if (pos >= buf.length) throw new EOFException("Protobuf varint 截断");
                byte b = buf[pos++];
                result |= (long) (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new IOException("Protobuf varint 溢出");
        }

        int readFixed32() throws IOException {
            if (pos + 4 > buf.length) throw new EOFException("Protobuf fixed32 截断");
            int v = ByteBuffer.wrap(buf, pos, 4).order(ByteOrder.LITTLE_ENDIAN).getInt();
            pos += 4;
            return v;
        }

        long readFixed64() throws IOException {
            if (pos + 8 > buf.length) throw new EOFException("Protobuf fixed64 截断");
            long v = ByteBuffer.wrap(buf, pos, 8).order(ByteOrder.LITTLE_ENDIAN).getLong();
            pos += 8;
            return v;
        }

        byte[] readBytes() throws IOException {
            int len = readVarint32();
            if (len < 0 || pos + len > buf.length) throw new EOFException("Protobuf bytes 截断");
            byte[] out = Arrays.copyOfRange(buf, pos, pos + len);
            pos += len;
            return out;
        }

        String readString() throws IOException {
            return new String(readBytes(), StandardCharsets.UTF_8);
        }

        void skip(int wireType) throws IOException {
            switch (wireType) {
                case 0:
                    readVarint64();
                    break;
                case 1:
                    readFixed64();
                    break;
                case 2: {
                    int len = readVarint32();
                    if (len < 0 || pos + len > buf.length) throw new EOFException();
                    pos += len;
                    break;
                }
                case 5:
                    readFixed32();
                    break;
                default:
                    throw new IOException("不支持的 Protobuf wireType: " + wireType);
            }
        }
    }
}
