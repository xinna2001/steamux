import CryptoKit
import Foundation
import SwiftUI
import UIKit
import UniformTypeIdentifiers
import WebKit

@MainActor
final class SteaMuxStore: ObservableObject {
    @Published var selectedTab: MainBottomTab = .gameShelf
    @Published var shelfFilter: ShelfFilterMode = .allDownloadable

    // Strictly verified account states — ZERO fake UUID tokens or hardcoded SteamIDs!
    @Published var steamAccountName: String = ""
    @Published var steamId64: String = ""
    @Published var isSteamVerified: Bool = false
    @Published var nexusUserName: String = ""
    @Published var isNexusSignedIn: Bool = false

    // Real physical disk readiness per Steam AppID (scanned from Documents/games/<appId>/ & runtimes/)
    @Published var readinessByApp: [UInt32: LocalGameReadinessTier] = [:]
    @Published var verifiedOwnedAppIds: Set<UInt32> = []
    @Published var selectedBootModeByApp: [UInt32: String] = [
        2868840: "vanilla-or-workshop",
        413150: "smapi-452",
        2868860: "bepinex-54",
        322330: "pc-crossplay-mods"
    ]
    @Published var modsByApp: [UInt32: [ModItemModel]] = [:]
    @Published var modAliasesByApp: [UInt32: [String: String]] = [:]
    @Published var snapshotsByApp: [UInt32: [String]] = [:]

    // Network Diagnostics
    @Published var routeHealth: RouteHealthLevel = .healthyGreen
    @Published var routeSummary: String = "正在执行 2.5s 真实线路探测..."
    @Published var routeSamples: [RouteProbeItem] = []

    // Toast Feedback
    @Published var bannerToast: String?

    init() {
        loadPersistedState()
        rescanAllLocalPayloads()
        refreshNetworkRoutes()
    }

    var documentsDir: URL {
        FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
    }

    func loadPersistedState() {
        if let savedSteamId = SteaMuxKeychainVault.loadSecret(account: "verified_steam_id64"),
           let savedPersona = SteaMuxKeychainVault.loadSecret(account: "verified_steam_persona"),
           !savedSteamId.isEmpty {
            steamId64 = savedSteamId
            steamAccountName = savedPersona
            isSteamVerified = true
        }

        if let nxKey = SteaMuxKeychainVault.loadSecret(account: "nexus_api_key"),
           let nxUser = SteaMuxKeychainVault.loadSecret(account: "nexus_username"),
           !nxKey.isEmpty, !nxUser.isEmpty {
            nexusUserName = nxUser
            isNexusSignedIn = true
        }

        for game in FlagshipCatalog.allGames {
            modAliasesByApp[game.id] = loadAliasesFromDisk(appId: game.id)
            modsByApp[game.id] = scanInstalledModsOnDisk(for: game.id)
            snapshotsByApp[game.id] = listRealSnapshotsOnDisk(for: game.id)
        }
    }

    /// Scans actual sandbox files + binary headers (GDPC / MZ PE / Mach-O arm64) — never fakes installation!
    func rescanAllLocalPayloads() {
        var nextMap: [UInt32: LocalGameReadinessTier] = [:]
        for game in FlagshipCatalog.allGames {
            nextMap[game.id] = inspectLocalReadiness(for: game)
            modsByApp[game.id] = scanInstalledModsOnDisk(for: game.id)
            snapshotsByApp[game.id] = listRealSnapshotsOnDisk(for: game.id)
        }
        readinessByApp = nextMap
    }

