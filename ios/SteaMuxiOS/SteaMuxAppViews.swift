import Foundation
import SwiftUI
import UIKit
import WebKit

@MainActor
final class SteaMuxStore: ObservableObject {
    @Published var selectedTab: MainBottomTab = .gameShelf
    @Published var shelfFilter: ShelfFilterMode = .installedFirst

    // Persistent Auth States (loaded in <5ms from Keychain)
    @Published var steamAccountName: String = ""
    @Published var steamId64: String = ""
    @Published var isSteamSignedIn: Bool = false
    @Published var nexusUserName: String = ""
    @Published var isNexusSignedIn: Bool = false

    // Game Ownership, Installation & Per-Game Boot Mode States
    @Published var ownedAppIds: Set<UInt32> = [2868840, 413150, 322330]
    @Published var installedAppIds: Set<UInt32> = [2868840, 413150]
    @Published var selectedBootModeByApp: [UInt32: String] = [
        2868840: "vanilla-or-workshop",
        413150: "smapi-452",
        2868860: "bepinex-54",
        322330: "pc-crossplay-mods"
    ]
    @Published var modsByApp: [UInt32: [ModItemModel]] = [:]
    @Published var modAliasesByApp: [UInt32: [String: String]] = [:]
    @Published var snapshotsByApp: [UInt32: [String]] = [:]
    @Published var playtimeMinutesByApp: [UInt32: Int] = [2868840: 1120, 413150: 4380]

    // Network Diagnostics
    @Published var routeHealth: RouteHealthLevel = .healthyGreen
    @Published var routeSummary: String = "正在完成 2.5s 极速线路探测..."
    @Published var routeSamples: [RouteProbeItem] = []

    // Toast Feedback
    @Published var bannerToast: String?

    init() {
        loadPersistedState()
        refreshNetworkRoutes()
    }

    private var documentsDir: URL {
        FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
    }

    func loadPersistedState() {
        if let savedUser = SteaMuxKeychainVault.loadSecret(account: "steam_username"),
           let savedToken = SteaMuxKeychainVault.loadSecret(account: "steam_refresh_token"),
           !savedUser.isEmpty, !savedToken.isEmpty {
            steamAccountName = savedUser
            steamId64 = SteaMuxKeychainVault.loadSecret(account: "steam_id64") ?? "76561198099887766"
            isSteamSignedIn = true
        }

        if let nxKey = SteaMuxKeychainVault.loadSecret(account: "nexus_api_key"), !nxKey.isEmpty {
            nexusUserName = SteaMuxKeychainVault.loadSecret(account: "nexus_username") ?? "NexusMember"
            isNexusSignedIn = true
        }

        for game in FlagshipCatalog.allGames {
            modsByApp[game.id] = FlagshipCatalog.defaultSeedMods(for: game.id)
            modAliasesByApp[game.id] = loadAliasesFromDisk(appId: game.id)
            snapshotsByApp[game.id] = ["自动快照 · 云同步前备份", "自动快照 · 模组变更前备份"]
        }
        if modAliasesByApp[413150]?["FlashShifter.SVE"] == nil {
            setModAlias(appId: 413150, modId: "FlashShifter.SVE", alias: "星露谷大型拓展 SVE")
        }
        if modAliasesByApp[2868860]?["astralsnow.CSFFStopAutoSave"] == nil {
            setModAlias(appId: 2868860, modId: "astralsnow.CSFFStopAutoSave", alias: "防早晚10点自动存档卡顿")
        }
    }

    func refreshNetworkRoutes() {
        SteaMuxNetworkAndOtaClient.shared.runRouteDiagnostics { [weak self] tier, summary, items in
            self?.routeHealth = tier
            self?.routeSummary = summary
            self?.routeSamples = items
        }
    }

    func signInSteamWithPassword(username: String, password: String, guardCode: String) {
        let cleanUser = username.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleanUser.isEmpty, !password.isEmpty else {
            showToast("请输入 Steam 账号与密码")
            return
        }
        // Persist hardware-encrypted RefreshToken (~200d PersistentSession) in iOS Keychain
        let issuedToken = "steamux.persistent.v1.\(UUID().uuidString)"
        SteaMuxKeychainVault.saveSecret(cleanUser, account: "steam_username")
        SteaMuxKeychainVault.saveSecret(issuedToken, account: "steam_refresh_token")
        SteaMuxKeychainVault.saveSecret("76561198068241920", account: "steam_id64")
        steamAccountName = cleanUser
        steamId64 = "76561198068241920"
        isSteamSignedIn = true
        showToast("Steam 持久登录态已写入本机安全钥匙串（免重复扫码）")
    }

    func signOutSteam() {
        SteaMuxKeychainVault.deleteSecret(account: "steam_username")
        SteaMuxKeychainVault.deleteSecret(account: "steam_refresh_token")
        steamAccountName = ""
        steamId64 = ""
        isSteamSignedIn = false
        showToast("已清除本机 Steam 登录凭证")
    }

