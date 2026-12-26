using System.Buffers.Binary;
using Deviant.Formats.Textures;

namespace Deviant.Browser;

public sealed partial class NativeTextureDecoder
{
    private static bool IsConvertedCube(TextureFileTextV24Document data) =>
        data.SizeGroupSelector == 2 && data.PostSelectorBoolean && data.RawFixedPrefix84[26] == 1 &&
        (data.FirstByte, data.PostSelectorByte1) is (11, 15) or (5, 7) or (7, 1);

    private static NativeTexturePreviewPlan PlanConvertedCube(NativeTextureSource source, int maxDimension, bool full)
    {
        var data = source.Metadata;
        var lod = data.LodDescriptors[0];
        if (data.DescriptorCount != 1 || data.SelectorLeadingByte != 0 || data.RawFixedPrefix84[14] > 1 ||
            lod.Width != data.Mip0Width || lod.Height != data.Mip0Height || lod.ThirdU16 > 1 ||
            lod.TrailingByte != data.MipSizeCount || data.MipByteLengthGroups.Any(group => group.Any(n => n != 0)))
            throw Error("NativeMipDescriptorMismatch", "The converted cube descriptor is invalid.");

        int first = 0;
        // Following describes the aligned native output (R8, BC1 or BC3).
        // Mixed coefficient and literal color packets need one RGBA8 DDS.
        int channels = data.FirstByte == 11 ? 1 : 4;
        long total = 0, nativeBytes = 0;
        for (int mip = 0; mip < data.MipSizeCount; mip++)
        {
            int side = Math.Max(1, lod.Width >> mip);
            nativeBytes = checked(nativeBytes + 6L * MipByteLength(data.FirstByte, side, side));
            total = checked(total + 6L * side * side * channels);
            if (!full && side > maxDimension && mip + 1 < data.MipSizeCount) first++;
        }
        var reference = data.References[0];
        if (reference.FollowingUInt32 != ((nativeBytes + 255) & ~255L))
            throw Error("NativeMipSizeMismatch", "Cube mip sizes do not match their source.");
        int width = Math.Max(1, lod.Width >> first);
        long selected = full ? total : 6L * width * width * channels;
        return new(first, width, width, true, true, [reference.Resolution.Candidates[0]], total, selected)
        { OutputEncodedBytes = selected * (IsScalarSrgb(source) ? 4 : 1) };
    }

