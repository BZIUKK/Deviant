using System.Buffers.Binary;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Textures;

internal static class ColorCubeChecks
{
    public static void Run()
    {
        foreach (var (format, selector) in new (byte, byte)[] { (5, 7), (7, 1) })
        foreach (var srgb in new[] { false, true })
            Check(format, selector, srgb);
        Console.WriteLine("Color cube face, mip, alpha, sRGB, malformed input and cancellation checks passed.");
    }

    private static void Check(byte format, byte selector, bool srgb)
    {
        const byte levels = 3;
        int blockBytes = format == 5 ? 8 : 16;
        var bytes = new byte[32 + 6 * levels * 96];
        "QZIP\0ETF_RAW_"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(21), bytes.Length - 32);
        // Uniform BC blocks make the expected color independent of interpolation.
        ushort[] colors = [0xf800, 0x07e0, 0x001f, 0xffe0, 0xf81f, 0x07ff];
        for (int n = 0; n < 6 * levels; n++)
        {
            int mip = n / 6;
            var packet = bytes.AsSpan(32 + n * 96, 96);
            packet[0] = 16;
            packet[2] = selector;
            packet[4] = 75;
            packet[6] = packet[8] = (byte)(4 >> mip);
            for (int c = 0; c < 3; c++) BinaryPrimitives.WriteSingleLittleEndian(packet[(12 + 4 * c)..], 1);
            packet[40] = 1;
            packet[44] = (byte)(16 - blockBytes);
            if (mip == 0) packet.Slice(48, 4).Fill(255);
            packet[56] = packet[60] = (byte)blockBytes;
            packet[80] = (byte)(100 + n);
            BinaryPrimitives.WriteUInt16LittleEndian(packet[(80 + blockBytes - 8)..], colors[(n + mip) % 6]);
        }
        var metadata = new byte[109 + 24 * levels + 12];
        "FILETEXT"u8.CopyTo(metadata);
        metadata[8] = 24;
        metadata[12] = format;
        metadata[13] = metadata[15] = 4;
        metadata[17] = metadata[38] = 1;
        metadata[19] = levels;
        metadata[24] = 2;
        metadata[26] = (byte)(srgb ? 1 : 0);
        metadata[96] = metadata[98] = metadata[106] = 1;
        metadata[99] = metadata[101] = 4;
        metadata[105] = levels;
        metadata[107] = 75;
        metadata[108] = selector;
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(metadata.Length - 12), 2229);
        metadata[^8] = 1;
        uint aligned = (uint)((6 * levels * blockBytes + 255) & ~255);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(metadata.Length - 4), aligned);
        ResourceIdentity owner = new("fixture", 1, "texture"), catalog = new("fixture", 0), resource = new("fixture", 2);
        SourceRevision revision = new("fixture", "test");
        var reference = new TextureFileTextV24ResourceReference(0, new(IdentifierNamespace.Archive, "1", owner, 2229),
            catalog, aligned, [0], new(ReferenceStatus.Unique, [resource]));
        var descriptor = new TextureFileTextV24Document(owner, revision, new(owner, 0, 12), new(owner, 0, metadata.Length),
            metadata[12..96], format, 4, 4, 1, levels, 2, false, 0, 1, 0, 1, [new(4, 4, 0, levels)], true, 75,
            selector, Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<uint>)new uint[levels]).ToArray(), [reference], []);
        static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        NativeTextureSource Source(byte[] data)
        {
            var payload = new NativeTexturePayload(resource, 2229, 1, new("test", 0, data.Length, Hash(data)), data, Hash(data));
            return new(resource, revision, catalog, "test", payload, descriptor, metadata, Hash(metadata), [payload]);
        }

        var decoder = new NativeTextureDecoder();
        var source = Source(bytes);
        var full = decoder.ReadDetailed(source);
        for (int mip = 0; mip < levels; mip++)
        {
            var preview = decoder.ReadPreview(source, 4 >> mip);
            for (int face = 0; face < 6; face++)
            foreach (var result in new[] { full, preview })
            {
                var doc = result.Document;
                int level = result == full ? mip : 0;
                var selected = doc.Subresources.Single(s => s.Selection.Face == (CubeFace)face && s.Selection.MipIndex == level);
                var pixels = doc.OriginalBytes.Span.Slice((int)selected.SourceOffset, selected.EncodedLength);
                var color = colors[(face + mip) % 6];
                var alpha = format == 5 ? 255 : 100 + mip * 6 + face;
                if (!doc.Info.IsCubeMap || doc.Info.IsSrgb != srgb || selected.Width != (4 >> mip) ||
                    pixels.Length != selected.Width * selected.Width * 4 ||
                    result.SupportedMips.Count(m => m.Face == (CubeFace)face && m.MipIndex == mip) != 1)
                    throw new InvalidDataException("Cube metadata mismatch.");
                for (int i = 0; i < pixels.Length; i += 4)
                    if (pixels[i] != ((color & 0xf800) != 0 ? 255 : 0) ||
                        pixels[i + 1] != ((color & 0x07e0) != 0 ? 255 : 0) ||
                        pixels[i + 2] != ((color & 0x001f) != 0 ? 255 : 0) || pixels[i + 3] != alpha)
                        throw new InvalidDataException("Incorrect face, mip or channel.");
            }
        }
        foreach (var offset in new[] { 34, 38, 72, 76, 80, 88, 92, bytes.Length - 96 + 48 })
        {
            var changed = bytes.ToArray();
            changed[offset] ^= 63;
            Reject(() => decoder.ReadDetailed(Source(changed)));
        }
        Reject(() => new NativeTextureDecoder(383).ReadPreview(source, 4));
        try { decoder.ReadPreview(source, 4, new CancellationToken(true)); }
        catch (OperationCanceledException) { return; }
        throw new InvalidDataException("Expected cancellation.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (TextureFormatException) { return; }
        throw new InvalidDataException("Invalid cube accepted.");
    }
}