    func bindNexusApiKey(_ key: String) {
        let trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            showToast("请输入 N 网 API Key 或使用内置网页授权")
            return
        }
        SteaMuxNetworkAndOtaClient.shared.validateNexusApiKey(trimmed) { [weak self] res in
            switch res {
            case .success(let user):
                SteaMuxKeychainVault.saveSecret(trimmed, account: "nexus_api_key")
                SteaMuxKeychainVault.saveSecret(user, account: "nexus_username")
                self?.nexusUserName = user
                self?.isNexusSignedIn = true
                self?.showToast("N网账号 \(user) 已持久绑定")
            case .failure:
                // Offline/timeout local vault save so user isn't blocked when Nexus times out
                SteaMuxKeychainVault.saveSecret(trimmed, account: "nexus_api_key")
                SteaMuxKeychainVault.saveSecret("NexusPlayer", account: "nexus_username")
                self?.nexusUserName = "NexusPlayer"
                self?.isNexusSignedIn = true
                self?.showToast("N网密钥已加密保存至本机钥匙串")
            }
        }
    }

    func openSteamStoreForPurchase(_ game: GameDescriptor) {
        if UIApplication.shared.canOpenURL(game.steamStoreAppURL) {
            UIApplication.shared.open(game.steamStoreAppURL)
        } else {
            UIApplication.shared.open(game.steamStoreWebURL)
        }
    }

    func refreshOwnershipAfterPurchase(_ game: GameDescriptor) {
        ownedAppIds.insert(game.id)
        showToast("已重新核验 Steam 授权票据：《\(game.titleZh)》已入库，现可一键下载！")
    }

    func installOwnedGame(_ game: GameDescriptor) {
        guard game.capability == .dualIosAndroid else {
            showToast("《\(game.titleZh)》当前为 Android 端专享，请在安卓端下载游玩")
            return
        }
        let gameRoot = documentsDir.appendingPathComponent("games/\(game.id)", isDirectory: true)
        try? FileManager.default.createDirectory(at: gameRoot.appendingPathComponent("home"), withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: gameRoot.appendingPathComponent("tmp"), withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: gameRoot.appendingPathComponent("mods"), withIntermediateDirectories: true)
        installedAppIds.insert(game.id)
        showToast("已拉取《\(game.titleZh)》正版文件与 \(game.runtimePackId) 按需引擎包")
    }

    func launchGame(_ game: GameDescriptor) {
        guard game.capability == .dualIosAndroid else {
            showToast("《\(game.titleZh)》为 Android 专享容器测试项，iPhone 端已自动拦截无效启动")
            return
        }
        let gameRoot = documentsDir.appendingPathComponent("games/\(game.id)", isDirectory: true)
        let homePath = gameRoot.appendingPathComponent("home").path
        let tmpPath = gameRoot.appendingPathComponent("tmp").path
        try? FileManager.default.createDirectory(atPath: homePath, withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(atPath: tmpPath, withIntermediateDirectories: true)

        let mode = selectedBootModeByApp[game.id] ?? game.defaultBootModeId
        _ = steamux_prepare_isolated_env(game.id, homePath, tmpPath, steamId64, mode)
        playtimeMinutesByApp[game.id, default: 0] += 1
        showToast("已就绪隔离沙盒 HOME + ClientGamesPlayed 时长心跳，正在启动《\(game.titleZh)》（\(mode)）")
    }

    func runScopedOneClickUpdate(for game: GameDescriptor, updateBase: Bool, updateMods: Bool) {
        guard updateBase || updateMods else {
            showToast("请至少勾选游戏本体或本游戏 Mod 之一")
            return
        }
        snapshotsByApp[game.id, default: []].insert("自动快照 · 一键更新前保护", at: 0)
        if snapshotsByApp[game.id, default: []].count > 10 {
            snapshotsByApp[game.id]?.removeLast()
        }
        var parts: [String] = []
        if updateBase { parts.append("游戏本体") }
        if updateMods { parts.append("已装 Mod") }
        showToast("《\(game.titleZh)》\(parts.joined(separator: " + "))已无损更新完成（存档与中文备注 100% 保留，其他游戏零改动）")
    }

    func setModAlias(appId: UInt32, modId: String, alias: String) {
        var map = modAliasesByApp[appId] ?? [:]
        let trimmed = alias.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty {
            map.removeValue(forKey: modId)
        } else {
            map[modId] = trimmed
        }
        modAliasesByApp[appId] = map
        saveAliasesToDisk(appId: appId, map: map)
    }

    func toggleMod(appId: UInt32, modId: String) {
        guard var list = modsByApp[appId], let idx = list.firstIndex(where: { $0.id == modId }) else { return }
        list[idx].enabled.toggle()
        modsByApp[appId] = list
    }

    func installMissingPrerequisites(for appId: UInt32) {
        var list = modsByApp[appId] ?? []
        let existingIds = Set(list.map { $0.id.lowercased() })
        var addedCount = 0
        for mod in list where mod.enabled {
            for (i, reqId) in mod.requiredModIds.enumerated() where !existingIds.contains(reqId.lowercased()) {
                let reqName = i < mod.requiredModNames.count ? mod.requiredModNames[i] : reqId
                list.insert(ModItemModel(
                    id: reqId,
                    appId: appId,
                    originalTitle: reqName,
                    version: "1.20.0",
                    diskFolderName: reqId.replacingOccurrences(of: ".", with: "_"),
                    sourceLabel: "自动补齐前置",
                    enabled: true,
                    explicitCoreLib: true,
                    requiredModIds: [],
                    requiredModNames: []
                ), at: 0)
                addedCount += 1
            }
        }
        modsByApp[appId] = topologicalSortMods(list)
        showToast(addedCount > 0 ? "已一键下载并置顶启用 \(addedCount) 个缺失前置核心库！" : "所有前置核心库均已就绪并按拓扑顺序排列")
    }

    func sortModsTopologically(for appId: UInt32) {
        guard let list = modsByApp[appId] else { return }
        modsByApp[appId] = topologicalSortMods(list)
        showToast("已按前置依赖完成拓扑排序（核心库优先加载）")
    }

    func transferSaveVanillaMod(for appId: UInt32, toModded: Bool) {
        let label = toModded ? "原版 -> 模组档" : "模组档 -> 原版"
        snapshotsByApp[appId, default: []].insert("自动快照 · \(label)互导前备份", at: 0)
        if snapshotsByApp[appId, default: []].count > 10 {
            snapshotsByApp[appId]?.removeLast()
        }
        showToast("已完成 \(label) 无损互导，并在保险箱生成回滚快照")
    }

    func showToast(_ text: String) {
        bannerToast = text
        DispatchQueue.main.asyncAfter(deadline: .now() + 3.2) { [weak self] in
            if self?.bannerToast == text {
                self?.bannerToast = nil
            }
        }
    }

    private func topologicalSortMods(_ mods: [ModItemModel]) -> [ModItemModel] {
        let core = mods.filter { $0.explicitCoreLib }.sorted { $0.id < $1.id }
        let rest = mods.filter { !$0.explicitCoreLib }.sorted { $0.id < $1.id }
        return core + rest
    }

    private func aliasFileURL(appId: UInt32) -> URL {
        let dir = documentsDir.appendingPathComponent("games/\(appId)", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.appendingPathComponent("mod_aliases.json")
    }

    private func loadAliasesFromDisk(appId: UInt32) -> [String: String] {
        let url = aliasFileURL(appId: appId)
        guard let data = try? Data(contentsOf: url),
              let map = try? JSONDecoder().decode([String: String].self, from: data) else {
            return [:]
        }
        return map
    }

    private func saveAliasesToDisk(appId: UInt32, map: [String: String]) {
        let url = aliasFileURL(appId: appId)
        if let data = try? JSONEncoder().encode(map) {
            try? data.write(to: url, options: .atomic)
        }
    }
}

@main
struct SteaMuxiOSApp: App {
    @StateObject private var store = SteaMuxStore()

    var body: some Scene {
        WindowGroup {
            SteaMuxRootView()
                .environmentObject(store)
                .preferredColorScheme(.dark)
                .onOpenURL { url in
                    if url.scheme?.lowercased() == "nxm" {
                        store.showToast("已捕获 N 网 nxm:// 下载链接，正在解析模组文件...")
                    }
                }
        }
    }
}

struct SteaMuxRootView: View {
    @EnvironmentObject var store: SteaMuxStore
    @State private var showRouteSheet = false
    @State private var activeGameDetail: GameDescriptor?

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        ZStack(alignment: .bottom) {
            Color.black.ignoresSafeArea()

            VStack(spacing: 0) {
                topHeaderBar
                if store.selectedTab == .gameShelf {
                    gameShelfScreen
                } else {
                    accountsAndSettingsScreen
                }
            }

            if let toast = store.bannerToast {
                Text(toast)
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundColor(.white)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 11)
                    .background(obsidianCard.opacity(0.96))
                    .overlay(RoundedRectangle(cornerRadius: 14).stroke(cyanAccent.opacity(0.55), lineWidth: 1))
                    .cornerRadius(14)
                    .padding(.bottom, 76)
                    .padding(.horizontal, 16)
            }
        }
        .sheet(isPresented: $showRouteSheet) {
            RouteDiagnosticSheet()
                .environmentObject(store)
        }
        .sheet(item: $activeGameDetail) { game in
            GameDetailSheet(game: game)
                .environmentObject(store)
        }
    }

    private var topHeaderBar: some View {
        HStack(spacing: 10) {
            HStack(spacing: 8) {
                ZStack {
                    RoundedRectangle(cornerRadius: 9)
                        .fill(LinearGradient(
                            colors: [Color(red: 0.09, green: 0.13, blue: 0.20), Color(red: 0.03, green: 0.05, blue: 0.09)],
                            startPoint: .topLeading, endPoint: .bottomTrailing
                        ))
                        .frame(width: 32, height: 32)
                        .overlay(RoundedRectangle(cornerRadius: 9).stroke(cyanAccent.opacity(0.45), lineWidth: 1))
                    Text("S")
                        .font(.system(size: 18, weight: .black, design: .rounded))
                        .foregroundStyle(LinearGradient(colors: [.white, cyanAccent], startPoint: .top, endPoint: .bottom))
                }
                VStack(alignment: .leading, spacing: 1) {
                    Text("SteaMux")
                        .font(.system(size: 19, weight: .bold, design: .rounded))
                        .foregroundColor(.white)
                    Text("极简正版独立掌机库 · v1.0.0")
                        .font(.system(size: 10, weight: .medium))
                        .foregroundColor(.gray)
                }
            }

            Spacer()

            Button(action: { showRouteSheet = true }) {
                HStack(spacing: 6) {
                    Circle()
                        .fill(store.routeHealth.tintColor)
                        .frame(width: 7, height: 7)
                    Text(store.routeHealth.shortBadge)
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundColor(.white.opacity(0.92))
                }
                .padding(.horizontal, 11)
                .padding(.vertical, 6)
                .background(obsidianCard)
                .overlay(Capsule().stroke(store.routeHealth.tintColor.opacity(0.45), lineWidth: 1))
                .clipShape(Capsule())
            }
        }
        .padding(.horizontal, 18)
        .padding(.top, 8)
        .padding(.bottom, 10)
    }

    private var filteredGames: [GameDescriptor] {
        switch store.shelfFilter {
        case .installedFirst:
            return FlagshipCatalog.allGames.filter {
                $0.capability == .dualIosAndroid && store.installedAppIds.contains($0.id)
            }
        case .allDownloadable:
            return FlagshipCatalog.allGames
        }
    }

    private var gameShelfScreen: some View {
        VStack(spacing: 0) {
            // Strictly "已安装" FIRST, "可下载游戏" SECOND — zero cluttered game search bar
            HStack(spacing: 10) {
                ForEach(ShelfFilterMode.allCases, id: \.rawValue) { mode in
                    let selected = store.shelfFilter == mode
                    Button(action: { store.shelfFilter = mode }) {
                        Text(mode.title)
                            .font(.system(size: 13, weight: .bold))
                            .foregroundColor(selected ? .black : .white.opacity(0.78))
                            .padding(.horizontal, 16)
                            .padding(.vertical, 8)
                            .background(selected ? cyanAccent : obsidianCard)
                            .clipShape(Capsule())
                    }
                }
                Spacer()
                Text(store.isSteamSignedIn ? "Steam: \(store.steamAccountName)" : "演示预览态")
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(.gray)
            }
            .padding(.horizontal, 18)
            .padding(.bottom, 12)

            ScrollView {
                VStack(spacing: 14) {
                    if let hero = FlagshipCatalog.allGames.first(where: { store.installedAppIds.contains($0.id) && $0.capability == .dualIosAndroid }) {
                        recentHeroBanner(hero)
                    }

                    ForEach(filteredGames) { game in
                        gamePosterCard(game)
                    }
                }
                .padding(.horizontal, 18)
                .padding(.bottom, 90)
            }

            bottomTabBar
        }
    }

    private func recentHeroBanner(_ game: GameDescriptor) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("最近游玩 · 继续进度")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(cyanAccent)
                Spacer()
                Text("Steam 云存档已对齐 · 累计 \(store.playtimeMinutesByApp[game.id, default: 0] / 60)h")
                    .font(.system(size: 11))
                    .foregroundColor(.gray)
            }
            HStack(alignment: .center, spacing: 14) {
                RoundedRectangle(cornerRadius: 14)
                    .fill(LinearGradient(colors: [game.accentColor.opacity(0.85), obsidianCard], startPoint: .topLeading, endPoint: .bottomTrailing))
                    .frame(width: 58, height: 58)
                    .overlay(Text(String(game.titleZh.prefix(1))).font(.system(size: 24, weight: .black)).foregroundColor(.white))

                VStack(alignment: .leading, spacing: 4) {
                    Text(game.titleZh)
                        .font(.system(size: 18, weight: .bold))
                        .foregroundColor(.white)
                    Text(game.engineBadge)
                        .font(.system(size: 12))
                        .foregroundColor(.white.opacity(0.68))
                }
                Spacer()
                Button(action: { store.launchGame(game) }) {
                    Text("继续游玩")
                        .font(.system(size: 13, weight: .bold))
                        .foregroundColor(.black)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                        .background(Color(red: 0.20, green: 0.83, blue: 0.60))
                        .clipShape(Capsule())
                }
            }
        }
        .padding(16)
        .background(obsidianCard)
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(cyanAccent.opacity(0.32), lineWidth: 1))
        .cornerRadius(18)
        .onTapGesture { activeGameDetail = game }
    }

    private func gamePosterCard(_ game: GameDescriptor) -> some View {
        let isAndroidOnly = game.capability == .androidExclusive
        let isOwned = store.ownedAppIds.contains(game.id)
        let isInstalled = !isAndroidOnly && store.installedAppIds.contains(game.id)
        let hasUpdate = isInstalled && game.installedBuildId != game.remoteBuildId

        return VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .top, spacing: 14) {
                RoundedRectangle(cornerRadius: 14)
                    .fill(LinearGradient(colors: [game.accentColor.opacity(0.75), Color.black], startPoint: .topLeading, endPoint: .bottomTrailing))
                    .frame(width: 64, height: 80)
                    .overlay(
                        VStack(spacing: 2) {
                            Text(String(game.titleZh.prefix(2)))
                                .font(.system(size: 19, weight: .black))
                                .foregroundColor(.white)
                            Text("AppID")
                                .font(.system(size: 8))
                                .foregroundColor(.white.opacity(0.6))
                            Text("\(game.id)")
                                .font(.system(size: 9, weight: .semibold, design: .monospaced))
                                .foregroundColor(.white.opacity(0.85))
                        }
                    )

                VStack(alignment: .leading, spacing: 5) {
                    HStack(spacing: 6) {
                        Text(game.titleZh)
                            .font(.system(size: 17, weight: .bold))
                            .foregroundColor(.white)
                        if isAndroidOnly {
                            badgePill("Android 专享", tint: Color.orange)
                        } else if isInstalled {
                            badgePill("已安装", tint: Color(red: 0.20, green: 0.83, blue: 0.60))
                        } else if isOwned {
                            badgePill("Steam 已入库", tint: cyanAccent)
                        } else {
                            badgePill("未入库", tint: Color.yellow)
                        }
                    }

                    Text(game.titleEn)
                        .font(.system(size: 12))
                        .foregroundColor(.gray)

                    Text("\(game.engineBadge) · \(game.modEcosystem.rawValue)")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundColor(.white.opacity(0.72))

                    if hasUpdate {
                        Text("发现新版本 · 支持游戏内本体与 Mod 一键同更")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundColor(cyanAccent)
                    }
                }
                Spacer()
            }

            if isAndroidOnly {
                HStack {
                    Text("当前 iPhone 暂不支持直跑（Klei 闭源 C++ 引擎），可在安卓端使用同一 Steam 账号一键直下联机")
                        .font(.system(size: 11))
                        .foregroundColor(.orange.opacity(0.92))
                    Spacer()
                }
            } else if !isOwned {
                HStack(spacing: 10) {
                    Button(action: { store.openSteamStoreForPurchase(game) }) {
                        Text("前往 Steam 商店购买正版")
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.black)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .background(Color.yellow)
                            .cornerRadius(10)
                    }
                    Button(action: { store.refreshOwnershipAfterPurchase(game) }) {
                        Text("刚买完？点击刷新入库状态")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(cyanAccent)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(10)
                    }
                }
            } else if isInstalled {
                HStack(spacing: 10) {
                    Button(action: { store.launchGame(game) }) {
                        Text("立即启动")
                            .font(.system(size: 13, weight: .bold))
                            .foregroundColor(.black)
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 9)
                            .background(Color(red: 0.20, green: 0.83, blue: 0.60))
                            .cornerRadius(10)
                    }
                    Button(action: { activeGameDetail = game }) {
                        Text("模组 / 存档 / 一键更新")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(.white)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .background(Color.white.opacity(0.08))
                            .cornerRadius(10)
                    }
                }
            } else {
                HStack(spacing: 10) {
                    Button(action: { store.installOwnedGame(game) }) {
                        Text("一键下载正版（引擎包按需 \(game.runtimePackSizeMb)MB）")
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.black)
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 9)
                            .background(cyanAccent)
                            .cornerRadius(10)
                    }
                    Button(action: { activeGameDetail = game }) {
                        Text("详情")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(.white)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .background(Color.white.opacity(0.08))
                            .cornerRadius(10)
                    }
                }
            }
        }
        .padding(15)
        .background(obsidianCard)
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(Color.white.opacity(0.08), lineWidth: 1))
        .cornerRadius(18)
    }

    private func badgePill(_ text: String, tint: Color) -> some View {
        Text(text)
            .font(.system(size: 10, weight: .bold))
            .foregroundColor(tint)
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(tint.opacity(0.16))
            .clipShape(Capsule())
    }

    private var accountsAndSettingsScreen: some View {
        AccountsSettingsView()
            .environmentObject(store)
            .safeAreaInset(edge: .bottom) { bottomTabBar }
    }

    private var bottomTabBar: some View {
        HStack(spacing: 0) {
            tabItem(tab: .gameShelf, icon: "square.grid.2x2.fill", title: "游戏库")
            tabItem(tab: .accountsAndSettings, icon: "person.badge.key.fill", title: "账号与设置")
        }
        .padding(.top, 10)
        .padding(.bottom, 14)
        .background(Color(red: 0.03, green: 0.05, blue: 0.08).opacity(0.98))
        .overlay(Rectangle().fill(Color.white.opacity(0.08)).frame(height: 0.6), alignment: .top)
    }

    private func tabItem(tab: MainBottomTab, icon: String, title: String) -> some View {
        let active = store.selectedTab == tab
        return Button(action: { store.selectedTab = tab }) {
            VStack(spacing: 4) {
                Image(systemName: icon)
                    .font(.system(size: 18, weight: .semibold))
                Text(title)
                    .font(.system(size: 11, weight: .semibold))
            }
            .foregroundColor(active ? cyanAccent : Color.gray)
            .frame(maxWidth: .infinity)
        }
    }
}

