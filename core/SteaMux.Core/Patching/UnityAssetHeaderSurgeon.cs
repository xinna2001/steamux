using System.Buffers.Binary;
using System.Text;

namespace SteaMux.Core.Patching;

public enum UnityBuildTargetId : int
{
    StandaloneOSX = 2,
    iOS = 9,
    Android = 13,
    StandaloneWindows64 = 19,
    StandaloneLinux64 = 24,
}

public sealed record UnitySerializedFileInspection(
    uint FormatVersion,
    string EngineVersion,
    int TargetPlatform,
    bool IsValidHeader);

/// <summary>
/// Binary surgeon for Unity 2019.4+ SerializedFile headers (Format v17..v22),
/// retargeting <c>m_TargetPlatform</c> (e.g., StandaloneOSX=2 Metal -&gt; iOS=9 Metal,
/// or StandaloneWin64/Linux -&gt; Android=13) on device without bundling copyrighted assets.
/// </summary>
public static class UnityAssetHeaderSurgeon
{
    public static UnitySerializedFileInspection InspectAndOptionallyRetarget(
        byte[] serializedFileBytes,
        UnityBuildTargetId? newTargetPlatform = null)
    {
        // Unity v17..v21 SerializedFile header (Big-Endian 20-byte header):
        //   [0..3]   uint32 metadataSize
        //   [4..7]   uint32 fileSize
        //   [8..11]  uint32 formatVersion (Unity 2019.4.38f1 uses v21!)
        //   [12..15] uint32 dataOffset
        //   [16]     byte   endianness (0 = little-endian metadata, 1 = big-endian metadata)
        //   [17..19] byte[3] reserved
        // Followed immediately at offset 20 by:
        //   null-terminated ASCII unityVersion (e.g. "2019.4.38f1\0")
        //   int32 m_TargetPlatform (little-endian when endianness == 0)
        if (serializedFileBytes is null || serializedFileBytes.Length < 32)
        {
            return new UnitySerializedFileInspection(0, string.Empty, 0, IsValidHeader: false);
        }

        var formatVersion = BinaryPrimitives.ReadUInt32BigEndian(serializedFileBytes.AsSpan(8, 4));
        if (formatVersion is < 15 or > 25)
        {
            return new UnitySerializedFileInspection(formatVersion, string.Empty, 0, IsValidHeader: false);
        }

        var metaBigEndian = serializedFileBytes[16] != 0;
        var cursor = formatVersion >= 22 ? 48 : 20;
        if (cursor >= serializedFileBytes.Length)
        {
            return new UnitySerializedFileInspection(formatVersion, string.Empty, 0, IsValidHeader: false);
        }

        var nulIdx = Array.IndexOf(serializedFileBytes, (byte)0, cursor);
        if (nulIdx < 0 || nulIdx + 5 > serializedFileBytes.Length)
        {
            return new UnitySerializedFileInspection(formatVersion, string.Empty, 0, IsValidHeader: false);
        }

        var unityVer = Encoding.ASCII.GetString(serializedFileBytes, cursor, nulIdx - cursor);
        var platformOffset = nulIdx + 1;
        var targetSpan = serializedFileBytes.AsSpan(platformOffset, 4);

        var currentPlatform = metaBigEndian
            ? BinaryPrimitives.ReadInt32BigEndian(targetSpan)
            : BinaryPrimitives.ReadInt32LittleEndian(targetSpan);

        if (newTargetPlatform.HasValue)
        {
            var nextVal = (int)newTargetPlatform.Value;
            if (metaBigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(targetSpan, nextVal);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(targetSpan, nextVal);
            }

            currentPlatform = nextVal;
        }

        return new UnitySerializedFileInspection(formatVersion, unityVer, currentPlatform, IsValidHeader: true);
    }
}
