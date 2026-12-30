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
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.Collections;
import java.util.HashSet;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Asynchronous Steam CDN official poster (600x900) and hero banner loader with RAM + disk cache.
 */
public final class SteaMuxArtworkLoader {

    private static final ExecutorService POOL = Executors.newFixedThreadPool(3);
    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    private static final LruCache<String, Bitmap> MEM_CACHE = new LruCache<String, Bitmap>(24 * 1024) {
        @Override
        protected int sizeOf(String key, Bitmap value) {
            return Math.max(1, value.getByteCount() / 1024);
        }
    };
    private static final Set<String> INFLIGHT = Collections.synchronizedSet(new HashSet<>());

    private SteaMuxArtworkLoader() {}

    public static void bind(Context context, int appId, boolean hero, ImageView target) {
        final String key = appId + (hero ? "_hero" : "_poster");
        target.setTag(key);

        Bitmap mem = MEM_CACHE.get(key);
        if (mem != null) {
            target.setImageBitmap(mem);
            return;
        }

        final File cacheDir = new File(context.getCacheDir(), "steamux_art");
        if (!cacheDir.exists()) {
            cacheDir.mkdirs();
        }
        final File diskFile = new File(cacheDir, key + ".jpg");

        POOL.execute(() -> {
            if (diskFile.isFile() && diskFile.length() > 512) {
                Bitmap diskBmp = BitmapFactory.decodeFile(diskFile.getAbsolutePath());
                if (diskBmp != null) {
                    MEM_CACHE.put(key, diskBmp);
                    MAIN.post(() -> {
                        if (key.equals(target.getTag())) {
                            target.setImageBitmap(diskBmp);
                        }
                    });
                    return;
                }
            }

            if (!INFLIGHT.add(key)) {
                return;
            }
            try {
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
                    File tmp = new File(cacheDir, key + ".tmp");
                    try (FileOutputStream fos = new FileOutputStream(tmp)) {
                        fos.write(downloaded);
                    }
                    tmp.renameTo(diskFile);
                    Bitmap bmp = BitmapFactory.decodeByteArray(downloaded, 0, downloaded.length);
                    if (bmp != null) {
                        MEM_CACHE.put(key, bmp);
                        MAIN.post(() -> {
                            if (key.equals(target.getTag())) {
                                target.setImageBitmap(bmp);
                            }
                        });
                    }
                }
            } catch (Exception ignored) {
            } finally {
                INFLIGHT.remove(key);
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
