package com.xinna.steamux;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.Process;
import android.view.Gravity;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.io.File;

/**
 * Multi-process isolated runtime launcher (:engine_sts2, :engine_sdv, :engine_csff, :engine_dst).
 * For Slay the Spire 2 (2868840), delegates directly to the installed Godot 4.5.1 + Mono native runtime
 * package (com.godot.game) when present, while tracking local session boundaries cleanly.
 */
public final class IsolatedEngineActivities {

    private abstract static class BaseIsolatedEngineActivity extends Activity {
        protected abstract String engineRuntimeLabel();

        @Override
        protected void onCreate(Bundle savedInstanceState) {
            super.onCreate(savedInstanceState);
            int appId = getIntent().getIntExtra("app_id", 2868840);
            String title = getIntent().getStringExtra("game_title");
            String procName = getIntent().getStringExtra("process_name");

            if (appId == 2868840) {
                Intent godotLaunch = getPackageManager().getLaunchIntentForPackage(SteaMuxCatalogAndStore.STS2_ENGINE_PACKAGE);
                if (godotLaunch != null) {
                    godotLaunch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                    startActivity(godotLaunch);
                    finish();
                    return;
                }
            }

            File gameDir = new File(getFilesDir(), "games/" + appId + "/game");
            LinearLayout root = new LinearLayout(this);
            root.setOrientation(LinearLayout.VERTICAL);
            root.setGravity(Gravity.CENTER);
            root.setBackgroundColor(0xFF05080E);
            int pad = (int) (28 * getResources().getDisplayMetrics().density);
            root.setPadding(pad, pad, pad, pad);

            TextView header = new TextView(this);
            header.setText((title != null ? title : "独立游戏") + " · " + engineRuntimeLabel());
            header.setTextColor(0xFFF8FAFC);
            header.setTypeface(Typeface.DEFAULT_BOLD);
            header.setTextSize(19f);
            header.setGravity(Gravity.CENTER);
            root.addView(header);

            TextView detail = new TextView(this);
            detail.setText("独立子进程 PID " + Process.myPid() + " (" + procName + ")\n"
                    + "本机游戏目录: " + gameDir.getAbsolutePath() + "\n"
                    + "当前首发里程碑已率先打通《杀戮尖塔 2》(Godot 4.5.1 + Mono)，该游戏的原生运行时正在接入中。");
            detail.setTextColor(0xFF94A3B8);
            detail.setTextSize(13.5f);
            detail.setGravity(Gravity.CENTER);
            detail.setPadding(0, pad / 2, 0, pad);
            root.addView(detail);

            Button backBtn = new Button(this);
            backBtn.setText("返回 SteaMux 游戏库");
            backBtn.setAllCaps(false);
            backBtn.setTypeface(Typeface.DEFAULT_BOLD);
            backBtn.setTextColor(0xFF04140D);
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(0xFF2ECC8F);
            bg.setCornerRadius(28f);
            backBtn.setBackground(bg);
            backBtn.setPadding(pad, pad / 2, pad, pad / 2);
            backBtn.setOnClickListener(v -> finish());
            root.addView(backBtn);

            setContentView(root);
        }
    }

    public static final class Sts2EngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "Godot 4.5.1 + Mono ARM64 运行时";
        }
    }

    public static final class StardewEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "FNA + SMAPI 4.5.2 隔离运行时";
        }
    }

    public static final class CardSurvivalEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "Unity 2019.4 + BepInEx 5.4 运行时";
        }
    }

    public static final class DstEngineActivity extends BaseIsolatedEngineActivity {
        @Override
        protected String engineRuntimeLabel() {
            return "PC x64 容器运行时 (Box64 + Wine + DXVK)";
        }
    }
}