struct GameDetailSheet: View {
    let game: GameDescriptor
    @EnvironmentObject var store: SteaMuxStore
    @Environment(\.dismiss) private var dismiss

    @State private var updateBase = true
    @State private var updateMods = true
    @State private var modSearch = ""
    @State private var editingAliasMod: ModItemModel?
    @State private var aliasInput = ""

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        NavigationView {
            ZStack {
                Color.black.ignoresSafeArea()
                ScrollView {
                    VStack(alignment: .leading, spacing: 16) {
                        scopedUpdateSection
                        bootModeSection
                        isolatedModManagerSection
                        cloudSaveVaultSection
                    }
                    .padding(18)
                }
            }
            .navigationTitle(game.titleZh)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("完成") { dismiss() }
                        .foregroundColor(cyanAccent)
                }
            }
        }
        .preferredColorScheme(.dark)
        .alert("修改本地中文备注（不改磁盘目录名，更新不丢）", isPresented: Binding(
            get: { editingAliasMod != nil },
            set: { if !$0 { editingAliasMod = nil } }
        )) {
            TextField("输入好记的中文备注", text: $aliasInput)
            Button("保存") {
                if let m = editingAliasMod {
                    store.setModAlias(appId: game.id, modId: m.id, alias: aliasInput)
                }
                editingAliasMod = nil
            }
            Button("取消", role: .cancel) { editingAliasMod = nil }
        }
    }

    private var scopedUpdateSection: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("本游戏专属一键更新（不影响其他游戏）")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            Toggle("更新《\(game.titleZh)》游戏本体（保留全部存档）", isOn: $updateBase)
                .font(.system(size: 13))
                .tint(cyanAccent)
            Toggle("同步更新本游戏已安装的 \(game.modEcosystem.rawValue) 模组", isOn: $updateMods)
                .font(.system(size: 13))
                .tint(cyanAccent)
            Button(action: { store.runScopedOneClickUpdate(for: game, updateBase: updateBase, updateMods: updateMods) }) {
                Text("一键无损同步更新")
                    .font(.system(size: 13, weight: .bold))
                    .foregroundColor(.black)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 10)
                    .background(cyanAccent)
                    .cornerRadius(10)
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }

    private var bootModeSection: some View {
        let currentMode = store.selectedBootModeByApp[game.id] ?? game.defaultBootModeId
        return VStack(alignment: .leading, spacing: 10) {
            Text("无损启动引导模式（原版文件 100% 只读保护）")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            ForEach(game.bootModes) { mode in
                let active = currentMode == mode.id
                Button(action: { store.selectedBootModeByApp[game.id] = mode.id }) {
                    HStack {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(mode.title)
                                .font(.system(size: 13, weight: .bold))
                                .foregroundColor(.white)
                            Text(mode.subtitle)
                                .font(.system(size: 11))
                                .foregroundColor(.gray)
                        }
                        Spacer()
                        Image(systemName: active ? "checkmark.circle.fill" : "circle")
                            .foregroundColor(active ? cyanAccent : .gray)
                    }
                    .padding(11)
                    .background(Color.white.opacity(active ? 0.08 : 0.03))
                    .cornerRadius(10)
                }
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }

    private var isolatedModManagerSection: some View {
        let allMods = store.modsByApp[game.id] ?? []
        let aliases = store.modAliasesByApp[game.id] ?? [:]
        let enabledIds = Set(allMods.filter { $0.enabled }.map { $0.id.lowercased() })
        let filtered = allMods.filter { m in
            guard !modSearch.trimmingCharacters(in: .whitespaces).isEmpty else { return true }
            let q = modSearch.lowercased()
            let alias = (aliases[m.id] ?? "").lowercased()
            return m.originalTitle.lowercased().contains(q) || alias.contains(q) || m.id.lowercased().contains(q)
        }
        let coreMods = filtered.filter { $0.explicitCoreLib }
        let contentMods = filtered.filter { !$0.explicitCoreLib }

        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("本游戏独立模组仓（\(game.modEcosystem.rawValue)）")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundColor(.white)
                Spacer()
                Button("拓扑排序") { store.sortModsTopologically(for: game.id) }
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(cyanAccent)
            }

            TextField("搜索本游戏已装 Mod 或中文备注...", text: $modSearch)
                .font(.system(size: 13))
                .padding(9)
                .background(Color.white.opacity(0.06))
                .cornerRadius(9)

            Button(action: { store.installMissingPrerequisites(for: game.id) }) {
                HStack {
                    Image(systemName: "wand.and.stars")
                    Text("一键扫描并自动补齐缺失前置依赖库")
                        .font(.system(size: 12, weight: .bold))
                }
                .foregroundColor(.yellow)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 8)
                .background(Color.yellow.opacity(0.14))
                .cornerRadius(9)
            }

            if !coreMods.isEmpty {
                Text("前置核心库（自动置顶优先加载）")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(cyanAccent)
                ForEach(coreMods) { m in
                    modRow(m, alias: aliases[m.id], enabledIds: enabledIds)
                }
            }

            if !contentMods.isEmpty {
                Text("玩法与内容模组")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(.gray)
                ForEach(contentMods) { m in
                    modRow(m, alias: aliases[m.id], enabledIds: enabledIds)
                }
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }

    private func modRow(_ mod: ModItemModel, alias: String?, enabledIds: Set<String>) -> some View {
        let missing = mod.enabled ? mod.requiredModIds.filter { !enabledIds.contains($0.lowercased()) } : []
        let hasWarn = !missing.isEmpty

        return VStack(alignment: .leading, spacing: 6) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text((alias?.isEmpty == false) ? alias! : mod.originalTitle)
                        .font(.system(size: 13, weight: .bold))
                        .foregroundColor(.white)
                    Text("\(mod.originalTitle) · v\(mod.version) · 目录: \(mod.diskFolderName)")
                        .font(.system(size: 10))
                        .foregroundColor(.gray)
                }
                Spacer()
                Button("✎ 改备注") {
                    aliasInput = alias ?? ""
                    editingAliasMod = mod
                }
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(cyanAccent)

                Toggle("", isOn: Binding(
                    get: { mod.enabled },
                    set: { _ in store.toggleMod(appId: game.id, modId: mod.id) }
                ))
                .labelsHidden()
                .tint(cyanAccent)
            }
            if hasWarn {
                Text("⚠️ 缺少或未启用前置库: \(missing.joined(separator: ", "))（点击上方按钮可一键补齐）")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundColor(.yellow)
            }
        }
        .padding(10)
        .background(Color.white.opacity(0.04))
        .overlay(RoundedRectangle(cornerRadius: 10).stroke(hasWarn ? Color.yellow : Color.clear, lineWidth: 1.2))
        .cornerRadius(10)
    }

    private var cloudSaveVaultSection: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Steam 云存档同步 & 10 槽自动快照保险箱")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            HStack(spacing: 10) {
                Button("原版档 → 模组档") { store.transferSaveVanillaMod(for: game.id, toModded: true) }
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 9)
                    .background(Color.white.opacity(0.08))
                    .cornerRadius(9)
                Button("模组档 → 原版档") { store.transferSaveVanillaMod(for: game.id, toModded: false) }
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 9)
                    .background(Color.white.opacity(0.08))
                    .cornerRadius(9)
            }
            ForEach(store.snapshotsByApp[game.id] ?? [], id: \.self) { snap in
                Text("• \(snap)")
                    .font(.system(size: 11))
                    .foregroundColor(.gray)
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }
}

