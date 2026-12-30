using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteaMux.Core.Steam;

public sealed record PersistedSteamSession(
    string AccountName,
    string SteamId64,
    string RefreshToken,
    string? GuardData,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset EstimatedExpiryUtc);

public sealed record PersistedNexusSession(
    string UserName,
    string ApiKey,
    bool IsPremium,
    DateTimeOffset BoundAtUtc);

/// <summary>
/// Device-local AES-256-GCM persistent credential vault designed to wrap hardware-backed
/// 32-byte master keys from iOS Keychain (kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly)
/// and Android Keystore (AES/GCM/NoPadding). Never writes plaintext tokens to disk or logs.
/// </summary>
public sealed class CredentialVault
{
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const byte EnvelopeFormatVersion = 1;

    private readonly byte[] _masterKey;
    private readonly string _storageDirectory;

    public CredentialVault(byte[] hardwareMasterKey32Bytes, string storageDirectory)
    {
        if (hardwareMasterKey32Bytes is null || hardwareMasterKey32Bytes.Length != 32)
        {
            throw new ArgumentException("Hardware master key must be exactly 32 bytes (256-bit).", nameof(hardwareMasterKey32Bytes));
        }

        _masterKey = (byte[])hardwareMasterKey32Bytes.Clone();
        _storageDirectory = storageDirectory;
        Directory.CreateDirectory(_storageDirectory);
    }

    public void SaveSteamSession(PersistedSteamSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session.AccountName);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.SteamId64);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.RefreshToken);
        WriteEncryptedJson("steam_session.vault", "steamux.auth.steam.v1", session);
    }

    public PersistedSteamSession? LoadSteamSession() =>
        ReadEncryptedJson<PersistedSteamSession>("steam_session.vault", "steamux.auth.steam.v1");

    public void ClearSteamSession() => DeleteVaultFile("steam_session.vault");

    public void SaveNexusSession(PersistedNexusSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session.ApiKey);
        WriteEncryptedJson("nexus_session.vault", "steamux.auth.nexus.v1", session);
    }

    public PersistedNexusSession? LoadNexusSession() =>
        ReadEncryptedJson<PersistedNexusSession>("nexus_session.vault", "steamux.auth.nexus.v1");

    public void ClearNexusSession() => DeleteVaultFile("nexus_session.vault");

    private void WriteEncryptedJson<T>(string fileName, string aadContext, T payload)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSizeBytes];
        var aad = Encoding.UTF8.GetBytes(aadContext);

        using (var aes = new AesGcm(_masterKey, TagSizeBytes))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        }

        var envelope = new byte[1 + NonceSizeBytes + TagSizeBytes + ciphertext.Length];
        envelope[0] = EnvelopeFormatVersion;
        Buffer.BlockCopy(nonce, 0, envelope, 1, NonceSizeBytes);
        Buffer.BlockCopy(tag, 0, envelope, 1 + NonceSizeBytes, TagSizeBytes);
        Buffer.BlockCopy(ciphertext, 0, envelope, 1 + NonceSizeBytes + TagSizeBytes, ciphertext.Length);

        var targetPath = Path.Combine(_storageDirectory, fileName);
        var tempPath = targetPath + ".tmp";
        File.WriteAllBytes(tempPath, envelope);
        File.Move(tempPath, targetPath, overwrite: true);
    }

    private T? ReadEncryptedJson<T>(string fileName, string aadContext)
    {
        var targetPath = Path.Combine(_storageDirectory, fileName);
        if (!File.Exists(targetPath))
        {
            return default;
        }

        var envelope = File.ReadAllBytes(targetPath);
        if (envelope.Length < 1 + NonceSizeBytes + TagSizeBytes || envelope[0] != EnvelopeFormatVersion)
        {
            throw new CryptographicException("Invalid or corrupted credential vault envelope.");
        }

        var nonce = envelope.AsSpan(1, NonceSizeBytes);
        var tag = envelope.AsSpan(1 + NonceSizeBytes, TagSizeBytes);
        var ciphertext = envelope.AsSpan(1 + NonceSizeBytes + TagSizeBytes);
        var plaintext = new byte[ciphertext.Length];
        var aad = Encoding.UTF8.GetBytes(aadContext);

        using (var aes = new AesGcm(_masterKey, TagSizeBytes))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        }

        return JsonSerializer.Deserialize<T>(plaintext);
    }

    private void DeleteVaultFile(string fileName)
    {
        var targetPath = Path.Combine(_storageDirectory, fileName);
        if (File.Exists(targetPath))
        {
            File.Delete(targetPath);
        }
    }
}
