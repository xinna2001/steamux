using SteamKit2;
using SteamKit2.Authentication;
using STS2Mobile.Steam.Abstractions;
using STS2Mobile.Steam.Auth;
using STS2Mobile.Steam.Connection;

namespace STS2Mobile.Launcher;

public enum SteamAuthPersistenceState
{
    SignedOut = 0,
    SavedPersistent = 1,
    SessionOnly = 2,
    TemporarilyLocked = 3,
}

/// <summary>
/// Steam sign-in and ownership verification for the launcher. Only the account name and a refresh token
/// are stored, in protected storage, and, once Steam has confirmed the account owns the game, its Steam
/// ID and Steam name. The token is read only when something connects to Steam. A password is handed
/// straight to SteamKit, which encrypts it for Steam; it is never stored or logged here.
/// </summary>
public sealed class SteamLoginSession : IDisposable
{
    private const string DeviceName = "STS2 Mobile";
    private const int ConnectAttempts = 3;
    private const string UnnamedPlayer = "Player";
    private static readonly TimeSpan RevokeTimeout = TimeSpan.FromSeconds(30);
    private readonly SteamCredentialStore _credentials;
    private readonly ILogger _logger;
    private readonly Func<string, string, CancellationToken, Task> _revoke;
    private SteamConnection? _connection;
    private string? _connectedAccountName;
    private ulong? _authenticatedSteamId;
    private string? _authenticatedPersonaName;
    private string? _ephemeralAccountName;
    private string? _ephemeralRefreshToken;
    private bool _ephemeralOwnsSts2;
    private bool _persistenceFallbackWarning;

    /// <summary>Steam is about to be asked whether the account owns the game. May be raised on any thread.</summary>
    public event Action? VerifyingOwnership;

    public SteamLoginSession(string dataDirectory, ISecureStorage secure, ITokenVault vault, ILogger logger) : this(dataDirectory, secure, vault, logger, null) { }

    /// <param name="revoke">Asks Steam to revoke a refresh token, given the account name and the token. Tests stand in for Steam here.</param>
    internal SteamLoginSession(string dataDirectory, ISecureStorage secure, ITokenVault vault, ILogger logger, Func<string, string, CancellationToken, Task>? revoke)
    {
        _logger = logger;
        _revoke = revoke ?? RevokeWithSteamAsync;
        Directory.CreateDirectory(dataDirectory);
        _credentials = new SteamCredentialStore(dataDirectory, secure, vault, logger);
        _credentials.Load();
    }

    public SteamAuthPersistenceState PersistenceState
    {
        get
        {
            if (_ephemeralRefreshToken != null) return SteamAuthPersistenceState.SessionOnly;
            if (_credentials.HasCredentials) return SteamAuthPersistenceState.SavedPersistent;
            if (_credentials.IsTemporarilyLocked) return SteamAuthPersistenceState.TemporarilyLocked;
            return SteamAuthPersistenceState.SignedOut;
        }
    }

    public bool IsSessionOnly => _ephemeralRefreshToken != null;

    public bool DidPersistenceFallbackToSessionOnly => _persistenceFallbackWarning;

    public bool IsTemporarilyLocked => _ephemeralRefreshToken == null && _credentials.IsTemporarilyLocked;

    public bool HasUnreadableCredentials => _ephemeralRefreshToken == null && _credentials.HasUnreadableStoredCredentials;

    private string? ActiveAccountName => _ephemeralAccountName ?? _credentials.AccountName;

    public string? LastKnownAccountName => ActiveAccountName ?? _credentials.LastKnownAccountName;

    /// <summary>
    /// The connection on the stored sign-in. Made here without connecting when nothing has connected yet in this launch (a Play that
    /// needed no Steam): it reads the token and connects when first used, for example by a lobby.
    /// </summary>
    public SteamConnection Connection => _connection ??= HasStoredCredentials
        ? CreateTrackedConnection(ActiveAccountName!, ReadRefreshToken)
        : throw new InvalidOperationException("Not signed in.");

    private SteamConnection CreateTrackedConnection(string accountName, Func<string> readToken, bool signInOnce = false)
    {
        _connectedAccountName = accountName;
        return new SteamConnection(accountName, readToken, _logger, signInOnce);
    }

    /// <summary>Disconnects any active Steam socket so switching accounts never reuses a previous account's live session.</summary>
    public void DisconnectActiveConnection()
    {
        Dispose();
        _authenticatedSteamId = null;
        _authenticatedPersonaName = null;
    }

