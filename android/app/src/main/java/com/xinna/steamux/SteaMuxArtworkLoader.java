package com.xinna.steamux;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.os.Handler;
import android.os.Looper;
import android.util.LruCache;
import android.widget.ImageView;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.lang.ref.WeakReference;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Asynchronous Steam CDN official poster (600x900) and hero banner loader with RAM + disk cache.
 * Supports coalesced multi-ImageView listeners so rapid page switches on weak networks never drop updates,
 * plus optional top-edge trim for squircle icons (e.g. removing top logo pixels on Stardew Valley).
 */
public final class SteaMuxArtworkLoader {

    private static final ExecutorService POOL = Executors.newFixedThreadPool(3);
    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final int MEM_CACHE_KB = Math.max(
            6 * 1024,
            Math.min(14 * 1024, (int) (Runtime.getRuntime().maxMemory() / 1024L / 12L)));
    private static final LruCache<String, Bitmap> MEM_CACHE = new LruCache<String, Bitmap>(MEM_CACHE_KB) {
        @Override
        protected int sizeOf(String key, Bitmap value) {
            return Math.max(1, value.getByteCount() / 1024);
        }
    };
    private static final Object LOCK = new Object();
    private static final Map<String, List<WeakReference<ImageView>>> INFLIGHT = new HashMap<>();

    private SteaMuxArtworkLoader() {}

    public static void warmBundledArtwork(Context context) {
        final Context appCtx = context.getApplicationContext();
        final int[] appIds = new int[]{
                SteaMuxCatalogAndStore.APP_STS2,
                SteaMuxCatalogAndStore.APP_STARDEW,
                SteaMuxCatalogAndStore.APP_BROTATO,
                SteaMuxCatalogAndStore.APP_CARD_SURVIVAL,
                SteaMuxCatalogAndStore.APP_DST
        };
        for (int aid : appIds) {
            loadBundledIntoCacheSync(appCtx, aid, false);
            loadBundledIntoCacheSync(appCtx, aid, true);
        }
    }

    private static Bitmap loadBundledIntoCacheSync(Context context, int appId, boolean hero) {
        final String rawKey = appId + (hero ? "_hero" : "_poster");
        Bitmap existing = MEM_CACHE.get(rawKey);
        if (existing != null && !existing.isRecycled()) {
            return existing;
        }
        try (InputStream is = context.getAssets().open("store-art/" + rawKey + ".jpg")) {
            ByteArrayOutputStream bos = new ByteArrayOutputStream(65536);
            byte[] buf = new byte[16384];
            int n;
            while ((n = is.read(buf)) > 0) {
                bos.write(buf, 0, n);
            }
            byte[] bytes = bos.toByteArray();
            if (bytes.length > 512) {
                Bitmap decoded = decodeBoundedBytes(bytes, hero ? 1024 : 720);
                if (decoded != null) {
                    MEM_CACHE.put(rawKey, decoded);
                    if (!hero && appId == SteaMuxCatalogAndStore.APP_BROTATO && decoded.getHeight() > 32 && decoded.getWidth() > 32) {
                        int bw = decoded.getWidth();
                        int bh = decoded.getHeight();
                        int targetH = Math.max(32, Math.min(bh, Math.round(bw * 1.03f)));
                        MEM_CACHE.put(rawKey + "_topanchor", Bitmap.createBitmap(decoded, 0, 0, bw, targetH));
                    }
                    return decoded;
                }
            }
        } catch (Exception ignored) {
        }
        return null;
    }

    public static void bind(Context context, int appId, boolean hero, ImageView target) {
        bind(context, appId, hero, 0f, false, target);
    }

    public static void bindPosterCard(Context context, int appId, ImageView target) {
        bind(context, appId, false, 0f, appId == SteaMuxCatalogAndStore.APP_BROTATO, target);
    }

    public static void bind(Context context, int appId, boolean hero, float cropTopFraction, ImageView target) {
        bind(context, appId, hero, cropTopFraction, false, target);
    }

