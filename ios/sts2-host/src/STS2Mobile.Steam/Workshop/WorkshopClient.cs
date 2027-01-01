using System.Globalization;
using SteamKit2.Internal;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Steam.Workshop;

public enum WorkshopBrowseSort
{
    Trend = 0,
    MostSubscribed = 1,
    MostRecent = 2,
    LastUpdated = 3,
    TopRated = 4,
    Subscribed = 5,
}

public sealed record WorkshopPageResult(uint Total, int Page, IReadOnlyList<WorkshopItem> Items);

/// <summary>
/// The game's Steam Workshop over the signed-in Steam connection: the player's subscriptions, search, an item's details and the
/// items it needs, and update checks. Nothing here downloads files (<see cref="WorkshopDownloader"/> does) or subscribes.
/// Connecting can block, so callers on the UI thread go through <see cref="Task.Run(Func{Task})"/>.
/// </summary>
public sealed class WorkshopClient
{
    public const int SearchPageSize = 30;
    public const int SubscribedPageSize = 100;
    /// <summary>The most items one download brings in, the item and everything it needs counted.</summary>
    public const int MaxItemsPerDownload = 25;

    // EPublishedFileQueryType (Steamworks official values, aligned with Sts2MobileLauncher).
    private const uint RankedByVote = 0;
    private const uint RankedByPublicationDate = 1;
    private const uint RankedByTrend = 3;
    private const uint RankedByTotalUniqueSubscriptions = 9;
    private const uint RankedByTextSearch = 12;
    private const uint RankedByLastUpdatedDate = 21;
    private const int SteamLanguageSimplifiedChinese = 6;

    private readonly IWorkshopCalls _calls;
    private readonly SteamConnection? _connection;
    private readonly uint _appId;

    public WorkshopClient(SteamConnection connection) : this(new ConnectionWorkshopCalls(connection), SteamApp.Id, connection) { }

    public WorkshopClient(SteamConnection connection, uint appId) : this(new ConnectionWorkshopCalls(connection), appId, connection) { }

    internal WorkshopClient(IWorkshopCalls calls, uint appId, SteamConnection? connection = null)
    {
        _calls = calls;
        _appId = appId;
        _connection = connection;
    }

    /// <summary>The game's Workshop items the player is subscribed to on Steam.</summary>
    public async Task<IReadOnlyList<WorkshopItem>> GetSubscribedAsync()
    {
        var response = await _calls.SendAsync<CPublishedFile_GetUserFiles_Request, CPublishedFile_GetUserFiles_Response>("GetUserFiles",
            new CPublishedFile_GetUserFiles_Request
            {
                steamid = _calls.SteamId,
                appid = _appId,
                type = "mysubscriptions",
                page = 1,
                numperpage = SubscribedPageSize,
                return_children = true,
                return_short_description = true,
                strip_description_bbcode = true,
            }).ConfigureAwait(false);
        return Items(response.publishedfiledetails);
    }

    /// <summary>The game's Workshop items matching <paramref name="text"/>, or the most subscribed ones for empty text.</summary>
    public async Task<IReadOnlyList<WorkshopItem>> SearchAsync(string text)
    {
        text = text.Trim();
        var response = await _calls.SendAsync<CPublishedFile_QueryFiles_Request, CPublishedFile_QueryFiles_Response>("QueryFiles",
            new CPublishedFile_QueryFiles_Request
            {
                query_type = text.Length == 0 ? RankedByTotalUniqueSubscriptions : RankedByTextSearch,
                search_text = text,
                appid = _appId,
                page = 1,
                numperpage = SearchPageSize,
                return_details = true,
                return_children = true,
                return_short_description = true,
                strip_description_bbcode = true,
            }).ConfigureAwait(false);
        return Items(response.publishedfiledetails);
    }

