package com.xinna.steamux;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.Process;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.io.File;

/**
 * Multi-process isolated runtime launcher (:engine_sts2, :engine_sdv, :engine_csff, :engine_brotato, :engine_dst).
 * - Tracks SteamPresenceSyncService session start/exit boundaries cleanly.
 * - Delegates directly to installed per-game native Android runner packages when present
 *   (e.g. com.godot.game for STS2, abc.smapi.gameloader / com.zane.stardewvalley / io.github.cinderbox for Stardew,
 *   org.godotengine.brotato for Brotato, com.winlator for CSFF/DST) with isolated depot/mods/saves extras.
 * - Zero haptics anywhere (setHapticFeedbackEnabled(false)).
 */
public final class IsolatedEngineActivities {

    private abstract static class BaseIsolatedEngineActivity extends Activity {
        protected abstract String engineRuntimeLabel();
        protected abstract String touchProfileSummary();

        private int launchedAppId = 0;

        @Override
        protected void onCreate(Bundle savedInstanceState) {
            super.onCreate(savedInstanceState);
            if (getWindow() != null && getWindow().getDecorView() != null) {
                getWindow().getDecorView().setHapticFeedbackEnabled(false);
            }

            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(this);
            launchedAppId = getIntent().getIntExtra("app_id", SteaMuxCatalogAndStore.APP_STS2);
            String title = getIntent().getStringExtra("game_title");
            String procName = getIntent().getStringExtra("process_name");

            store.recordGameLaunched(launchedAppId);
            notifyPresenceService(SteamPresenceSyncService.ACTION_GAME_STARTED, launchedAppId);

            // Prepare per-game runtime cache / retargeted headers / merged DLCs before handoff
            SteaMuxCatalogAndStore.DepotInspection inspection = store.inspectGameDepotAndRuntime(launchedAppId);
            File depotDir = store.gameDepotDir(launchedAppId);
            File modsDir = new File(store.gameRoot(launchedAppId), "mods");
            File savesDir = store.savesDir(launchedAppId, store.isModsMasterEnabled(launchedAppId));

            Intent externalRunner = store.getRunnerLaunchIntentForGame(launchedAppId);
            if (externalRunner != null) {
                externalRunner.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                externalRunner.putExtra("steamux_app_id", launchedAppId);
                externalRunner.putExtra("steamux_depot_dir", depotDir.getAbsolutePath());
                externalRunner.putExtra("steamux_mods_dir", modsDir.getAbsolutePath());
                externalRunner.putExtra("steamux_saves_dir", savesDir.getAbsolutePath());
                externalRunner.putExtra("steamux_mods_enabled", store.isModsMasterEnabled(launchedAppId));
                startActivity(externalRunner);
                finish();
                return;
            }

            float density = getResources().getDisplayMetrics().density;
            int pad = (int) (26 * density + 0.5f);

            LinearLayout root = new LinearLayout(this);
            root.setHapticFeedbackEnabled(false);
            root.setOrientation(LinearLayout.VERTICAL);
            root.setGravity(Gravity.CENTER);
            root.setBackgroundColor(0xFF070B12);
            root.setPadding(pad, pad, pad, pad);

            LinearLayout card = new LinearLayout(this);
            card.setHapticFeedbackEnabled(false);
            card.setOrientation(LinearLayout.VERTICAL);
            GradientDrawable cardBg = new GradientDrawable();
            cardBg.setColor(0xFF0E1622);
            cardBg.setCornerRadius(18 * density);
            cardBg.setStroke((int) Math.max(1f, density), 0xFF1D2C3F);
            card.setBackground(cardBg);
            card.setPadding(pad, pad, pad, pad);

            TextView header = new TextView(this);
            header.setText((title != null ? title : "独立游戏") + " · " + engineRuntimeLabel());
            header.setTextColor(0xFFF8FAFC);
            header.setTypeface(Typeface.DEFAULT_BOLD);
            header.setTextSize(18.5f);
            card.addView(header);

            TextView status = new TextView(this);
            status.setText("● " + inspection.headline);
            status.setTextColor(inspection.valid ? 0xFF34D399 : 0xFF38BDF8);
            status.setTypeface(Typeface.DEFAULT_BOLD);
            status.setTextSize(13.5f);
            status.setPadding(0, (int) (10 * density), 0, (int) (6 * density));
            card.addView(status);

            TextView detail = new TextView(this);
            detail.setText("独立子进程: PID " + Process.myPid() + " (" + procName + ")\n"
                    + "只读游戏仓库: " + depotDir.getAbsolutePath() + "\n"
                    + "隔离存档目录: " + savesDir.getAbsolutePath() + "\n"
                    + "校验与补丁状态: " + inspection.detail + "\n"
                    + "触控配置: " + touchProfileSummary());
            detail.setTextColor(0xFF94A3B8);
            detail.setTextSize(12.5f);
            detail.setLineSpacing(4 * density, 1.0f);
            detail.setPadding(0, 0, 0, (int) (18 * density));
            card.addView(detail);

            Button backBtn = new Button(this);
            backBtn.setHapticFeedbackEnabled(false);
            backBtn.setText("保存会话并返回游戏库");
            backBtn.setAllCaps(false);
            backBtn.setTypeface(Typeface.DEFAULT_BOLD);
            backBtn.setTextColor(0xFF042016);
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(0xFF23C48E);
            bg.setCornerRadius(14 * density);
            backBtn.setBackground(bg);
            backBtn.setPadding(pad, (int) (11 * density), pad, (int) (11 * density));
            backBtn.setOnClickListener(v -> finish());
            card.addView(backBtn, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

            root.addView(card, new LinearLayout.LayoutParams(
                    (int) Math.min(getResources().getDisplayMetrics().widthPixels - pad * 2, 560 * density),
                    ViewGroup.LayoutParams.WRAP_CONTENT));
            setContentView(root);
        }

        @Override
        protected void onDestroy() {
            if (launchedAppId != 0) {
                notifyPresenceService(SteamPresenceSyncService.ACTION_GAME_EXITED_SYNC_CLOUD, launchedAppId);
            }
            super.onDestroy();
        }

        private void notifyPresenceService(String action, int appId) {
            try {
                Intent svc = new Intent(this, SteamPresenceSyncService.class);
                svc.setAction(action);
                svc.putExtra("app_id", appId);
                startService(svc);
            } catch (Throwable ignored) {}
        }
    }