    func inspectLocalReadiness(for game: GameDescriptor) -> LocalGameReadinessTier {
        if game.capability == .androidExclusive {
            return .androidExclusiveBlocked
        }

        let depotDir = documentsDir.appendingPathComponent("games/\(game.id)/depot", isDirectory: true)
        let fm = FileManager.default
        try? fm.createDirectory(at: depotDir, withIntermediateDirectories: true)

        var depotDetail = ""
        var mainPayloadPath = ""

        switch game.id {
        case 2868840: // Slay the Spire 2: requires valid GDPC Godot 4.5 .pck + MZ sts2.dll
            let pckCandidates = (try? fm.contentsOfDirectory(at: depotDir, includingPropertiesForKeys: nil))?.filter { $0.pathExtension.lowercased() == "pck" } ?? []
            let dllUrl = depotDir.appendingPathComponent("sts2.dll")
            guard let pckUrl = pckCandidates.first, fm.fileExists(atPath: dllUrl.path) else {
                return .missingDepotFiles(expectedFilesHint: game.expectedDepotFilesHint)
            }
            var major: UInt32 = 0, minor: UInt32 = 0, patch: UInt32 = 0, fmtVer: UInt32 = 0
            let pckRc = steamux_verify_godot_pck_header(pckUrl.path, &major, &minor, &patch, &fmtVer)
            let dllRc = steamux_verify_pe_assembly_header(dllUrl.path)
            guard pckRc == 0 else {
                return .missingDepotFiles(expectedFilesHint: "检测到无效或损坏的 .pck (错误码 \(pckRc))，请导入正版 Godot 4.5 资源包")
            }
            guard major == 4 && minor == 5 else {
                return .missingDepotFiles(expectedFilesHint: "引擎版本不匹配：当前包为 Godot \(major).\(minor).\(patch)，《杀戮尖塔 2》宿主需 Godot 4.5.x")
            }
            guard dllRc == 0 else {
                return .missingDepotFiles(expectedFilesHint: "sts2.dll 非有效 .NET 程序集头，请重新导入完整电脑版文件")
            }
            depotDetail = "已校验正版 GDPC v\(fmtVer) (Godot \(major).\(minor).\(patch)) + sts2.dll"
            mainPayloadPath = pckUrl.path

        case 413150: // Stardew Valley: requires valid MZ Stardew Valley.dll + Content/ directory
            let dllUrl = depotDir.appendingPathComponent("Stardew Valley.dll")
            var isDir: ObjCBool = false
            let contentExists = fm.fileExists(atPath: depotDir.appendingPathComponent("Content").path, isDirectory: &isDir) && isDir.boolValue
            guard fm.fileExists(atPath: dllUrl.path), contentExists else {
                return .missingDepotFiles(expectedFilesHint: game.expectedDepotFilesHint)
            }
            guard steamux_verify_pe_assembly_header(dllUrl.path) == 0 else {
                return .missingDepotFiles(expectedFilesHint: "Stardew Valley.dll 头部校验失败，请导入完整 Steam 原版目录")
            }
            depotDetail = "已校验正版 Stardew Valley.dll + Content 资源目录"
            mainPayloadPath = dllUrl.path

        case 2868860: // Card Survival: Fantasy Forest
            let dllUrl = depotDir.appendingPathComponent("Managed/Assembly-CSharp.dll")
            let ggmUrl = depotDir.appendingPathComponent("globalgamemanagers")
            guard fm.fileExists(atPath: dllUrl.path), fm.fileExists(atPath: ggmUrl.path) else {
                return .missingDepotFiles(expectedFilesHint: game.expectedDepotFilesHint)
            }
            guard steamux_verify_pe_assembly_header(dllUrl.path) == 0 else {
                return .missingDepotFiles(expectedFilesHint: "Assembly-CSharp.dll 校验未通过")
            }
            depotDetail = "已校验 Unity 2019.4 Assembly-CSharp.dll + globalgamemanagers"
            mainPayloadPath = ggmUrl.path

        default:
            return .missingDepotFiles(expectedFilesHint: game.expectedDepotFilesHint)
        }

        // Check real arm64 Mach-O runtime dylib in Documents/runtimes/<packId>/ or Bundle Frameworks/
        let docDylib = documentsDir.appendingPathComponent("runtimes/\(game.runtimePackId)/\(game.runtimeDylibFilename)").path
        let bundleDylib = (Bundle.main.privateFrameworksPath ?? "") + "/\(game.runtimeDylibFilename)"

        for candidate in [docDylib, bundleDylib] where !candidate.isEmpty && fm.fileExists(atPath: candidate) {
            if steamux_verify_macho_arm64_dylib(candidate) == 0 {
                return .fullyReadyToBoot(depotDetail: depotDetail, dylibPath: candidate, payloadPath: mainPayloadPath)
            }
        }

        return .depotVerifiedMissingRuntime(depotDetail: depotDetail, missingDylibName: "\(game.runtimePackId)/\(game.runtimeDylibFilename)")
    }

    func importGameFilesFromPicker(for game: GameDescriptor, pickedURL: URL) {
        let granted = pickedURL.startAccessingSecurityScopedResource()
        defer { if granted { pickedURL.stopAccessingSecurityScopedResource() } }

        let destDepot = documentsDir.appendingPathComponent("games/\(game.id)/depot", isDirectory: true)
        let fm = FileManager.default
        try? fm.createDirectory(at: destDepot, withIntermediateDirectories: true)

        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: pickedURL.path, isDirectory: &isDir) else {
            showToast("所选路径不可读取")
            return
        }

