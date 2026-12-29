using Deviant.Browser;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    private string? previewOccurrenceKey;
    internal string? PreviewOccurrenceKey => previewOccurrenceKey;
    internal RenderOccurrence? PreviewOccurrence => previewOccurrenceKey is { } key ? occurrences.GetValueOrDefault(key) : null;

    internal async Task SetOccurrencePreviewAsync(RenderAssetSnapshot source, RenderOccurrence original,
        RenderOccurrence replacement, CancellationToken token)
    {
        Dispatcher.VerifyAccess(); token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(snapshot, source) || !ReferenceEquals(materialResidencySource, source) || disposed || renderException is not null ||
            service is null || materialDeviceGeneration != service.DeviceGeneration ||
            !ReferenceEquals(SceneOccurrencePreview.FindLeaf(source, original.Key), original) || !SceneOccurrencePreview.ValidReplacement(original, replacement) ||
            activeSubtreePreview is not null || previewOccurrenceKey is { } active && active != original.Key)
            throw new InvalidOperationException("The selected rendered occurrence or scene is no longer eligible. Reset the previous preview first.");
        if (!await loadGate.WaitAsync(0, token)) throw new InvalidOperationException("Wait for scene processing to finish, then retry the preview.");
        var current = generation;
        try
        {
            if (!ReferenceEquals(snapshot, source) || !ReferenceEquals(materialResidencySource, source) || service is null || materialDeviceGeneration != service.DeviceGeneration ||
                !occurrences.TryGetValue(original.Key, out var existing) || existing.GeometryKey != original.GeometryKey ||
                !parts.Any(part => part.GeometryKey == original.GeometryKey && part.Occurrences.Any(row => row.Key == original.Key)))
                throw new InvalidOperationException("The selected rendered occurrence is not resident.");
            if (existing.World != replacement.World || existing.WorldBounds != replacement.WorldBounds)
                await ReconcileGeometryInstancesAsync(source, original.GeometryKey, [replacement], token);
            if (current != generation || !ReferenceEquals(snapshot, source) || service is null || materialDeviceGeneration != service.DeviceGeneration) throw new OperationCanceledException(token);
        }
        finally
        {
            // Reconciliation publishes instance rows before awaiting presentation;
            // account for a cancellation after publication without mislabeling source.
            if (current == generation && ReferenceEquals(snapshot, source) && occurrences.TryGetValue(original.Key, out var effective))
            {
                previewOccurrenceKey = effective.World == original.World && effective.WorldBounds == original.WorldBounds ? null : original.Key;
                MarkMaterialResidencyDirty();
            }
            loadGate.Release();
        }
    }
}
