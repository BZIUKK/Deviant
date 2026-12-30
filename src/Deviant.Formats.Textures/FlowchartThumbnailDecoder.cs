using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Deviant.Formats.Textures;

/// <summary>Bounded in-memory preview from an exact checkpoint GFx/embedded DDS binding.</summary>
public sealed record FlowchartThumbnailPreview(ushort CharacterId, string ClassName, string EmbeddedFileName,
    int NominalWidth, int NominalHeight, int PaddedWidth, int PaddedHeight, int Width, int Height,
    ReadOnlyMemory<byte> Rgba8, int CompressedOffset, int CompressedLength, string DdsSha256);

/// <summary>
/// Reads only the proven UI_MENU_RESOURCE v6 / GFx1009 / embedded BC3 layout.
/// No paths are opened, no GFx code is executed, and no image is written or cached.
/// </summary>
public sealed class FlowchartThumbnailDecoder
{
    private const int MaximumSourceBytes = 8 * 1024 * 1024;
    private const int MaximumDecodedDdsBytes = 4 * 1024 * 1024;
    private const int MaximumDimensions = 2048;
    private const int MaximumPixels = 1024 * 1024;
    private const int MaximumImages = 256;
    private const int MaximumTags = 100000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record ExternalImage(ushort Id, ushort Raw0, ushort Raw1, ushort Width, ushort Height,
        string ClassName, string FileName);
    private sealed record EmbeddedImage(string FileName, int Offset, int CompressedLength, int DecodedLength);

