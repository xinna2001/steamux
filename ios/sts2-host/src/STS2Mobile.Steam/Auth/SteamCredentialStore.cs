using System.Text.Json;
using STS2Mobile.Steam.Abstractions;

namespace STS2Mobile.Steam.Auth;

/// <summary>
/// The signed-in account, kept in two encrypted files under silent device-local Keychain keys (<c>AfterFirstUnlockThisDeviceOnly</c>).
/// The profile (account name, and once Steam has confirmed that this sign-in owns the game, its Steam ID and Steam name) is read at
/// every launch with no prompt, so the game can start without a connection. The refresh token is sealed apart by <see cref="ITokenVault"/>
/// and read silently only when something connects to Steam, with any in-memory copy cleared before loading third-party game assemblies.
/// </summary>
public sealed class SteamCredentialStore
{
    private const string Tag = "Credentials";
    private readonly string _profilePath;
    private readonly string _tokenPath;
    private readonly string _legacyPath;
    private readonly ISecureStorage _secure;
    private readonly ITokenVault _vault;
    private readonly ILogger _logger;
    private readonly Action<string, string> _writeAtomically;
    private readonly object _tokenGate = new();
    private SteamProfile? _profile;
    private string? _token;
    private string? _lastRetiredAccountName;
    private bool _temporarilyLocked;
    private bool _unreadableCredentials;

    public SteamCredentialStore(string dataDirectory, ISecureStorage secure, ITokenVault vault, ILogger logger)
        : this(dataDirectory, secure, vault, logger, WriteAtomically)
    {
    }

    internal SteamCredentialStore(string dataDirectory, ISecureStorage secure, ITokenVault vault, ILogger logger, Action<string, string> writeAtomically)
    {
        _profilePath = Path.Combine(dataDirectory, "steam_profile.enc");
        _tokenPath = Path.Combine(dataDirectory, "steam_refresh.enc");
        _legacyPath = Path.Combine(dataDirectory, "steam_credentials.enc");
        _secure = secure;
        _vault = vault;
        _logger = logger;
        _writeAtomically = writeAtomically;
    }

    private void RetryLoadIfTemporarilyLocked()
    {
        if (_temporarilyLocked && _profile == null)
            Load();
    }

    public bool IsTemporarilyLocked
    {
        get
        {
            RetryLoadIfTemporarilyLocked();
            return _temporarilyLocked && _profile == null;
        }
    }

    /// <summary>
    /// True when credential files exist on disk (or failed to read/parse due to I/O, permission, or corruption)
    /// while <see cref="HasCredentials"/> is false — never treat this state as an anonymous guest session!
    /// </summary>
    public bool HasUnreadableStoredCredentials
    {
        get
        {
            if (_unreadableCredentials && _profile == null)
                Load();
            if (HasCredentials) return false;
            return _unreadableCredentials
                || File.Exists(_profilePath)
                || File.Exists(_tokenPath)
                || File.Exists(_legacyPath);
        }
    }

    public string? AccountName => HasCredentials ? _profile!.AccountName : null;

    /// <summary>
    /// Last known account name for pre-filling the Steam sign-in sheet when an expired or retired token requires re-authentication.
    /// Cleared on explicit sign-out (<see cref="Delete"/>).
    /// </summary>
    public string? LastKnownAccountName => AccountName ?? _profile?.AccountName ?? _lastRetiredAccountName;

    public bool HasCredentials
    {
        get
        {
            RetryLoadIfTemporarilyLocked();
            return _profile?.AccountName != null && (_token != null || File.Exists(_tokenPath));
        }
    }

    /// <summary>The account's Steam ID, kept only once Steam has confirmed this sign-in owns the game; null before then.</summary>
    public ulong? SteamId => HasCredentials && _profile!.SteamId is > 0 ? _profile.SteamId : null;

    /// <summary>
    /// The authenticated Steam ID of the signed-in account for multi-game directory partitioning, kept even when the account
    /// does not own Slay the Spire 2 (for example, an account that owns Stardew Valley or Brotato), and cleared on sign-out or new sign-in.
    /// </summary>
    public ulong? AccountSteamId => HasCredentials && (_profile!.SteamId ?? _profile.AccountSteamId) is > 0 and var id ? id : null;

    /// <summary>The account's Steam name as Steam last sent it, kept with <see cref="SteamId"/>; null if Steam had not sent one.</summary>
    public string? PersonaName => HasCredentials ? _profile!.PersonaName : null;

