using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Textures;

namespace Deviant.Desktop;

public sealed partial class AssetViewportService
{
    // Only pixel reads run in parallel. Material creation and GPU admission
    // remain ordered by the current camera and selection.
    internal sealed class TextureReadAhead(AssetViewportService service, RenderAssetSnapshot snapshot,
        CancellationToken token) : IAsyncDisposable
    {
        private const int MaxReads = 12;
        private const long WorkingSet = 48 * 1024 * 1024;
        private readonly SemaphoreSlim readers = new(4, 4);
        private readonly Dictionary<TextureContentKey, Task<TextureSurfaceLease>> pending = [];
        private long bytes;

        public bool Full => pending.Count >= MaxReads || bytes >= WorkingSet;

        public void Schedule(RenderMaterial material)
        {
            var budget = snapshot.MemoryBudget;
            // The binding table also contains unused shader inputs. Reading those
            // can fill the entire queue with pixels the renderer never consumes.
            if (material.Asset.SurfaceGraph is { } graph)
                foreach (int slot in graph.TextureSlots)
                {
                    if (Full) return;
                    if (material.TexturesBySlot.TryGetValue(slot, out var texture))
                        ScheduleTexture(texture, texture.Surface.IsSrgb);
                }
            foreach (var binding in material.Asset.Bindings)
                if (binding.Role == MaterialTextureRole.Normal &&
                    material.TexturesBySlot.TryGetValue(binding.SlotOrdinal, out var normal))
                    ScheduleTexture(normal, false);

            void ScheduleTexture(RenderTexture texture, bool srgb)
            {
                if (Full) return;
                var surface = texture.Surface;
                if (surface.PixelSource is not { } backing || surface.IsHdr || surface.DisplayTransform is not null ||
                    backing.ByteLength > WorkingSet - bytes || budget.MaximumBytes - budget.UsedBytes < WorkingSet * 3)
                    return;
                var key = TextureContentKey.Create(texture, snapshot.Revision, srgb);
                if (service.textures.Contains(key) || pending.ContainsKey(key)) return;
                bytes += backing.ByteLength;
                pending.Add(key, Task.Run(async () =>
                {
                    await readers.WaitAsync(token).ConfigureAwait(false);
                    try { return await surface.AcquireRgba8Async(token).ConfigureAwait(false); }
                    finally { readers.Release(); }
                }, token));
            }
        }

        public Task<TextureSurfaceLease>? Take(TextureContentKey key)
        {
            bool hit = pending.Remove(key, out var task);
            AssetLoadDiagnostics.Cache("ScenePixelReadAhead", key.RgbaSha256, hit);
            if (!hit) return null;
            bytes -= (long)key.Width * key.Height * 4;
            return task;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var task in pending.Values)
            {
                try { (await task.ConfigureAwait(false)).Dispose(); }
                // Unused guesses do not own the error. A foreground read will retry.
                catch (Exception) when (task.IsCanceled || task.IsFaulted) { }
            }
            pending.Clear();
            readers.Dispose();
        }
    }
}
