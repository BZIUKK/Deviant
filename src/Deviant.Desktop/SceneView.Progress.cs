using System.Windows;
using System.Windows.Threading;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public sealed record SceneActivityProgress(bool IsActive, string Stage, int Completed, int Total);

public partial class SceneView
{
    private CancellationTokenSource? automaticDiscoveryCancellation;
    private Task automaticDiscoveryTask = Task.CompletedTask;
    private long automaticDiscoveryGeneration;
    private bool automaticDiscoveryActive, batchDiscoveryActive, sectionLoadingActive, renderLoadingActive;
    private bool queryActive;
    private string renderLoadingStage = "Reading scene";
    private int renderLoadingCompleted, renderLoadingTotal;
    private bool renderLoadingTotalKnown;
    private string? activityTerminalStage;

    public event EventHandler<SceneActivityProgress>? ActivityProgressChanged;
    public SceneActivityProgress ActivityProgress { get; private set; } = new(false, "Ready", 0, 0);

    public bool IsDiscoveringAll => automaticDiscoveryActive;
    private bool IsStreamingSceneMaterials => SceneViewport?.IsStreamingMaterials == true;
    private bool HasPendingVisibleMaterials => IsStreamingSceneMaterials && !queriesSuspended &&
        SceneViewport.VisibleMaterialPartCount > SceneViewport.ResidentVisibleMaterialPartCount;
    private bool MaterialUploadIsForeground => HasPendingVisibleMaterials && !exportActive &&
        !renderLoadingActive && !regionsLoadingActive && !sectionLoadingActive && !scenePipelineActive;
    public bool IsLoading => schemaActive || sceneEventsActive || linkedScriptsActive || exportActive || queryActive || automaticDiscoveryActive || batchDiscoveryActive || sectionLoadingActive || renderLoadingActive || scenePipelineActive || regionsLoadingActive || HasPendingVisibleMaterials;

    private static bool IsMaterialActivityStage(string? stage) => stage is
        "Materials streaming" or "Materials paused" or "Materials incomplete" or "Visible materials limited by GPU memory" or
        "Reduced texture detail (GPU limit)";

    private string SettledActivityStage()
    {
        if (activityTerminalStage is { } terminal && !IsMaterialActivityStage(terminal)) return terminal;
        if (SceneViewport?.MaterialStreamingPaused == true) return "Materials paused";
        if (SceneViewport?.BudgetDeferredMaterialPartCount > 0) return "Visible materials limited by GPU memory";
        if (renderSnapshot?.IncompletePreviewReason is not null) return "Asset memory limit reached";
        if (renderSnapshot?.HasSkippedGeometry == true) return "Geometry incomplete";
        if (HasIncompleteRenderedMaterials) return "Materials incomplete";
        if (SceneViewport?.ReducedMaterialPartCount > 0) return "Reduced texture detail (GPU limit)";
        return "Ready";
    }

    private void UpdateMaterialStreamingActivity()
    {
        if (!renderLoadingActive && IsMaterialActivityStage(activityTerminalStage)) activityTerminalStage = null;
        UpdateRenderedCount();
        UpdateLoadingProgress();
    }

    public async Task DiscoverAllAsync(CancellationToken token = default)
    {
        var current = session;
        if (current is null) return;
        if (!automaticDiscoveryTask.IsCompleted)
        {
            await automaticDiscoveryTask.WaitAsync(token);
            return;
        }
        var own = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        automaticDiscoveryCancellation = own;
        var generation = ++automaticDiscoveryGeneration;
        var task = DiscoverAllCoreAsync(current, own, generation);
        automaticDiscoveryTask = task;
        try { await task; }
        finally
        {
            if (ReferenceEquals(automaticDiscoveryTask, task)) automaticDiscoveryTask = Task.CompletedTask;
            if (ReferenceEquals(automaticDiscoveryCancellation, own)) automaticDiscoveryCancellation = null;
            own.Dispose();
        }
    }

