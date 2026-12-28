using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Deviant.Formats.Narrative;

public sealed record MovieCameraActionDocument(float StoredIntervalRemainder, float FadeInDuration,
    float FadeOutDuration, ReadOnlyMemory<byte> TagExpression, byte CamSysInterpolationRaw, byte UseZoningRaw,
    uint Mode, float AngleYaw, float AnglePitch, IReadOnlyList<float> GlobalPosComponents,
    byte SnapToQuarterRaw, float QuarterAngleOffset, ReadOnlyMemory<byte> EncodedRecord, string RecordSha256);

/// <summary>Exact-offset MOVCAMSY v5, helper 3; control settings, not a camera keyframe or timeline.
 /// Native reader 0x14080CEF0, writer 0x14080D050; helper 0x1409BFAD0/0x1409BFC80;
 /// names from 0x14080D2F0, 0x14080D6A0, and 0x1409BF490.</summary>
public sealed class MovieCameraActionReader
{
    public const uint ScriptResourceType = 4288;
    public const int PrefixBytes = 28;
    public const int MaximumExpressionBytes = 64 * 1024;
    private const int Helper3TailBytes = 36; // two flags, helper discriminator, 33 opaque bytes
    public static int RecordBytes(ReadOnlySpan<byte> prefix)
    {
        if(prefix.Length < PrefixBytes || !prefix[..8].SequenceEqual("MOVCAMSY"u8))
            throw new InvalidDataException("Missing camera-action record at the explicit offset.");
        if(BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]) != 5)
            throw new InvalidDataException("Unsupported MOVCAMSY version (expected 5).");
        var length = BinaryPrimitives.ReadUInt32LittleEndian(prefix[24..]);
        if(length > MaximumExpressionBytes) throw new InvalidDataException("TagExpression exceeds bounded size.");
        return checked(PrefixBytes+(int)length+Helper3TailBytes);
    }

    public MovieCameraActionDocument Decode(uint type, ReadOnlySpan<byte> input, CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(type != ScriptResourceType)throw new ArgumentException("Expected script resource type 4288.",nameof(type));
        var total=RecordBytes(input);
        if(input.Length!=total)throw new InvalidDataException("Camera record has unsupported or truncated extent.");
        var n=total-PrefixBytes-Helper3TailBytes;
        var flags=PrefixBytes+n;
        if(input[flags+2]!=3)throw new InvalidDataException("Unsupported camera helper (expected discriminator 3).");
        var owned=input.ToArray();
        var h=flags+3;
        var mode=BinaryPrimitives.ReadUInt32LittleEndian(owned.AsSpan(h));
        var remainder=F32(owned,12); var fadeIn=F32(owned,16); var fadeOut=F32(owned,20);
        var yaw=F32(owned,h+4); var pitch=F32(owned,h+8);
        var pos=new[]{F32(owned,h+12),F32(owned,h+16),F32(owned,h+20),F32(owned,h+24)};
        var quarter=F32(owned,h+29);
        token.ThrowIfCancellationRequested();
        return new(remainder,fadeIn,fadeOut,owned.AsMemory(PrefixBytes,n),owned[flags],owned[flags+1],
            mode,yaw,pitch,Array.AsReadOnly(pos),owned[h+28],quarter,owned,
            Convert.ToHexString(SHA256.HashData(owned)).ToLowerInvariant());
    }
    private static float F32(byte[] data,int offset)
    {
        var value=BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset));
        if(!float.IsFinite(value))throw new InvalidDataException("Nonfinite camera settings float.");
        return value;
    }
}
