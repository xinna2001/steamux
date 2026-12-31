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
    private static final LruCache<String, Bitmap> MEM_CACHE = new LruCache<String, Bitmap>(28 * 1024) {
        @Override
        protected int sizeOf(String key, Bitmap value) {
            return Math.max(1, value.getByteCount() / 1024);
        }
    };
    private static final Object LOCK = new Object();
    private static final Map<String, List<WeakReference<ImageView>>> INFLIGHT = new HashMap<>();

    private SteaMuxArtworkLoader() {}

    public static void bind(Context context, int appId, boolean hero, ImageView target) {
        bind(context, appId, hero, 0f, target);
    }

    public static void bind(Context context, int appId, boolean hero, float cropTopFraction, ImageView target) {
        final int cropKeyPct = Math.max(0, Math.min(30, Math.round(cropTopFraction * 100f)));
        final String rawKey = appId + (hero ? "_hero" : "_poster");
        final String memKey = cropKeyPct > 0 ? (rawKey + "_crop" + cropKeyPct) : rawKey;
        target.setTag(memKey);

        Bitmap cached = MEM_CACHE.get(memKey);
        if (cached != null && !cached.isRecycled()) {
            target.setImageBitmap(cached);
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
        final File diskFile = new File(cacheDir, rawKey + ".jpg");

        POOL.execute(() -> {
            Bitmap result = null;
            try {
                Bitmap baseBmp = MEM_CACHE.get(rawKey);
                if (baseBmp == null || baseBmp.isRecycled()) {
                    if (diskFile.isFile() && diskFile.length() > 512) {
                        baseBmp = BitmapFactory.decodeFile(diskFile.getAbsolutePath());
                    }
                }
                if (baseBmp == null) {
                    String[] urls = hero
                            ? new String[]{
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_hero.jpg",
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/header.jpg"
                    }
                            : new String[]{
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_600x900_2x.jpg",
                            "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/" + appId + "/library_600x900.jpg"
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
                        baseBmp = BitmapFactory.decodeByteArray(downloaded, 0, downloaded.length);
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
                        // Per-game squircle framing so no game's English logo is half-chopped on top/bottom edges:
                        // - Brotato, Stardew & DST have upper title banners -> bottom-anchor (vWeight = 1.0f)
                        // - Card Survival has a bottom title banner -> top-anchor (vWeight = 0.08f)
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
                        result = Bitmap.createBitmap(baseBmp, xOff, yOff, side, side);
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
