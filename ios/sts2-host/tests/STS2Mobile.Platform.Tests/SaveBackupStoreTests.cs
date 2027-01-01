using System.Security.Cryptography;
using System.Text;

namespace STS2Mobile.Platform.Tests;

public sealed class SaveBackupStoreTests : IDisposable
{
    private const string Account = "76561198000000001";
    private const string OtherAccount = "76561198000000002";
    private readonly string _sandbox = Directory.CreateTempSubdirectory("sts2-save-backups-").FullName;
    private readonly SaveImportStore _imports;
    private readonly SaveBackupStore _backups;

    public SaveBackupStoreTests()
    {
        _imports = new SaveImportStore(_sandbox);
        _backups = new SaveBackupStore(_sandbox);
        Put($"steam/{Account}/settings.save", "current settings");
        Put($"steam/{Account}/profile1/saves/progress.save", "live progress");
        Put($"steam/{Account}/modded/profile1/saves/progress.save", "live modded");
    }

    public void Dispose() => Directory.Delete(_sandbox, recursive: true);

    [Fact]
    public void ListsOnlyCurrentAccountBackupsNewestFirstAndSkipsPartials()
    {
        CreateSwitchBackup("20261101T100000Z-before-beta", Account, "beta-prev");
        CreateSwitchBackup("20261102T100000Z-before-unlock-all", OtherAccount, "other");
        Put("save-backups/20261103T100000Z-before-stable.partial/steam/" + Account + "/profile1/saves/progress.save", "partial");
        _imports.BackUpCloud(Account, [Save("profile1/saves/progress.save", "cloud copy")], new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc));