    /// <summary>Reads the refresh token from silent device-local Keychain storage off the UI thread.</summary>
    private string ReadRefreshToken() => _ephemeralRefreshToken
        ?? _credentials.ReadRefreshToken()
        ?? throw new SteamTokenUnavailableException();

    /// <summary>Before the game starts: closes this launch's connection and drops all in-memory refresh tokens (both persistent cache and session-only), keeping only non-sensitive confirmed identity.</summary>
    public void ReleaseRefreshToken()
    {
        Dispose();
        _ephemeralRefreshToken = null;
        _credentials.DropRefreshToken();
    }

    /// <summary>
    /// Before the game starts with Steam lobbies: releases all in-memory refresh tokens on this session and makes the game's connection.
    /// When <paramref name="signInOnce"/> is true (or for a session-only launch), a one-shot handoff token is consumed during pre-load sign-in
    /// and cleared immediately so no refresh token remains in memory while game or mod assemblies run.
    /// </summary>
    public SteamConnection ConnectionForGame(bool signInOnce)
    {
        string account = AccountName;
        string? oneShotEphemeral = _ephemeralRefreshToken;
        ReleaseRefreshToken();
        if (oneShotEphemeral != null)
        {
            return _connection = CreateTrackedConnection(account, () =>
            {
                string? tok = Interlocked.Exchange(ref oneShotEphemeral, null);
                return tok ?? throw new SteamTokenUnavailableException();
            }, signInOnce: true);
        }
        return _connection = CreateTrackedConnection(account, OpenRefreshToken, signInOnce);
    }

    /// <summary>
    /// Signs <paramref name="connection"/>, from <see cref="ConnectionForGame"/>, in now, off the calling thread. When that fails or is
    /// cancelled the connection is closed and dropped, so the launcher's next Steam request makes a new one that reads the token again
    /// instead of one whose single sign-in is spent.
    /// </summary>
    public async Task SignInForGameAsync(SteamConnection connection, CancellationToken cancellationToken)
    {
        // No ConfigureAwait(false): the release runs back on the caller's thread, which owns this session's connection.
        try { await Task.Run(() => connection.SignIn(cancellationToken), cancellationToken).WaitAsync(cancellationToken); }
        catch
        {
            ReleaseRefreshToken();
            throw;
        }
    }

    private string OpenRefreshToken() => _ephemeralRefreshToken
        ?? _credentials.OpenRefreshToken()
        ?? throw new SteamTokenUnavailableException();

    /// <summary>Biometric token lock is permanently disabled in SteaMux (silent hardware Keychain only).</summary>
    public bool LockToken => _ephemeralRefreshToken == null && _credentials.LockToken;

    /// <summary>The stored token does ask before it is read; false where the device has no passcode.</summary>
    public bool TokenLocked => _ephemeralRefreshToken == null && _credentials.TokenLocked;

    /// <summary>Stores the token again, locked or not. Reading it first may ask the player to unlock it. False when it could not be done.</summary>
    public Task<bool> SetTokenLockAsync(bool lockToken, CancellationToken cancellationToken) =>
        _ephemeralRefreshToken != null
            ? Task.FromResult(false)
            : Task.Run(() => _credentials.SetTokenLock(lockToken), cancellationToken);

    /// <summary>Silently tries to lock a token that the player wants locked but was stored unlocked (for example before a passcode was set).</summary>
    public Task<bool> TryRelockTokenAsync(CancellationToken cancellationToken) =>
        _ephemeralRefreshToken != null
            ? Task.FromResult(false)
            : Task.Run(_credentials.TryRelockToken, cancellationToken);

    /// <summary>The account's Steam ID: the one kept when Steam confirmed the sign-in owns the game, so no connection is needed.</summary>
    public ulong SteamId => _credentials.SteamId ?? LiveSteamId ?? _authenticatedSteamId ?? throw new InvalidOperationException("No authenticated Steam ID.");

    /// <summary>
    /// Stable authenticated Steam ID for multi-game save/backup folders across cold restarts, even when the account does not own Slay the Spire 2.
    /// </summary>
    public ulong? AuthenticatedAccountSteamId => _credentials.AccountSteamId ?? LiveSteamId ?? _authenticatedSteamId;

