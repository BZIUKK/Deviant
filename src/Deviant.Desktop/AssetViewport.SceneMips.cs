using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    public int ReducedMaterialPartCount { get; private set; }
    public int ResizedMaterialPartCount { get; private set; }

    private void PlanSceneMips(RenderAssetSnapshot source, MaterialPartRank[] order, long limit)
    {
        if (!source.SupportsSceneMips) return;
        // Budget each distinct upload once. Geometry, programs and instance
        // buffers have separate reservations and may already be resident.
        using var timing = AssetLoadDiagnostics.Measure("SceneMipPlan");
        using var scratch = source.MemoryBudget.Reserve(checked(source.Materials.Count * 256L +
            source.Materials.Values.Sum(m => m.TexturesBySlot.Count * 256L) + 4096), "scene mip planning");
        var unique = new Dictionary<(string Hash, int Width, int Height, bool Srgb), RenderTexture>();
        var groups = new HashSet<int>();
        var selected = new HashSet<int>();
        long available = Math.Max(0, limit - (service!.GpuBytes - service.TextureBytes));
        long target = available - available / 8;
        long full = 0, selectedBytes = 0;
        foreach (var row in order)
        {
            if (!row.Selected && !row.InView) break;
            var binding = materialBindings[row.Index];
            if (binding.Material is not { } material || !groups.Add(binding.Group)) continue;
            foreach (var slot in material.Asset.SurfaceGraph?.TextureSlots ?? [])
                if (material.TexturesBySlot.TryGetValue(slot, out var texture)) Add(texture, texture.Surface.IsSrgb);
            foreach (var slot in material.Asset.Bindings)
                if (slot.Role == MaterialTextureRole.Normal && material.TexturesBySlot.TryGetValue(slot.SlotOrdinal, out var texture))
                    Add(texture, false);
            if (row.Selected && full <= available / 4)
            {
                selected.Add(binding.Group);
                selectedBytes = full;
            }
        }

        int edge = 0;
        if (full > target)
        {
            for (edge = 2048; edge > 64; edge /= 2)
            {
                long estimate = 0;
                foreach (var texture in unique.Values)
                {
                    var s = texture.Surface;
                    if (!AssetViewportService.CanReduce(texture, edge))
                        estimate += Size(texture);
                    else
                    {
                        int width = s.Width, height = s.Height;
                        while (width > edge || height > edge)
                        {
                            width = Math.Max(1, width / 2);
                            height = Math.Max(1, height / 2);
                        }
                        estimate += AssetViewportService.RgbaUploadBytes(width, height);
                    }
                }
                if (estimate + selectedBytes <= target) break;
            }
        }
        foreach (var binding in materialBindings)
        {
            binding.TargetEdge = edge != 0 && !selected.Contains(binding.Group) && binding.Material is { } material &&
                material.TexturesBySlot.Values.Any(texture => AssetViewportService.CanReduce(texture, edge)) ? edge : 0;
        }

        void Add(RenderTexture texture, bool srgb)
        {
            var s = texture.Surface;
            if (unique.TryAdd((texture.RgbaSha256, s.Width, s.Height, srgb), texture)) full += Size(texture);
        }
        static long Size(RenderTexture texture) => texture.Surface.EncodedDds?.Info.EncodedLength ??
            AssetViewportService.RgbaUploadBytes(texture.Surface.Width, texture.Surface.Height);
    }
}
