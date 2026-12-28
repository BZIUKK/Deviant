using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Deviant.Formats.Animation;

public readonly record struct AnimationEventRecord(
    int SourceIndex, ushort NativeOrderingKey, ushort OpaqueWord, uint OpaqueDwordA, uint OpaqueDwordB);

public sealed record AnimationEventStringEntry(uint OpaqueKey, ReadOnlyMemory<byte> RawBytes);

public sealed record AnimationEventDocument(
    IReadOnlyList<AnimationEventRecord> StoredRecords,
    IReadOnlyList<AnimationEventRecord> NativeOrderedRecords,
    IReadOnlyList<AnimationEventStringEntry> StringEntries,
    string PayloadSha256,
    ReadOnlyMemory<byte> EncodedFrame);

/// <summary>
/// Reads type 2212 QZIP EVENTS v0 for the qualified PC format. Native semantics are
/// limited to field widths, the opaque string table, and stable unsigned ordering.
/// No record field is qualified as time, event type, a camera or HUD action.
/// </summary>
public sealed class AnimationEventsReader
{
    public const uint NativeType = 2212;
    public const int MaximumFrameBytes = 1024 * 1024;
    private const int HeaderSize = 21;
    private const int RecordSize = 12;

    public AnimationEventDocument Decode(uint nativeType, ReadOnlySpan<byte> input,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (nativeType != NativeType) throw new ArgumentException("Expected native animation event type 2212.", nameof(nativeType));
        if (input.Length < HeaderSize || input.Length > MaximumFrameBytes)
            throw new InvalidDataException("EVENTS frame size exceeds supported bounds.");
        if (!input[..13].SequenceEqual("QZIP\0EVENTS__"u8))
            throw new InvalidDataException("Invalid QZIP EVENTS magic.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(input[13..]) != 0)
            throw new InvalidDataException("Unsupported EVENTS version.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(input[17..]) != (uint)(input.Length - HeaderSize))
            throw new InvalidDataException("EVENTS body length does not match frame.");
        var owned = input.ToArray();
        var cursor = new FrameCursor(owned.AsMemory(HeaderSize));
        var count = cursor.ReadU32();
        if (cursor.Remaining < 4 || count > (uint)((cursor.Remaining - 4) / RecordSize))
            throw new InvalidDataException("Record count exceeds EVENTS body.");
        var records = new List<AnimationEventRecord>((int)count);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            records.Add(new(i, cursor.ReadU16(), cursor.ReadU16(), cursor.ReadU32(), cursor.ReadU32()));
        }
        var stringCount = cursor.ReadU32();
        if (stringCount > (uint)(cursor.Remaining / 8))
            throw new InvalidDataException("String entry count exceeds EVENTS body.");
        var entries = new List<AnimationEventStringEntry>((int)stringCount);
        for (var i = 0; i < stringCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var key = cursor.ReadU32();
            var size = cursor.ReadU32();
            if (size > (uint)cursor.Remaining)
                throw new InvalidDataException("String's byte length exceeds EVENTS body.");
            entries.Add(new(key, cursor.ReadBytes((int)size)));
        }
        if (cursor.Remaining != 0)
            throw new InvalidDataException("Unexpected trailing bytes in EVENTS v0 body.");
        var ordered = records.OrderBy(r => r.NativeOrderingKey).ThenBy(r => r.SourceIndex).ToArray();
        token.ThrowIfCancellationRequested();
        return new(records.AsReadOnly(), Array.AsReadOnly(ordered), entries.AsReadOnly(),
            Convert.ToHexString(SHA256.HashData(owned)).ToLowerInvariant(), owned);
    }

    private sealed class FrameCursor(ReadOnlyMemory<byte> body)
    {
        private int offset;
        public int Remaining => body.Length - offset;
        public ReadOnlyMemory<byte> ReadBytes(int size)
        {
            if (size < 0 || size > Remaining) throw new InvalidDataException("Truncated required event field.");
            var slice = body.Slice(offset, size);
            offset += size;
            return slice;
        }
        public ushort ReadU16() => BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(2).Span);
        public uint ReadU32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4).Span);
    }
}