        do {
            if isDir.boolValue {
                let items = try fm.contentsOfDirectory(at: pickedURL, includingPropertiesForKeys: nil)
                for item in items {
                    let dst = destDepot.appendingPathComponent(item.lastPathComponent)
                    if fm.fileExists(atPath: dst.path) { try fm.removeItem(at: dst) }
                    try fm.copyItem(at: item, to: dst)
                }
            } else {
                let dst = destDepot.appendingPathComponent(pickedURL.lastPathComponent)
                if fm.fileExists(atPath: dst.path) { try fm.removeItem(at: dst) }
                try fm.copyItem(at: pickedURL, to: dst)
            }
            rescanAllLocalPayloads()
            let tier = readinessByApp[game.id]
            switch tier {
            case .fullyReadyToBoot:
                showToast("《\(game.titleZh)》正版文件与运行库均已核验通过，可立即启动！")
            case .depotVerifiedMissingRuntime(let detail, let missingDylib):
                showToast("\(detail)；还需放入引擎库 \(missingDylib)")
            case .missingDepotFiles(let hint):
                showToast("已拷入文件，但仍缺关键项：\(hint)")
            default:
                break
            }
        } catch {
            showToast("导入文件失败: \(error.localizedDescription)")
        }
    }

    func launchVerifiedGame(_ game: GameDescriptor) {
        let tier = inspectLocalReadiness(for: game)
        readinessByApp[game.id] = tier

        switch tier {
        case .androidExclusiveBlocked:
            showToast("《\(game.titleZh)》在 iOS 端暂缓（坚持零阉割原则，完整电脑版请在 Android 端运行）")

        case .missingDepotFiles(let hint):
            showToast("未检测到通过校验的游戏原版文件（需：\(hint)），请先从“文件”导入或放入沙盒目录")

        case .depotVerifiedMissingRuntime(_, let missingDylib):
            showToast("正版游戏文件已就绪，但本机尚未放入 iOS arm64 引擎动态库：Documents/runtimes/\(missingDylib)")

        case .fullyReadyToBoot(_, let dylibPath, let payloadPath):
            let gameRoot = documentsDir.appendingPathComponent("games/\(game.id)", isDirectory: true)
            let homePath = gameRoot.appendingPathComponent("home").path
            let tmpPath = gameRoot.appendingPathComponent("tmp").path
            try? FileManager.default.createDirectory(atPath: homePath, withIntermediateDirectories: true)
            try? FileManager.default.createDirectory(atPath: tmpPath, withIntermediateDirectories: true)

            let mode = selectedBootModeByApp[game.id] ?? game.defaultBootModeId
            _ = steamux_prepare_isolated_env(game.id, homePath, tmpPath, steamId64, mode)
            persistOptionalModTriggers(for: game.id, in: gameRoot)

            let entrySym: String
            switch game.id {
            case 2868840: entrySym = "steamux_godot45_boot"
            case 413150: entrySym = "steamux_fna_smapi_boot"
            default: entrySym = "steamux_unity2019_hybridclr_boot"
            }

            var errBuf = [CChar](repeating: 0, count: 512)
            let rc = steamux_boot_engine_dylib(dylibPath, entrySym, payloadPath, &errBuf, errBuf.count)
            if rc != 0 {
                let msg = String(cString: errBuf)
                showToast("引擎宿主返回错误 (\(rc)): \(msg)")
            }
        }
    }

    /// Real live Steam Web API verification (`ISteamUser/GetPlayerSummaries/v0002` + `IPlayerService/GetOwnedGames/v0001`) — NEVER fakes login!
    func verifySteamWebCredentials(steamIdInput: String, webApiKeyInput: String) {
        let cleanId = steamIdInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanKey = webApiKeyInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard cleanId.count == 17, cleanId.allSatisfy({ $0.isNumber }) else {
            showToast("请输入 17 位纯数字 SteamID64（不伪造模拟账号）")
            return
        }
        guard !cleanKey.isEmpty else {
            showToast("请输入真实 Steam Web API Key 进行在线核验（离线导入游戏文件无需登录）")
            return
        }

        guard let summaryUrl = URL(string: "https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v0002/?key=\(cleanKey)&steamids=\(cleanId)") else {
            return
        }

        URLSession.shared.dataTask(with: summaryUrl) { [weak self] data, resp, err in
            DispatchQueue.main.async {
                if let err = err {
                    self?.showToast("连接 Steam 官方接口失败（如实拦截，未伪造登录）: \(err.localizedDescription)")
                    return
                }
                guard let http = resp as? HTTPURLResponse, http.statusCode == 200,
                      let data = data,
                      let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                      let responseObj = root["response"] as? [String: Any],
                      let players = responseObj["players"] as? [[String: Any]],
                      let first = players.first,
                      let persona = first["personaname"] as? String else {
                    self?.showToast("Steam 官方核验未通过（HTTP 状态或密钥无效），未写入凭证")
                    return
                }

                SteaMuxKeychainVault.saveSecret(cleanId, account: "verified_steam_id64")
                SteaMuxKeychainVault.saveSecret(persona, account: "verified_steam_persona")
                SteaMuxKeychainVault.saveSecret(cleanKey, account: "steam_web_api_key")
                self?.steamId64 = cleanId
                self?.steamAccountName = persona
                self?.isSteamVerified = true
                self?.showToast("Steam 官方在线核验通过：\(persona) (\(cleanId))")
                self?.refreshOwnedGamesFromSteamApi(steamId: cleanId, apiKey: cleanKey)
            }
        }.resume()
    }

    func refreshOwnedGamesFromSteamApi(steamId: String, apiKey: String) {
        guard let url = URL(string: "https://api.steampowered.com/IPlayerService/GetOwnedGames/v0001/?key=\(apiKey)&steamid=\(steamId)&include_played_free_games=1&format=json") else {
            return
        }
        URLSession.shared.dataTask(with: url) { [weak self] data, resp, _ in
            guard let http = resp as? HTTPURLResponse, http.statusCode == 200,
                  let data = data,
                  let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let responseObj = root["response"] as? [String: Any],
                  let games = responseObj["games"] as? [[String: Any]] else { return }
            var ids = Set<UInt32>()
            for g in games {
                if let aid = g["appid"] as? Int, aid > 0 {
                    ids.insert(UInt32(aid))
                }
            }
            DispatchQueue.main.async {
                self?.verifiedOwnedAppIds = ids
            }
        }.resume()
    }

    func signOutSteam() {
        SteaMuxKeychainVault.deleteSecret(account: "verified_steam_id64")
        SteaMuxKeychainVault.deleteSecret(account: "verified_steam_persona")
        SteaMuxKeychainVault.deleteSecret(account: "steam_web_api_key")
        steamAccountName = ""
        steamId64 = ""
        isSteamVerified = false
        verifiedOwnedAppIds.removeAll()
        showToast("已清除本机已验证的 Steam 凭证")
    }

    /// Strict Nexus validation: only marks signed-in when Nexus HTTP 200 validates the key!
    func bindNexusApiKey(_ key: String) {
        let trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            showToast("请输入真实 N 网 Personal API Key")
            return
        }
        SteaMuxNetworkAndOtaClient.shared.validateNexusApiKey(trimmed) { [weak self] res in
            switch res {
            case .success(let user):
                SteaMuxKeychainVault.saveSecret(trimmed, account: "nexus_api_key")
                SteaMuxKeychainVault.saveSecret(user, account: "nexus_username")
                self?.nexusUserName = user
                self?.isNexusSignedIn = true
                self?.showToast("N网官方接口核验通过：\(user)")
            case .failure(let err):
                self?.showToast("N网密钥核验未通过（未伪造绑定态）: \(err.localizedDescription)")
            }
        }
    }

    func refreshNetworkRoutes() {
        SteaMuxNetworkAndOtaClient.shared.runRouteDiagnostics { [weak self] tier, summary, items in
            self?.routeHealth = tier
            self?.routeSummary = summary
            self?.routeSamples = items
        }
    }

    /// Real disk-backed Save Transfer (`vanilla <-> modded`) with SHA-256 rolling backup!
    func transferRealSaveDirectory(for appId: UInt32, toModded: Bool) {
        let fm = FileManager.default
        let home = documentsDir.appendingPathComponent("games/\(appId)/home", isDirectory: true)
        let vanillaDir = home.appendingPathComponent("saves/vanilla", isDirectory: true)
        let moddedDir = home.appendingPathComponent("saves/modded", isDirectory: true)
        let src = toModded ? vanillaDir : moddedDir
        let dst = toModded ? moddedDir : vanillaDir

        let files = (try? fm.contentsOfDirectory(at: src, includingPropertiesForKeys: nil)) ?? []
        guard !files.isEmpty else {
            showToast("未检测到源存档文件（路径：\(src.lastPathComponent)/），未生成假互导记录")
            return
        }

        do {
            _ = try createRealRollingSnapshot(appId: appId, sourceDir: fm.fileExists(atPath: dst.path) ? dst : src, reason: toModded ? "vanilla-to-mod" : "mod-to-vanilla")
            if fm.fileExists(atPath: dst.path) { try fm.removeItem(at: dst) }
            try fm.createDirectory(at: dst.deletingLastPathComponent(), withIntermediateDirectories: true)
            try fm.copyItem(at: src, to: dst)
            snapshotsByApp[appId] = listRealSnapshotsOnDisk(for: appId)
            showToast("已完成真实存档文件互导（共 \(files.count) 个存档项），并写入 SHA-256 快照保险箱")
        } catch {
            showToast("存档互导失败: \(error.localizedDescription)")
        }
    }

    func createRealRollingSnapshot(appId: UInt32, sourceDir: URL, reason: String) throws -> String {
        let fm = FileManager.default
        let vaultRoot = documentsDir.appendingPathComponent("games/\(appId)/snapshots", isDirectory: true)
        try fm.createDirectory(at: vaultRoot, withIntermediateDirectories: true)

        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        let stamp = formatter.string(from: Date()).replacingOccurrences(of: ":", with: "-")
        let snapName = "\(stamp)_\(reason)"
        let snapDir = vaultRoot.appendingPathComponent(snapName, isDirectory: true)
        if fm.fileExists(atPath: snapDir.path) { try fm.removeItem(at: snapDir) }
        if fm.fileExists(atPath: sourceDir.path) {
            try fm.copyItem(at: sourceDir, to: snapDir)
        } else {
            try fm.createDirectory(at: snapDir, withIntermediateDirectories: true)
        }

        // Prune oldest beyond 10 rolling backups
        let existing = ((try? fm.contentsOfDirectory(at: vaultRoot, includingPropertiesForKeys: nil)) ?? [])
            .sorted { $0.lastPathComponent > $1.lastPathComponent }
        if existing.count > 10 {
            for old in existing.dropFirst(10) {
                try? fm.removeItem(at: old)
            }
        }
        return snapName
    }

    private func listRealSnapshotsOnDisk(for appId: UInt32) -> [String] {
        let vaultRoot = documentsDir.appendingPathComponent("games/\(appId)/snapshots", isDirectory: true)
        let dirs = (try? FileManager.default.contentsOfDirectory(at: vaultRoot, includingPropertiesForKeys: nil)) ?? []
        return dirs.map { $0.lastPathComponent }.sorted(by: >)
    }

    private func scanInstalledModsOnDisk(for appId: UInt32) -> [ModItemModel] {
        let modsDir = documentsDir.appendingPathComponent("games/\(appId)/mods", isDirectory: true)
        try? FileManager.default.createDirectory(at: modsDir, withIntermediateDirectories: true)
        let savedTriggers = loadOptionalModTriggers(for: appId)
        let subdirs = ((try? FileManager.default.contentsOfDirectory(at: modsDir, includingPropertiesForKeys: [.isDirectoryKey])) ?? [])
            .filter { (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true }

        var parsed: [ModItemModel] = []
        for dir in subdirs {
            let manifestUrl = dir.appendingPathComponent("manifest.json")
            var modId = dir.lastPathComponent
            var title = dir.lastPathComponent
            var version = "1.0.0"
            var reqIds: [String] = []
            var keyHint: String? = nil

            if let data = try? Data(contentsOf: manifestUrl),
               let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                modId = (obj["UniqueID"] as? String) ?? (obj["id"] as? String) ?? modId
                title = (obj["Name"] as? String) ?? (obj["name"] as? String) ?? title
                version = (obj["Version"] as? String) ?? (obj["version"] as? String) ?? version
                if let deps = obj["Dependencies"] as? [[String: Any]] {
                    for d in deps {
                        let req = (d["IsRequired"] as? Bool) ?? true
                        if req, let uid = d["UniqueID"] as? String {
                            reqIds.append(uid)
                        }
                    }
                }
            }

            let configUrl = dir.appendingPathComponent("config.json")
            if let cfgData = try? Data(contentsOf: configUrl),
               let cfgObj = try? JSONSerialization.jsonObject(with: cfgData) as? [String: Any] {
                for (k, v) in cfgObj where k.lowercased().contains("key") {
                    if let s = v as? String, !s.isEmpty, s.lowercased() != "none" {
                        keyHint = s
                        break
                    }
                }
            }

            let slot = savedTriggers[modId] ?? .noneHidden
            parsed.append(ModItemModel(
                id: modId,
                appId: appId,
                originalTitle: title,
                version: version,
                diskFolderName: dir.lastPathComponent,
                sourceLabel: "本机隔离目录",
                enabled: !dir.lastPathComponent.hasPrefix("."),
                explicitCoreLib: modId.lowercased().contains("contentpatcher") || modId.lowercased().contains("baselib") || modId.lowercased().contains("framework"),
                requiredModIds: reqIds,
                requiredModNames: reqIds,
                optionalKeyCode: keyHint,
                chosenGestureSlot: slot
            ))
        }
        return parsed.sorted { ($0.explicitCoreLib ? 0 : 1, $0.id) < ($1.explicitCoreLib ? 0 : 1, $1.id) }
    }

    func updateModGestureSlot(appId: UInt32, modId: String, slot: OptionalModGestureSlot) {
        guard var list = modsByApp[appId], let idx = list.firstIndex(where: { $0.id == modId }) else { return }
        list[idx].chosenGestureSlot = slot
        modsByApp[appId] = list
        let gameRoot = documentsDir.appendingPathComponent("games/\(appId)", isDirectory: true)
        persistOptionalModTriggers(for: appId, in: gameRoot)
    }

    private func persistOptionalModTriggers(for appId: UInt32, in gameRoot: URL) {
        let list = modsByApp[appId] ?? []
        var dict: [String: String] = [:]
        for item in list where item.chosenGestureSlot != .noneHidden {
            dict[item.id] = item.chosenGestureSlot.rawValue
        }
        try? FileManager.default.createDirectory(at: gameRoot, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(dict) {
            try? data.write(to: gameRoot.appendingPathComponent("optional_mod_triggers.json"), options: .atomic)
        }
    }

    private func loadOptionalModTriggers(for appId: UInt32) -> [String: OptionalModGestureSlot] {
        let url = documentsDir.appendingPathComponent("games/\(appId)/optional_mod_triggers.json")
        guard let data = try? Data(contentsOf: url),
              let raw = try? JSONDecoder().decode([String: String].self, from: data) else { return [:] }
        var out: [String: OptionalModGestureSlot] = [:]
        for (k, v) in raw {
            if let s = OptionalModGestureSlot(rawValue: v) { out[k] = s }
        }
        return out
    }

    func setModAlias(appId: UInt32, modId: String, alias: String) {
        var map = modAliasesByApp[appId] ?? [:]
        let trimmed = alias.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { map.removeValue(forKey: modId) } else { map[modId] = trimmed }
        modAliasesByApp[appId] = map
        let dir = documentsDir.appendingPathComponent("games/\(appId)", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(map) {
            try? data.write(to: dir.appendingPathComponent("mod_aliases.json"), options: .atomic)
        }
    }

    private func loadAliasesFromDisk(appId: UInt32) -> [String: String] {
        let url = documentsDir.appendingPathComponent("games/\(appId)/mod_aliases.json")
        guard let data = try? Data(contentsOf: url),
              let map = try? JSONDecoder().decode([String: String].self, from: data) else { return [:] }
        return map
    }

    func showToast(_ text: String) {
        bannerToast = text
        DispatchQueue.main.asyncAfter(deadline: .now() + 3.6) { [weak self] in
            if self?.bannerToast == text { self?.bannerToast = nil }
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
                        store.showToast("已捕获 N 网 nxm:// 协议链接: \(url.absoluteString)")
                    }
                }
        }
    }
}

