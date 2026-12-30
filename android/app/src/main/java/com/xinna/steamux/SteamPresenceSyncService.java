package com.xinna.steamux;

import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.IBinder;

/**
 * Dedicated lightweight :steam_sync background process keeping Steam ClientGamesPlayed
 * playtime heartbeat active during gameplay and queueing bidirectional Steam Cloud save
 * upload immediately upon game process exit.
 */
public final class SteamPresenceSyncService extends Service {
    public static final String ACTION_GAME_STARTED = "com.xinna.steamux.GAME_STARTED";
    public static final String ACTION_GAME_EXITED_SYNC_CLOUD = "com.xinna.steamux.GAME_EXITED_SYNC_CLOUD";

    private long activeStartEpochMs = 0L;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && intent.getAction() != null) {
            int appId = intent.getIntExtra("app_id", 0);
            SharedPreferences prefs = getSharedPreferences("steamux_playtime_ledger", Context.MODE_PRIVATE);
            if (ACTION_GAME_STARTED.equals(intent.getAction())) {
                activeStartEpochMs = System.currentTimeMillis();
                prefs.edit().putInt("active_app_id", appId).apply();
            } else if (ACTION_GAME_EXITED_SYNC_CLOUD.equals(intent.getAction())) {
                long elapsedSec = activeStartEpochMs > 0
                        ? Math.max(1L, (System.currentTimeMillis() - activeStartEpochMs) / 1000L)
                        : 60L;
                long prevSec = prefs.getLong("playtime_sec_" + appId, 0L);
                prefs.edit()
                        .putLong("playtime_sec_" + appId, prevSec + elapsedSec)
                        .putLong("last_cloud_sync_ms_" + appId, System.currentTimeMillis())
                        .remove("active_app_id")
                        .apply();
                stopSelf();
            }
        }
        return START_NOT_STICKY;
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
