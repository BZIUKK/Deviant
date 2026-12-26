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
        private const int MaxReads = 4;
        private const long WorkingSet = 16 * 1024 * 1024;
        private readonly Dictionary<TextureContentKey, Task<TextureSurfaceLease>> pending = [];
        private long bytes;

        public bool Full => pending.Count >= MaxReads || bytes >= WorkingSet;

        public void Schedule(RenderMaterial material)
        {
            var budget = snapshot.MemoryBudget;
            foreach (var texture in material.TexturesBySlot.Values)
            {
                if (Full) return;
                var surface = texture.Surface;
                if (surface.PixelSource is not { } backing || surface.IsHdr || surface.DisplayTransform is not null ||
                    backing.ByteLength > WorkingSet - bytes || budget.MaximumBytes - budget.UsedBytes < WorkingSet * 3)
                    continue;
                var key = TextureContentKey.Create(texture, snapshot.Revision, surface.IsSrgb);
                if (service.textures.Contains(key) || pending.ContainsKey(key)) continue;
                bytes += backing.ByteLength;
                pending.Add(key, Task.Run(async () => await surface.AcquireRgba8Async(token).ConfigureAwait(false), token));
            }
        }

        public Task<TextureSurfaceLease>? Take(TextureContentKey key)
        {
            if (!pending.Remove(key, out var task)) return null;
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
        }
    }
}
