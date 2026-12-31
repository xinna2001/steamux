package com.xinna.steamux;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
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
 * - Validates base game depot & external runner availability BEFORE recording recent launch or starting session ledger.
 * - Provides clear, honest recoverable UI states when base files are missing, runner APK is absent, or handoff fails.
 * - Zero haptics anywhere (setHapticFeedbackEnabled(false)).
 */
public final class IsolatedEngineActivities {

    private abstract static class BaseIsolatedEngineActivity extends Activity {
        protected abstract String engineRuntimeLabel();
        protected abstract String touchProfileSummary();
        protected abstract String expectedRunnerHint();

        private int activeSessionAppId = 0;

        @Override
        protected void onCreate(Bundle savedInstanceState) {
            super.onCreate(savedInstanceState);
            if (getWindow() != null && getWindow().getDecorView() != null) {
                getWindow().getDecorView().setHapticFeedbackEnabled(false);
            }

            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(this);
            final int appId = getIntent().getIntExtra("app_id", SteaMuxCatalogAndStore.APP_STS2);
            final String title = getIntent().getStringExtra("game_title");
            final String procName = getIntent().getStringExtra("process_name");

            // Prepare per-game runtime cache / retargeted headers / merged DLCs before handoff
            SteaMuxCatalogAndStore.DepotInspection inspection = store.prepareAndInspectDepotForLaunch(appId);
            File depotDir = store.gameDepotDir(appId);
            File modsDir = new File(store.gameRoot(appId), "mods");
            File savesDir = store.savesDir(appId, store.isModsMasterEnabled(appId));

            String blockerTitle = null;
            String blockerReason = null;

            if (!inspection.valid) {
                blockerTitle = "尚未导入完整游戏本体";
                blockerReason = inspection.headline + "。请先在「导入与设置」导入正版游戏目录压缩包并通过完整性校验。";
            } else if (!depotDir.exists() || !depotDir.canRead()) {
                blockerTitle = "无法访问本机游戏资源目录";
                blockerReason = "目录不可读：" + depotDir.getAbsolutePath() + "。请在「导入与设置」重新导入游戏文件。";
            } else {
                boolean modsOn = store.isModsMasterEnabled(appId);
                boolean missingSmapiForMods = (appId == SteaMuxCatalogAndStore.APP_STARDEW)
                        && modsOn
                        && store.detectStardewSmapiRunnerPackage() == null;
                Intent externalRunner = missingSmapiForMods ? null : store.getRunnerLaunchIntentForGame(appId);
                if (externalRunner == null) {
                    blockerTitle = missingSmapiForMods ? "未检测到安卓 SMAPI 模组运行器" : "未检测到对应的安卓运行器";
                    blockerReason = expectedRunnerHint()
                            + "\n受 Android 应用专属存储隔离保护，外部运行器如需读取游戏或模组文件，请先在「导入与设置 → 导出游戏与模组目录」或「导出存档」导出压缩包。";
                } else {
                    try {
                        externalRunner.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                        externalRunner.putExtra("steamux_app_id", appId);
                        externalRunner.putExtra("steamux_depot_dir", depotDir.getAbsolutePath());
                        externalRunner.putExtra("steamux_mods_dir", modsDir.getAbsolutePath());
                        externalRunner.putExtra("steamux_saves_dir", savesDir.getAbsolutePath());
                        externalRunner.putExtra("steamux_mods_enabled", store.isModsMasterEnabled(appId));
                        startActivity(externalRunner);
                        // Only mark as recently played AFTER external runner launch succeeds!
                        store.recordGameLaunched(appId);
                        activeSessionAppId = appId;
                        notifyPresenceService(SteamPresenceSyncService.ACTION_GAME_STARTED, appId);
                        finish();
                        return;
                    } catch (Throwable launchErr) {
                        blockerTitle = "启动外部运行器失败";
                        blockerReason = "运行器未能响应启动请求（" + launchErr.getClass().getSimpleName() + "）。请检查运行器安装状态或重试。";
                    }
                }
            }

            float density = getResources().getDisplayMetrics().density;
            int pad = (int) (24 * density + 0.5f);

            LinearLayout root = new LinearLayout(this);
            root.setHapticFeedbackEnabled(false);
            root.setOrientation(LinearLayout.VERTICAL);
            root.setGravity(Gravity.CENTER);
            root.setBackgroundColor(0xFF070B12);
            root.setPadding(pad, pad, pad, pad);
            root.setOnApplyWindowInsetsListener((v, insets) -> {
                int top = insets.getSystemWindowInsetTop();
                int bottom = insets.getSystemWindowInsetBottom();
                int left = insets.getSystemWindowInsetLeft();
                int right = insets.getSystemWindowInsetRight();
                v.setPadding(pad + left, pad + top, pad + right, pad + bottom);
                return insets;
            });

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
            header.setTextSize(18f);
            card.addView(header);

            TextView status = new TextView(this);
            status.setText("● " + blockerTitle);
            status.setTextColor(0xFFF59E0B);
            status.setTypeface(Typeface.DEFAULT_BOLD);
            status.setTextSize(13.5f);
            status.setPadding(0, (int) (10 * density), 0, (int) (6 * density));
            card.addView(status);

            TextView detail = new TextView(this);
            detail.setText(blockerReason + "\n\n"
                    + "独立子进程: PID " + Process.myPid() + " (" + procName + ")\n"
                    + "校验状态: " + inspection.detail + "\n"
                    + "触控配置: " + touchProfileSummary());
            detail.setTextColor(0xFF94A3B8);
            detail.setTextSize(12.5f);
            detail.setLineSpacing(4 * density, 1.0f);
            detail.setPadding(0, 0, 0, (int) (18 * density));
            card.addView(detail);

            LinearLayout btnRow = new LinearLayout(this);
            btnRow.setOrientation(LinearLayout.HORIZONTAL);

            Button importBtn = new Button(this);
            importBtn.setHapticFeedbackEnabled(false);
            importBtn.setText("前往导入与设置");
            importBtn.setAllCaps(false);
            importBtn.setTypeface(Typeface.DEFAULT_BOLD);
            importBtn.setTextColor(0xFF042016);
            GradientDrawable primaryBg = new GradientDrawable();
            primaryBg.setColor(0xFF23C48E);
            primaryBg.setCornerRadius(12 * density);
            importBtn.setBackground(primaryBg);
            importBtn.setOnClickListener(v -> {
                Intent back = new Intent(this, MainActivity.class);
                back.setData(Uri.parse("steamux://import?app_id=" + appId));
                back.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
                startActivity(back);
                finish();
            });
            btnRow.addView(importBtn, new LinearLayout.LayoutParams(0, (int) (44 * density), 1f));

            Button backBtn = new Button(this);
            backBtn.setHapticFeedbackEnabled(false);
            backBtn.setText("返回详情");
            backBtn.setAllCaps(false);
            backBtn.setTypeface(Typeface.DEFAULT_BOLD);
            backBtn.setTextColor(0xFFF8FAFC);
            GradientDrawable secBg = new GradientDrawable();
            secBg.setColor(0xFF172334);
            secBg.setCornerRadius(12 * density);
            backBtn.setBackground(secBg);
            backBtn.setOnClickListener(v -> finish());
            LinearLayout.LayoutParams backLp = new LinearLayout.LayoutParams(0, (int) (44 * density), 1f);
            backLp.leftMargin = (int) (10 * density);
            btnRow.addView(backBtn, backLp);

            card.addView(btnRow, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

            root.addView(card, new LinearLayout.LayoutParams(
                    (int) Math.min(getResources().getDisplayMetrics().widthPixels - pad * 2, 560 * density),
                    ViewGroup.LayoutParams.WRAP_CONTENT));
            setContentView(root);
        }

        @Override
        protected void onDestroy() {
            if (activeSessionAppId != 0) {
                notifyPresenceService(SteamPresenceSyncService.ACTION_GAME_EXITED, activeSessionAppId);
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

        @Override
        protected String expectedRunnerHint() {
            return "请先在游戏详情页下载并安装《杀戮尖塔 2》Godot 4.5.1 Mono 原生引擎包（com.godot.game）。";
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

        @Override
        protected String expectedRunnerHint() {
            return "需安装 SMAPI Android 运行器（abc.smapi.gameloader / com.zane.stardewvalley）或兼容星露谷安卓端以启动。";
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

        @Override
        protected String expectedRunnerHint() {
            return "《卡牌生存：奇幻森林》需通过本机容器运行器（如 Winlator com.winlator）加载隔离重定向后的游戏目录。";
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

        @Override
        protected String expectedRunnerHint() {
            return "需安装 Godot 3.5 土豆兄弟运行器（org.godotengine.brotato）加载本机合并后的 Brotato.pck 与 DLC 扩展包。";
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

        @Override
        protected String expectedRunnerHint() {
            return "《饥荒联机版》需通过本机 PC 容器运行器（如 Winlator com.winlator）启动已同步 modoverrides.lua 的游戏目录。";
        }
    }
}