    private ulong? LiveSteamId =>
        _connection != null &&
        string.Equals(_connectedAccountName, ActiveAccountName, StringComparison.OrdinalIgnoreCase) &&
        _connection.Client.SteamID?.ConvertToUInt64() is > 0 and var id
            ? id
            : null;

    public string AccountName => ActiveAccountName ?? throw new InvalidOperationException("Not signed in.");

    /// <summary>
    /// The name the game shows for the local player: the account's Steam name, as other players see it, from this launch's connection
    /// or as stored at the last one, or a placeholder if Steam has never sent it. Never the account name, which is half of the sign-in.
    /// </summary>
    public string PlayerName => _connection?.PersonaName ?? _credentials.PersonaName ?? _authenticatedPersonaName ?? UnnamedPlayer;

    public bool HasStoredCredentials => _ephemeralRefreshToken != null || _credentials.HasCredentials;

    /// <summary>
    /// The stored or verified session-only sign-in has passed Steam's ownership check, so Play and the game's own start check need no
    /// connection even after <see cref="ReleaseRefreshToken"/> drops the refresh token before loading game assemblies.
    /// </summary>
    public bool OwnershipConfirmed => _ephemeralAccountName != null ? _ephemeralOwnsSts2 : _credentials.OwnershipConfirmed;

    /// <summary>What Play does before the game starts: nothing once ownership is confirmed, otherwise connects and verifies once.</summary>
    public Task PrepareToPlayAsync(CancellationToken cancellationToken) =>
        OwnershipConfirmed ? Task.CompletedTask : ConnectAndVerifyAsync(cancellationToken);

