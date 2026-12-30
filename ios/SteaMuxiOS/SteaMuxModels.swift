import Foundation
import SwiftUI

enum MainBottomTab: Int {
    case gameShelf = 0
    case accountsAndSettings = 1
}

enum ShelfFilterMode: Int, CaseIterable {
    case installedFirst = 0
    case allDownloadable = 1

    var title: String {
        switch self {
        case .installedFirst: return "已就绪本机"
        case .allDownloadable: return "全部支持目录"
        }
    }
}

enum RouteHealthLevel: String, Codable {
    case healthyGreen
    case fallbackAmber
    case unreachableRed

    var tintColor: Color {
        switch self {
        case .healthyGreen: return Color(red: 0.20, green: 0.83, blue: 0.60)
        case .fallbackAmber: return Color(red: 0.96, green: 0.62, blue: 0.04)
        case .unreachableRed: return Color(red: 0.97, green: 0.44, blue: 0.44)
        }
    }

    var shortBadge: String {
        switch self {
        case .healthyGreen: return "线路直连"
        case .fallbackAmber: return "国内加速中"
        case .unreachableRed: return "离线模式"
        }
    }
}

struct RouteProbeItem: Identifiable, Codable {
    var id: String { service }
    let service: String
    let host: String
    let ok: Bool
    let latencyMs: Int
    let usedFallback: Bool
}

struct BootModeSpec: Identifiable, Codable, Hashable {
    let id: String
    let title: String
    let subtitle: String
}

enum ModEcosystemType: String, Codable {
    case steamWorkshop = "Steam 创意工坊"
    case nexusMods = "N网 (Nexus Mods)"
}

enum PlatformCapability: String, Codable {
    case dualIosAndroid
    case iosIndependentEval
    case androidExclusive
}

/// Strictly honest 4-tier local readiness state — ZERO simulated/fake "installed" or "cloud synced" badges!
enum LocalGameReadinessTier: Equatable {
    case androidExclusiveBlocked
    case missingDepotFiles(expectedFilesHint: String)
    case depotVerifiedMissingRuntime(depotDetail: String, missingDylibName: String)
    case fullyReadyToBoot(depotDetail: String, dylibPath: String, payloadPath: String)
}

enum OptionalModGestureSlot: String, CaseIterable, Codable {
    case noneHidden = "none"
    case threeFingerTapDrawer = "three-finger-tap"
    case topPauseUtilityMenu = "pause-utility-menu"

    var labelZh: String {
        switch self {
        case .noneHidden: return "默认不加任何按钮（沿用原版直触）"
        case .threeFingerTapDrawer: return "收进三指轻点抽屉（不占单指双击）"
        case .topPauseUtilityMenu: return "收进左上暂停折叠栏"
        }
    }
}

struct ModItemModel: Identifiable, Codable, Hashable {
    let id: String
    let appId: UInt32
    let originalTitle: String
    let version: String
    let diskFolderName: String
    let sourceLabel: String
    var enabled: Bool
    let explicitCoreLib: Bool
    let requiredModIds: [String]
    let requiredModNames: [String]
    let optionalKeyCode: String?
    var chosenGestureSlot: OptionalModGestureSlot
}

enum InteractiveTouchSandboxKind: String, Identifiable {
    case sts2CardArena
    case stardewTopDownFarm

    var id: String { rawValue }
}

struct GameDescriptor: Identifiable {
    let id: UInt32
    let slug: String
    let titleZh: String
    let titleEn: String
    let engineBadge: String
    let accentRed: Double
    let accentGreen: Double
    let accentBlue: Double
    let capability: PlatformCapability
    let modEcosystem: ModEcosystemType
    let nexusDomain: String?
    let runtimePackId: String
    let runtimeDylibFilename: String
    let runtimePackSizeMb: Int
    let bootModes: [BootModeSpec]
    let defaultBootModeId: String
    let expectedDepotFilesHint: String
    let touchSandboxKind: InteractiveTouchSandboxKind?
    let engineeringStageNote: String

    var accentColor: Color {
        Color(red: accentRed, green: accentGreen, blue: accentBlue)
    }

    var steamStoreAppURL: URL {
        URL(string: "steam://store/\(id)")!
    }

    var steamStoreWebURL: URL {
        URL(string: "https://store.steampowered.com/app/\(id)/")!
    }
}

