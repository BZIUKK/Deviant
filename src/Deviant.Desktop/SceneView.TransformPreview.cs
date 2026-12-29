using System.Globalization;
using System.Numerics;
using System.Windows;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class SceneView
{
    private bool transformPreviewBusy;
    private RenderOccurrence? PreviewSelection()
    {
        if (renderSnapshot is not { } source || selectedOccurrence is not { } selected ||
            SceneViewport.SelectedMeshes is not [var selection] || selection.OccurrenceKey != selected.Key ||
            selection.PrimitiveKey is not null || section?.Result.Revision != source.Revision || session?.Revision != source.Revision ||
            renderLoadingActive || sectionLoadingActive || scenePipelineActive || regionsLoadingActive || exportActive) return null;
        return SceneOccurrencePreview.FindLeaf(source, selected.Key);
    }

    private void RefreshTransformPreview()
    {
        if (TransformPreviewPanel is null) return;
        var selected = PreviewSelection();
        var active = SceneViewport.PreviewOccurrence;
        TransformPreviewApply.IsEnabled = !transformPreviewBusy && selected is not null && (active is null || active.Key == selected.Key);
        TransformPreviewReset.IsEnabled = !transformPreviewBusy && active is not null;
        ExportPanel.IsEnabled = !transformPreviewBusy && active is null;
        ExportSelectionButton.IsEnabled = ExportPanel.IsEnabled && selectedOccurrence is not null && SceneViewport.SelectedMeshes.Count > 0 && renderSnapshot is { IncompletePreviewReason: null };
        if (active is null)
        {
            TransformPreviewPosition.Text = "0 0 0"; TransformPreviewRotation.Text = "0 0 0"; TransformPreviewScale.Text = "1 1 1";
            TransformPreviewStatus.Text = selected is null ? "Select one exact rendered leaf object (not a whole hierarchy or mesh part)." :
                "Preview only. Original local and world matrices above are unchanged.";
            TransformPreviewMatrix.Text = "";
        }
        else
        {
            TransformPreviewStatus.Text = "Preview active: " + active.Key + "\nReset to return to source. Export is unavailable until reset.";
            TransformPreviewMatrix.Text = FormatMatrix(active.World);
        }
    }

    private static Vector3 PreviewVector(string input)
    {
        var values = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (values.Length != 3 || !float.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !float.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            throw new ArgumentException("Enter three numbers separated by spaces (X Y Z, decimal point).");
        return new(x, y, z);
    }

    private async void TransformPreviewApply_Click(object sender, RoutedEventArgs e) => await ChangeTransformPreviewAsync(false);
    private async void TransformPreviewReset_Click(object sender, RoutedEventArgs e) => await ChangeTransformPreviewAsync(true);

    internal async Task ChangeTransformPreviewAsync(bool reset)
    {
        if (transformPreviewBusy) return;
        transformPreviewBusy = true;
        TransformPreviewApply.IsEnabled = TransformPreviewReset.IsEnabled = false;
        ExportPanel.IsEnabled = ExportSelectionButton.IsEnabled = false;
        string? error = null;
        try
        {
            var source = renderSnapshot ?? throw new InvalidOperationException("Load a scene first.");
            if (renderLoadingActive || sectionLoadingActive || scenePipelineActive || regionsLoadingActive || exportActive || section?.Result.Revision != source.Revision || session?.Revision != source.Revision)
                throw new InvalidOperationException("Finish the current scene operation first.");
            var original = reset && SceneViewport.PreviewOccurrenceKey is { } active ? SceneOccurrencePreview.FindLeaf(source, active) : PreviewSelection();
            if (original is null) throw new InvalidOperationException("Select one exact rendered leaf object.");
            var changed = reset ? original : SceneOccurrencePreview.Transform(original, PreviewVector(TransformPreviewPosition.Text),
                PreviewVector(TransformPreviewRotation.Text), PreviewVector(TransformPreviewScale.Text));
            await SceneViewport.SetOccurrencePreviewAsync(source, original, changed, lifetime.Token);
        }
        catch (OperationCanceledException) { error = "Preview cancelled or scene changed."; }
        catch (Exception failure) { error = failure.Message; }
        finally
        {
            transformPreviewBusy = false;
            RefreshTransformPreview();
            if (error is not null) TransformPreviewStatus.Text = error + (SceneViewport.PreviewOccurrenceKey is null ? "" : " Reset the active preview before exporting.");
        }
    }
}