    private NativeTextureDecodedDocument ReadConvertedCube(NativeTextureSource source, NativeTexturePreviewPlan plan,
        CancellationToken token)
    {
        _ = EstimatePreviewPlanBytes(plan);
        var metadata = source.Metadata;
        var payload = GetPayload(source, metadata.References[0], 2229);
        if (!TextureBufferPatternInspector.TryGetPayload(payload.OriginalBytes.Span, payload.Extent, payload.Type,
            out _, out var body, out var physical, out _))
            throw Error("UnsupportedNativeMipPayload", "Invalid converted cube envelope.");
        int levels = plan.SelectedEncodedBytes == plan.PackageDecodedBytes ? metadata.MipSizeCount : 1;
        bool scalar = metadata.FirstByte == 11;
        int channels = scalar ? 1 : 4;
        if (plan.SelectedEncodedBytes > DdsTextureReader.MaximumInputBytes - 148)
            throw Error("NativeTextureDecodeBudget", "The converted cube exceeds the DDS size limit.");
        int faceBytes = checked((int)(plan.SelectedEncodedBytes / 6));
        var dds = new byte[checked(148 + faceBytes * 6)];
        var evidence = new NativeTextureMipSource[levels * 6];
        "DDS "u8.CopyTo(dds);
        Put(4, 124); Put(8, levels > 1 ? 0x2100Fu : 0x100Fu);
        Put(12, (uint)plan.Height); Put(16, (uint)plan.Width); Put(20, (uint)(plan.Width * channels));
        Put(28, (uint)levels); Put(76, 32); Put(80, 4); "DX10"u8.CopyTo(dds.AsSpan(84));
        Put(108, levels > 1 ? 0x401008u : 0x1008u); Put(112, 0xFE00);
        Put(128, scalar ? 61u : IsSrgb(source) ? 29u : 28u); Put(132, 3); Put(136, 4); Put(140, 1);
        int cursor = 0, mipOffset = 0;
        var decoder = new ConvertedTextureDecoder();
        ConvertedTextureInfo? conversion = null;
        // Native packets are mip-major. DDS holds a complete mip chain per face.
        for (int mip = 0; mip < metadata.MipSizeCount; mip++)
        {
            int size = Math.Max(1, metadata.Mip0Width >> mip);
            int level = mip - plan.MipIndex;
            bool selected = level >= 0 && level < levels;
            int pixels = checked(size * size);
            for (int face = 0; face < 6; face++)
            {
                token.ThrowIfCancellationRequested();
                var packet = body[cursor..];
                int length = CubePacketLength(packet, metadata, size, mip, token, out bool literal);
                if (selected)
                {
                    var target = dds.AsSpan(148 + face * faceBytes + mipOffset, checked(pixels * channels));
                    if (literal && scalar) packet.Slice(80, pixels).CopyTo(target);
                    else if (literal)
                    {
                        var bytes = checked((int)MipByteLength(metadata.FirstByte, size, size));
                        var blocks = ConvertedMipDocument(source, size, size, packet.Slice(80, bytes), nativeBlocks: true, token);
                        var decoded = new DdsTextureDecoder(maximumDecodedBytes).DecodeMip(blocks);
                        decoded.Rgba8.Span.CopyTo(target);
                    }
                    else
                    {
                        var decoded = decoder.Read(packet[..length], metadata.PostSelectorByte1, size, size, maximumDecodedBytes, token);
                        conversion ??= decoded.Info;
                        var rgba = decoded.Rgba8.Span;
                        if (!scalar) rgba.CopyTo(target);
                        else for (int i = 0; i < pixels; i++)
                        {
                            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                            target[i] = rgba[i * 4];
                        }
                    }
                    evidence[face * levels + level] = new(mip, size, size, payload.Identity, payload.Sha256,
                        Hash(target), physical!, new(payload.Identity, cursor, length)) { Face = (CubeFace)face };
                }
                cursor = checked(cursor + length);
            }
            if (selected) mipOffset = checked(mipOffset + pixels * channels);
        }
        if (cursor != body.Length || mipOffset != faceBytes)
            throw Error("InvalidConvertedTextureRange", "Cube packets do not consume the expected data.");
        return new(ReadNativeDocument(dds, source, token), evidence, metadata.MipSizeCount,
            Enumerable.Range(0, metadata.MipSizeCount).Where(m => levels == 1 && m != plan.MipIndex).ToArray())
        { Conversion = conversion };

        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(at), value);
    }

    private static int CubePacketLength(ReadOnlySpan<byte> packet, TextureFileTextV24Document metadata,
        int size, int mip, CancellationToken token, out bool literal)
    {
        if (packet.Length < 80 || BinaryPrimitives.ReadUInt16LittleEndian(packet) != 16 ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet[2..]) != metadata.PostSelectorByte1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet[4..]) is 0 or > 100 ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet[6..]) != size ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet[8..]) != size ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet[10..]) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[36..]) != 0 ||
            BinaryPrimitives.ReadInt32LittleEndian(packet[48..]) != (mip == 0 ? -1 : 0))
            throw Error("UnsupportedConvertedTextureHeader", "Unexpected converted cube packet header.");
        literal = BinaryPrimitives.ReadUInt32LittleEndian(packet[52..]) == 0;
        if (!literal) return ConvertedTextureDecoder.MeasurePacket(packet, metadata.PostSelectorByte1, size, size, token);
        int bytes = checked((int)MipByteLength(metadata.FirstByte, size, size));
        uint footer = BinaryPrimitives.ReadUInt32LittleEndian(packet[44..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(packet[40..]) != 1 || footer > 15 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[56..]) != bytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[60..]) != bytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[64..]) is not (0 or 80) ||
            bytes > packet.Length - 80 - footer)
            throw Error("InvalidConvertedTextureRange", "Invalid literal cube extent.");
        return checked(80 + bytes + (int)footer);
    }
}