    private async Task DiscoverAllCoreAsync(ISceneCatalogSession current, CancellationTokenSource cancellation, long generation)
    {
        activityTerminalStage = null;
        automaticDiscoveryActive = true;
        DiscoverMore.IsEnabled = false;
        UpdateLoadingProgress();
        try
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, cancellation.Token);
            var first = current.Progress.Candidates == 0;
            while (first || current.Progress.HasMore)
            {
                first = false;
                cancellation.Token.ThrowIfCancellationRequested();
                if (generation != automaticDiscoveryGeneration || !ReferenceEquals(current, session)) return;
                var before = current.Progress;
                await DiscoverMoreAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (generation != automaticDiscoveryGeneration || !ReferenceEquals(current, session)) return;
                var after = current.Progress;
                if (after.Visited == before.Visited && after.Candidates == before.Candidates &&
                    after.Message is "Discovery failed" or "Cancelled") break;
                UpdateLoadingProgress();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == automaticDiscoveryGeneration) { Status.Text = "Discovery cancelled"; SetActivityTerminal("Cancelled"); }
        }
        catch { if (generation == automaticDiscoveryGeneration) SetActivityTerminal("Failed"); throw; }
        finally
        {
            if (generation == automaticDiscoveryGeneration)
            {
                automaticDiscoveryActive = false;
                DiscoverMore.IsEnabled = current.Progress.HasMore;
                UpdateLoadingProgress();
            }
        }
    }

    private void UpdateLoadingProgress()
    {
        if (SceneCount is null || SceneViewport is null || ViewportLoadingOverlay is null ||
            ViewportProcessing is null || ViewportLoadingProgress is null ||
            ViewportLoadingStage is null || ViewportLoadingCount is null) return;
        var discovery = session?.Progress;
        SceneCount.Text = discovery is null ? "" : $"{discovery.Available:N0} indexed";
        UpdateSceneActions();
        string stage;
        int completed, total;
        bool known;
        if (exportActive)
        {
            stage = exportProgress?.Stage ?? "Exporting FBX";
            completed = exportProgress?.Completed ?? 0;
            total = exportProgress?.Total ?? 0;
            known = total > 0;
        }
        else if(schemaActive){stage=particleIndexActive?"Finding particle emitters":cameraBankActive?"Indexing camera-system bank headers":"Indexing scene schema";completed=schemaProgress?.Visited??0;total=schemaProgress?.Total??0;known=total>0;}
        else if(sceneEventsActive){stage="Reading scene events";completed=total=0;known=false;}
        else if(linkedScriptsActive){stage=linkedProgress?.Stage??"Indexing linked scripts";completed=linkedProgress?.Completed??0;total=linkedProgress?.Total??0;known=total>0;}
        else if (renderLoadingActive)
        {
            stage = renderLoadingStage; completed = renderLoadingCompleted; total = renderLoadingTotal;
            known = renderLoadingTotalKnown;
        }
        else if (regionsLoadingActive)
        {
            stage = "Finding regions"; completed = regionsCompleted; total = regionsTotal; known = total > 0;
        }
        else if (queryActive && !sectionLoadingActive && !scenePipelineActive && !HasPendingVisibleMaterials)
        {
            stage = "Searching scenes"; completed = total = 0; known = false;
        }
        else if (sectionLoadingActive || scenePipelineActive)
        {
            stage = "Reading scene"; completed = total = 0; known = false;
        }
        else if (MaterialUploadIsForeground)
        {
            stage = "Materials streaming";
            total = Math.Max(0, SceneViewport.VisibleMaterialPartCount);
            completed = Math.Clamp(SceneViewport.ResidentVisibleMaterialPartCount, 0, total);
            known = total > 0;
        }
        else
        {
            stage = "Discovering scenes"; completed = discovery?.Visited ?? 0; total = discovery?.Candidates ?? 0; known = total > 0;
        }
        if (!IsLoading)
        {
            stage = SettledActivityStage(); cancellingActivity = false;
            if (IsMaterialActivityStage(stage))
            {
                total = Math.Max(0, SceneViewport.VisibleMaterialPartCount);
                completed = Math.Clamp(SceneViewport.ResidentVisibleMaterialPartCount, 0, total);
                known = total > 0;
            }
            else { completed = total = 0; known = false; }
        }
        else if (exportActive && exportCancellation?.IsCancellationRequested == true)
        { stage = "Cancelling export…"; completed = 0; known = false; }
        else if (cancellingActivity) { stage = "Cancelling…"; known = false; }
        else if (largeLoadDecision is not null) { stage = exportActive ? "Confirm export" : TopContinueLoad.Content + " this scene?"; }
        var update = new SceneActivityProgress(IsLoading, stage, completed, known ? total : 0);
        var needsMaterials = HasPendingVisibleMaterials;
        var viewportLoading = sectionLoadingActive || renderLoadingActive || scenePipelineActive || regionsLoadingActive || needsMaterials;
        var hasGeometry = SceneViewport.HasVisibleGeometry;
        ViewportLoadingOverlay.Visibility = viewportLoading || largeLoadDecision is not null ? Visibility.Visible : Visibility.Collapsed;
        ViewportLoadingOverlay.IsHitTestVisible = largeLoadDecision is not null;
        SceneViewport.IsEnabled = !viewportLoading || hasGeometry;
        var showAnimation = viewportLoading && largeLoadDecision is null;
        ViewportProcessing.IsActive = showAnimation;
        ViewportProcessing.Visibility = showAnimation ? Visibility.Visible : Visibility.Collapsed;
        ViewportLoadingProgress.Visibility = largeLoadDecision is null ? Visibility.Visible : Visibility.Collapsed;
        ViewportLoadingProgress.IsIndeterminate = viewportLoading && !known;
        ViewportLoadingProgress.Maximum = Math.Max(1, update.Total);
        ViewportLoadingProgress.Value = Math.Clamp(completed, 0, Math.Max(1, update.Total));
        ViewportLoadingStage.Text = stage;
        ViewportLoadingCount.Text = known ? $"{completed:N0} / {total:N0}" : "";
        ViewportLoadingCount.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        if (ActivityProgress != update)
        {
            ActivityProgress = update;
            ActivityProgressChanged?.Invoke(this, update);
        }
    }

    internal void NoteRenderEviction(string reason)
    {
        Status.Text = reason;
        SetActivityTerminal(reason);
    }

    private void SetActivityTerminal(string stage)
    {
        activityTerminalStage = stage;
        if (!IsLoading) UpdateLoadingProgress();
    }

    private static bool CanRestartWithLargerLimit(ArchiveException error) =>
        IsLargeWorkloadLimit(error.Code) &&
        (error.Code != "AssetMemoryLimit" ||
        error.Data["MemoryAdmission"] is AssetMemoryAdmission admission &&
        admission.MaximumBytes < 2L * 1024 * 1024 * 1024 &&
        admission.RequestedBytes <= 2L * 1024 * 1024 * 1024 - admission.UsedBytes);

    private static bool IsLargeWorkloadLimit(string code) => code is
        "AssetMemoryLimit" or "SceneLargeBranch" or "SceneGraphLimit" or "SceneInstanceLimit" or
        "ModelSelectionLimit" or "SceneVerificationLimit" or
        "NativeContainerLimit" or "NativePayloadLimit";

    private void UpdateRenderLoadingProgress(RenderLoadProgress progress)
    {
        if (!renderLoadingActive) { UpdateMaterialStreamingActivity(); return; }
        renderLoadingStage = progress.Stage switch
        {
            "Metadata" => "Reading scene",
            "Geometry" => "Loading geometry",
            "Materials" => "Loading materials",
            "Textures" => "Loading textures",
            "Loading" => "Uploading",
            "Ready" => "Finishing",
            _ => progress.Stage
        };
        renderLoadingCompleted = progress.Completed;
        renderLoadingTotal = progress.Total;
        renderLoadingTotalKnown = progress.Total > 0 && progress.Stage != "Metadata";
        UpdateLoadingProgress();
    }
}
