using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SteaMux.Core.Steam;

public enum CloudSyncDirection
{
    AlreadyInSync,
    UploadLocalToCloud,
    DownloadCloudToLocal,
    ConflictRequiresDecision,
}

public sealed record SaveFileDescriptor(
    string RelativePath,
    string Sha256Hex,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);

public sealed record CloudSyncDecision(
    string RelativePath,
    CloudSyncDirection Direction,
    string ReasonZh);

public sealed record PlaytimeSessionRecord(
    uint AppId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    int DurationSeconds,
    bool SyncedToSteamCm);

/// <summary>
/// Bidirectional Steam Cloud save planner + rolling 10-snapshot local backup vault +
/// Vanilla &lt;-&gt; Modded save slot transfer + Steam ClientGamesPlayed playtime ledger.
/// </summary>
public sealed class CloudSaveSyncEngine
{
    public const int MaxRollingSnapshotsPerGame = 10;

    private readonly string _snapshotVaultRoot;

    public CloudSaveSyncEngine(string snapshotVaultRoot)
    {
        _snapshotVaultRoot = snapshotVaultRoot;
        Directory.CreateDirectory(_snapshotVaultRoot);
    }

    public static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static IReadOnlyList<CloudSyncDecision> PlanBidirectionalSync(
        IReadOnlyDictionary<string, SaveFileDescriptor> localFiles,
        IReadOnlyDictionary<string, SaveFileDescriptor> cloudFiles,
        IReadOnlyDictionary<string, string>? lastSyncedHashes = null)
    {
        var allKeys = localFiles.Keys.Union(cloudFiles.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal);
        var decisions = new List<CloudSyncDecision>();

        foreach (var path in allKeys)
        {
            var hasLocal = localFiles.TryGetValue(path, out var local);
            var hasCloud = cloudFiles.TryGetValue(path, out var cloud);

            if (hasLocal && !hasCloud)
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.UploadLocalToCloud, "云端尚无此存档，上传手机最新进度"));
                continue;
            }

            if (!hasLocal && hasCloud)
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.DownloadCloudToLocal, "本机尚无此存档，拉取 Steam 云端进度"));
                continue;
            }

            if (string.Equals(local!.Sha256Hex, cloud!.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.AlreadyInSync, "云端与手机存档哈希完全一致"));
                continue;
            }

            string? baselineHash = null;
            lastSyncedHashes?.TryGetValue(path, out baselineHash);

            if (!string.IsNullOrEmpty(baselineHash))
            {
                if (string.Equals(baselineHash, cloud.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.UploadLocalToCloud, "仅手机侧有新增游玩记录，安全上传至 Steam 云"));
                    continue;
                }

                if (string.Equals(baselineHash, local.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.DownloadCloudToLocal, "仅电脑侧有新增游玩记录，安全拉取至手机"));
                    continue;
                }

                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.ConflictRequiresDecision, "手机与电脑均在离线期间修改过存档，已自动备份并等待选择"));
                continue;
            }

            var deltaSeconds = (local.LastModifiedUtc - cloud.LastModifiedUtc).TotalSeconds;
            if (Math.Abs(deltaSeconds) <= 2.0)
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.ConflictRequiresDecision, "双端时间戳接近且内容不同，需确认保留版本"));
            }
            else if (deltaSeconds > 2.0)
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.UploadLocalToCloud, "手机存档更新时间晚于云端，优先上传"));
            }
            else
            {
                decisions.Add(new CloudSyncDecision(path, CloudSyncDirection.DownloadCloudToLocal, "电脑云端存档更新时间晚于手机，优先下载"));
            }
        }

        return decisions;
    }

    public string CreateRollingSnapshot(uint appId, string saveDirectory, string reasonTag)
    {
        var gameVault = Path.Combine(_snapshotVaultRoot, appId.ToString());
        Directory.CreateDirectory(gameVault);

        var safeTag = string.Concat(reasonTag.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (string.IsNullOrEmpty(safeTag))
        {
            safeTag = "auto";
        }

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff");
        var archivePath = Path.Combine(gameVault, $"snapshot-{stamp}-{safeTag}.zip");

        if (Directory.Exists(saveDirectory))
        {
            ZipFile.CreateFromDirectory(saveDirectory, archivePath, CompressionLevel.Fastest, includeBaseDirectory: false);
        }
        else
        {
            using var zf = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        }

        PruneSnapshots(gameVault);
        return archivePath;
    }

    public IReadOnlyList<string> ListSnapshotsNewestFirst(uint appId)
    {
        var gameVault = Path.Combine(_snapshotVaultRoot, appId.ToString());
        if (!Directory.Exists(gameVault))
        {
            return [];
        }

        return Directory.GetFiles(gameVault, "snapshot-*.zip")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .ToList();
    }

    public string TransferSaveDirectoryWithBackup(
        uint appId,
        string sourceSaveDir,
        string targetSaveDir,
        string directionLabel)
    {
        if (!Directory.Exists(sourceSaveDir))
        {
            throw new DirectoryNotFoundException($"Source save directory does not exist: {sourceSaveDir}");
        }

        var backupZip = CreateRollingSnapshot(appId, Directory.Exists(targetSaveDir) ? targetSaveDir : sourceSaveDir, directionLabel);
        Directory.CreateDirectory(targetSaveDir);

        foreach (var srcFile in Directory.GetFiles(sourceSaveDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceSaveDir, srcFile);
            var dstFile = Path.Combine(targetSaveDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
            File.Copy(srcFile, dstFile, overwrite: true);
        }

        return backupZip;
    }

    public static void RecordPlaytimeSession(string ledgerPath, PlaytimeSessionRecord session)
    {
        List<PlaytimeSessionRecord> history = [];
        if (File.Exists(ledgerPath))
        {
            history = JsonSerializer.Deserialize<List<PlaytimeSessionRecord>>(File.ReadAllText(ledgerPath)) ?? [];
        }

        history.Add(session);
        Directory.CreateDirectory(Path.GetDirectoryName(ledgerPath)!);
        File.WriteAllText(ledgerPath, JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void PruneSnapshots(string gameVault)
    {
        var existing = Directory.GetFiles(gameVault, "snapshot-*.zip")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .ToList();

        for (var i = MaxRollingSnapshotsPerGame; i < existing.Count; i++)
        {
            File.Delete(existing[i]);
        }
    }
}
