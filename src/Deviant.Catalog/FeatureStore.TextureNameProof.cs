using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Deviant.Assets;

namespace Deviant.Catalog;

public sealed partial class FeatureStore
{
    private static ReadOnlySpan<byte> TextureNameProofHeader => "TNP2"u8;
    private sealed record CompactTextureNameProof(string ThinSha256, IReadOnlyList<TextureEvidence> Sources);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(TextureDiscoveryEntry))]
    [JsonSerializable(typeof(TextureEvidence[]))]
    [JsonSerializable(typeof(string[]))]
    [JsonSerializable(typeof(CompactTextureNameProof))]
    private sealed partial class TexturePageJson : JsonSerializerContext;

    private static bool ValidatePageProof(byte[] proof, byte[] json, TextureDiscoveryEntry entry,
        Func<TextureEvidence, bool>? validate, CancellationToken token)
    {
        if (proof.AsSpan().StartsWith(TextureNameProofHeader))
            return ValidCompactTextureNameProof(proof, entry, validate, storedUtf8: json, token: token);

        // Early caches include an exact copy of the list row followed by source
        // references. Compare its bytes and parse only the references. Noncanonical
        // legacy rows retain their existing field-by-field compatibility checks.
        ReadOnlySpan<byte> prefix = "{\"Thin\":"u8, separator = ",\"Sources\":"u8;
        int end = prefix.Length + json.Length;
        if (proof.Length > end + separator.Length && proof[^1] == '}' &&
            proof.AsSpan().StartsWith(prefix) && proof.AsSpan(prefix.Length, json.Length).SequenceEqual(json) &&
            proof.AsSpan(end).StartsWith(separator))
        {
            try
            {
                var sources = JsonSerializer.Deserialize(proof.AsSpan()[(end + separator.Length)..^1],
                    TexturePageJson.Default.TextureEvidenceArray);
                return sources is { Length: <= 128 } && ValidSources(sources, validate, token);
            }
            catch (JsonException) { return false; }
        }
        return ValidTextureNameProof(proof, System.Text.Encoding.UTF8.GetString(json), entry.Identity.Key,
            entry.Label, (int)entry.NameKind, entry.SearchText, validate);
    }

    private static bool ValidSources(IReadOnlyList<TextureEvidence> sources, Func<TextureEvidence, bool>? validate,
        CancellationToken token)
    {
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (source?.Source is null || validate is not null && !validate(source)) return false;
        }
        return true;
    }

    private static byte[] EncodeCompactTextureNameProof(TextureDiscoveryEntry thin, IReadOnlyList<TextureEvidence> sources)
    {
        var thinBytes = JsonSerializer.SerializeToUtf8Bytes(thin with { Alias = null });
        if (thinBytes.Length > MaximumTextureEvidenceBytes)
            throw new InvalidDataException("TextureProjectionEvidenceLimit");
        var content = JsonSerializer.SerializeToUtf8Bytes(new CompactTextureNameProof(
            Convert.ToHexString(SHA256.HashData(thinBytes)), sources));
        if (content.Length > MaximumTextureEvidenceBytes)
            throw new InvalidDataException("TextureProjectionEvidenceLimit");
        using var output = new MemoryStream();
        output.Write(TextureNameProofHeader);
        using (var compressor = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
            compressor.Write(content);
        if (output.Length > MaximumTextureNameProofBytes)
            throw new InvalidDataException("TextureProjectionNameProofLimit");
        return output.ToArray();
    }

    private static bool ValidCompactTextureNameProof(byte[] payload, TextureDiscoveryEntry thin,
        Func<TextureEvidence, bool>? validEvidence, string? storedJson = null,
        byte[]? storedUtf8 = null, CancellationToken token = default)
    {
        try
        {
            using var input = new MemoryStream(payload, TextureNameProofHeader.Length,
                payload.Length - TextureNameProofHeader.Length, writable: false);
            using var decompressor = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = decompressor.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Length + read > MaximumTextureEvidenceBytes) return false;
                output.Write(buffer.AsSpan(0, read));
            }
            var proof = JsonSerializer.Deserialize(output.GetBuffer().AsSpan(0, checked((int)output.Length)),
                TexturePageJson.Default.CompactTextureNameProof);
            if (proof is null || proof.Sources is null) return false;
            bool exact = (storedUtf8 is not null || storedJson is not null) && thin.Alias is null &&
                proof.ThinSha256 == Convert.ToHexString(SHA256.HashData(storedUtf8 ?? System.Text.Encoding.UTF8.GetBytes(storedJson!)));
            return (exact || proof.ThinSha256 == Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(thin with { Alias = null })))) &&
                ValidSources(proof.Sources, validEvidence, token);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or JsonException or ArgumentException or OverflowException)
        { return false; }
    }
}
