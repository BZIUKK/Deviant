using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Textures;
using System.Security.Cryptography;

namespace Deviant.Browser;

/// <summary>One serialized upload queue's view of alternative scene texture levels.</summary>
public sealed class SceneMipReader : IAsyncDisposable
{
    private const int WorkerCount = 4;
    private readonly SceneMetadataLeaseCache metadata;
    private readonly NativeModelSession models;
    private readonly Dictionary<(RenderTexture Texture, int Edge), Task<SceneMip>> resolved = [];
    private readonly ArchiveSourceSession.Lease source;
    private readonly SemaphoreSlim metadataGate = new(1, 1);
    private readonly SemaphoreSlim readers = new(WorkerCount, WorkerCount);
    private readonly CancellationTokenSource lifetime = new();
    private IDisposable? sceneLease;

    internal SceneMipReader(RenderAssetSnapshot scene, NativeModelSession models, bool allowLargeData)
    {
        if (models.Revision != scene.Revision || !ReferenceEquals(models.MemoryBudget, scene.MemoryBudget))
            throw new ArchiveException("SourceChanged", "The scene texture source changed.");
        this.models = models;
        metadata = new(models.Snapshot, scene.MemoryBudget, allowLargeData);
        sceneLease = scene.AcquireLease();
        try { source = ArchiveSourceSession.Acquire(models.Snapshot, (bytes, reason) => scene.MemoryBudget.Reserve(bytes, reason)); }
        catch { sceneLease.Dispose(); throw; }
    }

    public Task<SceneMip> ReadAsync(RenderTexture original, int maximumEdge, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(sceneLease is null, this);
        token.ThrowIfCancellationRequested();
        if (maximumEdge is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(maximumEdge));
        if (original.Surface.Revision != models.Revision || original.CatalogIdentity is not { } catalog ||
            original.SourceIdentity is null || original.NativeIdentity.MemberPath is null)
            throw new ArchiveException("TextureSourceMismatch", "The scene texture has no verified native binding.");
        var key = (original, maximumEdge);
        if (resolved.TryGetValue(key, out var existing)) return existing;
        var work = Task.Run(async () =>
        {
            using var own = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            await readers.WaitAsync(own.Token).ConfigureAwait(false);
            try { return await LoadAsync(original, catalog, maximumEdge, own.Token).ConfigureAwait(false); }
            finally { readers.Release(); }
        }, token);
        resolved.Add(key, work);
        return work;
    }

    private async Task<SceneMip> LoadAsync(RenderTexture original, ResourceIdentity catalog, int maximumEdge,
        CancellationToken token)
    {
        using var timing = AssetLoadDiagnostics.Measure("SceneMipRead", original.NativeIdentity.Key);
        var retained = new List<IDisposable>();
        try
        {
            retained.Add(models.MemoryBudget.Reserve(1024, "scene mip binding"));
            var texture = await ResolveAsync(original, catalog, maximumEdge, retained, token).ConfigureAwait(false);
            Validate(original, texture);
            source.Session.EnsureCurrent(models.Snapshot.RequireRecord(catalog.Ordinal).Package);
            source.Session.EnsureCurrent(models.Snapshot.RequireRecord(original.NativeIdentity.Ordinal).Package);
            source.Session.EnsureCurrent(models.Snapshot.RequireRecord(original.SourceIdentity!.Ordinal).Package);
            token.ThrowIfCancellationRequested();
            return new SceneMip(texture, retained);
        }
        catch
        {
            foreach (var item in retained) item.Dispose();
            throw;
        }
    }