    /// <summary>
    /// Paginated Workshop browse/search supporting Trend (7-day), Most Subscribed, Most Recent, Last Updated, Top Rated,
    /// and Subscribed tabs, with preview thumbnails, vote score, tags, full description, and batch-resolved creator persona names.
    /// </summary>
    public async Task<WorkshopPageResult> BrowsePageAsync(
        string query,
        WorkshopBrowseSort sort,
        int page = 1,
        int pageSize = SearchPageSize)
    {
        int safePage = Math.Max(1, page);
        uint safePageSize = (uint)Math.Clamp(pageSize, 1, 50);
        string trimmed = (query ?? "").Trim();

        List<PublishedFileDetails> detailsList;
        uint total;
        if (sort == WorkshopBrowseSort.Subscribed)
        {
            var subResp = await _calls.SendAsync<CPublishedFile_GetUserFiles_Request, CPublishedFile_GetUserFiles_Response>("GetUserFiles",
                new CPublishedFile_GetUserFiles_Request
                {
                    steamid = _calls.SteamId,
                    appid = _appId,
                    type = "mysubscriptions",
                    page = (uint)safePage,
                    numperpage = safePageSize,
                    language = SteamLanguageSimplifiedChinese,
                    return_children = true,
                    return_tags = true,
                    return_kv_tags = true,
                    return_vote_data = true,
                    return_metadata = true,
                    return_short_description = false,
                    strip_description_bbcode = true,
                }).ConfigureAwait(false);
            detailsList = subResp.publishedfiledetails;
            total = subResp.total;
        }
        else
        {
            uint queryType = trimmed.Length > 0
                ? RankedByTextSearch
                : sort switch
                {
                    WorkshopBrowseSort.Trend => RankedByTrend,
                    WorkshopBrowseSort.MostSubscribed => RankedByTotalUniqueSubscriptions,
                    WorkshopBrowseSort.MostRecent => RankedByPublicationDate,
                    WorkshopBrowseSort.LastUpdated => RankedByLastUpdatedDate,
                    WorkshopBrowseSort.TopRated => RankedByVote,
                    _ => RankedByTrend,
                };

            var req = new CPublishedFile_QueryFiles_Request
            {
                query_type = queryType,
                search_text = trimmed,
                appid = _appId,
                page = (uint)safePage,
                numperpage = safePageSize,
                language = SteamLanguageSimplifiedChinese,
                return_details = true,
                return_children = true,
                return_tags = true,
                return_kv_tags = true,
                return_vote_data = true,
                return_metadata = true,
                return_short_description = false,
                strip_description_bbcode = true,
            };
            if (queryType == RankedByTrend)
                req.days = 7;

            var resp = await _calls.SendAsync<CPublishedFile_QueryFiles_Request, CPublishedFile_QueryFiles_Response>("QueryFiles", req).ConfigureAwait(false);
            detailsList = resp.publishedfiledetails;
            total = resp.total;
        }

        IReadOnlyDictionary<ulong, string>? authors = null;
        if (_connection != null && detailsList.Count > 0)
        {
            var creatorIds = detailsList.Select(d => d.creator).Where(id => id > 0).Distinct().ToList();
            if (creatorIds.Count > 0)
            {
                try
                {
                    authors = await _connection.GetPersonaNamesAsync(creatorIds).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                catch
                {
                    authors = null;
                }
            }
        }

        var mapped = detailsList.Select(d =>
        {
            string author = authors != null && d.creator > 0 && authors.TryGetValue(d.creator, out string? name) ? name : "";
            return WorkshopItem.From(d, _appId, author);
        }).ToList();

        uint effectiveTotal = Math.Max(total, (uint)((safePage - 1) * pageSize + mapped.Count));
        return new WorkshopPageResult(effectiveTotal, safePage, mapped);
    }

    /// <summary>The items with these ids, each with a <see cref="WorkshopItem.Problem"/> when Steam has no usable item for it.</summary>
    public async Task<IReadOnlyList<WorkshopItem>> GetDetailsAsync(IReadOnlyCollection<ulong> ids)
    {
        if (ids.Count == 0) return [];
        var request = new CPublishedFile_GetDetails_Request
        {
            appid = _appId,
            includechildren = true,
            short_description = true,
            strip_description_bbcode = true,
        };
        request.publishedfileids.AddRange(ids);
        var response = await _calls.SendAsync<CPublishedFile_GetDetails_Request, CPublishedFile_GetDetails_Response>("GetDetails", request).ConfigureAwait(false);
        return Items(response.publishedfiledetails);
    }

    /// <summary>
    /// Fetches rich full-description details (tags, vote score, preview URL, creator name) for <paramref name="id"/>
    /// together with all required prerequisite Workshop items in topological install order.
    /// </summary>
    public async Task<IReadOnlyList<WorkshopItem>> GetRichDetailsWithRequiredAsync(ulong id)
    {
        var found = new Dictionary<ulong, WorkshopItem>();
        var asked = new HashSet<ulong>();
        var wanted = new List<ulong> { id };
        while (wanted.Count > 0)
        {
            if (asked.Count + wanted.Count > MaxItemsPerDownload)
                throw new InvalidDataException($"该模组依赖超过 {MaxItemsPerDownload - 1} 个前置创意工坊项目。");
            asked.UnionWith(wanted);

            var request = new CPublishedFile_GetDetails_Request
            {
                appid = _appId,
                language = SteamLanguageSimplifiedChinese,
                includechildren = true,
                includetags = true,
                includevotes = true,
                includemetadata = true,
                short_description = false,
                strip_description_bbcode = true,
            };
            request.publishedfileids.AddRange(wanted);
            var response = await _calls.SendAsync<CPublishedFile_GetDetails_Request, CPublishedFile_GetDetails_Response>("GetDetails", request).ConfigureAwait(false);

            IReadOnlyDictionary<ulong, string>? authors = null;
            if (_connection != null && response.publishedfiledetails.Count > 0)
            {
                var creatorIds = response.publishedfiledetails.Select(d => d.creator).Where(c => c > 0).Distinct().ToList();
                if (creatorIds.Count > 0)
                {
                    try { authors = await _connection.GetPersonaNamesAsync(creatorIds).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                    catch { authors = null; }
                }
            }

            foreach (var details in response.publishedfiledetails)
            {
                string author = authors != null && details.creator > 0 && authors.TryGetValue(details.creator, out string? nm) ? nm : "";
                var item = WorkshopItem.From(details, _appId, author);
                found.TryAdd(item.Id, item);
            }
            foreach (ulong missing in wanted.Where(missing => !found.ContainsKey(missing)))
            {
                found[missing] = new WorkshopItem(missing, "创意工坊项目 " + missing, 0, "", 0, 0, 0, [], [], $"Steam 未返回创意工坊项目 {missing} 的详情。");
            }
            wanted = found.Values.SelectMany(item => item.Required).Distinct().Where(required => !asked.Contains(required)).ToList();
        }

        var ordered = new List<WorkshopItem>();
        var placed = new HashSet<ulong>();
        Place(id);
        return ordered;

        void Place(ulong at)
        {
            if (!placed.Add(at)) return;
            var item = found[at];
            foreach (ulong required in item.Required) Place(required);
            ordered.Add(item);
        }
    }

    /// <summary>
    /// The item and every item it needs, directly or through another, each one after the items it needs. An id Steam does not answer
    /// for comes back as an item with a problem, so nothing needed goes missing quietly.
    /// </summary>
    public async Task<IReadOnlyList<WorkshopItem>> WithRequiredAsync(ulong id)
    {
        var found = new Dictionary<ulong, WorkshopItem>();
        var asked = new HashSet<ulong>();
        var wanted = new List<ulong> { id };
        while (wanted.Count > 0)
        {
            if (asked.Count + wanted.Count > MaxItemsPerDownload)
                throw new InvalidDataException($"This mod needs more than {MaxItemsPerDownload - 1} other Workshop items.");
            asked.UnionWith(wanted);
            foreach (var item in await GetDetailsAsync(wanted).ConfigureAwait(false)) found.TryAdd(item.Id, item);
            foreach (ulong missing in wanted.Where(missing => !found.ContainsKey(missing)))
                found[missing] = new WorkshopItem(missing, "Workshop item " + missing, 0, "", 0, 0, 0, [], [], $"Steam did not answer for Workshop item {missing}.");
            wanted = found.Values.SelectMany(item => item.Required).Distinct().Where(required => !asked.Contains(required)).ToList();
        }
        var ordered = new List<WorkshopItem>();
        var placed = new HashSet<ulong>();
        Place(id);
        return ordered;

        void Place(ulong at)
        {
            if (!placed.Add(at)) return;
            var item = found[at];
            foreach (ulong required in item.Required) Place(required);
            ordered.Add(item);
        }
    }

    /// <summary>
    /// The installed Workshop mods whose item now has another upload for <paramref name="branch"/> than the one installed. Items Steam
    /// no longer offers are left out, since there is nothing to update them to.
    /// </summary>
    /// <param name="installed">Each installed item's id and the upload it came from.</param>
    public async Task<IReadOnlyList<WorkshopDownload>> CheckUpdatesAsync(IReadOnlyDictionary<ulong, ulong> installed, string branch, WorkshopAppInfo app)
    {
        var updates = new List<WorkshopDownload>();
        foreach (var item in await GetDetailsAsync(installed.Keys.ToList()).ConfigureAwait(false))
        {
            if (item.Problem != null || !installed.TryGetValue(item.Id, out ulong current)) continue;
            ulong manifest = item.ManifestFor(branch, app.BranchesOldestFirst);
            if (manifest != 0 && manifest != current) updates.Add(new WorkshopDownload(item, manifest));
        }
        return updates;
    }

    /// <summary>A Workshop item's id from what the player typed: the number, or the address of its Steam Community page. Null otherwise.</summary>
    public static ulong? ParseId(string text)
    {
        text = text.Trim();
        if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)) return id == 0 ? null : id;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;
        if (uri.Host != "steamcommunity.com" && !uri.Host.EndsWith(".steamcommunity.com", StringComparison.Ordinal)) return null;
        if (!uri.AbsolutePath.TrimEnd('/').EndsWith("/filedetails", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (string part in uri.Query.TrimStart('?').Split('&'))
            if (part.StartsWith("id=", StringComparison.Ordinal) && ulong.TryParse(part[3..], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0)
                return id;
        return null;
    }

    private List<WorkshopItem> Items(IEnumerable<PublishedFileDetails> details) => details.Select(item => WorkshopItem.From(item, _appId)).ToList();
}
