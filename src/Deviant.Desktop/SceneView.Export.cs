using System.Numerics;
using System.Windows;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export.Models;
using Microsoft.Win32;

namespace Deviant.Desktop;

public partial class SceneView
{
    private CancellationTokenSource? exportCancellation;
    private Task exportTask = Task.CompletedTask;
    private bool exportActive;
    private RenderLoadProgress? exportProgress;
    internal event Action<SceneExportSource, SourceRevision, string>? QueueRequested;

    internal SceneExportSource CaptureExport(bool entire, bool allRegions)
    {
        if (transformPreviewBusy || SceneViewport.PreviewOccurrenceKey is not null) throw new InvalidOperationException("Reset the temporary transform preview before queueing an export.");
        if (renderLoadingActive || sectionLoadingActive || scenePipelineActive || renderSnapshot is not { } source ||
            lastSuccessfulSceneRenderRequest is not { } request || !ReferenceEquals(request.Section, section) ||
            source.Revision != session?.Revision || request.Section.Result.Revision != source.Revision)
            throw new InvalidOperationException("Finish loading the scene before queueing an export.");
        var branch = allRegions ? SelectedBranchIdentity ?? throw new InvalidOperationException("Choose a branch.") : request.BranchInstance;
        bool hidden = IncludeHiddenExport.IsChecked == true;
        bool merge = MergeExport.IsChecked == true;
        var choices = allRegions ? Array.Empty<RenderMeshSelection>() :
            ResolveGeometryExportChoices(source, SceneViewport.SelectedMeshes, entire, false, hidden, SceneViewport.IsOccurrenceVisible);
        return new(request.Section.Descriptor.Identity, branch, allRegions ? SceneRenderScope.Scene : request.Scope,
            allRegions ? new(Vector3.Zero, Vector3.One) : request.Region, allRegions ? 1024 : request.MaximumPreviewDimension,
            allRegions || request.AllowLargeData, allRegions,
            new(choices, merge, ExportPlacement.SelectedIndex == 1 ? SceneExportPlacement.Centered : SceneExportPlacement.Scene, hidden)
            { PreserveInstances = allRegions && !merge });
    }

    internal RenderAssetSnapshot? MatchingExportSnapshot(SceneExportSource saved, SourceRevision revision)
    {
        if (renderLoadingActive || sectionLoadingActive || scenePipelineActive || renderSnapshot is not { } source ||
            lastSuccessfulSceneRenderRequest is not { } request || !ReferenceEquals(request.Section, section) ||
            request.Section.Descriptor.Identity != saved.Section || source.Revision != revision ||
            request.Scope != saved.Scope || request.BranchInstance != saved.Branch ||
            request.MaximumPreviewDimension != saved.Dimension || request.AllowLargeData != saved.Large ||
            saved.Scope != SceneRenderScope.Scene && request.Region != saved.Region ||
            source.HasIncompleteMaterials || source.SourceExtents.Count == 0 ||
            saved.AllRegions && (source.Coverage.OutsideOccurrences != 0 || source.Coverage.TestedOccurrences != source.Occurrences.Count))
            return null;
        return source;
    }

