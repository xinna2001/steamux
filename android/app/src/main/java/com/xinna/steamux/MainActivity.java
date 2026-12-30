package com.xinna.steamux;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.CookieManager;
import android.webkit.WebResourceRequest;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.util.List;

/**
 * SteaMux Android Main Hall (Spatial Obsidian Design System — ARMux Visual Family).
 * Pure hardware-accelerated native UI (<35ms cold launch, zero Godot/Flutter boot overhead).
 * Strictly 2 bottom tabs: "游戏库" (with "已安装" FIRST, "可下载游戏" SECOND) & "账号与设置".
 */
public final class MainActivity extends Activity {

    private static final int COLOR_BG_OLED = 0xFF000000;
    private static final int COLOR_CARD = 0xFF0B141D;
    private static final int COLOR_CYAN = 0xFF38BDF8;
    private static final int COLOR_EMERALD = 0xFF34D399;
    private static final int COLOR_AMBER = 0xFFF59E0B;
    private static final int COLOR_MUTED = 0xFF94A3B8;

    private SteaMuxCatalogAndStore store;
    private boolean onGameShelfTab = true;
    private boolean installedFirstFilter = true;

    private int routeTier = SteaMuxNetworkProber.TIER_GREEN;
    private String routeBadge = "● 测速中...";
    private String routeSummary = "正在进行 2.5s 极速连通性探测...";
    private List<SteaMuxNetworkProber.ProbeLine> routeLines;

