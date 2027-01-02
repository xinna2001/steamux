using System.Text;
using STS2Mobile.Launcher;
using STS2Mobile.Steam.Abstractions;
using STS2Mobile.Steam.Auth;

namespace STS2Mobile.Steam.Tests;

// The stored sign-in: what the file keeps, playing with it and no connection once Steam has confirmed ownership, and signing out, which
// asks Steam to end the sign-in and forgets it here whatever Steam says.
public sealed class SignOutTests : IDisposable
{
    private const ulong Player = 76561198000000001;
    private readonly string _root = Directory.CreateTempSubdirectory("sign-out-").FullName;
    private readonly FakeKeychain _keychain = new();
    private readonly FakeVault _vault = new();
    private string ProfileFile => Path.Combine(_root, "steam_profile.enc");
    private string TokenFile => Path.Combine(_root, "steam_refresh.enc");
    private string LegacyFile => Path.Combine(_root, "steam_credentials.enc");

    public void Dispose() => Directory.Delete(_root, true);

    private SteamCredentialStore Store()
    {
        var store = new SteamCredentialStore(_root, _keychain, _vault, new QuietLogger());
        store.Load();
        return store;
    }

    [Fact]
    public void TheProfileHoldsNoTokenAndTheTokenIsSealedApartUnlockedByDefault()
    {
        Assert.True(Store().Save("player_one", "refresh-token"));
        string profile = _keychain.Decrypt(File.ReadAllText(ProfileFile))!;
        Assert.DoesNotContain("refresh-token", profile);
        Assert.DoesNotContain("Guard", profile);
        Assert.False(_vault.Locked);
        Assert.Equal("refresh-token", _vault.Open(File.ReadAllText(TokenFile)));
        var reread = Store();
        Assert.Equal("player_one", reread.AccountName);
        Assert.False(reread.LockToken);
        Assert.False(reread.TokenLocked);
    }

    [Fact]
    public void LoadingAndPlayingOfflineNeverReadTheToken()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        _vault.Opened = 0;
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        Assert.True(session.PrepareToPlayAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.Equal(Player, session.SteamId);
        Assert.False(session.Connection.IsConnected);
        Assert.Equal(0, _vault.Opened);
    }

    [Fact]
    public void TheTokenIsReadOnceWhenNeededAndAgainAfterItIsDropped()
    {
        Store().Save("player_one", "refresh-token");
        var store = Store();
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal(1, _vault.Opened);
        store.DropRefreshToken();
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.Equal(2, _vault.Opened);
    }