    public FlowchartThumbnailPreview Decode(ReadOnlyMemory<byte> source, string expectedInputSha256,
        int gfxOffset, int gfxLength, uint descriptorValue, ushort characterId, string className,
        int maximumWidth = 375, int maximumHeight = 128, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Require(source.Length is > 0 and <= MaximumSourceBytes, "FlowchartThumbnailSourceCap");
        Require(maximumWidth is > 0 and <= 512 && maximumHeight is > 0 and <= 512,
            "FlowchartThumbnailPreviewCap");
        Require(characterId > 0 && !string.IsNullOrWhiteSpace(className) && className.Length <= 4096,
            "FlowchartThumbnailBinding");
        Require(expectedInputSha256 is { Length: 64 } &&
            Convert.ToHexString(SHA256.HashData(source.Span)).Equals(expectedInputSha256, StringComparison.OrdinalIgnoreCase),
            "FlowchartThumbnailSourceChanged");
        Require(descriptorValue is > 0 and <= MaximumImages, "FlowchartThumbnailImageCap");

        var main = new Cursor(source, token);
        main.Magic("COM_CONT"u8);
        Require(main.Word() == 6, "FlowchartThumbnailContainerVersion");
        int header = main.Length(main.Word());
        Require(header >= 4 && header <= source.Length - 32, "FlowchartThumbnailContainerHeader");
        uint rawFooter = BinaryPrimitives.ReadUInt32LittleEndian(source.Span[24..]);
        main.Seek(32 + header);
        main.Magic("MENU_RES"u8);
        Require(main.Word() == 6, "FlowchartThumbnailMenuVersion");
        Require(main.Length(main.Word()) == main.Remaining, "FlowchartThumbnailMenuExtent");
        string menu = main.LengthString(main.Length(main.Word()));
        Require(menu.StartsWith("MENU_FLOWCHART_", StringComparison.Ordinal) && menu.EndsWith(".gfx", StringComparison.Ordinal),
            "FlowchartThumbnailMenu");
        _ = main.LengthString(main.Length(main.Word()));
        Require(float.IsFinite(BitConverter.UInt32BitsToSingle(main.Word())) &&
            float.IsFinite(BitConverter.UInt32BitsToSingle(main.Word())), "FlowchartThumbnailScale");
        Require(main.Byte() == 1 && main.Word() == descriptorValue, "FlowchartThumbnailDescriptor");
        Require(main.LengthString(main.Length(main.Word())) == menu && main.Length(main.Word()) == gfxLength &&
            main.Position == gfxOffset, "FlowchartThumbnailGfxExtent");
        var movie = new Cursor(main.Take(gfxLength), token);
        movie.Magic("GFX"u8);
        Require(movie.Byte() == 21 && movie.Word() == gfxLength, "FlowchartThumbnailGfxVersionOrExtent");
        int bits = movie.Byte() >> 3;
        Require(bits is > 0 and < 32, "FlowchartThumbnailGfxRect");
        movie.Skip((5 + 4 * bits + 7) / 8 - 1 + 4);

        var images = new Dictionary<ushort, ExternalImage>();
        var filenames = new HashSet<string>(StringComparer.Ordinal);
        var symbols = new List<(ushort Id, string ClassName)>();
        int tags = 0; bool ended = false;
        while (movie.Remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            Require(++tags <= MaximumTags, "FlowchartThumbnailTagCap");
            int tag = movie.Half(), code = tag >> 6, length = tag & 63;
            if (length == 63) length = movie.Length(movie.Word());
            var payload = new Cursor(movie.Take(length), token);
            if (code == 1009)
            {
                Require(images.Count < MaximumImages, "FlowchartThumbnailImageCap");
                ushort id = payload.Half(), raw0 = payload.Half(), raw1 = payload.Half();
                ushort width = payload.Half(), height = payload.Half();
                string cls = payload.LengthString(payload.Byte(), allowEmpty: true);
                string file = payload.LengthString(payload.Byte());
                Require(id > 0 && width > 0 && height > 0 && payload.Remaining == 0 &&
                    images.TryAdd(id, new(id, raw0, raw1, width, height, cls, file)) &&
                    filenames.Add(file), "FlowchartThumbnailExternalImageExtent");
            }
            else if (code == 76)
            {
                int count = payload.Half();
                Require(count <= 65536 - symbols.Count, "FlowchartThumbnailSymbolCap");
                for (int i = 0; i < count; i++) symbols.Add((payload.Half(), payload.NullTerminatedString()));
                Require(payload.Remaining == 0, "FlowchartThumbnailSymbolExtent");
            }
            else if (code == 0)
            {
                Require(length == 0 && movie.Remaining == 0, "FlowchartThumbnailGfxEnd");
                ended = true; break;
            }
        }
        Require(ended && images.Count == descriptorValue, "FlowchartThumbnailImageCount");
        var symbol = symbols.Where(s => s.ClassName == className).ToArray();
        Require(symbol.Length == 1 && symbol[0].Id == characterId, "FlowchartThumbnailUnresolvedSymbol");
        Require(images.TryGetValue(characterId, out var target) && target.ClassName == className,
            "FlowchartThumbnailUnresolvedImage");
        var image = target!;
        Require(image.Raw0 == 0 && image.Raw1 == 1 && image.FileName.EndsWith(".dds", StringComparison.Ordinal),
            "FlowchartThumbnailUnsupportedImageFormat");

        var records = new Dictionary<string, EmbeddedImage>(StringComparer.Ordinal);
        for (int i = 0; i < descriptorValue; i++)
        {
            token.ThrowIfCancellationRequested();
            string name = main.LengthString(main.Length(main.Word()));
            int stored = main.Length(main.Word()), decoded = main.Length(main.Word());
            Require(stored > 4 && decoded > 0 && filenames.Contains(name) &&
                records.TryAdd(name, new(name, main.Position, stored - 4, decoded)),
                "FlowchartThumbnailEmbeddedRecord");
            main.Skip(stored - 4);
        }
        Require(main.Remaining == 12 && main.Word() == 1 && main.Word() == rawFooter && main.Word() == 0 &&
            records.Count == images.Count && records.TryGetValue(image.FileName, out _),
            "FlowchartThumbnailEmbeddedFooterOrCount");
        var record = records[image.FileName];
        int w = image.Width, h = image.Height, pw = (w + 3) / 4 * 4, ph = (h + 3) / 4 * 4;
        Require(pw <= MaximumDimensions && ph <= MaximumDimensions && (long)pw * ph <= MaximumPixels,
            "FlowchartThumbnailDimensionCap");
        int ddsSize = checked(128 + pw / 4 * (ph / 4) * 16);
        Require(record.DecodedLength == ddsSize && ddsSize <= MaximumDecodedDdsBytes,
            "FlowchartThumbnailDecodedExtent");
        byte[] dds;
        try { dds = Inflate(source.Slice(record.Offset, record.CompressedLength), record.DecodedLength, token); }
        catch (InvalidDataException error) when (!error.Message.StartsWith("FlowchartThumbnail", StringComparison.Ordinal))
        { throw new InvalidDataException("FlowchartThumbnailZlibInvalid", error); }
        Require(dds.AsSpan(0, 4).SequenceEqual("DDS "u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(4)) == 124 &&
            dds.AsSpan(84, 4).SequenceEqual("DXT5"u8), "FlowchartThumbnailUnsupportedDds");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(12)) == ph &&
            BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(16)) == pw, "FlowchartThumbnailPaddedSize");

        var document = new DdsTextureReader().TakeOwnership(dds);
        var info = document.Info;
        Require(info.Format == TextureStorageFormat.Bc3 && info.Width == pw && info.Height == ph &&
            info.MipCount == 1 && info.ArrayLayerCount == 1 && !info.IsCubeMap && info.TrailingLength == 0,
            "FlowchartThumbnailDdsLayout");
        token.ThrowIfCancellationRequested();
        var decodedSurface = new DdsTextureDecoder(32 * 1024 * 1024).DecodeMip(document);
        Require(decodedSurface.Width == pw && decodedSurface.Height == ph &&
            decodedSurface.Rgba8.Length == pw * ph * 4, "FlowchartThumbnailPixelExtent");
        // The container's GFx width is the visible region; DDS dimensions are
        // block-padded. Never stretch the padding into the preview.
        double scale = Math.Min(1, Math.Min((double)maximumWidth / w, (double)maximumHeight / h));
        int outputWidth = Math.Max(1, (int)Math.Floor(w * scale)), outputHeight = Math.Max(1, (int)Math.Floor(h * scale));
        byte[] rgba = new byte[checked(outputWidth * outputHeight * 4)];
        for (int y = 0; y < outputHeight; y++)
        {
            token.ThrowIfCancellationRequested();
            int sy = y * h / outputHeight;
            for (int x = 0; x < outputWidth; x++)
            {
                int sx = x * w / outputWidth;
                decodedSurface.Rgba8.Span.Slice((sy * pw + sx) * 4, 4).CopyTo(rgba.AsSpan((y * outputWidth + x) * 4, 4));
            }
        }
        return new(characterId, className, record.FileName, w, h, pw, ph, outputWidth, outputHeight,
            rgba, record.Offset, record.CompressedLength, document.ContentSha256);
    }

    private static byte[] Inflate(ReadOnlyMemory<byte> compressed, int decodedLength, CancellationToken token)
    {
        ReadOnlySpan<byte> bytes = compressed.Span;
        Require(bytes.Length >= 6 && (bytes[0] & 15) == 8 && bytes[0] >> 4 <= 7 &&
            ((bytes[0] << 8) | bytes[1]) % 31 == 0 && (bytes[1] & 32) == 0, "FlowchartThumbnailZlibHeader");
        byte[] decoded = new byte[decodedLength];
        using var input = new ExactZlibInput(compressed.ToArray());
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        int written = 0;
        while (written < decoded.Length)
        {
            token.ThrowIfCancellationRequested();
            int read = zlib.Read(decoded.AsSpan(written));
            Require(read > 0, "FlowchartThumbnailZlibTruncated");
            written += read;
        }
        Require(zlib.ReadByte() == -1 && input.Position == input.Length, "FlowchartThumbnailZlibExtent");
        uint a = 1, b = 0;
        foreach (byte value in decoded) { a = (a + value) % 65521; b = (b + a) % 65521; }
        Require(((b << 16) | a) == BinaryPrimitives.ReadUInt32BigEndian(bytes[^4..]), "FlowchartThumbnailZlibChecksum");
        return decoded;
    }

    // Same exact-input strategy used by Deviant's native texture packet reader:
    // isolate the final bytes from inflater read-ahead.
    private sealed class ExactZlibInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private readonly long tailStart = Math.Max(0, bytes.Length - 8);
        private int Limit(int count) => Position < tailStart
            ? (int)Math.Min(count, tailStart - Position) : Math.Min(count, 1);
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Limit(count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Limit(buffer.Length)]);
    }

    private static void Require(bool ok, string diagnostic)
    { if (!ok) throw new InvalidDataException(diagnostic); }

    private sealed class Cursor(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        public int Position { get; private set; }
        public int Remaining => data.Length - Position;
        public ReadOnlyMemory<byte> Take(int n)
        {
            token.ThrowIfCancellationRequested();
            Require(n >= 0 && n <= Remaining, "FlowchartThumbnailTruncated");
            var result = data.Slice(Position, n); Position += n; return result;
        }
        public void Seek(int at) { Require(at >= Position && at <= data.Length, "FlowchartThumbnailOffset"); Position = at; }
        public void Skip(int n) => _ = Take(n);
        public byte Byte() => Take(1).Span[0];
        public ushort Half() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2).Span);
        public uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4).Span);
        public int Length(uint n) { Require(n <= int.MaxValue, "FlowchartThumbnailLengthOverflow"); return (int)n; }
        public void Magic(ReadOnlySpan<byte> magic) => Require(Take(magic.Length).Span.SequenceEqual(magic), "FlowchartThumbnailMagic");
        public string LengthString(int n, bool allowEmpty = false)
        {
            Require(n <= 4096 && (n > 0 || allowEmpty), "FlowchartThumbnailStringExtent");
            var bytes = Take(n).Span;
            Require(bytes.IndexOf((byte)0) < 0, "FlowchartThumbnailStringNul");
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException e) { throw new InvalidDataException("FlowchartThumbnailStringEncoding", e); }
        }
        public string NullTerminatedString()
        {
            int n = data.Span[Position..].IndexOf((byte)0);
            Require(n is > 0 and <= 4096, "FlowchartThumbnailSymbolName");
            string name = LengthString(n); Skip(1); return name;
        }
    }
}