    /// <summary>A sign-in is stored and Steam has confirmed, with it, that the account owns the game.</summary>
    public bool OwnershipConfirmed => SteamId != null;

    /// <summary>Biometric / passcode token lock is permanently disabled in SteaMux (silent hardware Keychain only).</summary>
    public bool LockToken => false;

    /// <summary>True only when an unmigrated pre-v1.0.5 profile recorded an owner-locked token slot before first online read.</summary>
    public bool TokenLocked
    {
        get
        {
            RetryLoadIfTemporarilyLocked();
            return _profile?.TokenLocked ?? false;
        }
    }

    public bool HasExplicitLockPreference => true;

    public void Load()
    {
        _temporarilyLocked = false;
        _unreadableCredentials = false;
        try
        {
            if (File.Exists(_profilePath)) _profile = ReadProfile();
            else if (File.Exists(_legacyPath)) Migrate();
        }
        catch (InvalidOperationException error)
        {
            // Keychain temporarily locked (e.g. device locked before first unlock): keep encrypted files untouched and retry on next access!
            _logger.Warn(Tag, "Stored credentials temporarily locked in Keychain", error);
            _profile = null;
            _temporarilyLocked = File.Exists(_profilePath) || File.Exists(_legacyPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warn(Tag, "Stored credentials could not be read", error);
            _profile = null;
            _unreadableCredentials = File.Exists(_profilePath) || File.Exists(_tokenPath) || File.Exists(_legacyPath);
        }
    }

    private SteamProfile? ReadProfile()
    {
        string? json = _secure.Decrypt(File.ReadAllText(_profilePath));
        if (json != null) return JsonSerializer.Deserialize(json, SteamStorageJsonContext.Default.SteamProfile);
        // The key is gone (for example after a restore to another device), so neither file can be read again.
        _logger.Warn(Tag, "The stored profile could not be decrypted; removing the sign-in");
        File.Delete(_profilePath);
        File.Delete(_tokenPath);
        return null;
    }

    /// <summary>Moves a sign-in stored in the single-file form into the two files under silent device Keychain storage.</summary>
    private void Migrate()
    {
        string? json = _secure.Decrypt(File.ReadAllText(_legacyPath));
        var legacy = json == null ? null : JsonSerializer.Deserialize(json, SteamStorageJsonContext.Default.LegacyCredentials);
        if (legacy is not { AccountName: not null, RefreshToken: not null })
        {
            _logger.Warn(Tag, "Stored credentials could not be decrypted; removing them");
            File.Delete(_legacyPath);
            return;
        }
        var profile = new SteamProfile
        {
            AccountName = legacy.AccountName,
            SteamId = legacy.SteamId,
            AccountSteamId = legacy.AccountSteamId ?? legacy.SteamId,
            PersonaName = legacy.PersonaName,
            LockToken = false,
            TokenLocked = false,
        };
        _profile = profile;
        _token = legacy.RefreshToken;
        if (SealToken(legacy.RefreshToken, profile) is not { } sealedProfile || !WriteProfile(sealedProfile)) return;
        _profile = sealedProfile;
        File.Delete(_legacyPath);
        _logger.Info(Tag, "Moved the sign-in to its profile and silent token files");
    }

    /// <summary>
    /// The refresh token: this launch's copy, or read silently from its file. Null when no sign-in is stored or when a dead/legacy-locked
    /// token was retired so the player can sign in cleanly without biometric prompts.
    /// </summary>
    public string? ReadRefreshToken()
    {
        lock (_tokenGate) return _token ??= OpenRefreshToken();
    }

    /// <summary>
    /// Reads the refresh token from its file without caching it in memory. Never triggers biometric or passcode prompts.
    /// </summary>
    public string? OpenRefreshToken()
    {
        lock (_tokenGate)
        {
            if (!HasCredentials)
            {
                if (_temporarilyLocked)
                    throw new SteamTokenUnavailableException(new InvalidOperationException("Steam credentials are temporarily locked."));
                return null;
            }
            string? token;
            try
            {
                token = _vault.Open(File.ReadAllText(_tokenPath));
            }
            catch (InvalidOperationException error) when (IsLegacyOwnerLockedTokenFailure(error))
            {
                _logger.Info(Tag, "Retiring legacy biometric-locked Steam token key so Face ID is never prompted");
                RetireUnusableToken();
                return null;
            }
            catch (InvalidOperationException error)
            {
                throw new SteamTokenUnavailableException(error);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _logger.Warn(Tag, "The stored token could not be read", error);
                return null;
            }
            if (token == null)
            {
                _logger.Warn(Tag, "The stored token could not be decrypted; removing it");
                RetireUnusableToken();
            }
            else
            {
                if (_profile is { } current && (current.LockToken != false || current.TokenLocked))
                {
                    var normalized = current with { LockToken = false, TokenLocked = false };
                    if (WriteProfile(normalized))
                        _profile = normalized;
                }
                _logger.Info(Tag, "Read the stored token (locked: False)");
            }
            return token;
        }
    }

    private bool IsLegacyOwnerLockedTokenFailure(InvalidOperationException error)
    {
        if (_profile?.TokenLocked != true && !string.Equals(error.GetType().Name, "KeychainLockedException", StringComparison.Ordinal))
            return false;
        return IsProfileKeyReadableRightNow();
    }

    private bool IsProfileKeyReadableRightNow()
    {
        try
        {
            return File.Exists(_profilePath) && _secure.Decrypt(File.ReadAllText(_profilePath)) != null;
        }
        catch
        {
            return false;
        }
    }

    private void RetireUnusableToken()
    {
        _lastRetiredAccountName = _profile?.AccountName ?? _lastRetiredAccountName;
        _profile = null;
        _token = null;
        _temporarilyLocked = false;
        _unreadableCredentials = false;
        TryDelete(_tokenPath);
        TryDelete(_profilePath);
        TryDelete(_legacyPath);
        TryDeleteKey(_vault.DeleteKey);
    }

    /// <summary>Forgets this launch's copy of the token. The next <see cref="ReadRefreshToken"/> reads the file again.</summary>
    public void DropRefreshToken()
    {
        lock (_tokenGate) _token = null;
    }

    /// <summary>
    /// Replaces the stored sign-in under silent device-local Keychain encryption. A new sign-in has not been checked for the game yet,
    /// so no Steam ID is kept with it. False, with nothing stored, when it could not be encrypted or written.
    /// </summary>
    public bool Save(string accountName, string refreshToken) => Save(accountName, refreshToken, lockTokenOverride: false);

    public bool Save(string accountName, string refreshToken, bool? lockTokenOverride)
    {
        _ = lockTokenOverride;
        RetryLoadIfTemporarilyLocked();
        if (_temporarilyLocked) return false;
        var profile = new SteamProfile { AccountName = accountName, LockToken = false, TokenLocked = false };
        if (SealToken(refreshToken, profile) is { } sealedProfile && WriteProfile(sealedProfile))
        {
            File.Delete(_legacyPath);
            _profile = sealedProfile;
            _lastRetiredAccountName = null;
            _temporarilyLocked = false;
            _unreadableCredentials = false;
            lock (_tokenGate) _token = refreshToken;
            return true;
        }
        // The two files may now belong to different sign-ins.
        Delete();
        return false;
    }

    /// <summary>Re-seals the stored token under silent device-local Keychain storage (biometric lock is disabled).</summary>
    public bool SetTokenLock(bool lockToken)
    {
        _ = lockToken;
        if (OpenRefreshToken() is not { } token) return false;
        var current = _profile!;
        var target = current with { LockToken = false, TokenLocked = false };
        if (!WriteProfile(target)) return false;
        if (SealToken(token, target) is not { } profile)
        {
            WriteProfile(current);
            return false;
        }
        _profile = profile;
        return WriteProfile(profile);
    }

    /// <summary>Biometric relocking is permanently disabled; always returns false without rotating keys.</summary>
    public bool TryRelockToken() => false;

    /// <summary>
    /// Steam has just confirmed that the stored sign-in owns the game: keeps the account's Steam ID and Steam name with it.
    /// </summary>
    public bool RecordOwnership(ulong steamId, string? personaName)
    {
        if (!HasCredentials) throw new InvalidOperationException("No stored sign-in to record ownership for.");
        if (steamId == 0) throw new ArgumentException("Authenticated Steam ID required.", nameof(steamId));
        var current = _profile!;
        string? name = !string.IsNullOrWhiteSpace(personaName) ? personaName : current.SteamId == steamId ? current.PersonaName : null;
        if (current.SteamId == steamId && current.AccountSteamId == steamId && current.PersonaName == name && current.LockToken == false && !current.TokenLocked)
            return true;
        _profile = current with { SteamId = steamId, AccountSteamId = steamId, PersonaName = name, LockToken = false, TokenLocked = false };
        return WriteProfile(_profile);
    }

    /// <summary>
    /// Records the authenticated Steam ID of the signed-in account without marking Slay the Spire 2 ownership confirmed,
    /// ensuring other games' per-account save/backup directories stay bound to the stable Steam ID across cold restarts.
    /// </summary>
    public bool RecordAccountIdentity(ulong steamId, string? personaName = null)
    {
        if (!HasCredentials) throw new InvalidOperationException("No stored sign-in to record identity for.");
        if (steamId == 0) throw new ArgumentException("Authenticated Steam ID required.", nameof(steamId));
        var current = _profile!;
        string? name = !string.IsNullOrWhiteSpace(personaName) ? personaName : current.PersonaName;
        if (current.AccountSteamId == steamId && current.PersonaName == name && current.LockToken == false && !current.TokenLocked)
            return true;
        _profile = current with { AccountSteamId = steamId, PersonaName = name, LockToken = false, TokenLocked = false };
        return WriteProfile(_profile);
    }

    /// <summary>
    /// Steam said the account does not own the game (for example after a refund): the sign-in stays, but no longer starts the game
    /// without asking Steam. Forgotten in memory even if the file cannot be written.
    /// </summary>
    public bool ForgetOwnership()
    {
        if (_profile is not { SteamId: not null } current) return true;
        _profile = current with { SteamId = null, AccountSteamId = current.AccountSteamId ?? current.SteamId, PersonaName = null };
        return WriteProfile(_profile);
    }

    /// <summary>Seals the refresh token under a silent device-local Keychain key (<c>lockToOwner: false</c>).</summary>
    private SteamProfile? SealToken(string token, SteamProfile profile)
    {
        string? existingCiphertext = TryReadExistingToken();
        try
        {
            if (!_vault.Seal(token, lockToOwner: false, requireLock: false, existingCiphertext,
                sealedToken => _writeAtomically(_tokenPath, sealedToken), out _))
                return null;
            return profile with { LockToken = false, TokenLocked = false };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.Warn(Tag, "The token could not be saved", error);
            return null;
        }
    }

    private string? TryReadExistingToken()
    {
        try { return File.Exists(_tokenPath) ? File.ReadAllText(_tokenPath) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private bool WriteProfile(SteamProfile profile)
    {
        try
        {
            string? encrypted = _secure.Encrypt(JsonSerializer.Serialize(profile, SteamStorageJsonContext.Default.SteamProfile));
            if (encrypted == null)
            {
                _logger.Warn(Tag, "The profile could not be encrypted");
                return false;
            }
            _writeAtomically(_profilePath, encrypted);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.Warn(Tag, "The profile could not be saved", error);
            return false;
        }
    }

    private static void WriteAtomically(string path, string contents)
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>
    /// Forgets the sign-in: deletes the files, then the keys they were encrypted with. The sign-in is gone from memory either way.
    /// </summary>
    public bool Delete()
    {
        _profile = null;
        _lastRetiredAccountName = null;
        _temporarilyLocked = false;
        _unreadableCredentials = false;
        DropRefreshToken();
        bool profileFileGone = TryDelete(_profilePath) & TryDelete(_legacyPath);
        bool tokenFileGone = TryDelete(_tokenPath);
        bool profileKeyGone = TryDeleteKey(_secure.DeleteKey);
        TryDeleteKey(_vault.DeleteKey);
        return profileFileGone || profileKeyGone || tokenFileGone;
    }

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.Warn(Tag, "Stored credentials could not be deleted", error);
            return false;
        }
    }

    private bool TryDeleteKey(Action deleteKey)
    {
        try
        {
            deleteKey();
            return true;
        }
        // The Keychain reports its own failures as InvalidOperationException.
        catch (InvalidOperationException error)
        {
            _logger.Warn(Tag, "A credentials key could not be deleted", error);
            return false;
        }
    }

    /// <summary>What the profile file holds. <see cref="LockToken"/> and <see cref="TokenLocked"/> are retained only for JSON schema compatibility.</summary>
    internal sealed record SteamProfile
    {
        public string? AccountName { get; init; }

        public ulong? SteamId { get; init; }

        public ulong? AccountSteamId { get; init; }

        public string? PersonaName { get; init; }

        public bool? LockToken { get; init; }

        public bool TokenLocked { get; init; }
    }

    /// <summary>A sign-in in the single-file form.</summary>
    internal sealed class LegacyCredentials
    {
        public string? AccountName { get; set; }

        public string? RefreshToken { get; set; }

        public ulong? SteamId { get; set; }

        public ulong? AccountSteamId { get; set; }

        public string? PersonaName { get; set; }
    }
}
