using System.Buffers.Binary;
using System.Text;

namespace SteaMux.Core.Patching;

public sealed record GodotPackInspectionResult(
    bool IsValidGodotPack,
    uint FormatVersion,
    uint EngineMajor,
    uint EngineMinor,
    uint EnginePatch,
    uint PackFlags,
    int EntryCount,
    string DiagnosticMessage)
{
    public string EngineVersionString => $"{EngineMajor}.{EngineMinor}.{EnginePatch}";

    public bool MatchesEngineLine(uint expectedMajor, uint expectedMinor) =>
        IsValidGodotPack && EngineMajor == expectedMajor && EngineMinor == expectedMinor;
}

/// <summary>
/// Clean-room binary inspector for Godot Engine .pck archives (Godot 3.x v1 and Godot 4.x v2/v3).
/// Verifies GDPC magic (0x43504447), engine major/minor/patch headers, and directory bounds without
/// loading multi-GB packs into RAM. Also distinguishes Godot 4.5 C# packs (e.g. Slay the Spire 2)
/// from Godot 3.5 GDScript packs (e.g. Brotato / 土豆兄弟).
/// </summary>
public static class GodotPackInspector
{
    public const uint GdpcMagic = 0x43504447; // "GDPC" little-endian
    private const int MinHeaderBytesV1 = 40;
    private const int MinHeaderBytesV2Plus = 104;

    public static GodotPackInspectionResult InspectFile(string pckPath)
    {
        if (string.IsNullOrWhiteSpace(pckPath) || !File.Exists(pckPath))
        {
            return new GodotPackInspectionResult(false, 0, 0, 0, 0, 0, 0, "未找到 .pck 资源包文件");
        }

        using var fs = new FileStream(pckPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return InspectStream(fs);
    }

    public static GodotPackInspectionResult InspectStream(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek || stream.Length < MinHeaderBytesV1)
        {
            return new GodotPackInspectionResult(false, 0, 0, 0, 0, 0, 0, ".pck 文件长度不足，疑似下载不完整或损坏");
        }

        Span<byte> hdr = stackalloc byte[MinHeaderBytesV2Plus];
        var toRead = (int)Math.Min(stream.Length, MinHeaderBytesV2Plus);
        stream.Seek(0, SeekOrigin.Begin);
        stream.ReadExactly(hdr[..toRead]);

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(hdr[0..4]);
        if (magic != GdpcMagic)
        {
            return new GodotPackInspectionResult(false, 0, 0, 0, 0, 0, 0, $"非合法的 Godot GDPC 资源包头 (0x{magic:X8})");
        }

        var fmtVer = BinaryPrimitives.ReadUInt32LittleEndian(hdr[4..8]);
        var major = BinaryPrimitives.ReadUInt32LittleEndian(hdr[8..12]);
        var minor = BinaryPrimitives.ReadUInt32LittleEndian(hdr[12..16]);
        var patch = BinaryPrimitives.ReadUInt32LittleEndian(hdr[16..20]);

        if (fmtVer is 0 or 1)
        {
            // Godot 3.x PCK v1 layout (e.g., Brotato / 土豆兄弟 Godot 3.5.x GDScript):
            // [0..20] magic, fmtVer, major, minor, patch; [20..84] 16 reserved uint32s; [84..88] file_count
            if (stream.Length < 88)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, 0, 0, "Godot 3.x .pck 目录头截断");
            }

