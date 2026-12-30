using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteaMux.Core.Updater;

public sealed record SteaMuxAssetDescriptor(
    string Name,
    long SizeBytes,
    string Sha256Hex);

public sealed record VerifiedSteaMuxManifest(
    string Version,
    int BuildNumber,
    string ReleaseTag,
    string ApkCertSha256,
    string SignatureEd25519Hex,
    SteaMuxAssetDescriptor AndroidApk,
    SteaMuxAssetDescriptor IosIpa,
    string CanonicalPayload);

public sealed record SteaMuxManifestVerificationResult(
    bool IsValid,
    string DiagnosticMessage,
    VerifiedSteaMuxManifest? Manifest);

/// <summary>
/// Canonical <c>SteaMuxManifestV1</c> payload builder + zero-dependency RFC 8032 Ed25519 signature
/// and SHA-256 fail-closed verifier for SteaMux dual-origin (CNB + GitHub) release manifests.
/// </summary>
public static class SteaMuxManifestVerifier
{
    public const string PinnedEd25519PublicKeyHex = "b994000b25e8ccb38370c62287b5b4870acd7d66d99f8d01bb77abca4145febe";
    public const string ExpectedAndroidCertSha256 = "8ecc96a98c19bca47e19607bab70631461a3cb4de0380a46930cd83a076a0bd5";

    private static readonly BigInteger FieldPrimeP = (BigInteger.One << 255) - 19;
    private static readonly BigInteger GroupOrderL = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    private static readonly BigInteger CurveD = ModP(-121665 * ModInverseP(121666));
    private static readonly BigInteger Curve2D = ModP(CurveD * 2);
    private static readonly BigInteger SqrtMinusOne = BigInteger.ModPow(2, (FieldPrimeP - 1) >> 2, FieldPrimeP);
    private static readonly ExtPoint BasePoint = CreateBasePoint();

