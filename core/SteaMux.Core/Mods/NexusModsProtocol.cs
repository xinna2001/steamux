using System.Text.RegularExpressions;

namespace SteaMux.Core.Mods;

public sealed record NxmLinkDescriptor(
    string GameDomain,
    int ModId,
    int FileId,
    string? Key,
    long? ExpiresUnixSeconds);

public static class NexusModsProtocol
{
    public const string ApiBaseV1 = "https://api.nexusmods.com/v1";
    public const string SsoWebSocketEndpoint = "wss://sso.nexusmods.com";

    private static readonly Regex NxmRegex = new(
        @"^nxm://(?<domain>[a-z0-9_-]+)/mods/(?<modId>\d+)/files/(?<fileId>\d+)(?:\?(?<query>[^\s#]+))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryParseNxmLink(string? rawUri, out NxmLinkDescriptor? descriptor)
    {
        descriptor = null;
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return false;
        }

        var match = NxmRegex.Match(rawUri.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["modId"].Value, out var modId) ||
            !int.TryParse(match.Groups["fileId"].Value, out var fileId))
        {
            return false;
        }

        string? key = null;
        long? expires = null;
        var query = match.Groups["query"].Value;
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                var k = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
                var v = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : string.Empty;
                if (k == "key" && !string.IsNullOrWhiteSpace(v))
                {
                    key = v;
                }
                else if (k == "expires" && long.TryParse(v, out var expVal))
                {
                    expires = expVal;
                }
            }
        }

        descriptor = new NxmLinkDescriptor(
            GameDomain: match.Groups["domain"].Value.ToLowerInvariant(),
            ModId: modId,
            FileId: fileId,
            Key: key,
            ExpiresUnixSeconds: expires);
        return true;
    }

    public static Uri BuildDownloadLinkEndpoint(NxmLinkDescriptor nxm)
    {
        var basePath = $"{ApiBaseV1}/games/{Uri.EscapeDataString(nxm.GameDomain)}/mods/{nxm.ModId}/files/{nxm.FileId}/download_link.json";
        if (!string.IsNullOrEmpty(nxm.Key) && nxm.ExpiresUnixSeconds.HasValue)
        {
            basePath += $"?key={Uri.EscapeDataString(nxm.Key)}&expires={nxm.ExpiresUnixSeconds.Value}";
        }

        return new Uri(basePath);
    }
}