    [Fact]
    public void ReleasingTheTokenBeforeTheGameMakesTheNextConnectionReadItAgain()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var launcherConnection = session.Connection;
        session.ReleaseRefreshToken();
        Assert.NotSame(launcherConnection, session.Connection);
        Assert.Equal(0, _vault.Opened);
    }

    [Fact]
    public void TheGamesConnectionReadsTheTokenWithoutTheStoreKeepingACopy()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        var store = Store();
        Assert.Equal("refresh-token", store.OpenRefreshToken());
        Assert.Equal("refresh-token", store.OpenRefreshToken());
        Assert.Equal(2, _vault.Opened);
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var game = session.ConnectionForGame(signInOnce: true);
        Assert.Same(game, session.Connection);
        Assert.False(game.IsConnected);
        Assert.Equal(2, _vault.Opened);
    }

    [Fact]
    public async Task ACancelledGameSignInLeavesTheLauncherAConnectionThatReadsTheTokenAgain()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var game = session.ConnectionForGame(signInOnce: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SignInForGameAsync(game, new CancellationToken(true)));
        var next = session.Connection;
        Assert.NotSame(game, next);
        Assert.Same(next, session.Connection);
        Assert.Equal(0, _vault.Opened);
    }

    [Fact]
    public async Task AFailedGameSignInLeavesTheLauncherAConnectionThatReadsTheTokenAgain()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        var game = session.ConnectionForGame(signInOnce: true);
        _vault.Decline = true;
        await Assert.ThrowsAsync<SteamTokenUnavailableException>(() => session.SignInForGameAsync(game, CancellationToken.None));
        Assert.NotSame(game, session.Connection);
    }

    [Fact]
    public void ADeclinedUnlockKeepsTheSignIn()
    {
        Store().Save("player_one", "refresh-token");
        var store = Store();
        _vault.Decline = true;
        var error = Assert.Throws<SteamTokenUnavailableException>(() => store.ReadRefreshToken());
        Assert.NotNull(error.InnerException);
        Assert.True(store.HasCredentials);
        Assert.True(File.Exists(TokenFile));
        _vault.Decline = false;
        Assert.Equal("refresh-token", store.ReadRefreshToken());
    }

    [Fact]
    public void ATokenWhoseKeyIsGoneIsRemovedAndTheSignInEnds()
    {
        Store().Save("player_one", "refresh-token");
        _vault.DeleteKey();
        var store = Store();
        Assert.Null(store.ReadRefreshToken());
        Assert.False(store.HasCredentials);
        Assert.False(File.Exists(TokenFile));
    }

    [Fact]
    public void TokenLockAndRelockNeverEnableBiometricOwnerLock()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.False(_vault.Locked);
        Assert.False(store.LockToken);
        Assert.False(store.TokenLocked);

        Assert.True(store.SetTokenLock(true));
        Assert.False(_vault.Locked);
        Assert.False(store.LockToken);
        Assert.False(store.TokenLocked);
        Assert.False(Store().TokenLocked);
        Assert.False(store.TryRelockToken());

        var reread = Store();
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
        reread.Save("player_two", "other-token");
        Assert.False(_vault.Locked);
        Assert.False(reread.LockToken);
        Assert.False(reread.TokenLocked);
    }

    [Fact]
    public void LegacyBiometricLockedVaultKeyIsRetiredWithoutPromptWhileDeviceLockPreservesSignIn()
    {
        // 1. Legacy v1.0.4 profile with LockToken=true, TokenLocked=true whose key WAS already unlocked normalizes cleanly on first read.
        Store().Save("legacy_unlocked", "legacy-token-1");
        File.WriteAllText(ProfileFile, _keychain.Encrypt($"{{\"AccountName\":\"legacy_unlocked\",\"SteamId\":{Player},\"LockToken\":true,\"TokenLocked\":true}}"));
        var migrated = Store();
        Assert.False(migrated.LockToken);
        Assert.True(migrated.TokenLocked);
        Assert.Equal("legacy-token-1", migrated.ReadRefreshToken());
        Assert.False(migrated.TokenLocked);
        Assert.False(Store().TokenLocked);

        // 2. Legacy v1.0.4 profile whose Keychain slot still has SecAccessControlUserPresence (skipped by kSecUseAuthenticationUISkip -> KeychainLockedException)
        //    while profile Keychain IS readable: offline play works before online read, and first online read retires the legacy key cleanly without leaving unreadable orphans!
        Store().Save("legacy_faceid_user", "legacy-token-2");
        File.WriteAllText(ProfileFile, _keychain.Encrypt($"{{\"AccountName\":\"legacy_faceid_user\",\"SteamId\":{Player},\"PersonaName\":\"Legacy Player\",\"LockToken\":true,\"TokenLocked\":true}}"));
        _vault.ThrowLegacyKeychainLocked = true;
        using (var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            // Offline play does NOT read the refresh token and succeeds immediately!
            Assert.True(session.OwnershipConfirmed);
            Assert.True(session.PrepareToPlayAsync(CancellationToken.None).IsCompletedSuccessfully);

            // First online token read retires the legacy UserPresence slot cleanly, leaves zero unreadable files, and preserves LastKnownAccountName for prefill!
            var store = Store();
            Assert.Null(store.ReadRefreshToken());
            Assert.False(store.HasCredentials);
            Assert.False(store.HasUnreadableStoredCredentials);
            Assert.False(_vault.HasKey);
            Assert.Equal("legacy_faceid_user", store.LastKnownAccountName);
        }
        _vault.ThrowLegacyKeychainLocked = false;

        // 3. Modern silent slot (LockToken=false, TokenLocked=false) hitting transient KeychainLockedException MUST preserve credentials & recover!
        Store().Save("modern_silent_user", "modern-token");
        var modernStore = Store();
        _vault.DeleteCalls = 0;
        _vault.ThrowLegacyKeychainLocked = true;
        Assert.Throws<SteamTokenUnavailableException>(() => modernStore.ReadRefreshToken());
        Assert.Equal(0, _vault.DeleteCalls);
        Assert.True(File.Exists(ProfileFile));
        Assert.True(File.Exists(TokenFile));
        _vault.ThrowLegacyKeychainLocked = false;
        Assert.Equal("modern-token", modernStore.ReadRefreshToken());

        // 4. Cached profile + token returns null (skip) while profile probe is temporarily unavailable: MUST probe profile, preserve files & keys, and recover!
        Store().Save("cached_probe_user", "cached-token");
        var cachedStore = Store();
        Assert.True(cachedStore.HasCredentials);
        int readsBefore = _keychain.DecryptCount;
        _vault.DeleteCalls = 0;
        _vault.SimulateSkipNull = true;
        _keychain.Simulatelocked = true;
        Assert.Throws<SteamTokenUnavailableException>(() => cachedStore.ReadRefreshToken());
        Assert.True(_keychain.DecryptCount > readsBefore);
        Assert.Equal(0, _vault.DeleteCalls);
        Assert.True(File.Exists(ProfileFile));
        Assert.True(File.Exists(TokenFile));
        _vault.SimulateSkipNull = false;
        _keychain.Simulatelocked = false;
        Assert.Equal("cached-token", cachedStore.ReadRefreshToken());

        // 5. Interrupted retirement (profile file temporarily undeletable after token & vault key are retired): reopen finishes cleanup with zero unreadable orphans!
        if (!OperatingSystem.IsWindows())
        {
            string sub = Path.Combine(_root, "interrupted-retire");
            Directory.CreateDirectory(sub);
            var subStore = new SteamCredentialStore(sub, _keychain, _vault, new QuietLogger());
            subStore.Save("interrupted_user", "interrupted-token");
            subStore.DropRefreshToken();
            File.WriteAllText(Path.Combine(sub, "steam_profile.enc"),
                _keychain.Encrypt($"{{\"AccountName\":\"interrupted_user\",\"SteamId\":{Player},\"LockToken\":true,\"TokenLocked\":true}}"));
            subStore.Load();
            _vault.DeleteCalls = 0;
            _vault.SimulateSkipNull = true;
            _vault.OnDeleteKey = () =>
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(sub, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            };
            try
            {
                Assert.Null(subStore.ReadRefreshToken());
                Assert.Equal(1, _vault.DeleteCalls);
                Assert.True(File.Exists(Path.Combine(sub, "steam_profile.enc")));
                Assert.False(File.Exists(Path.Combine(sub, "steam_refresh.enc")));
            }
            finally
            {
                _vault.OnDeleteKey = null;
                _vault.SimulateSkipNull = false;
                File.SetUnixFileMode(sub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var reopened = new SteamCredentialStore(sub, _keychain, _vault, new QuietLogger());
            reopened.Load();
            Assert.False(File.Exists(Path.Combine(sub, "steam_profile.enc")));
            Assert.False(File.Exists(Path.Combine(sub, "steam_refresh.enc")));
            Assert.False(reopened.HasCredentials);
            Assert.False(reopened.HasUnreadableStoredCredentials);
            Assert.Equal("interrupted_user", reopened.LastKnownAccountName);
        }

        // 6. Session-only (keepSignedIn=false) and persistence-fallback both drop _ephemeralRefreshToken on ReleaseRefreshToken (IsSessionOnly=false)!
        Directory.Delete(_root, true);
        Directory.CreateDirectory(_root);
        using (var sessOff = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            sessOff.RetainGeneralCredentials("ephemeral_a", "tok_a", keepSignedIn: false);
            Assert.True(sessOff.IsSessionOnly);
            sessOff.ReleaseRefreshToken();
            Assert.False(sessOff.IsSessionOnly);
            Assert.Equal("ephemeral_a", sessOff.AccountName);
        }
        _vault.FailSeal = true;
        using (var sessFallback = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            sessFallback.RetainGeneralCredentials("ephemeral_b", "tok_b", keepSignedIn: true);
            Assert.True(sessFallback.IsSessionOnly);
            Assert.True(sessFallback.DidPersistenceFallbackToSessionOnly);
            sessFallback.ReleaseRefreshToken();
            Assert.False(sessFallback.IsSessionOnly);
            Assert.Equal("ephemeral_b", sessFallback.AccountName);
        }
        _vault.FailSeal = false;

        // 7. Account switch while prior persisted profile/Keychain is temporarily unavailable MUST defer switch and preserve prior account!
        Store().Save("prior_persisted_user", "prior-secret-token");
        using (var warmSwitch = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            Assert.Equal("prior_persisted_user", warmSwitch.AccountName);
            _keychain.Simulatelocked = true;
            Assert.Throws<InvalidOperationException>(() => warmSwitch.RetainGeneralCredentials("intruder_user", "intruder-token", keepSignedIn: true));
            Assert.Throws<InvalidOperationException>(() => warmSwitch.RetainGeneralCredentials("intruder_user", "intruder-token", keepSignedIn: false));
            Assert.True(File.Exists(ProfileFile));
            Assert.True(File.Exists(TokenFile));
        }
        _keychain.Simulatelocked = false;
        using (var restoredAfterUnlock = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            Assert.True(restoredAfterUnlock.HasStoredCredentials);
            Assert.Equal("prior_persisted_user", restoredAfterUnlock.AccountName);
            Assert.Equal("prior-secret-token", Store().ReadRefreshToken());
        }

        // 8. Contrast: when the ENTIRE device Keychain is locked BeforeFirstUnlock on cold start, credentials are NEVER deleted!
        Store().Save("device_locked_user", "safe-token");
        _keychain.Simulatelocked = true;
        _vault.ThrowLegacyKeychainLocked = true;
        var whileLocked = Store();
        Assert.True(whileLocked.IsTemporarilyLocked);
        Assert.Throws<SteamTokenUnavailableException>(() => whileLocked.ReadRefreshToken());
        Assert.True(File.Exists(ProfileFile));
        Assert.True(File.Exists(TokenFile));
        Assert.True(_vault.HasKey);
        _keychain.Simulatelocked = false;
        _vault.ThrowLegacyKeychainLocked = false;
        var afterUnlock = Store();
        Assert.True(afterUnlock.HasCredentials);
        Assert.Equal("device_locked_user", afterUnlock.AccountName);
        Assert.Equal("safe-token", afterUnlock.ReadRefreshToken());
    }

    [Fact]
    public void TokenWriteFailureKeepsPreviousKeyAndExistingSignInIntact()
    {
        Store().Save("player_one", "refresh-token");
        string originalCiphertext = File.ReadAllText(TokenFile);
        int originalKey = _vault.CurrentKeyId;
        bool previousReadableDuringWrite = false;

        var failingStore = new SteamCredentialStore(_root, _keychain, _vault, new QuietLogger(), (path, contents) =>
        {
            if (path == TokenFile)
            {
                // Previous key must still decrypt the live file while the new file is being written.
                previousReadableDuringWrite = _vault.Open(originalCiphertext) == "refresh-token"
                    && _vault.Open(contents) == "refresh-token";
                throw new IOException("simulated disk full");
            }
            File.WriteAllText(path, contents);
        });
        failingStore.Load();

        Assert.False(failingStore.SetTokenLock(false));
        Assert.True(previousReadableDuringWrite);
        Assert.Equal(originalKey, _vault.CurrentKeyId);
        Assert.False(_vault.Locked);
        Assert.Equal(originalCiphertext, File.ReadAllText(TokenFile));
        Assert.Equal("refresh-token", Store().ReadRefreshToken());
    }

    [Fact]
    public void ASignInFromTheSingleOldFileMovesToTheTwoFiles()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt($"{{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\",\"SteamId\":{Player},\"PersonaName\":\"Player One\"}}"));
        var store = Store();
        Assert.True(store.OwnershipConfirmed);
        Assert.Equal("Player One", store.PersonaName);
        Assert.False(File.Exists(LegacyFile));
        Assert.False(store.LockToken);
        Assert.False(store.TokenLocked);
        Assert.Equal("refresh-token", _vault.Open(File.ReadAllText(TokenFile)));
        var reread = Store();
        Assert.True(reread.OwnershipConfirmed);
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
    }

    [Fact]
    public void AnOldFileThatCannotBeMovedYetStillSignsInAndStays()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt("{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\"}"));
        _vault.FailSeal = true;
        var store = Store();
        Assert.True(store.HasCredentials);
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        Assert.True(File.Exists(LegacyFile));
        _vault.FailSeal = false;
        Assert.True(Store().HasCredentials);
        Assert.False(File.Exists(LegacyFile));
    }

    [Fact]
    public void AnOldFileThatStillHasSteamGuardDataIsRead()
    {
        File.WriteAllText(LegacyFile, _keychain.Encrypt("{\"AccountName\":\"player_one\",\"RefreshToken\":\"refresh-token\",\"GuardData\":\"old\"}"));
        var store = Store();
        Assert.True(store.HasCredentials);
        Assert.Equal("refresh-token", store.ReadRefreshToken());
        // The file has no ownership record: the sign-in works, and the next Play asks Steam once.
        Assert.False(store.OwnershipConfirmed);
        Assert.Null(store.SteamId);
    }

    [Fact]
    public void ANewSignInIsNotConfirmedUntilSteamHasCheckedIt()
    {
        var store = Store();
        Assert.Throws<InvalidOperationException>(() => store.RecordOwnership(Player, "Name"));
        Assert.True(store.Save("player_one", "refresh-token"));
        Assert.False(store.OwnershipConfirmed);
        Assert.Null(store.SteamId);
        Assert.Throws<ArgumentException>(() => store.RecordOwnership(0, "Name"));
        Assert.False(store.OwnershipConfirmed);
    }

    [Fact]
    public void ConfirmedOwnershipIsKeptEncryptedWithTheSignIn()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.True(store.RecordOwnership(Player, "Player One"));
        Assert.Contains($"\"SteamId\":{Player}", _keychain.Decrypt(File.ReadAllText(ProfileFile))!);

        var reread = Store();
        Assert.True(reread.OwnershipConfirmed);
        Assert.Equal(Player, reread.SteamId);
        Assert.Equal("Player One", reread.PersonaName);
        Assert.Equal("refresh-token", reread.ReadRefreshToken());
    }

    [Fact]
    public void ANameSteamDidNotSendKeepsTheOneStoredForTheSameAccount()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        store.RecordOwnership(Player, null);
        Assert.Equal("Player One", Store().PersonaName);
        store.RecordOwnership(Player, "Renamed");
        Assert.Equal("Renamed", Store().PersonaName);
        store.RecordOwnership(Player + 1, null);
        Assert.Null(Store().PersonaName);
    }

    [Fact]
    public void SigningInAgainNeedsItsOwnOwnershipCheck()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        store.Save("player_two", "other-token");
        Assert.False(store.OwnershipConfirmed);
        Assert.False(Store().OwnershipConfirmed);
        Assert.Null(Store().PersonaName);
    }

    [Fact]
    public void ACheckThatFailsLaterKeepsTheSignInButEndsPlayWithoutSteam()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        store.RecordOwnership(Player, "Player One");
        Assert.True(store.ForgetOwnership());
        Assert.False(store.OwnershipConfirmed);
        var reread = Store();
        Assert.True(reread.HasCredentials);
        Assert.False(reread.OwnershipConfirmed);
        Assert.Null(reread.PersonaName);
        Assert.Equal(Player, reread.AccountSteamId);
    }

    [Fact]
    public void NonOwnerAccountIdentityPersistsAcrossColdRestartUntilReplacedOrDeleted()
    {
        var store = Store();
        store.Save("stardew_only", "refresh-token");
        Assert.True(store.RecordAccountIdentity(Player));
        Assert.False(store.OwnershipConfirmed);
        Assert.Null(store.SteamId);
        Assert.Equal(Player, store.AccountSteamId);

        var cold = Store();
        Assert.True(cold.HasCredentials);
        Assert.False(cold.OwnershipConfirmed);
        Assert.Null(cold.SteamId);
        Assert.Equal(Player, cold.AccountSteamId);

        cold.Save("another_user", "other-token");
        Assert.Null(cold.AccountSteamId);
        Assert.Null(Store().AccountSteamId);
    }

    [Fact]
    public void AConfirmedSignInPlaysWithItsStoredIdentityAndNoConnection()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);

        Assert.True(session.OwnershipConfirmed);
        Assert.True(session.PrepareToPlayAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.Equal(Player, session.SteamId);
        Assert.Equal("Player One", session.PlayerName);
        // Lobbies get a connection that has not connected; it connects when first used.
        Assert.False(session.Connection.IsConnected);
    }

    [Fact]
    public void WithoutAStoredSteamNameThePlayerIsNotCalledByTheAccountName()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, null);
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        Assert.Equal("Player", session.PlayerName);
    }

    [Fact]
    public async Task SigningOutEndsPlayWithoutSteam()
    {
        var stored = Store();
        stored.Save("player_one", "refresh-token");
        stored.RecordOwnership(Player, "Player One");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        await session.SignOutAsync(CancellationToken.None);

        Assert.False(session.OwnershipConfirmed);
        Assert.Throws<InvalidOperationException>(() => session.SteamId);
        Assert.Throws<InvalidOperationException>(() => session.Connection);
        // With no sign-in, Play stops before anything goes to Steam.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.PrepareToPlayAsync(CancellationToken.None));
        Assert.False(Store().OwnershipConfirmed);
    }

    [Fact]
    public void DeleteRemovesTheFilesAndTheKeys()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        Assert.True(store.Delete());
        Assert.False(store.HasCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
        Assert.False(_keychain.HasKey);
        Assert.False(_vault.HasKey);
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public void AKeychainFailureStillLeavesNoSignIn()
    {
        var store = Store();
        store.Save("player_one", "refresh-token");
        _keychain.FailDelete = true;
        _vault.FailDelete = true;
        Assert.True(store.Delete());
        Assert.False(File.Exists(ProfileFile));
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public void AProfileWhoseKeyIsGoneIsRemovedOnLoadWithItsToken()
    {
        Store().Save("player_one", "refresh-token");
        _keychain.DeleteKey();
        Assert.False(Store().HasCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
    }

    [Fact]
    public async Task SignOutRevokesTheStoredTokenThenForgetsIt()
    {
        Store().Save("player_one", "refresh-token");
        var revoked = new List<(string, string)>();
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (account, token, _) => { revoked.Add((account, token)); return Task.CompletedTask; });
        Assert.True(session.HasStoredCredentials);
        var result = await session.SignOutAsync(CancellationToken.None);
        Assert.Equal(new SignOutResult(Revoked: true, Forgotten: true), result);
        Assert.Equal([("player_one", "refresh-token")], revoked);
        Assert.False(session.HasStoredCredentials);
        Assert.False(File.Exists(ProfileFile));
        Assert.False(File.Exists(TokenFile));
        Assert.False(_keychain.HasKey);
    }

    [Fact]
    public async Task ASteamFailureDoesNotKeepTheSignIn()
    {
        Store().Save("player_one", "refresh-token");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => throw new TimeoutException("Steam connection timed out"));
        var result = await session.SignOutAsync(CancellationToken.None);
        Assert.Equal(new SignOutResult(Revoked: false, Forgotten: true), result);
        Assert.False(session.HasStoredCredentials);
        Assert.False(Store().HasCredentials);
    }

    [Fact]
    public async Task GivingUpOnSteamStillSignsOutHere()
    {
        Store().Save("player_one", "refresh-token");
        using var session = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, wait) => Task.Delay(Timeout.Infinite, wait));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var result = await session.SignOutAsync(stop.Token);
        Assert.Equal(new SignOutResult(Revoked: false, Forgotten: true), result);
        Assert.False(session.HasStoredCredentials);
    }

    [Fact]
    public void TheNoticeSaysWhetherSteamWasTold()
    {
        Assert.True(SignOut.Result(new(Revoked: true, Forgotten: true)).Succeeded);
        var local = SignOut.Result(new(Revoked: false, Forgotten: true));
        Assert.False(local.Succeeded);
        Assert.Contains("could not be told", local.Text);
        Assert.Contains("Authorized Devices", local.Text);
        Assert.Contains("may come back", SignOut.Result(new(Revoked: false, Forgotten: false)).Text);
        foreach (bool revoked in new[] { true, false })
            foreach (bool forgotten in new[] { true, false })
                Assert.Contains("saves are still on this iPhone", SignOut.Result(new(revoked, forgotten)).Text);
    }

    [Fact]
    public void KeepSignedInDistinguishesPersistentSessionOnlyFallbackAndTemporaryKeychainLock()
    {
        // 1. keepSignedIn = false -> SessionOnly in memory, leaves zero files on disk across restart
        using (var ephemeral = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            ephemeral.RetainGeneralCredentials("ephemeral_user", "ephemeral-refresh", keepSignedIn: false);
            Assert.Equal(SteamAuthPersistenceState.SessionOnly, ephemeral.PersistenceState);
            Assert.True(ephemeral.HasStoredCredentials);
            Assert.False(ephemeral.DidPersistenceFallbackToSessionOnly);
            Assert.False(File.Exists(ProfileFile));
            Assert.False(File.Exists(TokenFile));
        }
        using (var afterRestart = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            Assert.Equal(SteamAuthPersistenceState.SignedOut, afterRestart.PersistenceState);
            Assert.False(afterRestart.HasStoredCredentials);
        }

        // 2. keepSignedIn = true when vault write fails -> honest fallback to SessionOnly with warning flag!
        _vault.FailSeal = true;
        using (var fallback = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            fallback.RetainGeneralCredentials("fallback_user", "fallback-refresh", keepSignedIn: true);
            Assert.Equal(SteamAuthPersistenceState.SessionOnly, fallback.PersistenceState);
            Assert.True(fallback.DidPersistenceFallbackToSessionOnly);
            Assert.True(fallback.HasStoredCredentials);
        }
        _vault.FailSeal = false;

        // 3. keepSignedIn = true succeeds -> SavedPersistent, AND if Keychain is temporarily locked at boot,
        //    the SAME SteamLoginSession instance recovers SavedPersistent automatically once unlocked!
        using (var saved = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask))
        {
            saved.RetainGeneralCredentials("persistent_user", "persistent-refresh", keepSignedIn: true);
            Assert.Equal(SteamAuthPersistenceState.SavedPersistent, saved.PersistenceState);
            Assert.False(saved.DidPersistenceFallbackToSessionOnly);
        }

        _keychain.Simulatelocked = true;
        using var lockedThenUnlocked = new SteamLoginSession(_root, _keychain, _vault, new QuietLogger(), (_, _, _) => Task.CompletedTask);
        Assert.Equal(SteamAuthPersistenceState.TemporarilyLocked, lockedThenUnlocked.PersistenceState);
        Assert.True(lockedThenUnlocked.IsTemporarilyLocked);
        Assert.True(File.Exists(ProfileFile));
        Assert.True(File.Exists(TokenFile));

        _keychain.Simulatelocked = false;
        Assert.Equal(SteamAuthPersistenceState.SavedPersistent, lockedThenUnlocked.PersistenceState);
        Assert.False(lockedThenUnlocked.IsTemporarilyLocked);
        Assert.Equal("persistent_user", lockedThenUnlocked.AccountName);
    }

    /// <summary>Stands in for the Keychain-backed storage: reversible "encryption" that stops working once the key is deleted.</summary>
    private sealed class FakeKeychain : ISecureStorage
    {
        public bool HasKey { get; private set; }
        public bool FailDelete { get; set; }
        public bool Simulatelocked { get; set; }
        public int DecryptCount { get; private set; }

        public string? Encrypt(string plaintext)
        {
            if (Simulatelocked) throw new InvalidOperationException("Keychain temporarily locked (-25308)");
            HasKey = true;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        }

        public string? Decrypt(string ciphertext)
        {
            DecryptCount++;
            if (Simulatelocked) throw new InvalidOperationException("Keychain temporarily locked (-25308)");
            return HasKey ? Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext)) : null;
        }

        public void DeleteKey()
        {
            if (FailDelete) throw new InvalidOperationException("Keychain delete failed with status -1");
            HasKey = false;
        }
    }

    /// <summary>Stands in for the Keychain token vault: stages a fresh key per seal and retires superseded keys only after commit.</summary>
    private sealed class FakeVault : ITokenVault
    {
        private readonly Dictionary<int, bool> _activeKeys = new();
        private int _nextKeyId;
        private int _currentKey;
        public bool HasKey => _activeKeys.Count > 0;
        public bool Locked => _currentKey != 0 && _activeKeys.TryGetValue(_currentKey, out bool locked) && locked;
        public bool NoPasscode { get; set; }
        public bool Decline { get; set; }
        public bool ThrowLegacyKeychainLocked { get; set; }
        public bool SimulateSkipNull { get; set; }
        public bool FailSeal { get; set; }
        public bool FailDelete { get; set; }
        public int Opened { get; set; }
        public int DeleteCalls { get; set; }
        public Action? OnDeleteKey { get; set; }
        public int SealedCount { get; private set; }
        public int CurrentKeyId => _currentKey;

        public bool Seal(string plaintext, bool lockToOwner, bool requireLock, string? existingCiphertext, Action<string> commit, out bool locked)
        {
            if (FailSeal) throw new InvalidOperationException("Keychain write failed.");
            if (lockToOwner && requireLock && NoPasscode)
            {
                locked = false;
                return false;
            }
            int newKey = ++_nextKeyId;
            bool newLocked = lockToOwner && !NoPasscode;
            _activeKeys[newKey] = newLocked;
            try
            {
                commit(newKey + ":" + plaintext);
            }
            catch
            {
                _activeKeys.Remove(newKey);
                throw;
            }
            foreach (int oldKey in _activeKeys.Keys.Where(id => id != newKey).ToList())
                _activeKeys.Remove(oldKey);
            _currentKey = newKey;
            SealedCount++;
            locked = newLocked;
            return true;
        }

        public string? Open(string ciphertext)
        {
            string[] parts = ciphertext.Split(':', 2);
            if (!int.TryParse(parts[0], out int keyId) || !_activeKeys.TryGetValue(keyId, out _))
            {
                Opened++;
                return null;
            }
            if (SimulateSkipNull)
            {
                Opened++;
                return null;
            }
            if (ThrowLegacyKeychainLocked) throw new KeychainLockedException();
            if (Decline) throw new InvalidOperationException("Keychain read failed with status -128");
            Opened++;
            return parts[1];
        }

        private sealed class KeychainLockedException() : InvalidOperationException("Keychain item is temporarily locked (-25308).");

        public void DeleteKey()
        {
            DeleteCalls++;
            OnDeleteKey?.Invoke();
            if (FailDelete) throw new InvalidOperationException("Keychain delete failed with status -1");
            _activeKeys.Clear();
            _currentKey = 0;
        }
    }

    private sealed class QuietLogger : ILogger
    {
        public void Info(string tag, string message, Exception? exception = null) { }
        public void Warn(string tag, string message, Exception? exception = null) { }
        public void Error(string tag, string message, Exception? exception = null) { }
    }
}