    private static void bind(Context context, int appId, boolean hero, float cropTopFraction, boolean topAnchorPoster, ImageView target) {
        final int cropKeyPct = Math.max(0, Math.min(30, Math.round(cropTopFraction * 100f)));
        final String rawKey = appId + (hero ? "_hero" : "_poster");
        final String memKey = cropKeyPct > 0
                ? (rawKey + "_crop" + cropKeyPct)
                : (topAnchorPoster ? (rawKey + "_topanchor") : rawKey);
        target.setTag(memKey);

        Bitmap cached = MEM_CACHE.get(memKey);
        if (cached != null && !cached.isRecycled()) {
            target.setImageBitmap(cached);
            return;
        }

        // Zero-latency synchronous path for pre-bundled store posters & heroes
        if (cropKeyPct == 0 && !topAnchorPoster) {
            Bitmap bundledNow = loadBundledIntoCacheSync(context, appId, hero);
            if (bundledNow != null && !bundledNow.isRecycled()) {
                target.setImageBitmap(bundledNow);
                return;
            }
        } else if (topAnchorPoster) {
            loadBundledIntoCacheSync(context, appId, hero);
            Bitmap anchoredNow = MEM_CACHE.get(memKey);
            if (anchoredNow != null && !anchoredNow.isRecycled()) {
                target.setImageBitmap(anchoredNow);
                return;
            }
        }

        synchronized (LOCK) {
            List<WeakReference<ImageView>> waiters = INFLIGHT.get(memKey);
            if (waiters != null) {
                waiters.add(new WeakReference<>(target));
                return;
            }
            waiters = new ArrayList<>();
            waiters.add(new WeakReference<>(target));
            INFLIGHT.put(memKey, waiters);
        }

        final File cacheDir = new File(context.getApplicationContext().getCacheDir(), "steamux_art");
        if (!cacheDir.exists()) {
            cacheDir.mkdirs();
        }
        final File diskFile = new File(cacheDir, rawKey + ".jpg");

        POOL.execute(() -> {
            Bitmap result = null;
            try {
                final int targetMaxDim = hero ? 1024 : 720;
                Bitmap baseBmp = MEM_CACHE.get(rawKey);
                if (baseBmp == null || baseBmp.isRecycled()) {
                    if (diskFile.isFile() && diskFile.length() > 512) {
                        baseBmp = decodeBoundedFile(diskFile.getAbsolutePath(), targetMaxDim);
                    }
                }
                if (baseBmp == null) {
                    String[] urls = hero
                            ? new String[]{
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_hero.jpg",
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/header.jpg"
                    }
                            : new String[]{
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_600x900.jpg",
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_600x900_2x.jpg"
                    };

                    byte[] downloaded = null;
                    for (String u : urls) {
                        downloaded = fetchBytes(u);
                        if (downloaded != null && downloaded.length > 512) {
                            break;
                        }
                    }
                    if (downloaded != null && downloaded.length > 512) {
                        File tmp = new File(cacheDir, rawKey + "." + Thread.currentThread().getId() + ".tmp");
                        try (FileOutputStream fos = new FileOutputStream(tmp)) {
                            fos.write(downloaded);
                        }
                        if (!tmp.renameTo(diskFile)) {
                            tmp.delete();
                        }
                        baseBmp = decodeBoundedBytes(downloaded, targetMaxDim);
                    }
                }

                if (baseBmp != null) {
                    MEM_CACHE.put(rawKey, baseBmp);
                    if (cropKeyPct > 0 && baseBmp.getHeight() > 32 && baseBmp.getWidth() > 32) {
                        int bw = baseBmp.getWidth();
                        int bh = baseBmp.getHeight();
                        float sideScale = (appId == SteaMuxCatalogAndStore.APP_DST) ? 0.80f : 0.82f;
                        int side = Math.max(16, Math.min(bh, Math.round(bw * sideScale)));
                        int xOff = Math.max(0, (bw - side) / 2);
                        final float vWeight;
                        if (appId == SteaMuxCatalogAndStore.APP_CARD_SURVIVAL) {
                            vWeight = 0.08f;
                        } else if (appId == SteaMuxCatalogAndStore.APP_BROTATO
                                || appId == SteaMuxCatalogAndStore.APP_STARDEW
                                || appId == SteaMuxCatalogAndStore.APP_DST) {
                            vWeight = 1.0f;
                        } else {
                            vWeight = 0.5f;
                        }
                        int yOff = Math.max(0, Math.min(bh - side, Math.round((bh - side) * vWeight)));
                        Bitmap cropped = Bitmap.createBitmap(baseBmp, xOff, yOff, side, side);
                        if (cropped.getWidth() > 300) {
                            result = Bitmap.createScaledBitmap(cropped, 300, 300, true);
                        } else {
                            result = cropped;
                        }
                    } else if (topAnchorPoster && baseBmp.getHeight() > 32 && baseBmp.getWidth() > 32) {
                        int bw = baseBmp.getWidth();
                        int bh = baseBmp.getHeight();
                        int targetH = Math.max(32, Math.min(bh, Math.round(bw * 1.03f)));
                        result = Bitmap.createBitmap(baseBmp, 0, 0, bw, targetH);
                    } else {
                        result = baseBmp;
                    }
                    if (result != null) {
                        MEM_CACHE.put(memKey, result);
                    }
                }
            } catch (Exception ignored) {
            }

            final Bitmap finalBmp = result;
            final List<WeakReference<ImageView>> notifyList;
            synchronized (LOCK) {
                notifyList = INFLIGHT.remove(memKey);
            }
            if (finalBmp != null && notifyList != null) {
                MAIN.post(() -> {
                    for (WeakReference<ImageView> ref : notifyList) {
                        ImageView iv = ref.get();
                        if (iv != null && memKey.equals(iv.getTag())) {
                            iv.setImageBitmap(finalBmp);
                        }
                    }
                });
            }
        });
    }