            var entryCountV1 = BinaryPrimitives.ReadInt32LittleEndian(hdr[84..88]);
            if (entryCountV1 < 0 || entryCountV1 > 1_000_000)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, 0, 0, "Godot 3.x .pck 条目数异常");
            }

            return new GodotPackInspectionResult(
                true, fmtVer, major, minor, patch, 0, entryCountV1,
                $"Godot {major}.{minor}.{patch} (PCK v{fmtVer}, {entryCountV1} 项资源) 校验通过");
        }

        if (fmtVer is 2 or 3)
        {
            if (stream.Length < MinHeaderBytesV2Plus)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, 0, 0, "Godot 4.x .pck 头部截断");
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(hdr[20..24]);
            if ((flags & 0x1u) != 0)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, flags, 0, "该 .pck 启用了自定义加密标志，无法免密钥直读");
            }

            var fileBase = BinaryPrimitives.ReadInt64LittleEndian(hdr[24..32]);
            var dirOffset = fmtVer >= 3
                ? BinaryPrimitives.ReadInt64LittleEndian(hdr[32..40])
                : 96L; // PCK v2 directory begins right after 16 reserved uint32s (24 + 8 + 64 = 96)

            if (fileBase < 0 || fileBase > stream.Length || dirOffset < 24 || dirOffset > stream.Length - 4)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, flags, 0, "Godot 4.x .pck 目录偏移越界");
            }

            stream.Seek(dirOffset, SeekOrigin.Begin);
            Span<byte> countBuf = stackalloc byte[4];
            stream.ReadExactly(countBuf);
            var entryCount = BinaryPrimitives.ReadInt32LittleEndian(countBuf);
            if (entryCount < 0 || entryCount > 1_000_000)
            {
                return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, flags, 0, "Godot 4.x .pck 目录条目数异常");
            }

            return new GodotPackInspectionResult(
                true, fmtVer, major, minor, patch, flags, entryCount,
                $"Godot {major}.{minor}.{patch} (PCK v{fmtVer}, {entryCount} 项资源) 校验通过");
        }

        return new GodotPackInspectionResult(false, fmtVer, major, minor, patch, 0, 0, $"暂不支持的未知 PCK 格式版本 v{fmtVer}");
    }

    public static byte[] BuildSyntheticValidGodotPack(
        uint formatVersion,
        uint engineMajor,
        uint engineMinor,
        uint enginePatch,
        params (string Path, byte[] Payload)[] entries)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        if (formatVersion <= 1)
        {
            bw.Write(GdpcMagic);
            bw.Write(formatVersion);
            bw.Write(engineMajor);
            bw.Write(engineMinor);
            bw.Write(enginePatch);
            for (var i = 0; i < 16; i++) bw.Write(0u);
            bw.Write(entries.Length);
            long dataCursor = 88;
            foreach (var (path, payload) in entries)
            {
                var pathBytes = Encoding.UTF8.GetBytes(path);
                var pad = (4 - (pathBytes.Length % 4)) % 4;
                dataCursor += 4 + pathBytes.Length + pad + 8 + 8 + 16;
            }
            foreach (var (path, payload) in entries)
            {
                var pathBytes = Encoding.UTF8.GetBytes(path);
                var pad = (4 - (pathBytes.Length % 4)) % 4;
                bw.Write(pathBytes.Length + pad);
                bw.Write(pathBytes);
                if (pad > 0) bw.Write(new byte[pad]);
                bw.Write(dataCursor);
                bw.Write((long)payload.Length);
                bw.Write(System.Security.Cryptography.MD5.HashData(payload));
                dataCursor += payload.Length;
            }
            foreach (var (_, payload) in entries)
            {
                bw.Write(payload);
            }
            bw.Flush();
            return ms.ToArray();
        }

        // Godot 4.x PCK v3 (matches Godot 4.5 PackFormat)
        bw.Write(new byte[128]); // 104-byte header + alignment to 128
        const long fileBase = 128;
        var offsets = new List<long>(entries.Length);
        foreach (var (_, payload) in entries)
        {
            var alignPad = (int)((-ms.Position) & 31);
            if (alignPad > 0) bw.Write(new byte[alignPad]);
            offsets.Add(ms.Position - fileBase);
            bw.Write(payload);
        }

        var dirPad = (int)((-ms.Position) & 31);
        if (dirPad > 0) bw.Write(new byte[dirPad]);
        var dirOffset = ms.Position;

        bw.Write(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var (path, payload) = entries[i];
            var pathBytes = Encoding.UTF8.GetBytes(path);
            var pad = (-pathBytes.Length) & 3;
            bw.Write(pathBytes.Length + pad);
            bw.Write(pathBytes);
            if (pad > 0) bw.Write(new byte[pad]);
            bw.Write(offsets[i]);
            bw.Write((long)payload.Length);
            bw.Write(System.Security.Cryptography.MD5.HashData(payload));
            bw.Write(0u); // entry flags = 0 (unencrypted)
        }

        bw.Flush();
        ms.Seek(0, SeekOrigin.Begin);
        bw.Write(GdpcMagic);
        bw.Write(3u);
        bw.Write(engineMajor);
        bw.Write(engineMinor);
        bw.Write(enginePatch);
        bw.Write(2u); // RelativeFileBase
        bw.Write(fileBase);
        bw.Write(dirOffset);
        bw.Flush();
        return ms.ToArray();
    }
}
