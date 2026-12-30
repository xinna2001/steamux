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
        case .installedFirst: return "已安装"
        case .allDownloadable: return "可下载游戏"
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
    case androidExclusive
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
    let runtimePackSizeMb: Int
    let bootModes: [BootModeSpec]
    let defaultBootModeId: String
    let installedBuildId: String
    let remoteBuildId: String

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
            engineBadge: "Godot 4.5 · Mono 0%-JIT",
            accentRed: 0.22, accentGreen: 0.74, accentBlue: 0.97,
            capability: .dualIosAndroid,
            modEcosystem: .steamWorkshop,
            nexusDomain: "slaythespire2",
            runtimePackId: "godot45-mono-arm64",
            runtimePackSizeMb: 42,
            bootModes: [
                BootModeSpec(id: "vanilla-or-workshop", title: "原汁原味启动（自动挂载已启用工坊模组）", subtitle: "零内置作弊开关 · 100% 遵循正版规则与你自选的创意工坊 Mod"),
                BootModeSpec(id: "pure-vanilla-safe", title: "纯净安全模式（临时跳过全部 Mod）", subtitle: "不卸载已装模组，临时以纯原版模式启动排障")
            ],
            defaultBootModeId: "vanilla-or-workshop",
            installedBuildId: "17820411",
            remoteBuildId: "17894205"
        ),
        GameDescriptor(
            id: 413150,
            slug: "stardew-valley",
            titleZh: "星露谷物语",
            titleEn: "Stardew Valley",
            engineBadge: "FNA · SMAPI 4.5.2 无损双模",
            accentRed: 0.20, accentGreen: 0.83, accentBlue: 0.60,
            capability: .dualIosAndroid,
            modEcosystem: .nexusMods,
            nexusDomain: "stardewvalley",
            runtimePackId: "fna-smapi452-arm64",
            runtimePackSizeMb: 36,
            bootModes: [
                BootModeSpec(id: "smapi-452", title: "SMAPI 4.5.2 模组引导", subtitle: "挂载独立 Mods 目录与 N 网模组，零修改原版只读文件"),
                BootModeSpec(id: "pure-vanilla", title: "纯净原版直启", subtitle: "直接引导只读 Stardew Valley.dll，随时切回原版联机")
            ],
            defaultBootModeId: "smapi-452",
            installedBuildId: "16150900",
            remoteBuildId: "16150900"
        ),
        GameDescriptor(
            id: 2868860,
            slug: "card-survival-fantasy-forest",
            titleZh: "卡牌生存：奇幻森林",
            titleEn: "Card Survival: Fantasy Forest",
            engineBadge: "Unity 2019.4 · HybridCLR + Metal",
            accentRed: 0.65, accentGreen: 0.55, accentBlue: 0.98,
            capability: .dualIosAndroid,
            modEcosystem: .nexusMods,
            nexusDomain: "cardsurvivalfantasyforest",
            runtimePackId: "unity2019-hybridclr-arm64",
            runtimePackSizeMb: 48,
            bootModes: [
                BootModeSpec(id: "bepinex-54", title: "BepInEx 5.4 模组引导", subtitle: "支持 CSFFModFramework / WikiMod / 防自动保存卡顿等 N 网模组"),
                BootModeSpec(id: "pure-vanilla", title: "纯净原版直启", subtitle: "跳过 BepInEx 插件目录，纯原版卡牌生存体验")
            ],
            defaultBootModeId: "bepinex-54",
            installedBuildId: "0.70f",
            remoteBuildId: "0.70f"
        ),
        GameDescriptor(
            id: 322330,
            slug: "dont-starve-together",
            titleZh: "饥荒联机版",
            titleEn: "Don't Starve Together",
            engineBadge: "Klei C++ · Android 专享容器",
            accentRed: 0.96, accentGreen: 0.62, accentBlue: 0.04,
            capability: .androidExclusive,
            modEcosystem: .steamWorkshop,
            nexusDomain: "dontstarvetogether",
            runtimePackId: "box64-wine-dxvk-dst-arm64",
            runtimePackSizeMb: 58,
            bootModes: [
                BootModeSpec(id: "pc-crossplay-mods", title: "PC 联机与创意工坊模组模式", subtitle: "Android 端直跑 Steam PC 原版，支持直连电脑好友联机房")
            ],
            defaultBootModeId: "pc-crossplay-mods",
            installedBuildId: "770015",
            remoteBuildId: "770015"
        )
    ]

    static func defaultSeedMods(for appId: UInt32) -> [ModItemModel] {
        switch appId {
        case 2868840:
            return [
                ModItemModel(
                    id: "BaseLib.StS2",
                    appId: 2868840,
                    originalTitle: "BaseLib (StS2 Modding Core)",
                    version: "1.4.2",
                    diskFolderName: "2868840_baselib",
                    sourceLabel: "创意工坊",
                    enabled: true,
                    explicitCoreLib: true,
                    requiredModIds: [],
                    requiredModNames: []
                ),
                ModItemModel(
                    id: "MegaCrit.DamageMeter",
                    appId: 2868840,
                    originalTitle: "Combat Damage & Relic Tracker",
                    version: "2.1.0",
                    diskFolderName: "2868840_damagemeter",
                    sourceLabel: "创意工坊",
                    enabled: true,
                    explicitCoreLib: false,
                    requiredModIds: ["BaseLib.StS2"],
                    requiredModNames: ["BaseLib (StS2 Modding Core)"]
                )
            ]
        case 413150:
            return [
                ModItemModel(
                    id: "Pathoschild.ContentPatcher",
                    appId: 413150,
                    originalTitle: "Content Patcher",
                    version: "2.4.4",
                    diskFolderName: "ContentPatcher",
                    sourceLabel: "N网 #1915",
                    enabled: true,
                    explicitCoreLib: true,
                    requiredModIds: [],
                    requiredModNames: []
                ),
                ModItemModel(
                    id: "FlashShifter.SVE",
                    appId: 413150,
                    originalTitle: "Stardew Valley Expanded",
                    version: "1.15.6",
                    diskFolderName: "StardewValleyExpanded",
                    sourceLabel: "N网 #3753",
                    enabled: true,
                    explicitCoreLib: false,
                    requiredModIds: ["Pathoschild.ContentPatcher", "FlashShifter.FarmTypeManager"],
                    requiredModNames: ["Content Patcher", "Farm Type Manager"]
                )
            ]
        case 2868860:
            return [
                ModItemModel(
                    id: "CSFFModFramework",
                    appId: 2868860,
                    originalTitle: "CSFFModFramework",
                    version: "2.1.0",
                    diskFolderName: "CSFF_Mod_Framework",
                    sourceLabel: "N网 #12",
                    enabled: true,
                    explicitCoreLib: true,
                    requiredModIds: [],
                    requiredModNames: []
                ),
                ModItemModel(
                    id: "astralsnow.CSFFStopAutoSave",
                    appId: 2868860,
                    originalTitle: "Stop Auto-Save Stutter Fix",
                    version: "1.0.0",
                    diskFolderName: "CSFFStopAutoSave",
                    sourceLabel: "N网 #38",
                    enabled: true,
                    explicitCoreLib: false,
                    requiredModIds: ["CSFFModFramework"],
                    requiredModNames: ["CSFFModFramework"]
                )
            ]
        default:
            return []
        }
    }
}
