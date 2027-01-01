package com.xinna.steamux;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;

import java.io.File;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;

/**
 * ADB-only UI tour helper protected at the OS manifest boundary by {@code android.permission.DUMP}
 * (signature|privileged|development, held by {@code com.android.shell} / adb, never grantable to browsers or
 * third-party apps). Strictly fail-closed: refuses to seed or clean if any real player account or existing
 * non-tour saves/backups are present.
 */
public final class SteaMuxAdbTourReceiver extends BroadcastReceiver {

    private static final String TOUR_MARKER_FILE = "_steamux_adb_tour_seed.json";

    @Override
    public void onReceive(Context context, Intent intent) {
        if (context == null || intent == null) return;
        String op = intent.getStringExtra("op");
        if (op == null || op.isEmpty()) return;

        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(context);
        int appId = SteaMuxCatalogAndStore.APP_STS2;

        try {
            if ("seed_empty".equals(op)) {
                if (store.isSteamSignedIn() || store.hasAnySaves(appId) || !store.listBackups(appId).isEmpty()) {
                    return;
                }
                File stdDir = store.savesDir(appId, false);
                File marker = new File(stdDir, TOUR_MARKER_FILE);
                writeUtf8(marker, "{\"tour_snapshot\":1}");
                store.createBackup(appId, true);
                Thread.sleep(15);
                writeUtf8(marker, "{\"tour_snapshot\":2}");
                store.createBackup(appId, true);
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(act::refreshFromAdbTour);
                }
            } else if ("preview_scoped_zip".equals(op)) {
                File tmpZip = new File(context.getCacheDir(), "steamux_adb_tour_std_only.zip");
                try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(tmpZip))) {
                    zos.putNextEntry(new ZipEntry("standard/progress.json"));
                    zos.write("{\"act\":2,\"hp\":64}".getBytes(StandardCharsets.UTF_8));
                    zos.closeEntry();
                }
                Uri uri = Uri.fromFile(tmpZip);
                SteaMuxCatalogAndStore.ZipSaveInspection info = store.inspectSaveZip(uri);
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(() -> act.openSaveImportPreviewFromAdbTour(appId, uri, info));
                }
            } else if ("open_login_card".equals(op)) {
                boolean offline = "true".equalsIgnoreCase(intent.getStringExtra("offline"));
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(() -> act.openSteamLoginCardFromAdbTour(offline));
                }
            } else if ("open_self_update_card".equals(op)) {
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(act::openSelfUpdateCardFromAdbTour);
                }
            } else if ("open_workshop_preview".equals(op)) {
                if (store.isSteamSignedIn()) return;
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(act::openWorkshopPreviewFromAdbTour);
                }
            } else if ("clean_tour".equals(op)) {
                if (store.isSteamSignedIn()) return;
                File stdDir = store.savesDir(appId, false);
                File modDir = store.savesDir(appId, true);
                File marker = new File(stdDir, TOUR_MARKER_FILE);
                if (marker.isFile()
                        && SteaMuxCatalogAndStore.countSaveFilesRecursive(stdDir) == 1
                        && SteaMuxCatalogAndStore.countSaveFilesRecursive(modDir) == 0) {
                    List<SteaMuxCatalogAndStore.BackupEntry> bks = store.listBackups(appId);
                    for (SteaMuxCatalogAndStore.BackupEntry b : bks) {
                        deleteTree(b.directory);
                    }
                    marker.delete();
                }
                File tmpZip = new File(context.getCacheDir(), "steamux_adb_tour_std_only.zip");
                if (tmpZip.exists()) tmpZip.delete();
                MainActivity act = MainActivity.getActiveInstanceForTour();
                if (act != null) {
                    act.runOnUiThread(act::refreshFromAdbTour);
                }
            }
        } catch (Exception ignored) {
        }
    }

    private static void writeUtf8(File f, String content) throws Exception {
        File parent = f.getParentFile();
        if (parent != null && !parent.exists()) parent.mkdirs();
        try (FileOutputStream fos = new FileOutputStream(f)) {
            fos.write(content.getBytes(StandardCharsets.UTF_8));
        }
    }

    private static void deleteTree(File f) {
        if (f == null || !f.exists()) return;
        if (f.isDirectory()) {
            File[] children = f.listFiles();
            if (children != null) {
                for (File c : children) deleteTree(c);
            }
        }
        f.delete();
    }
}