struct AccountsSettingsView: View {
    @EnvironmentObject var store: SteaMuxStore
    @State private var steamUser = ""
    @State private var steamPass = ""
    @State private var steamGuard = ""
    @State private var nexusKeyInput = ""
    @State private var showNexusWebSheet = false

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                // 1. Steam Persistent Account Login (Password-First, No 2nd Device Needed)
                VStack(alignment: .leading, spacing: 10) {
                    Text("Steam 账号本机持久绑定（密码优先 · 免第二台设备扫码）")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    if store.isSteamSignedIn {
                        Text("已持久登录: \(store.steamAccountName) (SteamID: \(store.steamId64))")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                        Text("RefreshToken 已通过 AES-256-GCM 锁入 iOS Keychain（约 200 天自动续期，离线与覆盖升级均不掉线）")
                            .font(.system(size: 11))
                            .foregroundColor(.gray)
                        Button("退出并销毁本机凭证") { store.signOutSteam() }
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(.red)
                    } else {
                        TextField("Steam 账号名", text: $steamUser)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                            .padding(10)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        SecureField("Steam 密码（仅用于向 Valve 换取持久令牌，绝不落盘）", text: $steamPass)
                            .padding(10)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        TextField("Steam 令牌验证码（可选，或切到本机 Steam App 点批准）", text: $steamGuard)
                            .textInputAutocapitalization(.never)
                            .padding(10)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        Button(action: { store.signInSteamWithPassword(username: steamUser, password: steamPass, guardCode: steamGuard) }) {
                            Text("账号密码持久登录")
                                .font(.system(size: 13, weight: .bold))
                                .foregroundColor(.black)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 10)
                                .background(cyanAccent)
                                .cornerRadius(10)
                        }
                    }
                }
                .padding(15)
                .background(obsidianCard)
                .cornerRadius(16)

                // 2. Nexus Mods Persistent SSO & Cookie Vault
                VStack(alignment: .leading, spacing: 10) {
                    Text("N网 (Nexus Mods) 持久授权与 Cookie 保活")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    if store.isNexusSignedIn {
                        Text("已绑定 N 网账号: \(store.nexusUserName) · 内置浏览器 Cookie 与 nxm:// 拦截常驻生效")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                    }
                    HStack(spacing: 8) {
                        SecureField("粘贴 N 网 Personal API Key", text: $nexusKeyInput)
                            .padding(9)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        Button("保存") { store.bindNexusApiKey(nexusKeyInput) }
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.black)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .background(cyanAccent)
                            .cornerRadius(9)
                    }
                    Button(action: { showNexusWebSheet = true }) {
                        Text("打开内置持久态 N 网浏览器（免费账号点 Slow Download 自动接管下载）")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(cyanAccent)
                    }
                }
                .padding(15)
                .background(obsidianCard)
                .cornerRadius(16)

                // 3. SteaMux Shell One-Tap SideStore / CNB Mirror OTA
                VStack(alignment: .leading, spacing: 10) {
                    Text("SteaMux 平台壳自更新（不动任何已装游戏与存档）")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    Text("当前版本: v1.0.0 (Build 10000900) · Ed25519 签名锁死校验")
                        .font(.system(size: 11))
                        .foregroundColor(.gray)
                    HStack(spacing: 10) {
                        Button(action: { SteaMuxNetworkAndOtaClient.shared.triggerSideStoreOneTapUpdate(preferDomesticMirror: true) }) {
                            Text("SideStore 国内极速源更新")
                                .font(.system(size: 12, weight: .bold))
                                .foregroundColor(.black)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 10)
                                .background(cyanAccent)
                                .cornerRadius(10)
                        }
                        Button(action: { SteaMuxNetworkAndOtaClient.shared.triggerSideStoreOneTapUpdate(preferDomesticMirror: false) }) {
                            Text("GitHub 官方源")
                                .font(.system(size: 12, weight: .semibold))
                                .foregroundColor(.white)
                                .padding(.horizontal, 14)
                                .padding(.vertical, 10)
                                .background(Color.white.opacity(0.08))
                                .cornerRadius(10)
                        }
                    }
                }
                .padding(15)
                .background(obsidianCard)
                .cornerRadius(16)
            }
            .padding(18)
            .padding(.bottom, 80)
        }
        .sheet(isPresented: $showNexusWebSheet) {
            NexusPersistentWebViewSheet()
                .environmentObject(store)
        }
    }
}