    public static boolean isAllowedModPreviewUrl(String rawUrl) {
        if (rawUrl == null) return false;
        String trimmed = rawUrl.trim();
        if (!trimmed.regionMatches(true, 0, "https://", 0, 8)) return false;
        try {
            URL u = new URL(trimmed);
            if (!"https".equalsIgnoreCase(u.getProtocol())) return false;
            int port = u.getPort();
            if (port != -1 && port != 443) return false;
            String host = u.getHost() != null ? u.getHost().toLowerCase(java.util.Locale.US) : "";
            return "steamuserimages-a.akamaihd.net".equals(host)
                    || "steamusercontent-a.akamaihd.net".equals(host)
                    || "images.steamusercontent.com".equals(host)
                    || "images.akamai.steamusercontent.com".equals(host)
                    || host.endsWith(".steamusercontent.com")
                    || host.endsWith(".steamstatic.com")
                    || "nexusmods.com".equals(host)
                    || host.endsWith(".nexusmods.com")
                    || host.endsWith(".nexus-cdn.com");
        } catch (Exception ignored) {
            return false;
        }
    }

    private static String sha256Hex24(String input) {
        try {
            java.security.MessageDigest md = java.security.MessageDigest.getInstance("SHA-256");
            byte[] d = md.digest(input.getBytes(java.nio.charset.StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder(24);
            for (int i = 0; i < 12 && i < d.length; i++) {
                sb.append(String.format(java.util.Locale.US, "%02x", d[i] & 0xff));
            }
            return sb.toString();
        } catch (Exception e) {
            return Integer.toHexString(input.hashCode());
        }
    }

    /**
     * Binds a remote Workshop / Nexus Mod preview thumbnail (PNG / JPG / WebP) into a fixed-size ImageView
     * with RAM + disk cache and strict HTTPS CDN host verification, updating in-place without layout jumps.
     */
    public static void bindRemotePreviewUrl(Context context, String rawUrl, ImageView target) {
        if (target == null || context == null) return;
        if (!isAllowedModPreviewUrl(rawUrl)) {
            target.setTag(null);
            target.setImageDrawable(null);
            target.setVisibility(android.view.View.GONE);
            return;
        }
        final String cleanUrl = rawUrl.trim();
        final String memKey = "modprev_" + sha256Hex24(cleanUrl);
        target.setTag(memKey);

        Bitmap cached = MEM_CACHE.get(memKey);
        if (cached != null && !cached.isRecycled()) {
            target.setImageBitmap(cached);
            target.setVisibility(android.view.View.VISIBLE);
            return;
        }

        synchronized (LOCK) {
            List<WeakReference<ImageView>> waiters = INFLIGHT.get(memKey);
            if (waiters != null) {
                waiters.add(new WeakReference<>(target));
                return;
            }
            waiters = new ArrayList<>();
            waiters.add(new WeakReference<>(target));
            INFLIGHT.put(memKey, waiters);
        }

        final File cacheDir = new File(context.getApplicationContext().getCacheDir(), "steamux_art");
        if (!cacheDir.exists()) {
            cacheDir.mkdirs();
        }
        final File diskFile = new File(cacheDir, memKey + ".img");

        POOL.execute(() -> {
            Bitmap decoded = null;
            try {
                if (diskFile.isFile() && diskFile.length() > 128) {
                    decoded = decodeBoundedFile(diskFile.getAbsolutePath(), 160);
                }
                if (decoded == null) {
                    byte[] bytes = fetchPreviewBytesStrict(cleanUrl, 4 * 1024 * 1024);
                    if (bytes != null && bytes.length > 128) {
                        decoded = decodeBoundedBytes(bytes, 160);
                        if (decoded != null) {
                            File tmp = new File(cacheDir, memKey + "." + Thread.currentThread().getId() + ".tmp");
                            try (FileOutputStream fos = new FileOutputStream(tmp)) {
                                fos.write(bytes);
                            }
                            if (!tmp.renameTo(diskFile)) {
                                tmp.delete();
                            }
                        }
                    }
                }
                if (decoded != null) {
                    MEM_CACHE.put(memKey, decoded);
                }
            } catch (Exception ignored) {
            }

            final Bitmap finalBmp = decoded;
            final List<WeakReference<ImageView>> notifyList;
            synchronized (LOCK) {
                notifyList = INFLIGHT.remove(memKey);
            }
            if (finalBmp != null && notifyList != null) {
                MAIN.post(() -> {
                    for (WeakReference<ImageView> ref : notifyList) {
                        ImageView iv = ref.get();
                        if (iv != null && memKey.equals(iv.getTag())) {
                            iv.setImageBitmap(finalBmp);
                            iv.setVisibility(android.view.View.VISIBLE);
                        }
                    }
                });
            }
        });
    }

    private static byte[] fetchPreviewBytesStrict(String startUrl, int maxBytes) {
        String current = startUrl;
        for (int hop = 0; hop < 4; hop++) {
            if (!isAllowedModPreviewUrl(current)) return null;
            HttpURLConnection conn = null;
            try {
                conn = (HttpURLConnection) new URL(current).openConnection();
                conn.setInstanceFollowRedirects(false);
                conn.setConnectTimeout(7000);
                conn.setReadTimeout(9000);
                conn.setRequestProperty("User-Agent", "SteaMux-Android/1.0.3");
                int code = conn.getResponseCode();
                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                    String loc = conn.getHeaderField("Location");
                    if (loc == null || loc.isEmpty()) return null;
                    current = new URL(new URL(current), loc).toString();
                    continue;
                }
                if (code != 200) return null;
                try (InputStream in = conn.getInputStream();
                     ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                    byte[] buf = new byte[16384];
                    int total = 0;
                    int n;
                    while ((n = in.read(buf)) != -1) {
                        total += n;
                        if (total > maxBytes) return null;
                        out.write(buf, 0, n);
                    }
                    return out.toByteArray();
                }
            } catch (Exception e) {
                return null;
            } finally {
                if (conn != null) conn.disconnect();
            }
        }
        return null;
    }

    private static Bitmap decodeBoundedFile(String path, int maxDim) {
        BitmapFactory.Options bounds = new BitmapFactory.Options();
        bounds.inJustDecodeBounds = true;
        BitmapFactory.decodeFile(path, bounds);
        BitmapFactory.Options opts = new BitmapFactory.Options();
        opts.inSampleSize = computeSampleSize(bounds.outWidth, bounds.outHeight, maxDim);
        opts.inPreferredConfig = Bitmap.Config.ARGB_8888;
        Bitmap decoded = BitmapFactory.decodeFile(path, opts);
        return scaleDownIfNeeded(decoded, maxDim);
    }

    private static Bitmap decodeBoundedBytes(byte[] data, int maxDim) {
        BitmapFactory.Options bounds = new BitmapFactory.Options();
        bounds.inJustDecodeBounds = true;
        BitmapFactory.decodeByteArray(data, 0, data.length, bounds);
        BitmapFactory.Options opts = new BitmapFactory.Options();
        opts.inSampleSize = computeSampleSize(bounds.outWidth, bounds.outHeight, maxDim);
        opts.inPreferredConfig = Bitmap.Config.ARGB_8888;
        Bitmap decoded = BitmapFactory.decodeByteArray(data, 0, data.length, opts);
        return scaleDownIfNeeded(decoded, maxDim);
    }

    private static int computeSampleSize(int w, int h, int maxDim) {
        int sample = 1;
        int largest = Math.max(w, h);
        while (largest / (sample * 2) >= maxDim) {
            sample *= 2;
        }
        return Math.max(1, sample);
    }

    private static Bitmap scaleDownIfNeeded(Bitmap bmp, int maxDim) {
        if (bmp == null) return null;
        int w = bmp.getWidth();
        int h = bmp.getHeight();
        int largest = Math.max(w, h);
        if (largest <= maxDim || largest <= 0) return bmp;
        float ratio = maxDim / (float) largest;
        int nw = Math.max(16, Math.round(w * ratio));
        int nh = Math.max(16, Math.round(h * ratio));
        return Bitmap.createScaledBitmap(bmp, nw, nh, true);
    }

    private static byte[] fetchBytes(String urlStr) {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(urlStr).openConnection();
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(12000);
            conn.setInstanceFollowRedirects(true);
            if (conn.getResponseCode() != 200) {
                return null;
            }
            try (InputStream in = conn.getInputStream();
                 ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                byte[] buf = new byte[16384];
                int n;
                while ((n = in.read(buf)) != -1) {
                    out.write(buf, 0, n);
                }
                return out.toByteArray();
            }
        } catch (Exception e) {
            return null;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }
}
