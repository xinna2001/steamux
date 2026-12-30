using SteaMux.Core.Adapters;

namespace SteaMux.Core.Steam;

public enum ShelfFilterTab
{
    InstalledFirst = 0,
    AllDownloadable = 1,
}

public enum GameInstallAndLicenseState
{
    InstalledReady,
    OwnedReadyToDownload,
    UnownedRequiresPurchase,
    PlatformExclusiveUnavailable,
}

public sealed record GameShelfCardModel(
    uint AppId,
    string TitleZh,
    string TitleEn,
    string AccentHex,
    GamePlatformSupport PlatformSupport,
    ModEcosystemKind ModEcosystem,
    GameInstallAndLicenseState State,
    string PrimaryActionLabelZh,
    string? SecondaryActionLabelZh,
    string? BadgeLabelZh,
    string SteamStoreNativeDeepLink,
    string SteamStoreWebFallbackUrl,
    bool HasScopedUpdateAvailable,
    DateTimeOffset? LastPlayedUtc);

/// <summary>
/// Implements the exact SteaMux v4 Game Shelf UX contract:
/// 1. Default tab is strictly <see cref="ShelfFilterTab.InstalledFirst"/> ("已安装"), followed by
///    <see cref="ShelfFilterTab.AllDownloadable"/> ("可下载游戏").
/// 2. Platform-exclusive games (e.g. Don't Starve Together = AndroidOnly) show "Android 专享" on iOS
///    and block pointless multi-GB downloads while remaining 1-click playable on Android.
/// 3. Unowned games display "未入库" + "前往 Steam 商店购买正版" + "刚买完？点击刷新入库状态".
/// </summary>
public sealed class OwnershipAndShelfService
{
    private readonly GameCatalog _catalog;

    public OwnershipAndShelfService(GameCatalog catalog)
    {
        _catalog = catalog;
    }

    public static IReadOnlyList<(ShelfFilterTab Tab, string LabelZh)> GetShelfFilterPills() =>
    [
        (ShelfFilterTab.InstalledFirst, "已安装"),
        (ShelfFilterTab.AllDownloadable, "可下载游戏"),
    ];

    public IReadOnlyList<GameShelfCardModel> BuildShelf(
        HostMobilePlatform currentHost,
        ShelfFilterTab activeTab,
        IReadOnlySet<uint> ownedAppIds,
        IReadOnlySet<uint> installedAppIds,
        IReadOnlySet<uint> updateAvailableAppIds,
        IReadOnlyDictionary<uint, DateTimeOffset> lastPlayedByAppId)
    {
        var cards = new List<GameShelfCardModel>();
        foreach (var adapter in _catalog.All)
        {
            var supportedOnHost = adapter.PlatformSupport == GamePlatformSupport.DualNativeIosAndroid ||
                                  (adapter.PlatformSupport == GamePlatformSupport.AndroidOnly &&
                                   currentHost == HostMobilePlatform.AndroidArm64);

            var isInstalled = supportedOnHost && installedAppIds.Contains(adapter.AppId);
            var isOwned = ownedAppIds.Contains(adapter.AppId);

            if (activeTab == ShelfFilterTab.InstalledFirst && !isInstalled)
            {
                continue;
            }

            GameInstallAndLicenseState state;
            string primaryCta;
            string? secondaryCta = null;
            string? badge;

            if (!supportedOnHost)
            {
                state = GameInstallAndLicenseState.PlatformExclusiveUnavailable;
                primaryCta = "当前设备暂不支持（Android 专享）";
                secondaryCta = "可在安卓端使用同一 Steam 账号一键下载与联机";
                badge = "Android 专享";
            }
            else if (isInstalled && isOwned)
            {
                state = GameInstallAndLicenseState.InstalledReady;
                primaryCta = "立即游玩";
                badge = "已安装";
            }
            else if (isOwned)
            {
                state = GameInstallAndLicenseState.OwnedReadyToDownload;
                primaryCta = "一键下载";
                badge = "Steam 已入库";
            }
            else
            {
                state = GameInstallAndLicenseState.UnownedRequiresPurchase;
                primaryCta = "前往 Steam 商店购买正版";
                secondaryCta = "刚买完？点击刷新入库状态";
                badge = "未入库";
            }

            lastPlayedByAppId.TryGetValue(adapter.AppId, out var lastPlayed);
            DateTimeOffset? lastPlayedNullable = lastPlayed == default ? null : lastPlayed;

            cards.Add(new GameShelfCardModel(
                AppId: adapter.AppId,
                TitleZh: adapter.TitleZh,
                TitleEn: adapter.TitleEn,
                AccentHex: adapter.AccentHex,
                PlatformSupport: adapter.PlatformSupport,
                ModEcosystem: adapter.ModEcosystem,
                State: state,
                PrimaryActionLabelZh: primaryCta,
                SecondaryActionLabelZh: secondaryCta,
                BadgeLabelZh: badge,
                SteamStoreNativeDeepLink: $"steam://store/{adapter.AppId}",
                SteamStoreWebFallbackUrl: $"https://store.steampowered.com/app/{adapter.AppId}/",
                HasScopedUpdateAvailable: isInstalled && updateAvailableAppIds.Contains(adapter.AppId),
                LastPlayedUtc: lastPlayedNullable));
        }

        return cards
            .OrderByDescending(c => c.State == GameInstallAndLicenseState.InstalledReady)
            .ThenByDescending(c => c.LastPlayedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(c => c.State == GameInstallAndLicenseState.PlatformExclusiveUnavailable)
            .ThenBy(c => c.State == GameInstallAndLicenseState.UnownedRequiresPurchase)
            .ThenBy(c => c.AppId)
            .ToList();
    }
}