    private async Task<RenderTexture> ResolveAsync(RenderTexture original, ResourceIdentity catalog,
        int edge, List<IDisposable> retained, CancellationToken token)
    {
        // A resized preview already exhausted the descriptor chain. When the
        // source has no smaller level, filter the verified pixels we have.
        if (!original.PreviewWasResized && (original.SmallestNativeEdge is null || original.SmallestNativeEdge <= edge))
        {
            NativeContainerLease companion;
            IDisposable pin;
            await metadataGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var use = await metadata.AcquireAsync(original.NativeIdentity with { MemberPath = null }, token)
                    .ConfigureAwait(false);
                companion = use.Owner;
                pin = companion.AcquireLease();
            }
            finally { metadataGate.Release(); }
            using (pin)
            {
                var plan = await models.Textures.PlanSceneMipAsync(original, companion, edge, token).ConfigureAwait(false);
                if (plan.Width <= edge && plan.Height <= edge && plan.MipIndex > original.Surface.MipIndex)
                {
                    using var native = AssetLoadDiagnostics.Measure("SceneNativeMip", original.NativeIdentity.Key);
                    var mip = await models.ReadSurfaceAsync(companion, catalog, original.NativeIdentity, retained,
                        [], edge, token).ConfigureAwait(false);
                    if (mip.Surface.MipIndex != plan.MipIndex || mip.Surface.Width != plan.Width || mip.Surface.Height != plan.Height)
                        throw new ArchiveException("TextureSourceMismatch", "The preview mip does not match the source plan.");
                    return mip;
                }
            }
        }
        using var derived = AssetLoadDiagnostics.Measure("SceneFilteredMip", original.NativeIdentity.Key);
        var surface = original.Surface;
        if (surface.EncodedDds is { } encoded)
        {
            var decoder = new DdsTextureDecoder(models.MemoryBudget.MaximumBytes);
            var selection = surface.EncodedDdsSelection ?? encoded.DefaultSelection;
            using var scratch = models.MemoryBudget.Reserve(decoder.EstimateWorkingSetBytes(encoded, selection),
                "scene mip decode");
            var pixels = await decoder.DecodeSubresourceAsync(encoded, selection, token).ConfigureAwait(false);
            return Filter(original, pixels.Rgba8, edge, retained, token);
        }
        using var lease = await surface.AcquireRgba8Async(token).ConfigureAwait(false);
        return Filter(original, lease.Surface.Rgba8, edge, retained, token);
    }

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i =>
        i <= 10 ? i / (255f * 12.92f) : MathF.Pow((i / 255f + .055f) / 1.055f, 2.4f)).ToArray();

    private RenderTexture Filter(RenderTexture original, ReadOnlyMemory<byte> rgba, int edge,
        List<IDisposable> retained, CancellationToken token)
    {
        var s = original.Surface;
        // AcquireRgba8Async has already verified backed pixels against their receipt.
        if (rgba.Length != checked(s.Width * s.Height * 4) ||
            !string.Equals(s.PixelSource?.RgbaSha256 ?? Convert.ToHexString(SHA256.HashData(rgba.Span)),
                original.RgbaSha256, StringComparison.OrdinalIgnoreCase))
            throw new TextureFormatException("PreparedTextureChanged", "The scene texture pixels changed.");
        int width = s.Width, height = s.Height;
        while (width > edge || height > edge)
        {
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        retained.Add(models.MemoryBudget.Reserve(checked(width * height * 4), "filtered scene mip"));
        var pixels = new byte[width * height * 4];
        FilterPixels(rgba.Span, s.Width, s.Height, pixels, width, height, s.IsSrgb, token);
        var surface = TextureSurface.RestoreRgba8(width, height, pixels, s.SourceIsHdr, s.IsSrgb, s.MipIndex,
            s.SourceFormat, s.SourceFormatName, s.SourcePayloadSha256, s.Subresource, s.Identity, s.Revision);
        return original with { Surface = surface, RgbaSha256 = Convert.ToHexString(SHA256.HashData(pixels)),
            PreviewWasResized = true };
    }

    // Match component-wise mip filtering. Only color channels use the sRGB transfer.
    internal static void FilterPixels(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst, int width, int height,
        bool srgb, CancellationToken token)
    {
        for (int y = 0, output = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            int top = y * h / height, bottom = (y + 1) * h / height;
            for (int x = 0; x < width; x++)
            {
                int left = x * w / width, right = (x + 1) * w / width;
                float r = 0, g = 0, b = 0, a = 0;
                for (int sy = top; sy < bottom; sy++)
                for (int i = (sy * w + left) * 4, end = (sy * w + right) * 4; i < end; i += 4)
                {
                    r += srgb ? Linear[src[i]] : src[i];
                    g += srgb ? Linear[src[i+1]] : src[i+1];
                    b += srgb ? Linear[src[i+2]] : src[i+2];
                    a += src[i+3];
                }
                float count = (bottom - top) * (right - left);
                dst[output++] = Encode(r / count, srgb);
                dst[output++] = Encode(g / count, srgb);
                dst[output++] = Encode(b / count, srgb);
                dst[output++] = Encode(a / count, false);
            }
        }
        static byte Encode(float v, bool srgb)
        {
            if (srgb) v = 255 * (v <= .0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - .055f);
            return (byte)Math.Clamp(v + .5f, 0, 255);
        }
    }

    private static void Validate(RenderTexture original, RenderTexture mip)
    {
        if (original.SourceIdentity != mip.SourceIdentity || original.Sampling != mip.Sampling ||
            original.Surface.IsSrgb != mip.Surface.IsSrgb || original.Surface.SourceIsHdr != mip.Surface.SourceIsHdr ||
            original.Surface.Revision != mip.Surface.Revision)
            throw new ArchiveException("TextureSourceMismatch", "The preview mip differs from the scene texture binding.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref sceneLease, null) is not { } held) return;
        try
        {
            lifetime.Cancel();
            foreach (var work in resolved.Values)
            {
                try { (await work.ConfigureAwait(false)).Release(); }
                catch (Exception) when (work.IsFaulted || work.IsCanceled) { }
            }
            resolved.Clear();
            metadata.Dispose();
            lifetime.Dispose();
            metadataGate.Dispose();
            readers.Dispose();
        }
        finally { source.Dispose(); held.Dispose(); }
    }
}

public sealed class SceneMip
{
    private readonly RenderResourceGroup resources = new();
    internal SceneMip(RenderTexture texture, List<IDisposable> retained)
    {
        Texture = texture;
        foreach (var item in retained) resources.Add(item);
    }
    public RenderTexture Texture { get; }
    public IDisposable AcquireLease() => resources.AcquireLease();
    internal void Release() => resources.Dispose();
}