        var list = _backups.List(Account);
        Assert.Equal(2, list.Count);
        Assert.Equal(SaveBackupKind.BeforeCloudSend, list[0].Kind);
        Assert.Equal("20261104T120000Z-steam-cloud", list[0].Id);
        Assert.Equal(SaveBackupKind.BeforeSwitchToBeta, list[1].Kind);
        Assert.Equal("20261101T100000Z-before-beta", list[1].Id);
    }

    [Fact]
    public void RestoresSwitchBackupCreatesSafetyBackupAndKeepsDeviceSettings()
    {
        CreateSwitchBackup("20261101T100000Z-before-beta", Account, "older progress");
        Put($"save-backups/20261101T100000Z-before-beta/steam/{Account}/settings.save", "old settings");

        var result = _backups.Restore(Account, "20261101T100000Z-before-beta", new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc));
        Assert.Equal("20261110T080000Z-before-restore", result.SafetyBackupId);
        Assert.Equal("older progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("live progress", Read($"save-backups/20261110T080000Z-before-restore/steam/{Account}/profile1/saves/progress.save"));
    }

    [Fact]
    public void RestoresCloudGetBackupWithImportManifest()
    {
        _imports.Stage(Account, [Save("profile1/saves/progress.save", "cloud downloaded")], "test", new DateTime(2026, 11, 2, 1, 0, 0, DateTimeKind.Utc));
        string backup = _imports.Apply(_imports.FindPending(Account)!, new DateTime(2026, 11, 2, 1, 0, 1, DateTimeKind.Utc));
        string backupId = Path.GetFileName(backup);
        Assert.Equal("cloud downloaded", Read($"steam/{Account}/profile1/saves/progress.save"));

        var result = _backups.Restore(Account, backupId, new DateTime(2026, 11, 2, 2, 0, 0, DateTimeKind.Utc));
        Assert.Equal(SaveBackupKind.BeforeCloudGet, _backups.List(Account).Single(b => b.Id == backupId).Kind);
        Assert.Equal("live progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.False(File.Exists(Path.Combine(_sandbox, $"steam/{Account}/import-manifest.json")));
        Assert.NotNull(result.SafetyBackupId);
    }

    [Fact]
    public void RestoresCloudSendBackupAndUpdatesModdedMirror()
    {
        string backup = _imports.BackUpCloud(Account, [Save("profile1/saves/progress.save", "cloud original")], new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc));
        string backupId = Path.GetFileName(backup);

        var result = _backups.Restore(Account, backupId, new DateTime(2026, 11, 4, 13, 0, 0, DateTimeKind.Utc));
        Assert.Equal(1, result.FilesRestored);
        Assert.Equal("cloud original", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("cloud original", Read($"steam/{Account}/modded/profile1/saves/progress.save"));
    }

    [Fact]
    public void RestoresModdedSyncBackupWithoutTouchingStandardSaves()
    {
        string backup = _imports.CopySyncedToModded(Account, new DateTime(2026, 11, 3, 1, 0, 0, DateTimeKind.Utc))!;
        Assert.Equal("live progress", Read($"steam/{Account}/modded/profile1/saves/progress.save"));

        _backups.Restore(Account, Path.GetFileName(backup), new DateTime(2026, 11, 3, 2, 0, 0, DateTimeKind.Utc));
        Assert.Equal("live modded", Read($"steam/{Account}/modded/profile1/saves/progress.save"));
        Assert.Equal("live progress", Read($"steam/{Account}/profile1/saves/progress.save"));
    }

    [Fact]
    public void DeletesValidBackupAndRejectsPathTraversal()
    {
        CreateSwitchBackup("20261101T100000Z-before-beta", Account, "old");
        Assert.Throws<ArgumentException>(() => _backups.Delete("../steam"));
        Assert.Throws<ArgumentException>(() => _backups.Restore(Account, "../steam", DateTime.UtcNow));

        _backups.Delete("20261101T100000Z-before-beta");
        Assert.Empty(_backups.List(Account));
    }

    [Fact]
    public void CloudSendRestorePreservesSettingsSidecarsAndCleansStagingFolders()
    {
        Put($"steam/{Account}/profile2/saves/progress.save", "other profile");
        Put($"steam/{Account}/modded/quickmatch_voice.json", "voice sidecar");
        Put($"steam/{Account}.restore-staging/stale.txt", "stale");
        Put($"steam/{Account}.restore-previous/stale.txt", "stale");
        string backup = _imports.BackUpCloud(Account, [Save("profile1/saves/progress.save", "cloud original")], new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc));
        string backupId = Path.GetFileName(backup);

        _backups.Restore(Account, backupId, new DateTime(2026, 11, 4, 13, 0, 0, DateTimeKind.Utc));

        Assert.Equal("cloud original", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("cloud original", Read($"steam/{Account}/modded/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("other profile", Read($"steam/{Account}/profile2/saves/progress.save"));
        Assert.Equal("voice sidecar", Read($"steam/{Account}/modded/quickmatch_voice.json"));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_790_000_000).UtcDateTime,
            File.GetLastWriteTimeUtc(Path.Combine(_sandbox, $"steam/{Account}/profile1/saves/progress.save")));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-staging")));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-previous")));
    }

    [Fact]
    public void CloudSendRestoreFailureLeavesLiveSavesUntouched()
    {
        string backup = _imports.BackUpCloud(Account, [Save("profile1/saves/progress.save", "cloud original")], new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(Path.Combine(backup, "files/profile1/saves/progress.save"), "tampered");

        Assert.Throws<InvalidDataException>(() => _backups.Restore(Account, Path.GetFileName(backup), new DateTime(2026, 11, 4, 13, 0, 0, DateTimeKind.Utc)));

        Assert.Equal("live progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("live modded", Read($"steam/{Account}/modded/profile1/saves/progress.save"));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-staging")));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-previous")));
    }

    [Fact]
    public void CloudSendRestoreSucceedsWhenLiveSavesMissingOrModdedEmpty()
    {
        Directory.Delete(Path.Combine(_sandbox, $"steam/{Account}"), recursive: true);
        string backup = _imports.BackUpCloud(Account, [Save("profile1/saves/progress.save", "cloud original")], new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc));
        string backupId = Path.GetFileName(backup);

        _backups.Restore(Account, backupId, new DateTime(2026, 11, 4, 13, 0, 0, DateTimeKind.Utc));
        Assert.Equal("cloud original", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}/modded")));

        Directory.CreateDirectory(Path.Combine(_sandbox, $"steam/{Account}/modded"));
        File.WriteAllText(Path.Combine(_sandbox, $"steam/{Account}/profile1/saves/progress.save"), "changed");
        _backups.Restore(Account, backupId, new DateTime(2026, 11, 4, 14, 0, 0, DateTimeKind.Utc));
        Assert.Equal("cloud original", Read($"steam/{Account}/modded/profile1/saves/progress.save"));
    }

    [Fact]
    public void CreatesListsAndRestoresManualBackup()
    {
        var created = _backups.CreateManualBackup(Account, new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc));
        Assert.NotNull(created);
        Assert.Equal("20261129T150000Z-manual", created.Id);
        Assert.Equal(SaveBackupKind.Manual, created.Kind);
        Assert.Equal("Manual backup", SaveBackupStore.DescribeKind(created.Kind));
        Assert.Equal(1, created.Files);
        Assert.True(created.HasModded);

        Put($"steam/{Account}/profile1/saves/progress.save", "changed later");
        var restored = _backups.Restore(Account, created.Id, new DateTime(2026, 11, 29, 16, 0, 0, DateTimeKind.Utc));
        Assert.Equal("live progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("20261129T160000Z-before-restore", restored.SafetyBackupId);
    }

    [Theory]
    [InlineData(true, 2, 24)]
    [InlineData(false, 1, 11)]
    public void CombinedSummaryCountsModdedProfilesWithoutSidecarsOrDeviceFiles(bool includeStandard, int files, long bytes)
    {
        if (!includeStandard)
            File.Delete(Path.Combine(_sandbox, $"steam/{Account}/profile1/saves/progress.save"));
        Put($"steam/{Account}/modded/mod_cfg.json", "local mod config");
        Put($"steam/{Account}/modded/profile1/saves/progress.save.backup", "previous");
        var created = _backups.CreateManualBackup(Account, new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc));
        Assert.NotNull(created);
        Assert.Equal(files, created.CombinedSaveFiles);
        Assert.Equal(bytes, created.CombinedSaveBytes);
        Assert.Equal(includeStandard ? 1 : 0, created.Files);
        Assert.Equal(created, Assert.Single(_backups.List(Account)));
        Assert.Equal("local mod config", Read($"save-backups/{created.Id}/steam/{Account}/modded/mod_cfg.json"));
    }

    [Fact]
    public void ManualBackupReturnsNullWhenOnlyDeviceSettingsExist()
    {
        Directory.Delete(Path.Combine(_sandbox, $"steam/{Account}"), recursive: true);
        Put($"steam/{Account}/settings.save", "only settings");

        Assert.Null(_backups.CreateManualBackup(Account, new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc)));
        Assert.Empty(_backups.List(Account));
    }

    [Fact]
    public void ModdedSyncBackupIsIsolatedPerAccountAndUnscopedModdedFoldersAreHidden()
    {
        string backup = _imports.CopySyncedToModded(Account, new DateTime(2026, 11, 3, 1, 0, 0, DateTimeKind.Utc))!;
        string backupId = Path.GetFileName(backup);
        Put("save-backups/20261103T020000Z-modded/profile1/saves/progress.save", "unscoped legacy modded");

        var own = _backups.List(Account);
        Assert.Single(own);
        Assert.Equal(backupId, own[0].Id);
        Assert.Equal(SaveBackupKind.BeforeModdedSync, own[0].Kind);
        Assert.True(own[0].HasModded);
        Assert.Equal(1, own[0].CombinedSaveFiles);
        Assert.Equal(11, own[0].CombinedSaveBytes);

        Assert.Empty(_backups.List(OtherAccount));
        Assert.Throws<FileNotFoundException>(() => _backups.Restore(OtherAccount, backupId, new DateTime(2026, 11, 3, 3, 0, 0, DateTimeKind.Utc)));
        Assert.Throws<FileNotFoundException>(() => _backups.Restore(Account, "20261103T020000Z-modded", new DateTime(2026, 11, 3, 3, 0, 0, DateTimeKind.Utc)));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{OtherAccount}")));
    }

    [Fact]
    public void ManifestLessOtherAndCloudGetBackupsAreHiddenAndNestedOtherRestoresCorrectRoot()
    {
        Put("save-backups/20261105T100000Z-custom/profile1/saves/progress.save", "unscoped other");
        Put("save-backups/20261105T110000Z/profile1/saves/progress.save", "manifestless cloud get");
        Put($"save-backups/20261105T120000Z-custom/steam/{OtherAccount}/profile1/saves/progress.save", "other account nested");
        Put($"save-backups/20261105T130000Z-custom/steam/{Account}/profile1/saves/progress.save", "own nested other");

        _imports.Stage(Account, [Save("profile1/saves/progress.save", "cloud downloaded")], "test", new DateTime(2026, 11, 5, 14, 0, 0, DateTimeKind.Utc));
        string cloudGetBackup = _imports.Apply(_imports.FindPending(Account)!, new DateTime(2026, 11, 5, 14, 0, 1, DateTimeKind.Utc));
        string cloudGetId = Path.GetFileName(cloudGetBackup);

        var ownIds = _backups.List(Account).Select(entry => entry.Id).ToArray();
        Assert.Equal([cloudGetId, "20261105T130000Z-custom"], ownIds);
        var otherIds = _backups.List(OtherAccount).Select(entry => entry.Id).ToArray();
        Assert.Equal(["20261105T120000Z-custom"], otherIds);

        Assert.Throws<FileNotFoundException>(() => _backups.Restore(Account, "20261105T100000Z-custom", DateTime.UtcNow));
        Assert.Throws<FileNotFoundException>(() => _backups.Restore(Account, "20261105T110000Z", DateTime.UtcNow));
        Assert.Throws<FileNotFoundException>(() => _backups.Restore(Account, "20261105T120000Z-custom", DateTime.UtcNow));
        Assert.Throws<FileNotFoundException>(() => _backups.Restore(OtherAccount, cloudGetId, DateTime.UtcNow));

        _backups.Restore(Account, "20261105T130000Z-custom", new DateTime(2026, 11, 5, 15, 0, 0, DateTimeKind.Utc));
        Assert.Equal("own nested other", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}/steam")));
    }

    [Fact]
    public void RestoreStagedDirectoryRecoversRestorePreviousWhenLiveTargetIsAbsent()
    {
        string target = Path.Combine(_sandbox, "steam", Account);
        Directory.Move(target, target + ".restore-previous");

        Assert.Throws<IOException>(() => SaveBackupStore.RestoreStagedDirectory(target, _ => throw new IOException("staging failed")));

        Assert.True(Directory.Exists(target));
        Assert.False(Directory.Exists(target + ".restore-previous"));
        Assert.Equal("live progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
    }

    [Fact]
    public void RestoreRecoversInterruptedRestoreBeforeCreatingSafetyBackupAndPreservingSettings()
    {
        CreateSwitchBackup("20261101T100000Z-before-beta", Account, "older progress");
        string target = Path.Combine(_sandbox, "steam", Account);
        Directory.Move(target, target + ".restore-previous");

        var result = _backups.Restore(Account, "20261101T100000Z-before-beta", new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc));

        Assert.Equal("20261110T080000Z-before-restore", result.SafetyBackupId);
        Assert.Equal("older progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("live progress", Read($"save-backups/20261110T080000Z-before-restore/steam/{Account}/profile1/saves/progress.save"));
        Assert.False(Directory.Exists(target + ".restore-previous"));
    }

    [Fact]
    public void BackupAndRestoreDirectoryWalksSkipSymlinks()
    {
        string outside = Directory.CreateTempSubdirectory("sts2-symlink-outside-").FullName;
        try
        {
            string secretFile = Path.Combine(outside, "secret.save");
            File.WriteAllText(secretFile, "outside secret");
            Directory.CreateDirectory(Path.Combine(outside, "dir"));
            File.WriteAllText(Path.Combine(outside, "dir", "nested.save"), "outside nested");

            string accountDir = Path.Combine(_sandbox, "steam", Account);
            File.CreateSymbolicLink(Path.Combine(accountDir, "profile1", "saves", "linked.save"), secretFile);
            Directory.CreateSymbolicLink(Path.Combine(accountDir, "profile2"), Path.Combine(outside, "dir"));
            Directory.CreateSymbolicLink(Path.Combine(accountDir, "loop"), accountDir);

            var manual = _backups.CreateManualBackup(Account, new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc));
            Assert.NotNull(manual);
            Assert.Equal(1, manual.Files);
            Assert.False(File.Exists(Path.Combine(_sandbox, $"save-backups/{manual.Id}/steam/{Account}/profile1/saves/linked.save")));
            Assert.False(Directory.Exists(Path.Combine(_sandbox, $"save-backups/{manual.Id}/steam/{Account}/profile2")));

            string backupAccountDir = Path.Combine(_sandbox, "save-backups", manual.Id, "steam", Account);
            File.CreateSymbolicLink(Path.Combine(backupAccountDir, "profile1", "saves", "from-backup-link.save"), secretFile);
            Directory.CreateSymbolicLink(Path.Combine(backupAccountDir, "profile3"), Path.Combine(outside, "dir"));
            Directory.CreateSymbolicLink(Path.Combine(_sandbox, "save-backups", "20261130T000000Z-manual"), Path.Combine(_sandbox, "save-backups", manual.Id));

            var listed = _backups.List(Account);
            Assert.Single(listed);
            Assert.Equal(manual.Id, listed[0].Id);
            Assert.Equal(1, listed[0].Files);
            Assert.Equal(2, listed[0].CombinedSaveFiles);

            var restored = _backups.Restore(Account, manual.Id, new DateTime(2026, 11, 29, 16, 0, 0, DateTimeKind.Utc));
            Assert.Equal(1, restored.FilesRestored);
            Assert.False(File.Exists(Path.Combine(accountDir, "profile1", "saves", "from-backup-link.save")));
            Assert.False(Directory.Exists(Path.Combine(accountDir, "profile3")));
            Assert.Equal("outside secret", File.ReadAllText(secretFile));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void RestoresNestedBeforeCloudGetBackupWithoutDoubleNestingAccountFolder()
    {
        Put($"save-backups/20261124T133000Z/steam/{Account}/profile1/saves/progress.save", "nested pre-cloud progress");

        var entries = _backups.List(Account);
        var entry = Assert.Single(entries, item => item.Id == "20261124T133000Z");
        Assert.Equal(SaveBackupKind.BeforeCloudGet, entry.Kind);

        var result = _backups.Restore(Account, entry.Id, new DateTime(2026, 11, 30, 6, 0, 0, DateTimeKind.Utc));
        Assert.Equal(1, result.FilesRestored);
        Assert.Equal("nested pre-cloud progress", Read($"steam/{Account}/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}/steam")));
    }

    [Fact]
    public void DeleteAllForAccountRemovesEverySnapshotKindWithoutTouchingOtherAccounts()
    {
        var manualA = _backups.CreateManualBackup(Account, new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc));
        Assert.NotNull(manualA);
        Put($"save-backups/20261129T151000Z-steam-cloud/manifest.json", $"{{\"account\":\"{Account}\"}}");
        Put($"save-backups/20261129T151000Z-steam-cloud/files/profile1/saves/progress.save", "cloud copy A");
        Put($"save-backups/20261129T152000Z-manual/steam/{OtherAccount}/profile1/saves/progress.save", "manual B");
        Put($"save-backups/20261129T152000Z-manual/steam/{Account}/profile1/saves/progress.save", "shared dir A");
        Put($"save-backups/20261129T153000Z-steam-cloud/manifest.json", $"{{\"account\":\"{OtherAccount}\"}}");
        Put($"save-backups/20261129T153000Z-steam-cloud/files/profile1/saves/progress.save", "cloud copy B");

        Assert.Equal(3, _backups.List(Account).Count);
        Assert.Equal(2, _backups.List(OtherAccount).Count);

        long freed = _backups.DeleteAllForAccount(Account);
        Assert.True(freed > 0);
        Assert.Empty(_backups.List(Account));
        Assert.Equal(2, _backups.List(OtherAccount).Count);
        Assert.Equal("manual B", Read($"save-backups/20261129T152000Z-manual/steam/{OtherAccount}/profile1/saves/progress.save"));
        Assert.Equal("cloud copy B", Read($"save-backups/20261129T153000Z-steam-cloud/files/profile1/saves/progress.save"));
    }

    [Fact]
    public void MixedOwnershipBackupAndDeviceSettingsStayProtectedDuringAccountPurge()
    {
        Put($"steam/{Account}/settings.save", "device-settings");
        Put($"steam/{Account}/settings.save.backup", "device-settings-backup");
        Put($"steam/{Account}/profile1/saves/progress.save", "live-standard-A");
        Put($"steam/{Account}/modded/profile1/saves/progress.save", "live-modded-A");
        Put($"steam/{Account}.restore-previous/profile1/saves/progress.save", "interrupted-prev-A");
        Put($"steam/{Account}.restore-staging/profile1/saves/progress.save", "interrupted-stage-A");
        Put($"save-backups/20261130T080000Z/steam/{Account}/profile1/saves/progress.save", "legacy-import-A");
        Put($"save-backups/20261130T080000Z/import-manifest.json", $"{{\"account\":\"{Account}\"}}");

        // Conflicting synthetic layout: steam/<OtherAccount> exists while top-level manifest names <Account>.
        const string MixedId = "20260911T123000Z-manual";
        Put($"save-backups/{MixedId}/steam/{OtherAccount}/profile1/saves/progress.save", "other-account-backup");
        Put($"save-backups/{MixedId}/manifest.json", $"{{\"account\":\"{Account}\"}}");

        // Malformed manifest with numeric account field must not throw or interrupt live cleanup.
        Put("save-backups/20261105T171718Z-steam-cloud/manifest.json", "{\"account\":127}");

        var imports = new SaveImportStore(_sandbox);
        imports.Stage(Account, [Save("profile1/saves/progress.save", "pending-cloud-A")], "test", new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc));
        Assert.NotNull(imports.FindPending(Account));
        Assert.Contains(_backups.List(OtherAccount), item => item.Id == MixedId);

        long measured = _backups.MeasureAccountCleanupBytes(Account);
        long purged = _backups.PurgeAccountSavesAndStaging(Account, out int skippedConflicts);

        Assert.Equal(measured, purged);
        Assert.Equal(1, skippedConflicts);
        Assert.Equal("device-settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("device-settings-backup", Read($"steam/{Account}/settings.save.backup"));
        Assert.False(File.Exists(Path.Combine(_sandbox, $"steam/{Account}/profile1/saves/progress.save")));
        Assert.False(File.Exists(Path.Combine(_sandbox, $"steam/{Account}/modded/profile1/saves/progress.save")));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-previous")));
        Assert.False(Directory.Exists(Path.Combine(_sandbox, $"steam/{Account}.restore-staging")));
        Assert.False(File.Exists(Path.Combine(_sandbox, "save-backups/20261130T080000Z/import-manifest.json")));
        Assert.Null(imports.FindPending(Account));
        Assert.Equal("other-account-backup", Read($"save-backups/{MixedId}/steam/{OtherAccount}/profile1/saves/progress.save"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AccountPurgeKeepsOnlyCommittedSettingsAcrossAnInterruptedRestore(bool hasStaging)
    {
        string live = Path.Combine(_sandbox, "steam", Account);
        Put($"steam/{Account}/settings.save.backup", "backup settings");
        Put($"steam/{OtherAccount}/profile1/saves/progress.save", "other progress");
        Directory.Move(live, live + ".restore-previous");
        if (hasStaging)
        {
            Put($"steam/{Account}.restore-staging/settings.save", "uncommitted");
            Put($"steam/{Account}.restore-staging/profile2/saves/progress.save", "new");
        }
        long expected = "live progress".Length + "live modded".Length + (hasStaging ? "uncommitted".Length + "new".Length : 0);
        Assert.Equal(expected, _backups.MeasureAccountCleanupBytes(Account));
        Assert.False(Directory.Exists(live));
        Assert.Equal("live progress", Read($"steam/{Account}.restore-previous/profile1/saves/progress.save"));
        Assert.Equal("current settings", Read($"steam/{Account}.restore-previous/settings.save"));
        if (hasStaging) Assert.Equal("uncommitted", Read($"steam/{Account}.restore-staging/settings.save"));

        Assert.Equal(expected, _backups.PurgeAccountSavesAndStaging(Account, out int conflicts));
        Assert.Equal(0, conflicts);
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.Equal("backup settings", Read($"steam/{Account}/settings.save.backup"));
        Assert.Equal(2, Directory.GetFileSystemEntries(live).Length);
        Assert.False(Directory.Exists(live + ".restore-previous"));
        Assert.False(Directory.Exists(live + ".restore-staging"));
        Assert.Equal("other progress", Read($"steam/{OtherAccount}/profile1/saves/progress.save"));
        Assert.Equal(0, _backups.PurgeAccountSavesAndStaging(Account, out _));
    }

    [Fact]
    public void AccountPurgePrefersLiveSettingsOverEitherRestoreDirectory()
    {
        Put($"steam/{Account}.restore-previous/settings.save", "previous");
        Put($"steam/{Account}.restore-previous/settings.save.backup", "stale");
        Put($"steam/{Account}.restore-staging/settings.save", "staged");
        long measured = _backups.MeasureAccountCleanupBytes(Account);
        Assert.Equal(measured, _backups.PurgeAccountSavesAndStaging(Account, out _));
        Assert.Equal("current settings", Read($"steam/{Account}/settings.save"));
        Assert.False(File.Exists(Path.Combine(_sandbox, "steam", Account, "settings.save.backup")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AccountPurgeDoesNotCreateALiveDirectoryWithoutSettings(bool previous, bool staging)
    {
        string live = Path.Combine(_sandbox, "steam", Account);
        Directory.Delete(live, recursive: true);
        if (previous) Put($"steam/{Account}.restore-previous/profile1/saves/progress.save", "old");
        if (staging) Put($"steam/{Account}.restore-staging/profile1/saves/progress.save", "new");
        long measured = _backups.MeasureAccountCleanupBytes(Account);
        Assert.False(Directory.Exists(live));
        Assert.Equal((previous ? 3L : 0L) + (staging ? 3L : 0L), measured);
        Assert.Equal(measured, _backups.PurgeAccountSavesAndStaging(Account, out _));
        Assert.False(Directory.Exists(live));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AccountPurgeRejectsStagingOnlySettingsBeforeDeletingAnyBackup(bool previous)
    {
        string live = Path.Combine(_sandbox, "steam", Account);
        var backup = _backups.CreateManualBackup(Account, DateTime.UtcNow);
        Assert.NotNull(backup);
        Directory.Delete(live, recursive: true);
        if (previous) Put($"steam/{Account}.restore-previous/profile1/saves/progress.save", "old");
        Put($"steam/{Account}.restore-staging/settings.save", "uncommitted");
        Assert.Throws<IOException>(() => _backups.MeasureAccountCleanupBytes(Account));
        Assert.Throws<IOException>(() => _backups.PurgeAccountSavesAndStaging(Account, out _));
        Assert.Equal(backup, Assert.Single(_backups.List(Account)));
        Assert.Equal("uncommitted", Read($"steam/{Account}.restore-staging/settings.save"));
        Assert.False(Directory.Exists(live));
    }

    [Fact]
    public void AccountPurgeNeverFollowsAnotherAccountsDirectoryThroughRollback()
    {
        string live = Path.Combine(_sandbox, "steam", Account);
        string other = Path.Combine(_sandbox, "steam", OtherAccount);
        Directory.Delete(live, recursive: true);
        Put($"steam/{OtherAccount}/settings.save", "other settings");
        Put($"steam/{OtherAccount}/profile1/saves/progress.save", "other progress");
        Directory.CreateSymbolicLink(live + ".restore-previous", other);
        Assert.Throws<IOException>(() => _backups.MeasureAccountCleanupBytes(Account));
        Assert.Throws<IOException>(() => _backups.PurgeAccountSavesAndStaging(Account, out _));
        Assert.Equal("other settings", Read($"steam/{OtherAccount}/settings.save"));
        Assert.Equal("other progress", Read($"steam/{OtherAccount}/profile1/saves/progress.save"));
        Assert.False(Directory.Exists(live));
    }

    private void CreateSwitchBackup(string id, string account, string progress)
    {
        Put($"save-backups/{id}/steam/{account}/profile1/saves/progress.save", progress);
    }

    private void Put(string relative, string text)
    {
        string path = Path.Combine(_sandbox, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_sandbox, relative));

    private static StagedSave Save(string name, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return new(name, bytes, Convert.ToHexStringLower(SHA1.HashData(bytes)), 1_790_000_000);
    }
}