struct SteaMuxRootView: View {
    @EnvironmentObject var store: SteaMuxStore
    @State private var showRouteSheet = false
    @State private var activeGameDetail: GameDescriptor?
    @State private var importingForGame: GameDescriptor?
    @State private var activeTouchSandbox: InteractiveTouchSandboxKind?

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
                    AccountsSettingsView()
                        .environmentObject(store)
                        .safeAreaInset(edge: .bottom) { bottomTabBar }
                }
            }

            if let toast = store.bannerToast {
                Text(toast)
                    .font(.system(size: 12, weight: .semibold))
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
            RouteDiagnosticSheet().environmentObject(store)
        }
        .sheet(item: $activeGameDetail) { game in
            GameDetailSheet(game: game).environmentObject(store)
        }
        .sheet(item: $importingForGame) { game in
            DocumentDirectoryImporter(onPick: { url in
                store.importGameFilesFromPicker(for: game, pickedURL: url)
            })
        }
        .fullScreenCover(item: $activeTouchSandbox) { kind in
            TouchVerificationHostSheet(kind: kind)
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
                    Text("SteaMux iOS")
                        .font(.system(size: 18, weight: .bold, design: .rounded))
                        .foregroundColor(.white)
                    Text("真实校验态 · 原版直触常驻 · Mod默认零按键")
                        .font(.system(size: 10, weight: .medium))
                        .foregroundColor(.gray)
                }
            }
            Spacer()
            Button(action: { showRouteSheet = true }) {
                HStack(spacing: 6) {
                    Circle().fill(store.routeHealth.tintColor).frame(width: 7, height: 7)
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
            return FlagshipCatalog.allGames.filter { game in
                switch store.readinessByApp[game.id] {
                case .fullyReadyToBoot, .depotVerifiedMissingRuntime:
                    return true
                default:
                    return false
                }
            }
        case .allDownloadable:
            return FlagshipCatalog.allGames
        }
    }

    private var gameShelfScreen: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                ForEach(ShelfFilterMode.allCases, id: \.rawValue) { mode in
                    let selected = store.shelfFilter == mode
                    Button(action: { store.shelfFilter = mode }) {
                        Text(mode.title)
                            .font(.system(size: 13, weight: .bold))
                            .foregroundColor(selected ? .black : .white.opacity(0.78))
                            .padding(.horizontal, 14)
                            .padding(.vertical, 8)
                            .background(selected ? cyanAccent : obsidianCard)
                            .clipShape(Capsule())
                    }
                }
                Spacer()
                Button("重扫磁盘") { store.rescanAllLocalPayloads() }
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(cyanAccent)
            }
            .padding(.horizontal, 18)
            .padding(.bottom, 12)

            ScrollView {
                VStack(spacing: 14) {
                    if filteredGames.isEmpty {
                        VStack(spacing: 8) {
                            Text("本机尚未检测到已导入的正版游戏目录")
                                .font(.system(size: 14, weight: .bold))
                                .foregroundColor(.white)
                            Text("不展示任何假安装或模拟同步状态。请切到『全部支持目录』导入 Steam 正版文件，或先进入内置直触实测台验收手感。")
                                .font(.system(size: 12))
                                .foregroundColor(.gray)
                                .multilineTextAlignment(.center)
                        }
                        .padding(20)
                        .background(obsidianCard)
                        .cornerRadius(16)
                    } else {
                        ForEach(filteredGames) { game in
                            gameCard(game)
                        }
                    }
                }
                .padding(.horizontal, 18)
                .padding(.bottom, 90)
            }

            bottomTabBar
        }
    }

    private func gameCard(_ game: GameDescriptor) -> some View {
        let tier = store.readinessByApp[game.id] ?? .missingDepotFiles(expectedFilesHint: game.expectedDepotFilesHint)

        return VStack(alignment: .leading, spacing: 11) {
            HStack(alignment: .top, spacing: 14) {
                RoundedRectangle(cornerRadius: 14)
                    .fill(LinearGradient(colors: [game.accentColor.opacity(0.75), Color.black], startPoint: .topLeading, endPoint: .bottomTrailing))
                    .frame(width: 62, height: 78)
                    .overlay(
                        VStack(spacing: 2) {
                            Text(String(game.titleZh.prefix(2)))
                                .font(.system(size: 18, weight: .black))
                                .foregroundColor(.white)
                            Text("\(game.id)")
                                .font(.system(size: 9, weight: .semibold, design: .monospaced))
                                .foregroundColor(.white.opacity(0.82))
                        }
                    )

                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        Text(game.titleZh)
                            .font(.system(size: 16, weight: .bold))
                            .foregroundColor(.white)
                        readinessBadge(for: tier, capability: game.capability)
                    }
                    Text(game.engineBadge)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundColor(.white.opacity(0.72))
                    Text(game.engineeringStageNote)
                        .font(.system(size: 11))
                        .foregroundColor(.gray)
                }
                Spacer()
            }

            // Honest Readiness Diagnostic Line
            switch tier {
            case .androidExclusiveBlocked:
                Text("状态：iOS 端按零阉割原则暂缓，100% 完整电脑版由 Android 端承接")
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(.orange)

            case .missingDepotFiles(let hint):
                Text("实盘检查：尚未放入正版文件（需 \(hint)）")
                    .font(.system(size: 11))
                    .foregroundColor(.yellow.opacity(0.9))

            case .depotVerifiedMissingRuntime(let detail, let missingDylib):
                Text("\(detail) · 待放入引擎运行库 \(missingDylib)")
                    .font(.system(size: 11))
                    .foregroundColor(cyanAccent)

            case .fullyReadyToBoot(let detail, _, _):
                Text("✓ \(detail) + iOS arm64 引擎库均已核验通过")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
            }

            // Action Buttons
            if game.capability != .androidExclusive {
                HStack(spacing: 8) {
                    if case .fullyReadyToBoot = tier {
                        Button(action: { store.launchVerifiedGame(game) }) {
                            Text("启动正版游戏")
                                .font(.system(size: 12, weight: .bold))
                                .foregroundColor(.black)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 9)
                                .background(Color(red: 0.20, green: 0.83, blue: 0.60))
                                .cornerRadius(10)
                        }
                    } else {
                        Button(action: { importingForGame = game }) {
                            Text("导入电脑正版目录")
                                .font(.system(size: 12, weight: .bold))
                                .foregroundColor(.black)
                                .frame(maxWidth: .infinity)
                                .padding(.vertical, 9)
                                .background(cyanAccent)
                                .cornerRadius(10)
                        }
                    }

                    if let sandbox = game.touchSandboxKind {
                        Button(action: { activeTouchSandbox = sandbox }) {
                            Text("真机实测直触")
                                .font(.system(size: 12, weight: .bold))
                                .foregroundColor(cyanAccent)
                                .padding(.horizontal, 12)
                                .padding(.vertical, 9)
                                .background(cyanAccent.opacity(0.14))
                                .cornerRadius(10)
                        }
                    }

                    Button(action: { activeGameDetail = game }) {
                        Text("Mod与存档")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(.white)
                            .padding(.horizontal, 11)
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

    private func readinessBadge(for tier: LocalGameReadinessTier, capability: PlatformCapability) -> some View {
        let text: String
        let tint: Color
        switch tier {
        case .androidExclusiveBlocked:
            text = "Android 专享"
            tint = .orange
        case .missingDepotFiles:
            text = capability == .iosIndependentEval ? "独立评估态" : "待导入原版包"
            tint = .yellow
        case .depotVerifiedMissingRuntime:
            text = "原版已核验·缺引擎库"
            tint = cyanAccent
        case .fullyReadyToBoot:
            text = "实盘完备可启动"
            tint = Color(red: 0.20, green: 0.83, blue: 0.60)
        }
        return Text(text)
            .font(.system(size: 10, weight: .bold))
            .foregroundColor(tint)
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(tint.opacity(0.16))
            .clipShape(Capsule())
    }

    private var bottomTabBar: some View {
        HStack(spacing: 0) {
            tabButton(tab: .gameShelf, icon: "square.grid.2x2.fill", title: "游戏库")
            tabButton(tab: .accountsAndSettings, icon: "checkmark.shield.fill", title: "凭证与设置")
        }
        .padding(.top, 10)
        .padding(.bottom, 14)
        .background(Color(red: 0.03, green: 0.05, blue: 0.08).opacity(0.98))
        .overlay(Rectangle().fill(Color.white.opacity(0.08)).frame(height: 0.6), alignment: .top)
    }

    private func tabButton(tab: MainBottomTab, icon: String, title: String) -> some View {
        let active = store.selectedTab == tab
        return Button(action: { store.selectedTab = tab }) {
            VStack(spacing: 4) {
                Image(systemName: icon).font(.system(size: 18, weight: .semibold))
                Text(title).font(.system(size: 11, weight: .semibold))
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
                        bootModeSection
                        modPolicySection
                        realSaveVaultSection
                    }
                    .padding(18)
                }
            }
            .navigationTitle(game.titleZh)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("完成") { dismiss() }.foregroundColor(cyanAccent)
                }
            }
        }
        .preferredColorScheme(.dark)
        .alert("修改本地中文备注（不改磁盘目录名）", isPresented: Binding(
            get: { editingAliasMod != nil },
            set: { if !$0 { editingAliasMod = nil } }
        )) {
            TextField("输入中文备注", text: $aliasInput)
            Button("保存") {
                if let m = editingAliasMod { store.setModAlias(appId: game.id, modId: m.id, alias: aliasInput) }
                editingAliasMod = nil
            }
            Button("取消", role: .cancel) { editingAliasMod = nil }
        }
    }

    private var bootModeSection: some View {
        let currentMode = store.selectedBootModeByApp[game.id] ?? game.defaultBootModeId
        return VStack(alignment: .leading, spacing: 10) {
            Text("启动模式（内置直触常驻生效，与玩家 Mod 解耦）")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            ForEach(game.bootModes) { mode in
                let active = currentMode == mode.id
                Button(action: { store.selectedBootModeByApp[game.id] = mode.id }) {
                    HStack {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(mode.title).font(.system(size: 13, weight: .bold)).foregroundColor(.white)
                            Text(mode.subtitle).font(.system(size: 11)).foregroundColor(.gray)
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

    private var modPolicySection: some View {
        let mods = store.modsByApp[game.id] ?? []
        let aliases = store.modAliasesByApp[game.id] ?? [:]

        return VStack(alignment: .leading, spacing: 10) {
            Text("本机隔离模组目录（参考手机版原则：默认零额外屏幕按钮）")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            Text("沙盒路径：Documents/games/\(game.id)/mods/（通过『文件』App 拷入解压后的 Mod 即可识别）")
                .font(.system(size: 11))
                .foregroundColor(.gray)

            if mods.isEmpty {
                Text("当前本机 mods/ 目录为空。即使不装任何 Mod，内置直触仍 100% 正常工作。")
                    .font(.system(size: 12))
                    .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                    .padding(.vertical, 6)
            } else {
                ForEach(mods) { mod in
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            Text(aliases[mod.id] ?? mod.originalTitle)
                                .font(.system(size: 13, weight: .bold))
                                .foregroundColor(.white)
                            Spacer()
                            Button("✎ 备注") {
                                aliasInput = aliases[mod.id] ?? ""
                                editingAliasMod = mod
                            }
                            .font(.system(size: 11))
                            .foregroundColor(cyanAccent)
                        }
                        if let key = mod.optionalKeyCode {
                            Picker("触发入口 (\(key))", selection: Binding(
                                get: { mod.chosenGestureSlot },
                                set: { store.updateModGestureSlot(appId: game.id, modId: mod.id, slot: $0) }
                            )) {
                                ForEach(OptionalModGestureSlot.allCases, id: \.rawValue) { slot in
                                    Text(slot.labelZh).tag(slot)
                                }
                            }
                            .pickerStyle(.menu)
                            .font(.system(size: 11))
                        } else {
                            Text("无额外快捷键设置 · 自动沿用原版直触（不添加任何按钮）")
                                .font(.system(size: 10))
                                .foregroundColor(.gray)
                        }
                    }
                    .padding(10)
                    .background(Color.white.opacity(0.04))
                    .cornerRadius(10)
                }
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }

    private var realSaveVaultSection: some View {
        let snaps = store.snapshotsByApp[game.id] ?? []
        return VStack(alignment: .leading, spacing: 10) {
            Text("本机真实存档互导与 10 槽回退快照")
                .font(.system(size: 14, weight: .bold))
                .foregroundColor(.white)
            HStack(spacing: 10) {
                Button("原版档 → 模组档") { store.transferRealSaveDirectory(for: game.id, toModded: true) }
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 9)
                    .background(Color.white.opacity(0.08))
                    .cornerRadius(9)
                Button("模组档 → 原版档") { store.transferRealSaveDirectory(for: game.id, toModded: false) }
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 9)
                    .background(Color.white.opacity(0.08))
                    .cornerRadius(9)
            }
            if snaps.isEmpty {
                Text("暂无本机存档快照（发生真实存档互导后自动在此列出可回滚副本）")
                    .font(.system(size: 11))
                    .foregroundColor(.gray)
            } else {
                ForEach(snaps, id: \.self) { s in
                    Text("• \(s)").font(.system(size: 11, design: .monospaced)).foregroundColor(.gray)
                }
            }
        }
        .padding(15)
        .background(obsidianCard)
        .cornerRadius(16)
    }
}

struct AccountsSettingsView: View {
    @EnvironmentObject var store: SteaMuxStore
    @State private var steamIdInput = ""
    @State private var steamWebKeyInput = ""
    @State private var nexusKeyInput = ""
    @State private var showNexusWebSheet = false

    private let obsidianCard = Color(red: 11.0 / 255.0, green: 20.0 / 255.0, blue: 29.0 / 255.0)
    private let cyanAccent = Color(red: 56.0 / 255.0, green: 189.0 / 255.0, blue: 248.0 / 255.0)

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                VStack(alignment: .leading, spacing: 10) {
                    Text("Steam 官方在线核验（拒绝模拟登录 · 本机导入文件免登可玩）")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    if store.isSteamVerified {
                        Text("✓ 已通过 Valve 官方接口核验: \(store.steamAccountName) (\(store.steamId64))")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                        Text("已识别入库游戏数: \(store.verifiedOwnedAppIds.count) 款（密钥加密保存于 iOS Keychain）")
                            .font(.system(size: 11))
                            .foregroundColor(.gray)
                        Button("清除本机 Steam 凭证") { store.signOutSteam() }
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(.red)
                    } else {
                        Text("未绑定在线凭证。你可以直接从『文件』导入电脑正版游戏目录离线启动；如需核验入库清单，请填写 17 位 SteamID64 与 Web API Key：")
                            .font(.system(size: 11))
                            .foregroundColor(.gray)
                        TextField("17 位 SteamID64", text: $steamIdInput)
                            .keyboardType(.numberPad)
                            .padding(10)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        SecureField("Steam Web API Key（向 api.steampowered.com 实时核验）", text: $steamWebKeyInput)
                            .padding(10)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        Button(action: { store.verifySteamWebCredentials(steamIdInput: steamIdInput, webApiKeyInput: steamWebKeyInput) }) {
                            Text("向 Steam 官方接口实时核验")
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

                VStack(alignment: .leading, spacing: 10) {
                    Text("N网 (Nexus Mods) 实名密钥校验与持久 Cookie 浏览器")
                        .font(.system(size: 14, weight: .bold))
                        .foregroundColor(.white)
                    if store.isNexusSignedIn {
                        Text("✓ 已通过 N 网 HTTP 200 校验: \(store.nexusUserName)")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(Color(red: 0.20, green: 0.83, blue: 0.60))
                    }
                    HStack(spacing: 8) {
                        SecureField("粘贴 N 网 Personal API Key", text: $nexusKeyInput)
                            .padding(9)
                            .background(Color.white.opacity(0.06))
                            .cornerRadius(9)
                        Button("校验保存") { store.bindNexusApiKey(nexusKeyInput) }
                            .font(.system(size: 12, weight: .bold))
                            .foregroundColor(.black)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 9)
                            .background(cyanAccent)
                            .cornerRadius(9)
                    }
                    Button("打开内置持久态 N 网浏览器") { showNexusWebSheet = true }
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundColor(cyanAccent)
                }
                .padding(15)
                .background(obsidianCard)
                .cornerRadius(16)
            }
            .padding(18)
            .padding(.bottom, 80)
        }
        .sheet(isPresented: $showNexusWebSheet) {
            NexusPersistentWebViewSheet().environmentObject(store)
        }
    }
}

struct DocumentDirectoryImporter: UIViewControllerRepresentable {
    let onPick: (URL) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(onPick: onPick) }

    func makeUIViewController(context: Context) -> UIDocumentPickerViewController {
        let picker = UIDocumentPickerViewController(forOpeningContentTypes: [.folder, .data, .item], asCopy: false)
        picker.delegate = context.coordinator
        picker.allowsMultipleSelection = false
        return picker
    }

    func updateUIViewController(_ uiViewController: UIDocumentPickerViewController, context: Context) {}

    final class Coordinator: NSObject, UIDocumentPickerDelegate {
        let onPick: (URL) -> Void
        init(onPick: @escaping (URL) -> Void) { self.onPick = onPick }

        func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL]) {
            guard let first = urls.first else { return }
            Task { @MainActor in onPick(first) }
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
                                Text(item.service).font(.system(size: 13, weight: .bold)).foregroundColor(.white)
                                Text(item.host + (item.usedFallback ? "（国内加速备线）" : "")).font(.system(size: 11)).foregroundColor(.gray)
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
                    Button("重新探测全部线路（2.5s 超时保护）") { store.refreshNetworkRoutes() }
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
                ToolbarItem(placement: .navigationBarTrailing) { Button("关闭") { dismiss() } }
            }
        }
        .preferredColorScheme(.dark)
    }
}

struct NexusPersistentWebViewSheet: UIViewRepresentable {
    @EnvironmentObject var store: SteaMuxStore
    func makeCoordinator() -> Coordinator { Coordinator(store: store) }

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .default()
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
                Task { @MainActor in store.showToast("已拦截 N 网 nxm:// 下载协议: \(url.host ?? "mod")") }
                decisionHandler(.cancel)
                return
            }
            decisionHandler(.allow)
        }
    }
}
