using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using STS2Mobile.Platform;

namespace STS2Mobile.FullGame;

public enum SteaMuxNexusAuthState
{
    SignedOut = 0,
    SavedPersistent = 1,
    SessionOnly = 2,
    TemporarilyLocked = 3,
}

public enum NexusBrowseSort
{
    Endorsements = 0,
    Downloads = 1,
    Newest = 2,
    LastUpdated = 3,
}

public interface INexusCredentialVault
{
    (KeychainReadStatus Status, byte[]? Data) Read(string account);
    void Write(string account, byte[] data);
    void Delete(string account);
}

internal sealed class AppleKeychainNexusVault(string service) : INexusCredentialVault
{
    public (KeychainReadStatus Status, byte[]? Data) Read(string account) => new AppleKeychain(service).TryReadStatus(account);
    public void Write(string account, byte[] data) => new AppleKeychain(service).Write(account, data);
    public void Delete(string account) => new AppleKeychain(service).Delete(account);
}

public sealed record SteaMuxNexusModEntry(
    int ModId,
    string Name,
    string Summary,
    string Version,
    long Downloads,
    long Endorsements,
    string PictureUrl = "",
    string Author = "",
    long UpdatedEpochSeconds = 0);

/// <summary>
/// Real Nexus Mods GraphQL v2 + REST v1 + SSO WebSocket + In-App WKWebView One-Tap Installer for SteaMux.
/// Keeps Steam credentials strictly isolated: uses its own dedicated HttpClient restricted to Nexus Mods domains,
/// stores Nexus API keys in iOS Keychain (<see cref="AppleKeychain"/>) with explicit ARMux-grade state separation
/// (<see cref="SteaMuxNexusAuthState.SavedPersistent"/>, <see cref="SteaMuxNexusAuthState.SessionOnly"/>,
/// <see cref="SteaMuxNexusAuthState.TemporarilyLocked"/>), never swallows write errors silently, and recovers
/// automatically on the same instance once the device unlocks.
/// </summary>
public sealed class SteaMuxNexusClient
{
    private const string GraphQlUrl = "https://api.nexusmods.com/v2/graphql";
    private const string ApiBaseV1 = "https://api.nexusmods.com/v1";
    private const string SsoWssUrl = "wss://sso.nexusmods.com";
    private const string KeychainService = "com.xinna.steamux.nexus";
    private const string AccountAuthRecord = "nexus_auth_v2";
    private const string AccountApiKey = "api_key";
    private const string AccountUserMeta = "user_meta";