    private readonly record struct ExtPoint(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T)
    {
        public static ExtPoint Neutral => new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);
    }

    public static string BuildCanonicalManifestString(
        string version,
        int buildNumber,
        string releaseTag,
        string apkName,
        long apkSizeBytes,
        string apkSha256Hex,
        string ipaName,
        long ipaSizeBytes,
        string ipaSha256Hex)
    {
        return $"SteaMuxManifestV1|{version.Trim()}|{buildNumber}|{releaseTag.Trim()}|{apkName.Trim()}|{apkSizeBytes}|{apkSha256Hex.Trim().ToLowerInvariant()}|{ipaName.Trim()}|{ipaSizeBytes}|{ipaSha256Hex.Trim().ToLowerInvariant()}";
    }

    public static byte[] BuildCanonicalManifestBytes(
        string version,
        int buildNumber,
        string releaseTag,
        string apkName,
        long apkSizeBytes,
        string apkSha256Hex,
        string ipaName,
        long ipaSizeBytes,
        string ipaSha256Hex)
    {
        return Encoding.UTF8.GetBytes(BuildCanonicalManifestString(
            version, buildNumber, releaseTag, apkName, apkSizeBytes, apkSha256Hex, ipaName, ipaSizeBytes, ipaSha256Hex));
    }

    public static SteaMuxManifestVerificationResult VerifyManifestJson(
        string manifestJson,
        string pinnedPublicKeyHex = PinnedEd25519PublicKeyHex,
        string? expectedApkCertSha256 = ExpectedAndroidCertSha256)
    {
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return new SteaMuxManifestVerificationResult(false, "发布清单内容为空", null);
        }

        if (!TryDecodeHex(pinnedPublicKeyHex, 32, out var pubKeyBytes))
        {
            return new SteaMuxManifestVerificationResult(false, "固定 Ed25519 公钥格式非法", null);
        }

        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            var root = doc.RootElement;

            var ver = root.GetProperty("version").GetString() ?? string.Empty;
            var buildNum = root.GetProperty("build_number").GetInt32();
            var tag = root.GetProperty("release_tag").GetString() ?? string.Empty;
            var certSha = root.TryGetProperty("apk_cert_sha256", out var certProp)
                ? (certProp.GetString() ?? string.Empty).Trim().ToLowerInvariant()
                : string.Empty;
            var sigHex = (root.GetProperty("manifest_sig_ed25519").GetString() ?? string.Empty).Trim().ToLowerInvariant();

            var assets = root.GetProperty("assets");
            var apkNode = assets.GetProperty("android_apk");
            var ipaNode = assets.GetProperty("ios_ipa");

            var apk = new SteaMuxAssetDescriptor(
                Name: apkNode.GetProperty("name").GetString() ?? string.Empty,
                SizeBytes: apkNode.GetProperty("size_bytes").GetInt64(),
                Sha256Hex: (apkNode.GetProperty("sha256").GetString() ?? string.Empty).Trim().ToLowerInvariant());

            var ipa = new SteaMuxAssetDescriptor(
                Name: ipaNode.GetProperty("name").GetString() ?? string.Empty,
                SizeBytes: ipaNode.GetProperty("size_bytes").GetInt64(),
                Sha256Hex: (ipaNode.GetProperty("sha256").GetString() ?? string.Empty).Trim().ToLowerInvariant());

            if (string.IsNullOrWhiteSpace(ver) || buildNum <= 0 || string.IsNullOrWhiteSpace(tag) ||
                string.IsNullOrWhiteSpace(apk.Name) || apk.SizeBytes <= 0 || !IsValidSha256Hex(apk.Sha256Hex) ||
                string.IsNullOrWhiteSpace(ipa.Name) || ipa.SizeBytes <= 0 || !IsValidSha256Hex(ipa.Sha256Hex))
            {
                return new SteaMuxManifestVerificationResult(false, "发布清单缺少必要版本或哈希字段", null);
            }

            if (!string.IsNullOrWhiteSpace(expectedApkCertSha256) &&
                !string.Equals(certSha, expectedApkCertSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                return new SteaMuxManifestVerificationResult(false, "Android 签名证书指纹与固定根证书不一致", null);
            }

            if (!TryDecodeHex(sigHex, 64, out var sigBytes))
            {
                return new SteaMuxManifestVerificationResult(false, "manifest_sig_ed25519 不是合法的 64 字节签名", null);
            }

            var canonical = BuildCanonicalManifestString(
                ver, buildNum, tag, apk.Name, apk.SizeBytes, apk.Sha256Hex, ipa.Name, ipa.SizeBytes, ipa.Sha256Hex);
            var msgBytes = Encoding.UTF8.GetBytes(canonical);

            if (!VerifyEd25519Signature(msgBytes, sigBytes, pubKeyBytes))
            {
                return new SteaMuxManifestVerificationResult(false, "Ed25519 签名校验未通过，拒绝信任被篡改的清单", null);
            }

            var verified = new VerifiedSteaMuxManifest(
                Version: ver,
                BuildNumber: buildNum,
                ReleaseTag: tag,
                ApkCertSha256: certSha,
                SignatureEd25519Hex: sigHex,
                AndroidApk: apk,
                IosIpa: ipa,
                CanonicalPayload: canonical);

            return new SteaMuxManifestVerificationResult(true, $"SteaMux v{ver} Ed25519 清单验签通过", verified);
        }
        catch (Exception ex)
        {
            return new SteaMuxManifestVerificationResult(false, $"解析发布清单失败: {ex.Message}", null);
        }
    }

    public static bool VerifyFileSizeAndSha256(string filePath, long expectedSizeBytes, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || expectedSizeBytes <= 0 || !IsValidSha256Hex(expectedSha256Hex))
        {
            return false;
        }

        var fi = new FileInfo(filePath);
        if (fi.Length != expectedSizeBytes)
        {
            return false;
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actualHex = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actualHex),
            Encoding.ASCII.GetBytes(expectedSha256Hex.Trim().ToLowerInvariant()));
    }

    /// <summary>
    /// Strict RFC 8032 Ed25519 signature verifier (rejects non-canonical S &gt;= L and invalid curve points).
    /// </summary>
    public static bool VerifyEd25519Signature(ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature64, ReadOnlySpan<byte> publicKey32)
    {
        if (signature64.Length != 64 || publicKey32.Length != 32)
        {
            return false;
        }

        var rEncoded = signature64[..32];
        var sEncoded = signature64[32..64];
        var scalarS = new BigInteger(sEncoded, isUnsigned: true, isBigEndian: false);
        if (scalarS < BigInteger.Zero || scalarS >= GroupOrderL)
        {
            return false;
        }

        if (!TryDecodePoint(publicKey32, out var pointA) || !TryDecodePoint(rEncoded, out var pointR))
        {
            return false;
        }

        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha512.AppendData(rEncoded);
        sha512.AppendData(publicKey32);
        sha512.AppendData(message);
        Span<byte> hash64 = stackalloc byte[64];
        sha512.GetHashAndReset(hash64);

        var scalarK = new BigInteger(hash64, isUnsigned: true, isBigEndian: false) % GroupOrderL;
        var lhs = ScalarMultiply(BasePoint, scalarS);
        var rhs = PointAdd(pointR, ScalarMultiply(pointA, scalarK));
        return PointsEqual(lhs, rhs);
    }

    public static bool IsValidSha256Hex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var trimmed = hex.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryDecodeHex(string? hex, int expectedByteLength, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var clean = hex.Trim();
        if (clean.Length != expectedByteLength * 2)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(clean);
            return bytes.Length == expectedByteLength;
        }
        catch
        {
            return false;
        }
    }

    private static ExtPoint CreateBasePoint()
    {
        var by = ModP(4 * ModInverseP(5));
        var bx = RecoverX(by, 0) ?? throw new InvalidOperationException("Failed to initialize Ed25519 base point");
        return new ExtPoint(bx, by, BigInteger.One, ModP(bx * by));
    }

    private static bool TryDecodePoint(ReadOnlySpan<byte> encoded32, out ExtPoint point)
    {
        point = ExtPoint.Neutral;
        if (encoded32.Length != 32)
        {
            return false;
        }

        Span<byte> yBytes = stackalloc byte[32];
        encoded32.CopyTo(yBytes);
        var signBit = (yBytes[31] >> 7) & 1;
        yBytes[31] &= 0x7F;

        var y = new BigInteger(yBytes, isUnsigned: true, isBigEndian: false);
        if (y >= FieldPrimeP)
        {
            return false;
        }

        var x = RecoverX(y, signBit);
        if (x is null)
        {
            return false;
        }

        point = new ExtPoint(x.Value, y, BigInteger.One, ModP(x.Value * y));
        return true;
    }

    private static BigInteger? RecoverX(BigInteger y, int signBit)
    {
        var y2 = ModP(y * y);
        var u = ModP(y2 - BigInteger.One);
        var v = ModP(CurveD * y2 + BigInteger.One);
        var x2 = ModP(u * ModInverseP(v));

        if (x2.IsZero)
        {
            return signBit == 0 ? BigInteger.Zero : null;
        }

        var x = BigInteger.ModPow(x2, (FieldPrimeP + 3) >> 3, FieldPrimeP);
        if (ModP(x * x - x2) != BigInteger.Zero)
        {
            x = ModP(x * SqrtMinusOne);
            if (ModP(x * x - x2) != BigInteger.Zero)
            {
                return null;
            }
        }

        if (((int)(x & BigInteger.One)) != signBit)
        {
            x = FieldPrimeP - x;
        }

        return x;
    }

    private static ExtPoint PointAdd(ExtPoint p1, ExtPoint p2)
    {
        var a = ModP((p1.Y - p1.X) * (p2.Y - p2.X));
        var b = ModP((p1.Y + p1.X) * (p2.Y + p2.X));
        var c = ModP(p1.T * Curve2D * p2.T);
        var d = ModP(2 * p1.Z * p2.Z);
        var e = ModP(b - a);
        var f = ModP(d - c);
        var g = ModP(d + c);
        var h = ModP(b + a);
        return new ExtPoint(
            X: ModP(e * f),
            Y: ModP(g * h),
            Z: ModP(f * g),
            T: ModP(e * h));
    }

    private static ExtPoint ScalarMultiply(ExtPoint point, BigInteger scalar)
    {
        var result = ExtPoint.Neutral;
        var addend = point;
        var k = scalar;
        while (k > BigInteger.Zero)
        {
            if (!k.IsEven)
            {
                result = PointAdd(result, addend);
            }
            addend = PointAdd(addend, addend);
            k >>= 1;
        }
        return result;
    }

    private static bool PointsEqual(ExtPoint p1, ExtPoint p2) =>
        ModP(p1.X * p2.Z - p2.X * p1.Z).IsZero &&
        ModP(p1.Y * p2.Z - p2.Y * p1.Z).IsZero;

    private static BigInteger ModP(BigInteger v)
    {
        var r = v % FieldPrimeP;
        return r.Sign < 0 ? r + FieldPrimeP : r;
    }

    private static BigInteger ModInverseP(BigInteger v) =>
        BigInteger.ModPow(ModP(v), FieldPrimeP - 2, FieldPrimeP);
}
