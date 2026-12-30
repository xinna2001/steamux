using System.Net;
using System.Text.RegularExpressions;

namespace SteaMux.Core.Steam;

public enum RouteHealthTier
{
    HealthyGreen,
    DomesticFallbackAmber,
    UnreachableRed,
}

public sealed record EndpointProbeSample(
    string ServiceName,
    string Host,
    bool Succeeded,
    int LatencyMs,
    bool UsedDomesticFallback,
    string? ErrorCode = null);

public sealed record NetworkDiagnosticReport(
    RouteHealthTier OverallTier,
    string HeadlineZh,
    string DetailZh,
    bool CanLaunchInstalledGamesOffline,
    IReadOnlyList<string> RecommendedActionsZh,
    IReadOnlyList<EndpointProbeSample> Samples);

/// <summary>
/// Strict Steam + Nexus Mods + Dual-Origin OTA network policy with full Mainland China
/// Steam Cloud OSS/COS/CDN bucket support and 2.5s domestic fallback diagnostics.
/// </summary>
public static class SteamNetworkPolicy
{
    public const int DefaultRouteProbeTimeoutMs = 2500;
    public const string DomesticCommunityMirrorHost = "steamcommunity.rmbgame.net";

    private static readonly string[] OfficialSteamRoots =
    [
        "steampowered.com",
        "steamcommunity.com",
        "steamcontent.com",
        "steamstatic.com",
        "steamserver.net",
    ];

    private static readonly string[] AllowedModAndOtaHosts =
    [
        "api.nexusmods.com",
        "users.nexusmods.com",
        "files.nexus-cdn.com",
        "supporter-files.nexus-cdn.com",
        "steamcommunity.rmbgame.net",
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "cnb.cool",
        "api.cnb.cool",
    ];

    private static readonly Regex[] CloudStoragePatterns =
    [
        // Amazon S3 regional & dualstack
        new(@"^steamcloud-[a-z0-9]+(?:-[a-z0-9]+)*\.s3(?:\.dualstack)?\.[a-z]{2}(?:-[a-z]+)+-[0-9]+\.amazonaws\.com\z", RegexOptions.CultureInvariant),
        // Google Cloud Storage
        new(@"^steamcloud-[a-z0-9]+(?:-[a-z0-9]+)*\.storage\.googleapis\.com\z", RegexOptions.CultureInvariant),
        // Microsoft Azure Blob Storage
        new(@"^steamcloud[a-z0-9]{1,20}\.blob\.core\.windows\.net\z", RegexOptions.CultureInvariant),
        // Alibaba Cloud OSS (Mainland China regional + accelerate endpoints: hangzhou, shanghai, beijing, shenzhen, sgp, hkg, etc.)
        new(@"^steamcloud-[a-z0-9-]+\.oss(?:-[a-z0-9-]+)?\.aliyuncs\.com\z", RegexOptions.CultureInvariant),
        // Tencent Cloud COS (Mainland China Steam Cloud nodes)
        new(@"^steamcloud-[a-z0-9-]+\.cos\.[a-z0-9-]+\.myqcloud\.com\z", RegexOptions.CultureInvariant),
        // Valve UserContent & Akamai CDN
        new(@"^(?:[a-z0-9-]+\.)?steamusercontent\.com\z", RegexOptions.CultureInvariant),
    ];

    private static readonly HashSet<string> CloudStorageExactHosts = new(StringComparer.Ordinal)
    {
        "steamusercontent-a.akamaihd.net",
        "cdn.steamusercontent.com",
    };

    public static bool IsValidDnsHostname(string? host)
    {
        if (string.IsNullOrEmpty(host) || host.Length > 253 ||
            host.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) ||
            IPAddress.TryParse(host, out _))
        {
            return false;
        }

        var normalized = host.ToLowerInvariant();
        return !normalized.Split('.').Any(label =>
            label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-'));
    }