enum FlagshipCatalog {
    static let allGames: [GameDescriptor] = [
        GameDescriptor(
            id: 2868840,
            slug: "slay-the-spire-2",
            titleZh: "杀戮尖塔 2",
            titleEn: "Slay the Spire 2",
            engineBadge: "Godot 4.5.1 · Mono 0%-JIT · 内置卡牌常驻直触",
            accentRed: 0.22, accentGreen: 0.74, accentBlue: 0.97,
            capability: .dualIosAndroid,
            modEcosystem: .steamWorkshop,
            nexusDomain: "slaythespire2",
            runtimePackId: "godot45-mono-arm64",
            runtimeDylibFilename: "libgodot45_mono_ios.dylib",
            runtimePackSizeMb: 42,
            bootModes: [
                BootModeSpec(id: "vanilla-or-workshop", title: "原汁原味启动（自动挂载已启用工坊模组）", subtitle: "内置卡牌直触常驻生效 · 玩家 Mod 默认零屏幕悬浮键"),
                BootModeSpec(id: "pure-vanilla-safe", title: "纯净原版模式（仅跳过玩家 Mod，100% 保留卡牌直触）", subtitle: "排障或纯原版游玩时使用，轻点抬牌/上拖瞄准/防误触结束回合完整保留")
            ],
            defaultBootModeId: "vanilla-or-workshop",
            expectedDepotFilesHint: "Slay the Spire 2.pck (GDPC v3, Godot 4.5) + sts2.dll",
            touchSandboxKind: .sts2CardArena,
            engineeringStageNote: "iOS 运行桥 + GDPC 4.5 实包校验 + 内置卡牌直触状态机已接入（可点下方按钮真机实测手感）"
        ),
        GameDescriptor(
            id: 413150,
            slug: "stardew-valley",
            titleZh: "星露谷物语",
            titleEn: "Stardew Valley",
            engineBadge: "FNA · 0%-JIT 解释器桥 · 内置俯视角常驻直触",
            accentRed: 0.20, accentGreen: 0.83, accentBlue: 0.60,
            capability: .dualIosAndroid,
            modEcosystem: .nexusMods,
            nexusDomain: "stardewvalley",
            runtimePackId: "fna-smapi452-arm64",
            runtimeDylibFilename: "libfna_sdv_ios.dylib",
            runtimePackSizeMb: 36,
            bootModes: [
                BootModeSpec(id: "smapi-452", title: "SMAPI 4.5.2 模组引导（内置直触常驻 + Mod 默认零按钮）", subtitle: "挂载独立 Mods 目录，第三方 Mod 默认不添屏幕按钮，仅按需收进手势抽屉"),
                BootModeSpec(id: "pure-vanilla", title: "纯净原版直启（跳过全部玩家 Mod，100% 保留俯视角直触）", subtitle: "由内置直触引导层加载只读 Stardew Valley.dll，点地绕障/排队浇水/分堆完整可用")
            ],
            defaultBootModeId: "smapi-452",
            expectedDepotFilesHint: "Stardew Valley.dll + Content/ 目录",
            touchSandboxKind: .stardewTopDownFarm,
            engineeringStageNote: "iOS 运行桥 + 纯原版常驻直触解耦 + 俯视角寻路/排队/防误砍/分堆状态机已接入（可点下方真机实测）"
        ),
        GameDescriptor(
            id: 2868860,
            slug: "card-survival-fantasy-forest",
            titleZh: "卡牌生存：奇幻森林",
            titleEn: "Card Survival: Fantasy Forest",
            engineBadge: "Unity 2019.4 · Metal 头部重定向 · 独立评估态",
            accentRed: 0.65, accentGreen: 0.55, accentBlue: 0.98,
            capability: .iosIndependentEval,
            modEcosystem: .nexusMods,
            nexusDomain: "cardsurvivalfantasyforest",
            runtimePackId: "unity2019-hybridclr-arm64",
            runtimeDylibFilename: "libunity2019_hybridclr_ios.dylib",
            runtimePackSizeMb: 48,
            bootModes: [
                BootModeSpec(id: "bepinex-54", title: "BepInEx 5.4 模组引导（复用卡牌直触母版）", subtitle: "支持 CSFFModFramework 等模组，macOS Metal 资源头无损重映射"),
                BootModeSpec(id: "pure-vanilla", title: "纯净原版直启（保留卡牌直触）", subtitle: "跳过 BepInEx 插件目录，保留卡牌点阅与拖拽直触")
            ],
            defaultBootModeId: "bepinex-54",
            expectedDepotFilesHint: "Managed/Assembly-CSharp.dll + globalgamemanagers (macOS Metal Depot 2868862)",
            touchSandboxKind: .sts2CardArena,
            engineeringStageNote: "单独评估：Unity 2019.4 Metal 资产头重定向与卡牌直触母版可复用；iOS 免 JIT 尚需独立 HybridCLR 运行库，未备齐前如实拦截"
        ),
        GameDescriptor(
            id: 322330,
            slug: "dont-starve-together",
            titleZh: "饥荒联机版",
            titleEn: "Don't Starve Together",
            engineBadge: "Klei C++ · Android 专享完整电脑版",
            accentRed: 0.96, accentGreen: 0.62, accentBlue: 0.04,
            capability: .androidExclusive,
            modEcosystem: .steamWorkshop,
            nexusDomain: "dontstarvetogether",
            runtimePackId: "box64-wine-dxvk-dst-arm64",
            runtimeDylibFilename: "",
            runtimePackSizeMb: 58,
            bootModes: [
                BootModeSpec(id: "pc-crossplay-mods", title: "Android 端 100% 完整电脑版直跑", subtitle: "绝不阉割瘦身，iOS 端按约定暂缓")
            ],
            defaultBootModeId: "pc-crossplay-mods",
            expectedDepotFilesHint: "Android 专享（data/ + bin64/dontstarve_steam_x64.exe）",
            touchSandboxKind: nil,
            engineeringStageNote: "严格遵守零阉割红线：iOS 端暂缓不做瘦身版，完整电脑版由 Android 端承接"
        )
    ]
}