    public static final class Sts2EngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "Godot 4.5.1 + Mono ARM64 运行时";
        }

        @Override
        protected String touchProfileSummary() {
            return "内置卡牌桌面直触层常驻（轻点抬起预览 · 上滑出牌 · 回合结束防误触）";
        }
    }

    public static final class StardewEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "FNA + SMAPI 4.5.2 隔离运行时";
        }

        @Override
        protected String touchProfileSummary() {
            return "内置俯视角农场网格直触常驻（A* 点地寻路 · 双指缩放防挥刀 · 玩家 Mod 零默认按钮）";
        }
    }

    public static final class CardSurvivalEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "Unity 2019.4.38 + BepInEx 5.4 隔离运行时";
        }

        @Override
        protected String touchProfileSummary() {
            return "内置卡牌桌面直触层复用（横向滚槽与竖向拖拽解耦 · CSFFModFramework 已就绪）";
        }
    }

    public static final class BrotatoEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "Godot 3.5.3 GDPC v1 + 多 DLC 合包运行时";
        }

        @Override
        protected String touchProfileSummary() {
            return "左半屏任意按压动态浮动摇杆 + 原生自动瞄准保留";
        }
    }

    public static final class DstEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "PC x64 容器运行时 (Box64 + Wine + DXVK)";
        }

        @Override
        protected String touchProfileSummary() {
            return "饥荒联机版触控走位交互层 + Klei 跨端联机房与工坊 Lua 模组同步";
        }
    }
}