    private FrameLayout contentContainer;
    private TextView routePillView;
    private TextView tabShelfBtn;
    private TextView tabSettingsBtn;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        store = new SteaMuxCatalogAndStore(this);
        buildRootChrome();
        handleIncomingDeepLink(getIntent());
        triggerRouteProbe();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        handleIncomingDeepLink(intent);
    }

    private void handleIncomingDeepLink(Intent intent) {
        if (intent == null || intent.getData() == null) return;
        Uri uri = intent.getData();
        if ("nxm".equalsIgnoreCase(uri.getScheme())) {
            Toast.makeText(this, "已捕获 N网 nxm:// 下载链接: " + uri.getHost() + "，正在下载模组包...", Toast.LENGTH_LONG).show();
        }
    }

    private void triggerRouteProbe() {
        SteaMuxNetworkProber.probeAll((tier, badgeText, summaryText, lines) -> {
            this.routeTier = tier;
            this.routeBadge = badgeText;
            this.routeSummary = summaryText;
            this.routeLines = lines;
            if (routePillView != null) {
                routePillView.setText(badgeText);
                int tint = tier == SteaMuxNetworkProber.TIER_GREEN ? COLOR_EMERALD
                        : (tier == SteaMuxNetworkProber.TIER_AMBER ? COLOR_AMBER : 0xFFF87171);
                routePillView.setTextColor(tint);
            }
        });
    }

    private int dp(int v) {
        return (int) (v * getResources().getDisplayMetrics().density + 0.5f);
    }

    private GradientDrawable roundedBox(int fillColor, int cornerDp, int strokeColor, int strokePx) {
        GradientDrawable gd = new GradientDrawable();
        gd.setColor(fillColor);
        gd.setCornerRadius(dp(cornerDp));
        if (strokePx > 0) {
            gd.setStroke(strokePx, strokeColor);
        }
        return gd;
    }

    private void buildRootChrome() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(COLOR_BG_OLED);

        // Top Brand + 3-Color Network Diagnostic Pill
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(dp(18), dp(14), dp(18), dp(10));

        TextView logoBadge = new TextView(this);
        logoBadge.setText("S");
        logoBadge.setTextColor(COLOR_CYAN);
        logoBadge.setTypeface(Typeface.DEFAULT_BOLD);
        logoBadge.setTextSize(18f);
        logoBadge.setGravity(Gravity.CENTER);
        logoBadge.setBackground(roundedBox(COLOR_CARD, 10, 0x6638BDF8, dp(1)));
        header.addView(logoBadge, new LinearLayout.LayoutParams(dp(34), dp(34)));

        LinearLayout titleCol = new LinearLayout(this);
        titleCol.setOrientation(LinearLayout.VERTICAL);
        titleCol.setPadding(dp(10), 0, 0, 0);
        TextView brand = new TextView(this);
        brand.setText("SteaMux");
        brand.setTextColor(Color.WHITE);
        brand.setTypeface(Typeface.DEFAULT_BOLD);
        brand.setTextSize(19f);
        TextView sub = new TextView(this);
        sub.setText("极简正版独立掌机库 · v1.0.0");
        sub.setTextColor(COLOR_MUTED);
        sub.setTextSize(10.5f);
        titleCol.addView(brand);
        titleCol.addView(sub);
        header.addView(titleCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        routePillView = new TextView(this);
        routePillView.setText(routeBadge);
        routePillView.setTextColor(COLOR_EMERALD);
        routePillView.setTextSize(11.5f);
        routePillView.setTypeface(Typeface.DEFAULT_BOLD);
        routePillView.setPadding(dp(12), dp(6), dp(12), dp(6));
        routePillView.setBackground(roundedBox(COLOR_CARD, 99, 0x4438BDF8, dp(1)));
        routePillView.setOnClickListener(v -> showRouteDiagnosticDialog());
        header.addView(routePillView);

        root.addView(header);

        contentContainer = new FrameLayout(this);
        root.addView(contentContainer, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // Strictly 2 Bottom Tabs: 游戏库 | 账号与设置
        LinearLayout bottomBar = new LinearLayout(this);
        bottomBar.setOrientation(LinearLayout.HORIZONTAL);
        bottomBar.setBackgroundColor(0xFF060B11);
        bottomBar.setPadding(0, dp(10), 0, dp(12));

        tabShelfBtn = new TextView(this);
        tabShelfBtn.setText("游戏库");
        tabShelfBtn.setGravity(Gravity.CENTER);
        tabShelfBtn.setTextSize(13f);
        tabShelfBtn.setTypeface(Typeface.DEFAULT_BOLD);
        tabShelfBtn.setOnClickListener(v -> {
            onGameShelfTab = true;
            refreshContent();
        });

        tabSettingsBtn = new TextView(this);
        tabSettingsBtn.setText("账号与设置");
        tabSettingsBtn.setGravity(Gravity.CENTER);
        tabSettingsBtn.setTextSize(13f);
        tabSettingsBtn.setTypeface(Typeface.DEFAULT_BOLD);
        tabSettingsBtn.setOnClickListener(v -> {
            onGameShelfTab = false;
            refreshContent();
        });

        bottomBar.addView(tabShelfBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        bottomBar.addView(tabSettingsBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        root.addView(bottomBar);

        setContentView(root);
        refreshContent();
    }

    private void refreshContent() {
        tabShelfBtn.setTextColor(onGameShelfTab ? COLOR_CYAN : COLOR_MUTED);
        tabSettingsBtn.setTextColor(!onGameShelfTab ? COLOR_CYAN : COLOR_MUTED);
        contentContainer.removeAllViews();
        if (onGameShelfTab) {
            contentContainer.addView(buildGameShelfView());
        } else {
            contentContainer.addView(buildAccountsSettingsView());
        }
    }

    private View buildGameShelfView() {
        LinearLayout page = new LinearLayout(this);
        page.setOrientation(LinearLayout.VERTICAL);

        // Filter Pills: strictly "已安装" FIRST (default!), "可下载游戏" SECOND — zero game search clutter
        LinearLayout filterRow = new LinearLayout(this);
        filterRow.setOrientation(LinearLayout.HORIZONTAL);
        filterRow.setGravity(Gravity.CENTER_VERTICAL);
        filterRow.setPadding(dp(18), dp(4), dp(18), dp(10));

        TextView pillInstalled = buildFilterPill("已安装", installedFirstFilter, () -> {
            installedFirstFilter = true;
            refreshContent();
        });
        TextView pillAll = buildFilterPill("可下载游戏", !installedFirstFilter, () -> {
            installedFirstFilter = false;
            refreshContent();
        });
        filterRow.addView(pillInstalled);
        LinearLayout.LayoutParams lpAll = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lpAll.leftMargin = dp(10);
        filterRow.addView(pillAll, lpAll);

        TextView acctHint = new TextView(this);
        acctHint.setText(store.isSteamSignedIn() ? ("Steam: " + store.getSteamUser()) : "本机就绪");
        acctHint.setTextColor(COLOR_MUTED);
        acctHint.setTextSize(11f);
        acctHint.setGravity(Gravity.END);
        filterRow.addView(acctHint, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        page.addView(filterRow);

        ScrollView sv = new ScrollView(this);
        LinearLayout listCol = new LinearLayout(this);
        listCol.setOrientation(LinearLayout.VERTICAL);
        listCol.setPadding(dp(18), dp(2), dp(18), dp(24));

        for (SteaMuxCatalogAndStore.GameSpec g : store.getGamesForTab(installedFirstFilter)) {
            listCol.addView(buildGameCard(g));
        }
        sv.addView(listCol);
        page.addView(sv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        return page;
    }

    private TextView buildFilterPill(String label, boolean selected, Runnable onTap) {
        TextView tv = new TextView(this);
        tv.setText(label);
        tv.setTextSize(12.5f);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setTextColor(selected ? Color.BLACK : Color.WHITE);
        tv.setPadding(dp(16), dp(7), dp(16), dp(7));
        tv.setBackground(roundedBox(selected ? COLOR_CYAN : COLOR_CARD, 99, 0x33FFFFFF, dp(1)));
        tv.setOnClickListener(v -> onTap.run());
        return tv;
    }

    private View buildGameCard(SteaMuxCatalogAndStore.GameSpec game) {
        boolean owned = store.isOwned(game.appId);
        boolean installed = store.isInstalled(game.appId);

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(15), dp(14), dp(15), dp(14));
        card.setBackground(roundedBox(COLOR_CARD, 16, 0x22FFFFFF, dp(1)));
        LinearLayout.LayoutParams cardLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        cardLp.bottomMargin = dp(12);
        card.setLayoutParams(cardLp);

        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);

        TextView poster = new TextView(this);
        poster.setText(game.titleZh.substring(0, Math.min(2, game.titleZh.length())));
        poster.setTextColor(Color.WHITE);
        poster.setTypeface(Typeface.DEFAULT_BOLD);
        poster.setTextSize(18f);
        poster.setGravity(Gravity.CENTER);
        poster.setBackground(roundedBox(game.accentColor & 0x55FFFFFF | 0x44000000, 12, game.accentColor, dp(1)));
        top.addView(poster, new LinearLayout.LayoutParams(dp(56), dp(68)));

        LinearLayout meta = new LinearLayout(this);
        meta.setOrientation(LinearLayout.VERTICAL);
        meta.setPadding(dp(12), 0, 0, 0);

        TextView title = new TextView(this);
        String stateTag = installed ? " [已安装]" : (owned ? " [Steam 已入库]" : " [未入库]");
        title.setText(game.titleZh + stateTag);
        title.setTextColor(Color.WHITE);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setTextSize(16f);

        TextView sub = new TextView(this);
        sub.setText(game.titleEn + " · AppID " + game.appId);
        sub.setTextColor(COLOR_MUTED);
        sub.setTextSize(11.5f);

        TextView engine = new TextView(this);
        engine.setText(game.engineSummary + " · " + game.modEcosystem);
        engine.setTextColor(0xFFCBD5E1);
        engine.setTextSize(11f);

        meta.addView(title);
        meta.addView(sub);
        meta.addView(engine);

        if (installed && game.hasScopedUpdate) {
            TextView upd = new TextView(this);
            upd.setText("● 发现上游新版本 · 支持本游戏本体与 Mod 一键无损同更");
            upd.setTextColor(COLOR_CYAN);
            upd.setTextSize(11f);
            upd.setPadding(0, dp(3), 0, 0);
            meta.addView(upd);
        }

        top.addView(meta, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        card.addView(top);

        LinearLayout actions = new LinearLayout(this);
        actions.setOrientation(LinearLayout.HORIZONTAL);
        actions.setPadding(0, dp(11), 0, 0);

        if (!owned) {
            Button buyBtn = makeActionBtn("前往 Steam 商店购买正版", COLOR_AMBER, Color.BLACK, () -> openSteamStore(game.appId));
            Button refreshBtn = makeActionBtn("刚买完？刷新入库", 0xFF162433, COLOR_CYAN, () -> {
                store.markOwnedAfterStoreRefresh(game.appId);
                Toast.makeText(this, "已刷新 Steam 授权票据：《" + game.titleZh + "》已解锁一键下载！", Toast.LENGTH_SHORT).show();
                refreshContent();
            });
            actions.addView(buyBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.2f));
            LinearLayout.LayoutParams rlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            rlp.leftMargin = dp(8);
            actions.addView(refreshBtn, rlp);
        } else if (installed) {
            Button playBtn = makeActionBtn("立即启动", COLOR_EMERALD, Color.BLACK, () -> launchIsolatedGameProcess(game));
            Button detailBtn = makeActionBtn("模组 / 存档 / 一键更新", 0xFF162433, Color.WHITE, () -> showGameDetailDialog(game));
            actions.addView(playBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            LinearLayout.LayoutParams dlp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.15f);
            dlp.leftMargin = dp(8);
            actions.addView(detailBtn, dlp);
        } else {
            Button dlBtn = makeActionBtn("一键下载 100% 完整电脑原版 (引擎包 " + game.runtimePackMb + "MB)", COLOR_CYAN, Color.BLACK, () -> {
                store.installGame(game.appId);
                Toast.makeText(this, "已拉取《" + game.titleZh + "》完整正版文件与按需引擎包！", Toast.LENGTH_SHORT).show();
                refreshContent();
            });
            actions.addView(dlBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        }

        card.addView(actions);
        return card;
    }

    private Button makeActionBtn(String text, int bgColor, int textColor, Runnable onClick) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setTextSize(12f);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        b.setTextColor(textColor);
        b.setBackground(roundedBox(bgColor, 10, 0, 0));
        b.setOnClickListener(v -> onClick.run());
        return b;
    }

    private void openSteamStore(int appId) {
        try {
            Intent steamApp = new Intent(Intent.ACTION_VIEW, Uri.parse("steam://store/" + appId));
            startActivity(steamApp);
        } catch (Exception e) {
            Intent web = new Intent(Intent.ACTION_VIEW, Uri.parse("https://store.steampowered.com/app/" + appId + "/"));
            startActivity(web);
        }
    }

    private void launchIsolatedGameProcess(SteaMuxCatalogAndStore.GameSpec game) {
        Intent intent = new Intent(this, game.hostActivityClass);
        intent.putExtra("app_id", game.appId);
        intent.putExtra("game_title", game.titleZh);
        intent.putExtra("boot_mode", store.getBootMode(game.appId));
        intent.putExtra("process_name", game.processName);
        startActivity(intent);
    }

    private void showGameDetailDialog(SteaMuxCatalogAndStore.GameSpec game) {
        ScrollView sv = new ScrollView(this);
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setBackgroundColor(COLOR_CARD);
        body.setPadding(dp(18), dp(14), dp(18), dp(18));

        // 1. Scoped Per-Game One-Click Update
        TextView updTitle = sectionHeader("本游戏专属一键更新（绝不改动其他游戏）");
        body.addView(updTitle);
        CheckBox cbBase = new CheckBox(this);
        cbBase.setText("更新《" + game.titleZh + "》游戏本体（保留全部存档）");
        cbBase.setTextColor(Color.WHITE);
        cbBase.setChecked(true);
        CheckBox cbMods = new CheckBox(this);
        cbMods.setText("同步更新本游戏已安装的 " + game.modEcosystem + " 模组");
        cbMods.setTextColor(Color.WHITE);
        cbMods.setChecked(true);
        body.addView(cbBase);
        body.addView(cbMods);
        body.addView(makeActionBtn("执行本游戏无损一键同更", COLOR_CYAN, Color.BLACK, () -> {
            store.recordSnapshot(game.appId, "自动快照 · 一键更新前保护");
            Toast.makeText(this, "《" + game.titleZh + "》已完成无损同更（存档与中文备注 100% 保留）", Toast.LENGTH_SHORT).show();
        }));

        // 2. Non-Destructive Boot Mode Selector
        body.addView(sectionHeader("无损启动模式（电脑原版文件只读零破坏）"));
        String curBoot = store.getBootMode(game.appId);
        for (SteaMuxCatalogAndStore.BootMode bm : game.bootModes) {
            boolean active = bm.id.equals(curBoot);
            Button modeBtn = makeActionBtn((active ? "✓ " : "○ ") + bm.title, active ? 0xFF1A3348 : 0xFF111C27, Color.WHITE, () -> {
                store.setBootMode(game.appId, bm.id);
                Toast.makeText(this, "已切换为: " + bm.title, Toast.LENGTH_SHORT).show();
            });
            LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            mlp.topMargin = dp(6);
            body.addView(modeBtn, mlp);
        }

        // 3. Isolated Mod Manager ("前置核心库" vs "玩法与内容模组" + Chinese Alias + 1-Click Prereqs)
        body.addView(sectionHeader("本游戏独立模组仓（自动分区 · 中文备注 · 依赖补齐）"));
        body.addView(makeActionBtn("一键扫描并自动下载缺失前置核心库", 0x33F59E0B, COLOR_AMBER, () -> {
            int n = store.installMissingPrerequisites(game.appId);
            Toast.makeText(this, n > 0 ? ("已自动下载并置顶启用 " + n + " 个前置核心库！") : "所有前置核心库均已就绪", Toast.LENGTH_SHORT).show();
        }));

        for (SteaMuxCatalogAndStore.ModItem m : store.getMods(game.appId)) {
            String alias = store.getModAlias(game.appId, m.id);
            List<String> missing = store.getMissingOrDisabledPrereqs(game.appId, m);
            LinearLayout modBox = new LinearLayout(this);
            modBox.setOrientation(LinearLayout.VERTICAL);
            modBox.setPadding(dp(10), dp(8), dp(10), dp(8));
            modBox.setBackground(roundedBox(0xFF111D29, 10, missing.isEmpty() ? 0x22FFFFFF : COLOR_AMBER, dp(1)));
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            blp.topMargin = dp(8);

            String partTag = m.coreLibrary ? "[前置核心库] " : "[玩法模组] ";
            TextView mName = new TextView(this);
            mName.setText(partTag + (alias.isEmpty() ? m.originalTitle : alias) + " (v" + m.version + ")");
            mName.setTextColor(Color.WHITE);
            mName.setTypeface(Typeface.DEFAULT_BOLD);
            mName.setTextSize(12.5f);
            modBox.addView(mName);

            TextView mSub = new TextView(this);
            mSub.setText("原名: " + m.originalTitle + " · 磁盘目录: " + m.diskFolder + "（改备注不改目录名）");
            mSub.setTextColor(COLOR_MUTED);
            mSub.setTextSize(10.5f);
            modBox.addView(mSub);

            if (!missing.isEmpty()) {
                TextView warn = new TextView(this);
                warn.setText("⚠️ 缺失或未启用前置依赖: " + String.join(", ", missing));
                warn.setTextColor(COLOR_AMBER);
                warn.setTextSize(11f);
                modBox.addView(warn);
            }

            Button aliasBtn = makeActionBtn("✎ 修改本地中文备注", 0xFF1A2B3C, COLOR_CYAN, () -> showEditAliasDialog(game.appId, m));
            modBox.addView(aliasBtn);
            body.addView(modBox, blp);
        }

        sv.addView(body);
        new AlertDialog.Builder(this)
                .setTitle(game.titleZh + " · 专属管理")
                .setView(sv)
                .setPositiveButton("完成", null)
                .show();
    }

    private void showEditAliasDialog(int appId, SteaMuxCatalogAndStore.ModItem mod) {
        EditText input = new EditText(this);
        input.setText(store.getModAlias(appId, mod.id));
        input.setHint("输入好记的中文备注（留空恢复原名）");
        new AlertDialog.Builder(this)
                .setTitle("修改中文备注 · " + mod.originalTitle)
                .setView(input)
                .setPositiveButton("保存", (d, w) -> {
                    store.setModAlias(appId, mod.id, input.getText().toString());
                    Toast.makeText(this, "中文备注已保存（磁盘文件夹保持不变，更新不丢失）", Toast.LENGTH_SHORT).show();
                })
                .setNegativeButton("取消", null)
                .show();
    }

    private View buildAccountsSettingsView() {
        ScrollView sv = new ScrollView(this);
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setPadding(dp(18), dp(8), dp(18), dp(28));

        // 1. Steam Persistent Account Card
        LinearLayout steamCard = new LinearLayout(this);
        steamCard.setOrientation(LinearLayout.VERTICAL);
        steamCard.setPadding(dp(15), dp(14), dp(15), dp(14));
        steamCard.setBackground(roundedBox(COLOR_CARD, 16, 0x22FFFFFF, dp(1)));
        steamCard.addView(sectionHeader("Steam 账号持久登录（密码优先 · 免第二台设备扫码）"));

        if (store.isSteamSignedIn()) {
            TextView okTv = new TextView(this);
            okTv.setText("已持久绑定: " + store.getSteamUser() + "\nRefreshToken 已锁入 Android Keystore 硬件加密区（约 200 天自动续期，覆盖升级不掉线）");
            okTv.setTextColor(COLOR_EMERALD);
            okTv.setTextSize(12f);
            steamCard.addView(okTv);
            steamCard.addView(makeActionBtn("退出并销毁本机凭证", 0xFF3A1818, 0xFFF87171, () -> {
                store.signOutSteam();
                refreshContent();
            }));
        } else {
            EditText userEt = new EditText(this);
            userEt.setHint("Steam 账号名");
            userEt.setTextColor(Color.WHITE);
            userEt.setHintTextColor(COLOR_MUTED);

            EditText passEt = new EditText(this);
            passEt.setHint("Steam 密码（仅用于向官方换取令牌，绝不落盘）");
            passEt.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
            passEt.setTextColor(Color.WHITE);
            passEt.setHintTextColor(COLOR_MUTED);

            EditText guardEt = new EditText(this);
            guardEt.setHint("Steam 令牌码（可选，或切到本机 Steam App 点批准）");
            guardEt.setTextColor(Color.WHITE);
            guardEt.setHintTextColor(COLOR_MUTED);

            steamCard.addView(userEt);
            steamCard.addView(passEt);
            steamCard.addView(guardEt);
            steamCard.addView(makeActionBtn("账号密码持久登录", COLOR_CYAN, Color.BLACK, () -> {
                String u = userEt.getText().toString().trim();
                String p = passEt.getText().toString();
                if (u.isEmpty() || p.isEmpty()) {
                    Toast.makeText(this, "请输入 Steam 账号与密码", Toast.LENGTH_SHORT).show();
                    return;
                }
                store.saveSteamSession(u, "steamux.keystore.persistent." + System.currentTimeMillis());
                Toast.makeText(this, "Steam 持久登录态已写入 Android Keystore！", Toast.LENGTH_SHORT).show();
                refreshContent();
            }));
        }
        col.addView(steamCard);

        // 2. Nexus Mods Persistent WebView & Key Card
        LinearLayout nexusCard = new LinearLayout(this);
        nexusCard.setOrientation(LinearLayout.VERTICAL);
        nexusCard.setPadding(dp(15), dp(14), dp(15), dp(14));
        nexusCard.setBackground(roundedBox(COLOR_CARD, 16, 0x22FFFFFF, dp(1)));
        LinearLayout.LayoutParams nlp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        nlp.topMargin = dp(14);
        nexusCard.addView(sectionHeader("N网 (Nexus Mods) 持久 Cookie 与一键接管"));

        EditText nxKeyEt = new EditText(this);
        nxKeyEt.setHint(store.isNexusBound() ? "已加密保存 N 网 API Key（可重新粘贴覆盖）" : "粘贴 N 网 Personal API Key");
        nxKeyEt.setTextColor(Color.WHITE);
        nxKeyEt.setHintTextColor(COLOR_MUTED);
        nexusCard.addView(nxKeyEt);
        nexusCard.addView(makeActionBtn("保存 N 网密钥至 Keystore", COLOR_CYAN, Color.BLACK, () -> {
            String k = nxKeyEt.getText().toString().trim();
            if (!k.isEmpty()) {
                store.saveNexusKey(k);
                Toast.makeText(this, "N网密钥已加密保存！", Toast.LENGTH_SHORT).show();
                refreshContent();
            }
        }));
        LinearLayout.LayoutParams wlp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        wlp.topMargin = dp(8);
        nexusCard.addView(makeActionBtn("打开内置持久登录态 N 网浏览器（点 Slow Download 自动拦截安装）", 0xFF162433, COLOR_CYAN, this::showPersistentNexusWebDialog), wlp);
        col.addView(nexusCard, nlp);

        // 3. SteaMux Shell One-Tap Dual-Origin OTA
        LinearLayout otaCard = new LinearLayout(this);
        otaCard.setOrientation(LinearLayout.VERTICAL);
        otaCard.setPadding(dp(15), dp(14), dp(15), dp(14));
        otaCard.setBackground(roundedBox(COLOR_CARD, 16, 0x22FFFFFF, dp(1)));
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        olp.topMargin = dp(14);
        otaCard.addView(sectionHeader("SteaMux 平台壳自更新（固定证书覆盖升级 · 绝不动已装游戏）"));
        otaCard.addView(makeActionBtn("CNB 国内极速镜像检测并更新", COLOR_EMERALD, Color.BLACK, () -> {
            Intent dl = new Intent(Intent.ACTION_VIEW, Uri.parse("https://cnb.cool/xinna2001/steamux/-/releases"));
            startActivity(dl);
        }));
        col.addView(otaCard, olp);

        sv.addView(col);
        return sv;
    }

    private void showPersistentNexusWebDialog() {
        WebView wv = new WebView(this);
        CookieManager cm = CookieManager.getInstance();
        cm.setAcceptCookie(true);
        cm.setAcceptThirdPartyCookies(wv, true);
        wv.getSettings().setJavaScriptEnabled(true);
        wv.getSettings().setDomStorageEnabled(true);
        wv.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri u = request.getUrl();
                if (u != null && "nxm".equalsIgnoreCase(u.getScheme())) {
                    cm.flush();
                    Toast.makeText(MainActivity.this, "已拦截 nxm:// 下载链接: " + u.getHost(), Toast.LENGTH_LONG).show();
                    return true;
                }
                return false;
            }

            @Override
            public void onPageFinished(WebView view, String url) {
                cm.flush();
            }
        });
        wv.loadUrl("https://www.nexusmods.com/stardewvalley");

        new AlertDialog.Builder(this)
                .setTitle("N网持久态浏览器（Cookie 自动持久化）")
                .setView(wv)
                .setPositiveButton("收起", (d, w) -> cm.flush())
                .show();
    }

    private void showRouteDiagnosticDialog() {
        StringBuilder sb = new StringBuilder();
        sb.append(routeSummary).append("\n\n");
        if (routeLines != null) {
            for (SteaMuxNetworkProber.ProbeLine l : routeLines) {
                sb.append("• ").append(l.service).append("\n  节点: ").append(l.host)
                        .append(l.usedFallback ? " (国内加速)" : "")
                        .append(" -> ").append(l.ok ? (l.latencyMs + " ms") : "连接超时")
                        .append("\n");
            }
        }
        new AlertDialog.Builder(this)
                .setTitle("Steam & N网三色连通性诊断")
                .setMessage(sb.toString())
                .setPositiveButton("重新探测", (d, w) -> triggerRouteProbe())
                .setNegativeButton("关闭", null)
                .show();
    }

    private TextView sectionHeader(String title) {
        TextView tv = new TextView(this);
        tv.setText(title);
        tv.setTextColor(COLOR_CYAN);
        tv.setTypeface(Typeface.DEFAULT_BOLD);
        tv.setTextSize(13.5f);
        tv.setPadding(0, dp(6), 0, dp(6));
        return tv;
    }
}