    public static bool IsOfficialSteamUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true } || (uri.Scheme != "https" && uri.Scheme != "wss") ||
            uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (!IsValidDnsHostname(uri.IdnHost))
        {
            return false;
        }

        var normalized = uri.IdnHost.ToLowerInvariant();
        return OfficialSteamRoots.Any(root =>
            normalized == root || normalized.EndsWith("." + root, StringComparison.Ordinal));
    }

    public static bool IsSteamCloudStorageUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true } || uri.Scheme != "https" || uri.Port != 443 ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (!IsValidDnsHostname(uri.IdnHost))
        {
            return false;
        }

        var normalized = uri.IdnHost.ToLowerInvariant();
        return CloudStorageExactHosts.Contains(normalized) ||
               CloudStoragePatterns.Any(p => p.IsMatch(normalized));
    }

    public static bool IsAllowedEcosystemUri(Uri? uri)
    {
        if (IsOfficialSteamUri(uri) || IsSteamCloudStorageUri(uri))
        {
            return true;
        }

        if (uri is not { IsAbsoluteUri: true } || (uri.Scheme != "https" && uri.Scheme != "wss") ||
            uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) ||
            !IsValidDnsHostname(uri.IdnHost))
        {
            return false;
        }

        var normalized = uri.IdnHost.ToLowerInvariant();
        return AllowedModAndOtaHosts.Any(h => normalized == h || normalized.EndsWith("." + h, StringComparison.Ordinal));
    }

    public static string SanitizeUriForDiagnostics(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
            ? $"scheme={uri.Scheme} host={uri.IdnHost} port={uri.Port}"
            : "invalid-uri";

    public static NetworkDiagnosticReport BuildDiagnosticReport(IReadOnlyList<EndpointProbeSample> samples)
    {
        if (samples.Count == 0)
        {
            return new NetworkDiagnosticReport(
                RouteHealthTier.UnreachableRed,
                "尚未完成线路探测",
                "未采集到 Steam 或 N 网连通性数据，已安装游戏仍可直接离线启动。",
                CanLaunchInstalledGamesOffline: true,
                ["点击重新探测线路", "直接离线启动已安装游戏"],
                samples);
        }

        var steamCoreOk = samples.Any(s => s.ServiceName == "SteamCM" && s.Succeeded);
        var workshopSample = samples.FirstOrDefault(s => s.ServiceName == "SteamWorkshop");
        var nexusSample = samples.FirstOrDefault(s => s.ServiceName == "NexusMods");

        if (steamCoreOk && (workshopSample is null || (workshopSample.Succeeded && !workshopSample.UsedDomesticFallback)) &&
            (nexusSample is null || nexusSample.Succeeded))
        {
            return new NetworkDiagnosticReport(
                RouteHealthTier.HealthyGreen,
                "全链路直连畅通",
                "Steam 登录/云存档、创意工坊与 N 网接口均直连正常。",
                CanLaunchInstalledGamesOffline: true,
                ["无需额外操作"],
                samples);
        }

        if (steamCoreOk && ((workshopSample?.UsedDomesticFallback ?? false) || (nexusSample is { Succeeded: false })))
        {
            var notes = new List<string>();
            if (workshopSample?.UsedDomesticFallback == true)
            {
                notes.Add($"创意工坊直连超时（>{DefaultRouteProbeTimeoutMs}ms），已自动切换国内加速节点（{workshopSample.Host}）");
            }
            if (nexusSample is { Succeeded: false })
            {
                notes.Add("N 网接口当前连接超时，可使用本地压缩包导入 Mod");
            }

            return new NetworkDiagnosticReport(
                RouteHealthTier.DomesticFallbackAmber,
                "已启用国内容灾加速路线",
                string.Join("；", notes) + "。Steam 正版下载与云存档不受影响。",
                CanLaunchInstalledGamesOffline: true,
                ["保持国内加速路线浏览工坊", "若 N 网超时可点击『导入本地 Mod 压缩包』", "重新探测线路"],
                samples);
        }

        return new NetworkDiagnosticReport(
            RouteHealthTier.UnreachableRed,
            "Steam / N 网当前无法连接",
            "当前网络无法访问 Steam 核心节点，云存档同步与在线下载暂不可用，但本机已安装的游戏与 Mod 可 100% 正常离线游玩（时长将在联网后自动补记）。",
            CanLaunchInstalledGamesOffline: true,
            ["直接离线启动本机已装游戏", "检查 Wi-Fi / 加速器后点击『重新探测线路』", "通过『导入本地 Mod 包』离线装卸模组"],
            samples);
    }
}
