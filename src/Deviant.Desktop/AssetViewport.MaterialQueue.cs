using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    // Overlap independent shader generation and backed-pixel waits. Calls start
    // on the dispatcher and only the current priority row is attached to the view.
    private sealed class MaterialQueue(AssetViewportService service, RenderAssetSnapshot source,
        CancellationToken token) : IAsyncDisposable
    {
        public AssetViewportService.TextureReadAhead Ahead { get; } = new(service, source, token);
        private readonly Dictionary<int, Task<AssetViewportService.MaterialLease>> pending = [];
        private readonly HashSet<ResourceIdentity> preparing = [];
        private bool sequential;
        private SceneMipReader? mipReader;
        public void ScheduleMips(MaterialBinding binding)
        {
            if (binding.Material is not { } material || binding.TargetEdge == 0 ||
                source.MemoryBudget.MaximumBytes - source.MemoryBudget.UsedBytes < 192L * 1024 * 1024) return;
            mipReader ??= source.OpenSceneMips();
            foreach (int slot in material.Asset.SurfaceGraph?.TextureSlots ?? []) ScheduleTexture(slot);
            foreach (var slot in material.Asset.Bindings)
                if (slot.Role == MaterialTextureRole.Normal) ScheduleTexture(slot.SlotOrdinal);
            void ScheduleTexture(int slot)
            {
                if (material.TexturesBySlot.TryGetValue(slot, out var texture) &&
                    AssetViewportService.CanReduce(texture, binding.TargetEdge))
                    _ = mipReader.ReadAsync(texture, binding.TargetEdge, token);
            }
        }

        public bool CanSchedule => !sequential && pending.Count < 4 &&
            source.MemoryBudget.MaximumBytes - source.MemoryBudget.UsedBytes >= 128L * 1024 * 1024 &&
            service.GpuLimitBytes - service.GpuBytes >= 512L * 1024 * 1024;

        public void Schedule(MaterialBinding binding)
        {
            if (binding.Material is not { } material || pending.ContainsKey(binding.Index) ||
                !preparing.Add(material.Asset.Identity)) return;
            pending.Add(binding.Index, AcquireAsync(binding));
        }

        private Task<AssetViewportService.MaterialLease> AcquireAsync(MaterialBinding binding) =>
            service.AcquireMaterialAsync(source, binding.Material, binding.Primitive, token, ahead: Ahead, scenePreview: true);

        public async Task<AssetViewportService.MaterialLease> TakeAsync(MaterialBinding binding)
        {
            using var wait = AssetLoadDiagnostics.Measure("MaterialForegroundWait");
            if (binding.TargetEdge > 0)
                return await service.AcquireMaterialAsync(source, binding.Material, binding.Primitive, token,
                    mipReader: mipReader ??= source.OpenSceneMips(), maximumEdge: binding.TargetEdge, scenePreview: true);
            if (!pending.Remove(binding.Index, out var task)) return await AcquireAsync(binding);
            preparing.Remove(binding.Material!.Asset.Identity);
            return await task;
        }

        public async ValueTask DrainAsync()
        {
            sequential = true;
            foreach (var task in pending.Values)
            {
                try { (await task).Dispose(); }
                // A discarded prediction is retried normally if it is still visible.
                catch (Exception) when (task.IsCanceled || task.IsFaulted) { }
            }
            pending.Clear();
            preparing.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            try { await DrainAsync(); }
            finally
            {
                try { await Ahead.DisposeAsync(); }
                finally { if (mipReader is not null) await mipReader.DisposeAsync(); }
            }
        }
    }
}