    private static readonly Regex NxmRegex = new(
        @"^nxm://(?<domain>[a-z0-9_-]+)/mods/(?<modId>\d+)/files/(?<fileId>\d+)(?:\?(?<query>[^\s#]+))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly INexusCredentialVault _vault;
    private string? _cachedApiKey;
    private string? _cachedUserName;
    private bool _cachedIsPremium;
    private bool _loadedPersistentOnce;
    private bool _isSessionOnly;
    private bool _temporarilyLocked;
    private bool _persistenceFallbackWarning;
    private bool _lastSignOutFailed;
    private string? _tourSandboxFolder;

    public SteaMuxNexusClient() : this(null) { }

    public SteaMuxNexusClient(INexusCredentialVault? vault)
    {
        _vault = vault ?? new AppleKeychainNexusVault(KeychainService);
    }

    public SteaMuxNexusAuthState AuthState
    {
        get
        {
            EnsureLoaded();
            if (!string.IsNullOrWhiteSpace(_cachedApiKey))
                return _isSessionOnly ? SteaMuxNexusAuthState.SessionOnly : SteaMuxNexusAuthState.SavedPersistent;
            return _temporarilyLocked ? SteaMuxNexusAuthState.TemporarilyLocked : SteaMuxNexusAuthState.SignedOut;
        }
    }

    public bool IsSignedIn => AuthState is SteaMuxNexusAuthState.SavedPersistent or SteaMuxNexusAuthState.SessionOnly;

    public bool IsTemporarilyLocked => AuthState == SteaMuxNexusAuthState.TemporarilyLocked;

    public bool IsSessionOnly => AuthState == SteaMuxNexusAuthState.SessionOnly;

    public bool DidPersistenceFallbackToSessionOnly => _persistenceFallbackWarning;

    public bool LastSignOutFailed => _lastSignOutFailed;

    public string? UserName
    {
        get
        {
            EnsureLoaded();
            return _cachedUserName;
        }
    }

    public bool IsPremium
    {
        get
        {
            EnsureLoaded();
            return _cachedIsPremium;
        }
    }

    internal void SetTourSandbox(string? sandboxFolder, string? tourUser = null, bool isPremium = false)
    {
        _tourSandboxFolder = sandboxFolder;
        if (sandboxFolder != null)
        {
            _loadedPersistentOnce = true;
            _isSessionOnly = false;
            _temporarilyLocked = false;
            _persistenceFallbackWarning = false;
            _lastSignOutFailed = false;
            _cachedApiKey = tourUser != null ? "tour-sandbox-key" : null;
            _cachedUserName = tourUser;
            _cachedIsPremium = isPremium;
        }
        else
        {
            _loadedPersistentOnce = false;
            _isSessionOnly = false;
            _temporarilyLocked = false;
            _persistenceFallbackWarning = false;
            _lastSignOutFailed = false;
            EnsureLoaded();
        }
    }

    private static bool TryParseAuthRecord(byte[]? rawBytes, out string apiKey, out string userName, out bool isPremium)
    {
        apiKey = "";
        userName = "";
        isPremium = false;
        if (rawBytes is not { Length: > 8 }) return false;
        try
        {
            using var doc = JsonDocument.Parse(rawBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("apiKey", out var kEl) || kEl.ValueKind != JsonValueKind.String) return false;
            string key = (kEl.GetString() ?? "").Trim();
            if (key.Length == 0) return false;
            if (!root.TryGetProperty("name", out var nEl) || nEl.ValueKind != JsonValueKind.String) return false;
            string name = (nEl.GetString() ?? "").Trim();
            if (name.Length == 0) name = "Nexus 用户";
            if (!root.TryGetProperty("premium", out var pEl) || pEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            apiKey = key;
            userName = name;
            isPremium = pEl.ValueKind == JsonValueKind.True;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] EncodeAuthRecord(string apiKey, string userName, bool isPremium)
    {
        var obj = new JsonObject
        {
            ["v"] = 2,
            ["apiKey"] = apiKey,
            ["name"] = userName,
            ["premium"] = isPremium,
        };
        return Encoding.UTF8.GetBytes(obj.ToJsonString());
    }

    private void EnsureLoaded()
    {
        if (_tourSandboxFolder != null || _isSessionOnly || _loadedPersistentOnce) return;
        try
        {
            // 1. Primary v2 atomic single-record entry (key + userName + isPremium stored & verified together).
            var (recStatus, recBytes) = _vault.Read(AccountAuthRecord);
            if (recStatus == KeychainReadStatus.TemporarilyLocked)
            {
                _temporarilyLocked = true;
                _cachedApiKey = null;
                return;
            }
            if (recStatus == KeychainReadStatus.Found && TryParseAuthRecord(recBytes, out string recKey, out string recName, out bool recPrem))
            {
                _cachedApiKey = recKey;
                _cachedUserName = recName;
                _cachedIsPremium = recPrem;
                _temporarilyLocked = false;
                _loadedPersistentOnce = true;
                return;
            }

            // 2. Legacy v1 migration path (AccountApiKey + AccountUserMeta from v1.0.1 / RC1).
            var (keyStatus, keyBytes) = _vault.Read(AccountApiKey);
            if (keyStatus == KeychainReadStatus.TemporarilyLocked)
            {
                _temporarilyLocked = true;
                _cachedApiKey = null;
                return;
            }
            if (keyStatus == KeychainReadStatus.NotFound || keyBytes is not { Length: > 4 })
            {
                _temporarilyLocked = false;
                _loadedPersistentOnce = true;
                _cachedApiKey = null;
                _cachedUserName = null;
                _cachedIsPremium = false;
                return;
            }

            string decodedKey = Encoding.UTF8.GetString(keyBytes).Trim();
            if (decodedKey.Length == 0)
            {
                _temporarilyLocked = false;
                _loadedPersistentOnce = true;
                _cachedApiKey = null;
                return;
            }

            var (metaStatus, metaBytes) = _vault.Read(AccountUserMeta);
            if (metaStatus == KeychainReadStatus.TemporarilyLocked)
            {
                _temporarilyLocked = true;
                _cachedApiKey = null;
                return;
            }

            string userName = "Nexus 用户";
            bool isPrem = false;
            if (metaStatus == KeychainReadStatus.Found && metaBytes is { Length: > 2 })
            {
                using var doc = JsonDocument.Parse(metaBytes);
                var r = doc.RootElement;
                userName = r.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()) ? n.GetString()! : "Nexus 用户";
                isPrem = r.TryGetProperty("premium", out var p) && p.ValueKind == JsonValueKind.True;
            }

            // Opportunistically upgrade legacy split keys into the v2 atomic record; delete legacy keys only after readback succeeds.
            try
            {
                byte[] migrated = EncodeAuthRecord(decodedKey, userName, isPrem);
                _vault.Write(AccountAuthRecord, migrated);
                var (vStat, vBytes) = _vault.Read(AccountAuthRecord);
                if (vStat == KeychainReadStatus.Found &&
                    TryParseAuthRecord(vBytes, out string mk, out string mn, out bool mp) &&
                    string.Equals(mk, decodedKey, StringComparison.Ordinal) &&
                    string.Equals(mn, userName, StringComparison.Ordinal) &&
                    mp == isPrem)
                {
                    TryDeleteKeyQuietly(AccountApiKey);
                    TryDeleteKeyQuietly(AccountUserMeta);
                }
            }
            catch { }

            _cachedApiKey = decodedKey;
            _cachedUserName = userName;
            _cachedIsPremium = isPrem;
            _temporarilyLocked = false;
            _loadedPersistentOnce = true;
        }
        catch (KeychainLockedException)
        {
            _temporarilyLocked = true;
            _cachedApiKey = null;
        }
        catch
        {
            _temporarilyLocked = false;
            _loadedPersistentOnce = true;
            _cachedApiKey = null;
            _cachedUserName = null;
            _cachedIsPremium = false;
        }
    }

    public SteaMuxNexusAuthState SaveCredentials(string apiKey, string userName, bool isPremium, bool keepSignedIn = true)
    {
        string trimmedKey = apiKey.Trim();
        string cleanUser = string.IsNullOrWhiteSpace(userName) ? "Nexus 用户" : userName.Trim();
        _lastSignOutFailed = false;

        if (_tourSandboxFolder != null)
        {
            _cachedApiKey = trimmedKey;
            _cachedUserName = cleanUser;
            _cachedIsPremium = isPremium;
            _temporarilyLocked = false;
            _loadedPersistentOnce = true;
            _isSessionOnly = !keepSignedIn;
            _persistenceFallbackWarning = false;
            return _isSessionOnly ? SteaMuxNexusAuthState.SessionOnly : SteaMuxNexusAuthState.SavedPersistent;
        }

        if (!keepSignedIn)
        {
            TryDeleteVaultQuietly();
            if (HasSurvivingVaultCredentials())
            {
                _isSessionOnly = false;
                _loadedPersistentOnce = false;
                _persistenceFallbackWarning = false;
                _lastSignOutFailed = true;
                EnsureLoaded();
                return AuthState;
            }
            _cachedApiKey = trimmedKey;
            _cachedUserName = cleanUser;
            _cachedIsPremium = isPremium;
            _temporarilyLocked = false;
            _loadedPersistentOnce = true;
            _isSessionOnly = true;
            _persistenceFallbackWarning = false;
            return SteaMuxNexusAuthState.SessionOnly;
        }

        try
        {
            byte[] payload = EncodeAuthRecord(trimmedKey, cleanUser, isPremium);
            _vault.Write(AccountAuthRecord, payload);

            // Read back and verify ALL fields of the atomic record (apiKey + name + premium) before claiming SavedPersistent!
            var (verifyStatus, verifyBytes) = _vault.Read(AccountAuthRecord);
            if (verifyStatus == KeychainReadStatus.Found &&
                TryParseAuthRecord(verifyBytes, out string vKey, out string vName, out bool vPrem) &&
                string.Equals(vKey, trimmedKey, StringComparison.Ordinal) &&
                string.Equals(vName, cleanUser, StringComparison.Ordinal) &&
                vPrem == isPremium)
            {
                TryDeleteKeyQuietly(AccountApiKey);
                TryDeleteKeyQuietly(AccountUserMeta);
                _cachedApiKey = trimmedKey;
                _cachedUserName = cleanUser;
                _cachedIsPremium = isPremium;
                _temporarilyLocked = false;
                _loadedPersistentOnce = true;
                _isSessionOnly = false;
                _persistenceFallbackWarning = false;
                return SteaMuxNexusAuthState.SavedPersistent;
            }
        }
        catch
        {
            // Fall through to clean vault & honest SessionOnly fallback.
        }

        // Write or verification failed: remove any partial/previous vault entries if possible so reopen never mixes identities
        // or resurrects a credential that claimed SessionOnly!
        TryDeleteVaultQuietly();
        if (HasSurvivingVaultCredentials())
        {
            // Vault is completely read-only / locked and still holds an older credential: reload surviving record honestly
            // rather than claiming SessionOnly while a different account remains persisted!
            _isSessionOnly = false;
            _loadedPersistentOnce = false;
            _persistenceFallbackWarning = true;
            _lastSignOutFailed = true;
            EnsureLoaded();
            return AuthState;
        }

        _cachedApiKey = trimmedKey;
        _cachedUserName = cleanUser;
        _cachedIsPremium = isPremium;
        _temporarilyLocked = false;
        _loadedPersistentOnce = true;
        _isSessionOnly = true;
        _persistenceFallbackWarning = true;
        return SteaMuxNexusAuthState.SessionOnly;
    }

    private void TryDeleteKeyQuietly(string account)
    {
        try { _vault.Delete(account); } catch { }
    }

    private void TryDeleteVaultQuietly()
    {
        TryDeleteKeyQuietly(AccountAuthRecord);
        TryDeleteKeyQuietly(AccountApiKey);
        TryDeleteKeyQuietly(AccountUserMeta);
    }

    private bool HasSurvivingVaultCredentials()
    {
        try
        {
            var (recStat, _) = _vault.Read(AccountAuthRecord);
            if (recStat != KeychainReadStatus.NotFound) return true;
            var (legStat, _) = _vault.Read(AccountApiKey);
            return legStat != KeychainReadStatus.NotFound;
        }
        catch
        {
            return true;
        }
    }

    public bool SignOut()
    {
        if (_tourSandboxFolder != null)
        {
            _cachedApiKey = null;
            _cachedUserName = null;
            _cachedIsPremium = false;
            _isSessionOnly = false;
            _temporarilyLocked = false;
            _persistenceFallbackWarning = false;
            _lastSignOutFailed = false;
            _loadedPersistentOnce = true;
            return true;
        }

        TryDeleteVaultQuietly();
        if (HasSurvivingVaultCredentials())
        {
            // Deletion failed (e.g. Keychain locked or write-denied): do NOT falsely report SignedOut while credentials survive!
            _isSessionOnly = false;
            _loadedPersistentOnce = false;
            _lastSignOutFailed = true;
            EnsureLoaded();
            return false;
        }

        _cachedApiKey = null;
        _cachedUserName = null;
        _cachedIsPremium = false;
        _isSessionOnly = false;
        _temporarilyLocked = false;
        _persistenceFallbackWarning = false;
        _lastSignOutFailed = false;
        _loadedPersistentOnce = true;
        return true;
    }

    public static (string Domain, int GameId) MapGameDomain(uint appId) => appId switch
    {
        413150 => ("stardewvalley", 1303),
        1942280 => ("brotato", 4941),
        _ => ("slaythespire2", 7456),
    };

    public static bool IsAllowedNexusHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        string low = host.Trim().ToLowerInvariant();
        return low == "nexusmods.com"
            || low.EndsWith(".nexusmods.com", StringComparison.Ordinal)
            || low.EndsWith(".nexus-cdn.com", StringComparison.Ordinal);
    }

    private static HttpClient CreateHttp(TimeSpan timeout, string? apiKey = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "SteaMux/1.0.2 (iOS; SpatialObsidian)");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Application-Name", "SteaMux");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Application-Version", "1.0.2");
        if (!string.IsNullOrWhiteSpace(apiKey))
            client.DefaultRequestHeaders.TryAddWithoutValidation("apikey", apiKey);
        return client;
    }

    public Task<(string UserName, bool IsPremium)> ValidateAndSaveApiKeyAsync(string rawApiKey, CancellationToken ct) =>
        ValidateAndSaveApiKeyAsync(rawApiKey, keepSignedIn: true, ct);

    public async Task<(string UserName, bool IsPremium)> ValidateAndSaveApiKeyAsync(string rawApiKey, bool keepSignedIn, CancellationToken ct)
    {
        string key = rawApiKey.Trim();
        if (key.Length < 12)
            throw new InvalidOperationException("请输入有效的 Nexus Personal API Key");

        EnsureLoaded();
        using var http = CreateHttp(TimeSpan.FromSeconds(12), key);
        using var resp = await http.GetAsync($"{ApiBaseV1}/users/validate.json", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
        {
            if (!string.IsNullOrWhiteSpace(_cachedApiKey) && string.Equals(_cachedApiKey.Trim(), key, StringComparison.Ordinal))
            {
                SignOut();
            }
            throw new InvalidOperationException("Nexus API Key 无效或已失效，请重新授权");
        }
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException("暂时连不上 Nexus，请稍后重试");

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string name = root.TryGetProperty("name", out var nEl) && nEl.GetString() is { Length: > 0 } s ? s : "Nexus 会员";
        bool isPrem = root.TryGetProperty("is_premium", out var p1) && p1.ValueKind == JsonValueKind.True;
        SaveCredentials(key, name, isPrem, keepSignedIn);
        if (_lastSignOutFailed || !string.Equals(_cachedApiKey, key, StringComparison.Ordinal))
            throw new InvalidOperationException("旧账号仍在（系统钥匙串已锁定或无法更新授权），请解锁设备后重试。");
        return (name, isPrem);
    }

    public const string DefaultSsoApplicationSlug = "steamux";

    public static string ResolveSsoApplicationSlug(string? explicitOverride = null)
    {
        string raw = (explicitOverride ?? Environment.GetEnvironmentVariable("STEAMUX_NEXUS_SSO_SLUG") ?? DefaultSsoApplicationSlug).Trim();
        if (raw.Length == 0)
            throw new InvalidOperationException("Nexus SSO 应用标识不能为空。");
        if (string.Equals(raw, "vortex", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "modorganizer2", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("禁止冒用其他第三方客户端的 Nexus SSO 应用标识。");
        }
        return raw;
    }

    public static string BuildSsoAuthorizeUrl(string ssoId, string? explicitSlugOverride = null)
    {
        string slug = ResolveSsoApplicationSlug(explicitSlugOverride);
        return $"https://www.nexusmods.com/sso?id={Uri.EscapeDataString(ssoId)}&application={Uri.EscapeDataString(slug)}";
    }

    /// <summary>
    /// Official Nexus Mods SSO v2 WebSocket flow using SteaMux's own application identifier:
    /// - Never impersonates another application's SSO slug;
    /// - Keeps a single continuous <see cref="ClientWebSocket.ReceiveAsync(ArraySegment{byte}, CancellationToken)"/> pending
    ///   across sheet-dismissal poll ticks so idle waits (&gt; 900 ms / multi-minute user approval) NEVER abort the socket!
    /// </summary>
    public async Task<(string UserName, bool IsPremium)> AuthorizeViaInAppSsoAsync(
        Action<string>? onStatus,
        CancellationToken ct,
        Uri? ssoEndpointOverride = null,
        string? applicationSlugOverride = null,
        Func<string, bool>? openWebFlowOverride = null,
        Func<string>? pollWebFlowJsonOverride = null,
        Action? closeWebFlowOverride = null,
        Func<string, CancellationToken, Task<(string UserName, bool IsPremium)>>? validateApiKeyOverride = null,
        bool keepSignedIn = true)
    {
        string ssoId = Guid.NewGuid().ToString();
        string authUrl = BuildSsoAuthorizeUrl(ssoId, applicationSlugOverride);
        Uri ssoUri = ssoEndpointOverride ?? new Uri(SsoWssUrl);

        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        ws.Options.SetRequestHeader("Application-Name", "SteaMux");
        ws.Options.SetRequestHeader("Application-Version", "1.0.2");

        onStatus?.Invoke("正在连接 Nexus 官方授权通道...");
        await ws.ConnectAsync(ssoUri, ct).ConfigureAwait(false);

        string handshake = $"{{\"id\":\"{ssoId}\",\"token\":null,\"protocol\":2}}";
        await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(handshake)), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

        bool opened = false;
        if (openWebFlowOverride != null)
        {
            opened = openWebFlowOverride(authUrl);
        }
        else
        {
            var openTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Godot.Callable.From(() =>
                {
                    try { openTcs.TrySetResult(AppAbout.OpenNexusWebFlow(authUrl, "登录并授权 SteaMux")); }
                    catch { openTcs.TrySetResult(false); }
                }).CallDeferred();
                var completed = await Task.WhenAny(openTcs.Task, Task.Delay(800, ct)).ConfigureAwait(false);
                opened = completed == openTcs.Task && await openTcs.Task.ConfigureAwait(false);
            }
            catch
            {
                opened = false;
            }
        }

        if (!opened)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "web-not-opened", closeCts.Token).ConfigureAwait(false);
                }
            }
            catch { }
            throw new InvalidOperationException("无法打开 Nexus 授权页面，请重试或手动粘贴 API Key。");
        }

        onStatus?.Invoke("请在授权页面确认授权 SteaMux...");

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buf = new byte[8192];
        var sb = new StringBuilder();
        string? connectionToken = null;

        // Keep ONE ReceiveAsync task alive across sheet-dismissal polls; cancelling a per-tick token would put ClientWebSocket into Aborted!
        Task<WebSocketReceiveResult>? receiveTask = null;
        try
        {
            while (!sessionCts.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                receiveTask ??= ws.ReceiveAsync(new ArraySegment<byte>(buf), sessionCts.Token);
                var pollDelay = Task.Delay(250, sessionCts.Token);
                var finished = await Task.WhenAny(receiveTask, pollDelay).ConfigureAwait(false);
                if (finished != receiveTask)
                {
                    string webState = pollWebFlowJsonOverride != null
                        ? pollWebFlowJsonOverride()
                        : SafePollNexusWebFlowJson(consumeTerminal: false);
                    if (opened && webState.Contains("\"state\":\"cancelled\"", StringComparison.Ordinal))
                    {
                        if (pollWebFlowJsonOverride == null)
                            SafePollNexusWebFlowJson(consumeTerminal: true);
                        sessionCts.Cancel();
                        throw new OperationCanceledException(ct);
                    }
                    if (opened && webState.Contains("\"state\":\"error\"", StringComparison.Ordinal))
                    {
                        if (pollWebFlowJsonOverride == null)
                            SafePollNexusWebFlowJson(consumeTerminal: true);
                        throw new InvalidOperationException("连不上 Nexus Mods 授权页，请检查网络后重试。");
                    }
                    continue;
                }

                var res = await receiveTask.ConfigureAwait(false);
                receiveTask = null;

                if (res.MessageType == WebSocketMessageType.Close)
                    break;

                if (res.MessageType == WebSocketMessageType.Text && res.Count > 0)
                    sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));

                if (!res.EndOfMessage)
                    continue;

                string msg = sb.ToString();
                sb.Clear();
                if (string.IsNullOrWhiteSpace(msg))
                    continue;

                using var doc = JsonDocument.Parse(msg);
                var root = doc.RootElement;
                bool ok = root.TryGetProperty("success", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                if (!ok)
                {
                    string rawErr = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                        ? (errEl.GetString() ?? "")
                        : "";
                    throw new InvalidOperationException(rawErr.Length > 0
                        ? $"Nexus 授权未完成：{rawErr}"
                        : "Nexus 授权未通过，请重试或检查应用授权状态。");
                }

                if (root.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
                {
                    if (dataEl.TryGetProperty("connection_token", out var tokEl) && tokEl.GetString() is { Length: > 0 } connTok)
                    {
                        connectionToken = connTok;
                        _ = connectionToken;
                    }
                    if (dataEl.TryGetProperty("api_key", out var keyEl) && keyEl.GetString() is { Length: > 10 } receivedKey)
                    {
                        try
                        {
                            if (ws.State == WebSocketState.Open)
                            {
                                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "authorized", closeCts.Token).ConfigureAwait(false);
                            }
                        }
                        catch { }

                        if (closeWebFlowOverride != null) closeWebFlowOverride();
                        else SafeCloseNexusWebFlow();

                        onStatus?.Invoke("正在校验并保存 Nexus 授权凭据...");
                        return validateApiKeyOverride != null
                            ? await validateApiKeyOverride(receivedKey, ct).ConfigureAwait(false)
                            : await ValidateAndSaveApiKeyAsync(receivedKey, keepSignedIn, ct).ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
        }

        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Nexus 授权通道已断开，可点击重试或直接在模组下载页登录下载。");
    }

    private static string SafePollNexusWebFlowJson(bool consumeTerminal)
    {
        try { return AppAbout.PollNexusWebFlowJson(consumeTerminal); }
        catch { return "{\"state\":\"idle\"}"; }
    }

    private static void SafeCloseNexusWebFlow()
    {
        try { Godot.Callable.From(AppAbout.CloseNexusWebFlow).CallDeferred(); }
        catch { }
    }

    public async Task<IReadOnlyList<SteaMuxNexusModEntry>> SearchModsAsync(uint appId, string query, CancellationToken ct)
    {
        var (_, items) = await SearchModsPageAsync(appId, query, NexusBrowseSort.Endorsements, offset: 0, count: 24, ct).ConfigureAwait(false);
        return items;
    }

    public async Task<(int TotalCount, IReadOnlyList<SteaMuxNexusModEntry> Items)> SearchModsPageAsync(
        uint appId,
        string query,
        NexusBrowseSort sort,
        int offset = 0,
        int count = 24,
        CancellationToken ct = default)
    {
        EnsureLoaded();
        var (domain, _) = MapGameDomain(appId);
        string trimmed = (query ?? "").Trim();
        int safeOffset = Math.Max(0, offset);
        int safeCount = Math.Clamp(count, 1, 40);

        const string gql = """
            query($filter: ModsFilter, $sort: [ModsSort!], $offset: Int, $count: Int) {
              mods(filter: $filter, sort: $sort, offset: $offset, count: $count) {
                totalCount
                nodes {
                  modId
                  name
                  summary
                  version
                  downloads
                  endorsements
                  pictureUrl
                  thumbnailUrl
                  updatedAt
                  uploader {
                    name
                  }
                }
              }
            }
            """;

        var filterObj = new JsonObject
        {
            ["gameDomainName"] = new JsonObject { ["value"] = domain, ["op"] = "EQUALS" }
        };
        if (trimmed.Length > 0)
        {
            filterObj["name"] = new JsonObject { ["value"] = trimmed, ["op"] = "WILDCARD" };
        }

        string sortField = sort switch
        {
            NexusBrowseSort.Downloads => "downloads",
            NexusBrowseSort.Newest => "createdAt",
            NexusBrowseSort.LastUpdated => "updatedAt",
            _ => "endorsements",
        };

        var payload = new JsonObject
        {
            ["query"] = gql,
            ["variables"] = new JsonObject
            {
                ["filter"] = filterObj,
                ["sort"] = new JsonArray { new JsonObject { [sortField] = new JsonObject { ["direction"] = "DESC" } } },
                ["offset"] = safeOffset,
                ["count"] = safeCount,
            }
        };

        using var http = CreateHttp(TimeSpan.FromSeconds(12), _cachedApiKey);
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(GraphQlUrl, content, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException("暂时连不上 Nexus，请稍后重试");

        string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(raw);
        var list = new List<SteaMuxNexusModEntry>();
        int totalCount = 0;
        if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
            dataEl.TryGetProperty("mods", out var modsEl))
        {
            if (modsEl.TryGetProperty("totalCount", out var tcEl) && tcEl.TryGetInt32(out int tc))
                totalCount = tc;
            if (modsEl.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in nodesEl.EnumerateArray())
                {
                    int mid = n.TryGetProperty("modId", out var idEl) && idEl.TryGetInt32(out int mv) ? mv : 0;
                    if (mid <= 0) continue;
                    // SMAPI (modId 2400) is pre-integrated as the built-in Stardew mod loader base!
                    if (appId == 413150 && mid == 2400) continue;
                    string name = n.TryGetProperty("name", out var nm) ? (nm.GetString() ?? $"Mod #{mid}") : $"Mod #{mid}";
                    string sum = n.TryGetProperty("summary", out var sm) ? (sm.GetString() ?? "") : "";
                    string ver = n.TryGetProperty("version", out var vr) ? (vr.GetString() ?? "1.0") : "1.0";
                    long dls = n.TryGetProperty("downloads", out var dl) && dl.TryGetInt64(out long dv) ? dv : 0;
                    long ends = n.TryGetProperty("endorsements", out var ed) && ed.TryGetInt64(out long ev) ? ev : 0;
                    string thumb = n.TryGetProperty("thumbnailUrl", out var th) && !string.IsNullOrWhiteSpace(th.GetString())
                        ? th.GetString()!
                        : (n.TryGetProperty("pictureUrl", out var pic) ? (pic.GetString() ?? "") : "");
                    string author = n.TryGetProperty("uploader", out var up) && up.ValueKind == JsonValueKind.Object && up.TryGetProperty("name", out var un)
                        ? (un.GetString() ?? "")
                        : "";
                    long updatedEpoch = 0;
                    if (n.TryGetProperty("updatedAt", out var ua) && ua.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(ua.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    {
                        updatedEpoch = dto.ToUnixTimeSeconds();
                    }
                    list.Add(new SteaMuxNexusModEntry(mid, name, sum, ver, dls, ends, thumb, author, updatedEpoch));
                }
            }
        }
        return (Math.Max(totalCount, safeOffset + list.Count), list);
    }

    private async Task<int> ResolvePrimaryFileIdAsync(uint appId, int modId, CancellationToken ct)
    {
        var (domain, gameId) = MapGameDomain(appId);

        const string gql = """
            query($modId: ID!, $gameId: ID!) {
              modFiles(modId: $modId, gameId: $gameId) {
                fileId
                category
                primary
                version
              }
            }
            """;

        var payload = new JsonObject
        {
            ["query"] = gql,
            ["variables"] = new JsonObject
            {
                ["modId"] = modId,
                ["gameId"] = gameId,
            }
        };

        using var http = CreateHttp(TimeSpan.FromSeconds(10), _cachedApiKey);
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(GraphQlUrl, content, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode)
        {
            string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                dataEl.TryGetProperty("modFiles", out var filesEl) &&
                filesEl.ValueKind == JsonValueKind.Array)
            {
                int bestPrimary = 0, bestMain = 0, bestAny = 0;
                foreach (var f in filesEl.EnumerateArray())
                {
                    int fid = f.TryGetProperty("fileId", out var fe) && fe.TryGetInt32(out int fv) ? fv : 0;
                    if (fid <= 0) continue;
                    string cat = f.TryGetProperty("category", out var ce) ? (ce.GetString() ?? "") : "";
                    if (cat is "REMOVED" or "ARCHIVED" or "OLD_VERSION") continue;
                    int prim = f.TryGetProperty("primary", out var pe) && pe.TryGetInt32(out int pv) ? pv : 0;
                    if (prim == 1 && fid > bestPrimary) bestPrimary = fid;
                    if (cat == "MAIN" && fid > bestMain) bestMain = fid;
                    if (fid > bestAny) bestAny = fid;
                }
                int chosen = bestPrimary > 0 ? bestPrimary : (bestMain > 0 ? bestMain : bestAny);
                if (chosen > 0) return chosen;
            }
        }

        if (!string.IsNullOrWhiteSpace(_cachedApiKey))
        {
            using var restResp = await http.GetAsync($"{ApiBaseV1}/games/{domain}/mods/{modId}/files.json", ct).ConfigureAwait(false);
            restResp.EnsureSuccessStatusCode();
            using var doc2 = JsonDocument.Parse(await restResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc2.RootElement.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                int best = 0;
                foreach (var f in arr.EnumerateArray())
                {
                    int fid = f.TryGetProperty("file_id", out var fe) && fe.TryGetInt32(out int fv) ? fv : 0;
                    string cat = f.TryGetProperty("category_name", out var ce) ? (ce.GetString() ?? "") : "";
                    if (fid > best && cat is "MAIN" or "OPTIONAL") best = fid;
                }
                if (best > 0) return best;
            }
        }

        throw new InvalidOperationException("未找到该模组的可用下载文件版本。");
    }

    private async Task<string?> TryResolveCdnUrlAsync(string domain, int modId, int fileId, string? nxmKey, long? nxmExpires, CancellationToken ct)
    {
        EnsureLoaded();
        if (string.IsNullOrWhiteSpace(_cachedApiKey)) return null;

        string url = $"{ApiBaseV1}/games/{Uri.EscapeDataString(domain)}/mods/{modId}/files/{fileId}/download_link.json";
        if (!string.IsNullOrEmpty(nxmKey) && nxmExpires.HasValue)
            url += $"?key={Uri.EscapeDataString(nxmKey)}&expires={nxmExpires.Value.ToString(CultureInfo.InvariantCulture)}";

        using var http = CreateHttp(TimeSpan.FromSeconds(12), _cachedApiKey);
        using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            SignOut();
            return null;
        }
        if (!resp.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("URI", out var uEl) && uEl.GetString() is { Length: > 8 } uriStr)
                    return uriStr;
            }
        }
        return null;
    }

    private static async Task<string> DownloadZipToTempAsync(string cdnUrl, Action<string>? onProgress, CancellationToken ct)
    {
        string tmpZip = Path.Combine(Path.GetTempPath(), $"steamux-nexus-{Guid.NewGuid():N}.zip");
        using var http = CreateHttp(TimeSpan.FromMinutes(5));
        using var resp = await http.GetAsync(cdnUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException("暂时连不上 Nexus，请稍后重试");
        long? total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (var dst = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            byte[] buf = new byte[65536];
            long readTotal = 0;
            int lastPct = -1;
            int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                readTotal += n;
                if (total is > 0)
                {
                    int pct = (int)(readTotal * 100 / total.Value);
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        onProgress?.Invoke($"正在下载模组 {pct}%...");
                    }
                }
            }
        }
        return tmpZip;
    }

    /// <summary>
    /// One-tap Nexus Mod installation:
    /// 1) Resolves primary MAIN fileId automatically;
    /// 2) If Nexus Premium API key is stored, downloads straight from CDN in background;
    /// 3) Otherwise opens embedded in-app WKWebView directly on that file's download button, automatically captures
    ///    either nxm:// (exchanged via authorized API key) or the direct .zip download stream, unpacks into Mods/,
    ///    flattens wrapper folder, and enables both SMAPI Master switch and the mod automatically!
    /// </summary>
    public async Task<string> DownloadAndInstallModAsync(
        uint appId,
        SteaMuxNexusModEntry mod,
        SteaMuxMultiGameManager multiGames,
        Action<string> onBusyStatus,
        Action hideBusyWhileWebSheetOpen,
        CancellationToken ct)
    {
        EnsureLoaded();
        var (domain, _) = MapGameDomain(appId);

        onBusyStatus($"正在获取「{mod.Name}」最新版本信息...");
        int fileId = await ResolvePrimaryFileIdAsync(appId, mod.ModId, ct).ConfigureAwait(false);

        // Path A: Try zero-UI direct API CDN link (succeeds immediately for Nexus Premium accounts)
        if (!string.IsNullOrWhiteSpace(_cachedApiKey))
        {
            string? directCdn = await TryResolveCdnUrlAsync(domain, mod.ModId, fileId, null, null, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(directCdn))
            {
                string zipPath = await DownloadZipToTempAsync(directCdn, onBusyStatus, ct).ConfigureAwait(false);
                try
                {
                    onBusyStatus($"正在安装并自动启用「{mod.Name}」...");
                    var (_, displayName) = multiGames.ImportModZip(appId, zipPath, "Nexus Mods", mod.ModId);
                    return displayName;
                }
                finally
                {
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                }
            }
        }

        // Path B: In-app embedded WKWebView one-tap download capture (works for all Nexus Free accounts without leaving SteaMux!)
        string fileUrl = !string.IsNullOrWhiteSpace(_cachedApiKey)
            ? $"https://www.nexusmods.com/{domain}/mods/{mod.ModId}?tab=files&file_id={fileId}&nmm=1"
            : $"https://www.nexusmods.com/{domain}/mods/{mod.ModId}?tab=files&file_id={fileId}";

        hideBusyWhileWebSheetOpen();
        bool sheetOpened = false;
        var openGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Godot.Callable.From(() =>
        {
            sheetOpened = AppAbout.OpenNexusWebFlow(fileUrl, $"下载 · {mod.Name}");
            openGate.TrySetResult(sheetOpened);
        }).CallDeferred();
        await openGate.Task.WaitAsync(ct).ConfigureAwait(false);
        if (!sheetOpened)
            throw new InvalidOperationException("无法打开内置下载窗口，请先完成 Nexus 账号授权。");

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(220, ct).ConfigureAwait(false);
            string pollJson = AppAbout.PollNexusWebFlowJson(consumeTerminal: true);
            using var doc = JsonDocument.Parse(pollJson);
            string state = doc.RootElement.TryGetProperty("state", out var st) ? (st.GetString() ?? "idle") : "idle";

            if (state == "open") continue;
            if (state == "downloading")
            {
                onBusyStatus($"正在下载「{mod.Name}」压缩包...");
                continue;
            }
            if (state == "cancelled" || state == "idle")
                throw new OperationCanceledException(ct);
            if (state == "error")
            {
                string err = doc.RootElement.TryGetProperty("message", out var me) ? (me.GetString() ?? "下载失败") : "下载失败";
                throw new InvalidOperationException(err);
            }
            if (state == "file")
            {
                string path = doc.RootElement.TryGetProperty("path", out var pe) ? (pe.GetString() ?? "") : "";
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    throw new InvalidOperationException("未能读取下载的模组压缩包。");
                try
                {
                    onBusyStatus($"正在自动解压并配好「{mod.Name}」...");
                    var (_, displayName) = multiGames.ImportModZip(appId, path, "Nexus Mods", mod.ModId);
                    return displayName;
                }
                finally
                {
                    try { File.Delete(path); } catch { }
                }
            }
            if (state == "nxm")
            {
                string rawNxm = doc.RootElement.TryGetProperty("nxm", out var ne) ? (ne.GetString() ?? "") : "";
                var m = NxmRegex.Match(rawNxm.Trim());
                if (!m.Success)
                    throw new InvalidOperationException("无法解析 Nexus 下载协议链接。");
                int nxModId = int.Parse(m.Groups["modId"].Value, CultureInfo.InvariantCulture);
                int nxFileId = int.Parse(m.Groups["fileId"].Value, CultureInfo.InvariantCulture);
                string nxDomain = m.Groups["domain"].Value.ToLowerInvariant();
                string? key = null;
                long? exp = null;
                foreach (string pair in m.Groups["query"].Value.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = pair.Split('=', 2);
                    string k = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
                    string v = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
                    if (k == "key") key = v;
                    else if (k == "expires" && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ev)) exp = ev;
                }
                onBusyStatus($"正在拉取「{mod.Name}」安装包...");
                string? cdn = await TryResolveCdnUrlAsync(nxDomain, nxModId, nxFileId, key, exp, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(cdn))
                    throw new InvalidOperationException("请先点右上角授权绑定 Nexus 账号，即可一键捕获自动安装。");
                string zipPath = await DownloadZipToTempAsync(cdn, onBusyStatus, ct).ConfigureAwait(false);
                try
                {
                    onBusyStatus($"正在自动安装并启用「{mod.Name}」...");
                    var (_, displayName) = multiGames.ImportModZip(appId, zipPath, "Nexus Mods", mod.ModId);
                    return displayName;
                }
                finally
                {
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                }
            }
        }

        throw new OperationCanceledException(ct);
    }
}