    /// <summary>
    /// For players who have Steam on a second device to scan the challenge.
    /// <paramref name="displayChallenge"/> receives the challenge each time Steam issues or rotates
    /// it and may be called from a background thread.
    /// </summary>
    public async Task SignInQrAsync(Action<string> displayChallenge, CancellationToken cancellationToken)
    {
        using (var steam = new SteamSignInClient())
        {
            await steam.EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            QrAuthSession session = await steam.Client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
            {
                DeviceFriendlyName = DeviceName,
                IsPersistentSession = true
            }).WaitAsync(cancellationToken).ConfigureAwait(false);
            session.ChallengeURLChanged = () => displayChallenge(session.ChallengeURL);
            displayChallenge(session.ChallengeURL);
            AuthPollResult result = await WaitForApprovalAsync(session, steam, cancellationToken).ConfigureAwait(false);
            Retain(result);
        }
        await ConnectAndVerifyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The flow that works on a single phone: Steam Guard completes through <paramref name="guard"/>,
    /// where the player approves in the Steam app or types its code.
    /// </summary>
    public async Task SignInWithPasswordAsync(string accountName, string password, ISteamGuardPrompt guard, CancellationToken cancellationToken)
    {
        using (var steam = new SteamSignInClient())
        {
            await steam.EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            var authenticator = new SteamGuardAuthenticator(guard);
            CredentialsAuthSession session = await steam.Client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = accountName,
                Password = password,
                Authenticator = authenticator,
                DeviceFriendlyName = DeviceName,
                IsPersistentSession = true
            }).WaitAsync(cancellationToken).ConfigureAwait(false);
            AuthPollResult result;
            try
            {
                result = await session.PollingWaitForResultAsync(cancellationToken).ConfigureAwait(false);
            }
            // Once the player's part is done, an interrupted wait only means iOS suspended the launcher
            // while they were in the Steam app. Keep polling the same session rather than starting over.
            catch (Exception error) when (authenticator.Submitted && IsInterruptedWait(error, cancellationToken))
            {
                result = await WaitForApprovalAsync(session, steam, cancellationToken).ConfigureAwait(false);
            }
            Retain(result);
        }
        await ConnectAndVerifyAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ClearEphemeralState()
    {
        _ephemeralAccountName = null;
        _ephemeralRefreshToken = null;
        _ephemeralOwnsSts2 = false;
        _persistenceFallbackWarning = false;
    }

    private void Retain(AuthPollResult result)
    {
        if (_credentials.IsTemporarilyLocked || (_credentials.HasPersistedFilesOnDisk && !_credentials.CanConfirmLiveProfileReadableIfPresent()))
            throw new InvalidOperationException("Could not retain Steam authentication while prior Keychain credentials are temporarily locked.");
        var outcome = _credentials.TrySave(result.AccountName, result.RefreshToken);
        if (outcome != CredentialSaveOutcome.Saved)
            throw new InvalidOperationException("Could not retain Steam authentication securely.");
        DisconnectActiveConnection();
        ClearEphemeralState();
    }

    private void RetainGeneral(AuthPollResult result, bool keepSignedIn) =>
        RetainGeneralCredentials(result.AccountName, result.RefreshToken, keepSignedIn);

    internal void RetainGeneralCredentials(string accountName, string refreshToken, bool keepSignedIn)
    {
        if (!keepSignedIn)
        {
            if (_credentials.IsTemporarilyLocked || (_credentials.HasPersistedFilesOnDisk && !_credentials.CanConfirmLiveProfileReadableIfPresent()))
                throw new InvalidOperationException("旧账号仍在（系统钥匙串暂不可用，无法切换账号），请解锁设备后重试。");
            DisconnectActiveConnection();
            ClearEphemeralState();
            if (!_credentials.Delete())
            {
                _credentials.Load();
                throw new InvalidOperationException("旧账号仍在（系统钥匙串已锁定或无法清除旧登录态），请解锁设备后重试。");
            }
            _ephemeralAccountName = accountName;
            _ephemeralRefreshToken = refreshToken;
            return;
        }

        // Always store Hall persistent credentials in silent device-local Keychain (AfterFirstUnlockThisDeviceOnly), never biometric-locked.
        // If a prior persisted account exists on disk and storage/Keychain is temporarily unavailable, defer switching rather than deleting the prior account!
        bool hadPriorPersisted = _credentials.HasPersistedFilesOnDisk;
        var outcome = _credentials.TrySave(accountName, refreshToken, lockTokenOverride: false);
        if (outcome == CredentialSaveOutcome.Saved)
        {
            DisconnectActiveConnection();
            ClearEphemeralState();
            return;
        }
        if (outcome == CredentialSaveOutcome.TemporarilyUnavailable || hadPriorPersisted)
        {
            throw new InvalidOperationException("旧账号仍在（系统钥匙串暂不可用，无法更新登录态），请解锁设备后重试。");
        }

        DisconnectActiveConnection();
        ClearEphemeralState();
        _ephemeralAccountName = accountName;
        _ephemeralRefreshToken = refreshToken;
        _persistenceFallbackWarning = true;
    }

    private static bool IsInterruptedWait(Exception error, CancellationToken cancellationToken) =>
        error is OperationCanceledException or AsyncJobFailedException or TimeoutException && !cancellationToken.IsCancellationRequested;

    private static async Task<AuthPollResult> WaitForApprovalAsync(AuthSession session, SteamSignInClient steam, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await steam.EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
                if (await session.PollAuthSessionStatusAsync().ConfigureAwait(false) is { } result) return result;
            }
            // A poll that timed out or lost its connection is expected when iOS suspends the launcher
            // while the player approves in the Steam app. The challenge stays valid, so poll again.
            // An expired or rejected challenge surfaces as AuthenticationException and ends the attempt.
            catch (Exception error) when (IsInterruptedWait(error, cancellationToken)) { }
            await Task.Delay(session.PollingInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<bool> VerifyOwnershipAsync(CancellationToken cancellationToken) =>
        OwnershipVerifier.VerifyAsync(Connection).WaitAsync(cancellationToken);

    public async Task ConnectAndVerifyAsync(CancellationToken cancellationToken)
    {
        if (!HasStoredCredentials) throw new InvalidOperationException("Steam sign-in required.");
        string activeAccount = ActiveAccountName!;
        // Reuse an already-connected verified session ONLY when it belongs to the exact currently stored account!
        if (_connection is { IsConnected: true } &&
            string.Equals(_connectedAccountName, activeAccount, StringComparison.OrdinalIgnoreCase) &&
            OwnershipConfirmed)
        {
            return;
        }
        VerifyingOwnership?.Invoke();
        bool owns;
        for (int attempt = 1; ; attempt++)
        {
            Dispose();
            _connection = CreateTrackedConnection(activeAccount, ReadRefreshToken);
            try
            {
                // The connection's first sign-in blocks its caller; keep it off the UI thread.
                // Connecting can hold that thread for its whole timeout, and Back should not wait for it.
                owns = await Task.Run(() => VerifyOwnershipAsync(cancellationToken), cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
                break;
            }
            // A server that does not answer says nothing about the account or the network: the next connection tries another.
            catch (TimeoutException) when (attempt < ConnectAttempts)
            {
                _logger.Info("Connection", "Steam did not answer; retrying");
            }
            // Steam sometimes answers a valid sign-in by sending the client to another of its servers.
            // That says nothing about the account, so it is retried instead of shown as a failure.
            catch (SteamLoginFailedException busy) when (IsServerBusy(busy.Result) && attempt < ConnectAttempts)
            {
                _logger.Info("Connection", "Steam asked for another server (" + busy.Result + "); retrying");
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
        if (!owns)
        {
            _ephemeralOwnsSts2 = false;
            if (_ephemeralRefreshToken == null)
                _credentials.ForgetOwnership();
            if (LiveSteamId is { } nonOwnerSid)
            {
                _authenticatedSteamId = nonOwnerSid;
                if (_ephemeralRefreshToken == null)
                    _credentials.RecordAccountIdentity(nonOwnerSid, _connection?.PersonaName);
            }
            throw new UnauthorizedAccessException("The signed-in Steam account does not own Slay the Spire 2.");
        }
        ulong steamId = LiveSteamId ?? throw new InvalidOperationException("Steam did not provide an authenticated account identity.");
        _authenticatedSteamId = steamId;
        _authenticatedPersonaName = _connection!.PersonaName;
        if (_ephemeralRefreshToken != null)
        {
            _ephemeralOwnsSts2 = true;
        }
        else if (!_credentials.RecordOwnership(steamId, _connection!.PersonaName))
        {
            _logger.Warn("Ownership", "Confirmed ownership could not be stored; the next launch asks Steam again");
        }
    }

    /// <summary>
    /// Authenticates via QR for the multi-game SteaMux Hall without requiring Slay the Spire 2 ownership upfront
    /// (so accounts owning Stardew Valley or Brotato can sign in cleanly too; Spire 2 ownership is also recorded if owned).
    /// </summary>
    public async Task SignInQrGeneralAsync(Action<string> displayChallenge, CancellationToken cancellationToken, bool keepSignedIn = true)
    {
        DisconnectActiveConnection();
        using (var steam = new SteamSignInClient())
        {
            await steam.EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            QrAuthSession session = await steam.Client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
            {
                DeviceFriendlyName = "SteaMux Mobile",
                IsPersistentSession = keepSignedIn
            }).WaitAsync(cancellationToken).ConfigureAwait(false);
            session.ChallengeURLChanged = () => displayChallenge(session.ChallengeURL);
            displayChallenge(session.ChallengeURL);
            AuthPollResult result = await WaitForApprovalAsync(session, steam, cancellationToken).ConfigureAwait(false);
            RetainGeneral(result, keepSignedIn);
        }
        await ConnectAccountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Authenticates via password + Steam Guard for the multi-game SteaMux Hall without requiring Spire 2 ownership upfront.
    /// Route failover across official Valve CM nodes happens strictly BEFORE password credentials are submitted.
    /// </summary>
    public async Task SignInWithPasswordGeneralAsync(
        string accountName,
        string password,
        ISteamGuardPrompt guard,
        CancellationToken cancellationToken,
        Action<string>? onRouteProgress = null,
        bool keepSignedIn = true)
    {
        DisconnectActiveConnection();
        using (var steam = new SteamSignInClient())
        {
            await steam.EnsureConnectedAsync(onRouteProgress, cancellationToken).ConfigureAwait(false);
            var authenticator = new SteamGuardAuthenticator(guard);
            CredentialsAuthSession session = await steam.Client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = accountName,
                Password = password,
                Authenticator = authenticator,
                DeviceFriendlyName = "SteaMux Mobile",
                IsPersistentSession = keepSignedIn
            }).WaitAsync(cancellationToken).ConfigureAwait(false);
            AuthPollResult result;
            try
            {
                result = await session.PollingWaitForResultAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (authenticator.Submitted && IsInterruptedWait(error, cancellationToken))
            {
                result = await WaitForApprovalAsync(session, steam, cancellationToken).ConfigureAwait(false);
            }
            RetainGeneral(result, keepSignedIn);
        }
        await ConnectAccountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connects the stored Steam session and records SteamId/PersonaName (plus Spire 2 ownership if owned).</summary>
    public async Task ConnectAccountAsync(CancellationToken cancellationToken)
    {
        if (!HasStoredCredentials) throw new InvalidOperationException("Steam sign-in required.");
        string activeAccount = ActiveAccountName!;
        if (_connection is { IsConnected: true } &&
            string.Equals(_connectedAccountName, activeAccount, StringComparison.OrdinalIgnoreCase) &&
            LiveSteamId != null)
        {
            return;
        }
        bool ownsSts2 = false;
        for (int attempt = 1; ; attempt++)
        {
            Dispose();
            _connection = CreateTrackedConnection(activeAccount, ReadRefreshToken);
            try
            {
                ownsSts2 = await Task.Run(() => VerifyOwnershipAsync(cancellationToken), cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (TimeoutException) when (attempt < ConnectAttempts)
            {
                _logger.Info("Connection", "Steam did not answer; retrying");
            }
            catch (SteamLoginFailedException busy) when (IsServerBusy(busy.Result) && attempt < ConnectAttempts)
            {
                _logger.Info("Connection", "Steam asked for another server (" + busy.Result + "); retrying");
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
        if (LiveSteamId is { } sid)
        {
            _authenticatedSteamId = sid;
            _authenticatedPersonaName = _connection?.PersonaName;
            if (_ephemeralRefreshToken != null)
            {
                _ephemeralOwnsSts2 = ownsSts2;
            }
            else if (ownsSts2)
            {
                _credentials.RecordOwnership(sid, _connection!.PersonaName);
            }
            else
            {
                _credentials.ForgetOwnership();
                _credentials.RecordAccountIdentity(sid, _connection?.PersonaName);
            }
        }
    }

    /// <summary>Connects and verifies that the signed-in Steam account owns <paramref name="appId"/>.</summary>
    public async Task ConnectAndVerifyAppAsync(uint appId, CancellationToken cancellationToken)
    {
        if (appId == STS2Mobile.Steam.SteamApp.Id)
        {
            await ConnectAndVerifyAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        await ConnectAccountAsync(cancellationToken).ConfigureAwait(false);
        bool owns = await Task.Run(() => OwnershipVerifier.VerifyAppAsync(Connection, appId).WaitAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!owns)
            throw new UnauthorizedAccessException($"The signed-in Steam account does not own AppID {appId}.");
    }

    /// <summary>
    /// Signs out of Steam on this device: asks Steam to revoke the stored refresh token, then forgets the sign-in here whatever Steam
    /// answered, or after <see cref="RevokeTimeout"/> without an answer. The game and the saves are not touched.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting for Steam; the sign-in is still forgotten here.</param>
    public async Task<SignOutResult> SignOutAsync(CancellationToken cancellationToken)
    {
        // Another connection signed in with the same token could be what Steam ends first.
        DisconnectActiveConnection();
        bool revoked = false;
        if (HasStoredCredentials)
        {
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                wait.CancelAfter(RevokeTimeout);
                string acct = ActiveAccountName!;
                string token = await Task.Run(ReadRefreshToken, wait.Token).ConfigureAwait(false);
                await _revoke(acct, token, wait.Token).ConfigureAwait(false);
                revoked = true;
            }
            catch (Exception error)
            {
                _logger.Warn("SignOut", "Steam did not confirm revoking the sign-in", error);
            }
        }
        ClearEphemeralState();
        bool forgotten = _credentials.Delete();
        if (!forgotten)
            _credentials.Load();
        _logger.Info("SignOut", $"Signed out (revoked={revoked}, forgotten={forgotten})");
        return new SignOutResult(revoked, forgotten);
    }

    /// <summary>A connection of its own, signed in with the token one last time. It is closed once the request ends, even after the wait gives up.</summary>
    private async Task RevokeWithSteamAsync(string accountName, string refreshToken, CancellationToken cancellationToken)
    {
        var connection = new SteamConnection(accountName, refreshToken, _logger);
        // Connecting blocks its caller, so it runs off the UI thread.
        Task revoke = Task.Run(connection.RevokeRefreshTokenAsync);
        _ = revoke.ContinueWith(_ => connection.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        await revoke.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Results that mean "this server cannot take you now", never "this account is refused".</summary>
    public static bool IsServerBusy(EResult result) => result is EResult.TryAnotherCM or EResult.ServiceUnavailable;

    public static bool IsSessionExpiredOrRevoked(EResult result) =>
        result is EResult.AccessDenied or EResult.InvalidPassword or EResult.Expired or EResult.AccountLogonDenied;

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
        _connectedAccountName = null;
    }
}