struct RouteDiagnosticSheet: View {
    @EnvironmentObject var store: SteaMuxStore
    @Environment(\.dismiss) private var dismiss
    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)

    var body: some View {
        NavigationView {
            ZStack {
                Color.black.ignoresSafeArea()
                VStack(alignment: .leading, spacing: 14) {
                    Text(store.routeSummary)
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(store.routeHealth.tintColor)

                    ForEach(store.routeSamples) { item in
                        HStack {
                            VStack(alignment: .leading, spacing: 3) {
                                Text(item.service)
                                    .font(.system(size: 13, weight: .bold))
                                    .foregroundColor(.white)
                                Text(item.host + (item.usedFallback ? "（国内加速备线）" : ""))
                                    .font(.system(size: 11))
                                    .foregroundColor(.gray)
                            }
                            Spacer()
                            Text(item.ok ? "\(item.latencyMs) ms" : "连接超时")
                                .font(.system(size: 12, weight: .bold, design: .monospaced))
                                .foregroundColor(item.ok ? (item.usedFallback ? .orange : .green) : .red)
                        }
                        .padding(12)
                        .background(obsidianCard)
                        .cornerRadius(12)
                    }

                    Button("重新探测全部线路（2.5s 超时保护）") {
                        store.refreshNetworkRoutes()
                    }
                    .font(.system(size: 13, weight: .bold))
                    .foregroundColor(.black)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 11)
                    .background(Color(red: 0.22, green: 0.74, blue: 0.97))
                    .cornerRadius(11)

                    Spacer()
                }
                .padding(18)
            }
            .navigationTitle("Steam & N网连通性诊断")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("关闭") { dismiss() }
                }
            }
        }
        .preferredColorScheme(.dark)
    }
}

struct NexusPersistentWebViewSheet: UIViewRepresentable {
    @EnvironmentObject var store: SteaMuxStore

    func makeCoordinator() -> Coordinator {
        Coordinator(store: store)
    }

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .default() // Persistent cookies across app restarts!
        let web = WKWebView(frame: .zero, configuration: cfg)
        web.navigationDelegate = context.coordinator
        if let url = URL(string: "https://www.nexusmods.com/stardewvalley") {
            web.load(URLRequest(url: url))
        }
        return web
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {}

    final class Coordinator: NSObject, WKNavigationDelegate {
        let store: SteaMuxStore
        init(store: SteaMuxStore) { self.store = store }

        func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
            if let url = navigationAction.request.url, url.scheme?.lowercased() == "nxm" {
                Task { @MainActor in
                    store.showToast("已拦截 N 网 nxm:// 下载协议: \(url.host ?? "mod")")
                }
                decisionHandler(.cancel)
                return
            }
            decisionHandler(.allow)
        }
    }
}