    private void QueueScene_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var job = CaptureExport(QueueSceneScope.SelectedIndex == 1, QueueSceneScope.SelectedIndex == 2);
            QueueRequested?.Invoke(job, renderSnapshot!.Revision, SceneTitle.Text);
        }
        catch (Exception error) { RenderStatus.Text = error.Message; }
    }
    private const int NoticesPerPage = 10;
    private IReadOnlyList<FbxGeometryExportLoss> exportNotices = [];
    private int noticeStart;

    private void ShowExportNotices(FbxGeometryExportReport? report)
    {
        exportNotices = report?.Losses ?? [];
        ExportNoticesTab.Visibility = exportNotices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ExportFileLabel.Text = report?.OutputFileName ?? "";
        ShowNoticePage(0);
    }

    private void PreviousNotices_Click(object sender, RoutedEventArgs e) => ShowNoticePage(noticeStart - NoticesPerPage);
    private void NextNotices_Click(object sender, RoutedEventArgs e) => ShowNoticePage(noticeStart + NoticesPerPage);

    private void ShowNoticePage(int start)
    {
        noticeStart = Math.Clamp(start, 0, Math.Max(0, exportNotices.Count - 1) / NoticesPerPage * NoticesPerPage);
        int end = Math.Min(noticeStart + NoticesPerPage, exportNotices.Count);
        PreviousNotices.IsEnabled = noticeStart > 0;
        NextNotices.IsEnabled = end < exportNotices.Count;
        NoticesRange.Text = end == 0 ? "" : $"{noticeStart + 1:N0}–{end:N0} of {exportNotices.Count:N0}";
        NoticeText.Text = string.Join("\n\n", exportNotices.Skip(noticeStart).Take(NoticesPerPage)
            .Select(loss => $"{loss.Code}\n{loss.Subject}\n{loss.Detail}"));
        NoticeText.ScrollToHome();
    }
    public Func<RenderAssetSnapshot, SceneFbxExportRequest, string, IProgress<RenderLoadProgress>?, CancellationToken,
        Task<FbxGeometryExportReport>>? GeometryExportProvider { get; set; }

    public async Task<FbxGeometryExportReport> ExportGeometryAsync(string path, bool entireLoadedScene = false,
        bool allRegions = false, bool merge = false, SceneExportPlacement placement = SceneExportPlacement.Scene,
        bool includeHidden = false, CancellationToken token = default)
    {
        if (transformPreviewBusy || SceneViewport.PreviewOccurrenceKey is not null) throw new InvalidOperationException("Reset the temporary transform preview before exporting.");
        if (!exportTask.IsCompleted) throw new InvalidOperationException("An export is already running.");
        var provider = GeometryExportProvider ?? throw new InvalidOperationException("FBX export is unavailable.");
        var current = renderSnapshot ?? throw new InvalidOperationException("Load a scene first.");
        if (current.IncompletePreviewReason is not null && !allRegions)
            throw new InvalidOperationException("The provisional scene preview is incomplete. Load a smaller verified region before exporting.");
        using var retained = current.AcquireLease();
        using var own = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        exportCancellation = own; exportActive = true; exportProgress = null;
        var selected = SceneViewport.SelectedMeshes.ToArray();
        using var progress = new CoalescedDispatcherProgress<RenderLoadProgress>(Dispatcher, p =>
        {
            if (own.IsCancellationRequested || !ReferenceEquals(own, exportCancellation)) return;
            exportProgress = p;
            RenderStatus.Text = p.Stage;
            UpdateLoadingProgress();
        });
        var task = RunAsync(); exportTask = task;
        UpdateLoadingProgress();
        try { return await task; }
        finally
        {
            if (ReferenceEquals(exportCancellation, own)) exportCancellation = null;
            exportActive = false; exportProgress = null; exportTask = Task.CompletedTask; UpdateLoadingProgress();
        }
        async Task<FbxGeometryExportReport> RunAsync()
        {
            RenderAssetSnapshot? full = null;
            try
            {
                var source = current;
                if (allRegions)
                {
                    var loaded = section ?? throw new InvalidOperationException("Open a scene first.");
                    var branch = SelectedBranchIdentity ?? throw new InvalidOperationException("Select a scene branch.");
                    var loader = RenderProvider ?? throw new InvalidOperationException("Scene loading is unavailable.");
                    if (!await ConfirmLargeDataAsync("Export all regions of this scene? This can take extra time and memory.", own.Token))
                        throw new OperationCanceledException(own.Token);
                    own.Token.ThrowIfCancellationRequested();
                    var request = new SceneRenderRequest(loaded, branch, new(Vector3.Zero, Vector3.One), SceneRenderScope.Scene)
                        { AllowLargeData = true };
                    // The export provider pins and verifies the source extents again before writing.
                    // Provisional streaming slices and regional snapshots must never stand in for a whole scene.
                    var reuse = !renderLoadingActive && !sectionLoadingActive && !regionsLoadingActive &&
                        ReferenceEquals(current, renderSnapshot) && ReferenceEquals(section, loaded) &&
                        lastSuccessfulSceneRenderRequest is { } last && ReferenceEquals(last.Section, loaded) &&
                        last.Scope == request.Scope && last.BranchInstance == request.BranchInstance &&
                        last.MaximumPreviewDimension == request.MaximumPreviewDimension && last.AllowLargeData &&
                        current.Revision == session?.Revision && current.Revision == loaded.Result.Revision &&
                        ReferenceEquals(current.MemoryBudget, lastSuccessfulRenderBudget) &&
                        current.SourceExtents.Count > 0 && !current.HasIncompleteMaterials &&
                        current.Coverage.OutsideOccurrences == 0 && current.Coverage.IncludedOccurrences == current.Occurrences.Count &&
                        current.Coverage.TestedOccurrences == current.Occurrences.Count;
                    AssetLoadDiagnostics.Cache("SceneExportResident", branch.Key, reuse);
                    if (!reuse)
                    {
                        full = await loader(request, progress, own.Token);
                        source = full;
                    }
                }
                var choices = ResolveGeometryExportChoices(source, selected, entireLoadedScene, allRegions, includeHidden, SceneViewport.IsOccurrenceVisible);
                var exportRequest = new SceneFbxExportRequest(choices, merge, placement, includeHidden)
                    { PreserveInstances = allRegions && !merge };
                FbxGeometryExportReport result;
                try { result = await provider(source, exportRequest, path, progress, own.Token); }
                catch (ArchiveException error) when (error.Code == "AssetMemoryLimit" && source.MemoryBudget.MaximumBytes < 2L * 1024 * 1024 * 1024)
                {
                    if (!await ConfirmLargeDataAsync("This export needs more than the current asset budget. Continue with a temporary 2 GiB allowance?", own.Token))
                        throw new OperationCanceledException(own.Token);
                    using var allowance = source.MemoryBudget.AllowLargeSceneLoad();
                    result = await provider(source, exportRequest, path, progress, own.Token);
                }
                ShowExportNotices(result);
                RenderStatus.Text = result.Losses.Count == 0 ? "Exported" :
                    $"Exported · {result.Losses.Count:N0} notices in the Export tab";
                return result;
            }
            finally { full?.Dispose(); }
        }
    }

    private static RenderMeshSelection[] ResolveGeometryExportChoices(RenderAssetSnapshot source,
        IEnumerable<RenderMeshSelection> selection, bool entire, bool allRegions, bool includeHidden, Func<string, bool> isVisible)
    {
        if (source.IncompletePreviewReason is not null)
            throw new InvalidOperationException("The provisional scene preview is incomplete. Load a smaller verified region before exporting.");
        if (allRegions && source.HasSkippedGeometry)
            throw new InvalidOperationException("The full scene has skipped invalid geometry. Export the loaded valid geometry instead.");
        var selected = selection.ToArray();
        var occurrences = source.Occurrences.ToDictionary(occurrence => occurrence.Key, StringComparer.Ordinal);
        bool Eligible(RenderOccurrence occurrence) => includeHidden || occurrence.SourceVisible && (allRegions || isVisible(occurrence.Key));
        var choices = entire || allRegions
            ? source.Occurrences.Where(Eligible).Select(occurrence => new RenderMeshSelection(occurrence.Key)).ToArray()
            : selected.Where(item => occurrences.TryGetValue(item.OccurrenceKey, out var occurrence) && Eligible(occurrence)).ToArray();
        if (choices.Length > 0) return choices;
        if (source.Occurrences.Count == 0) throw new InvalidOperationException("No meshes are loaded.");
        if (entire || allRegions) throw new InvalidOperationException("No visible meshes to export. Enable Include hidden to include hidden meshes.");
        if (selected.Length == 0) throw new InvalidOperationException("Select a mesh to export.");
        if (!selected.Any(item => occurrences.ContainsKey(item.OccurrenceKey)))
            throw new InvalidOperationException("The selected meshes are no longer loaded. Select a mesh to export.");
        throw new InvalidOperationException("The selected meshes are hidden. Enable Include hidden to export them.");
    }
    private async void ExportSelection_Click(object sender, RoutedEventArgs e) => await PickExportAsync(false, false);
    private async void ExportLoadedScene_Click(object sender, RoutedEventArgs e) => await PickExportAsync(true, false);
    private async void ExportAllRegions_Click(object sender, RoutedEventArgs e) => await PickExportAsync(false, true);
    private async Task PickExportAsync(bool entire, bool allRegions)
    {
        try
        {
            if (transformPreviewBusy || SceneViewport.PreviewOccurrenceKey is not null) throw new InvalidOperationException("Reset the temporary transform preview before exporting.");
            if (!exportTask.IsCompleted) throw new InvalidOperationException("An export is already running.");
            if (GeometryExportProvider is null) throw new InvalidOperationException("FBX export is unavailable.");
            var source = renderSnapshot ?? throw new InvalidOperationException("Load a scene first.");
            bool includeHidden = IncludeHiddenExport.IsChecked == true;
            if (allRegions)
            {
                if (section is null || SelectedBranchIdentity is null) throw new InvalidOperationException("Select a scene branch.");
                if (RenderProvider is null) throw new InvalidOperationException("Scene loading is unavailable.");
            }
            else ResolveGeometryExportChoices(source, SceneViewport.SelectedMeshes, entire, false, includeHidden, SceneViewport.IsOccurrenceVisible);
            var dialog = new SaveFileDialog { Filter = "FBX model (*.fbx)|*.fbx", DefaultExt = ".fbx", FileName = entire || allRegions ? "Scene.fbx" : "Selection.fbx" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            await ExportGeometryAsync(dialog.FileName, entire, allRegions, MergeExport.IsChecked == true,
                ExportPlacement.SelectedIndex == 1 ? SceneExportPlacement.Centered : SceneExportPlacement.Scene, includeHidden);
        }
        catch (OperationCanceledException) { RenderStatus.Text = "Export cancelled"; }
        catch (Exception error) { RenderStatus.Text = error.Message; Advanced.Text = error.ToString(); AssetBudgetFailure?.Invoke(error); }
    }
}
