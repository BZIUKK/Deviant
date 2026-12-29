using System.Windows;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly AssetModelView modelView = new();
    private AssetViewportService? viewportService;
    private AssetMemoryBudget? renderMemoryBudget;
    private NativeModelSession? nativeModels;
    private SceneRenderSession? sceneRenderer;
    private bool loadingRenderDependencies;
    private SceneRenderViewState? sceneReturnState;
    private RenderAssetSnapshot? parkedScene;
    private System.Windows.Threading.DispatcherTimer? parkedSceneTimer;
    private string? sceneEvictionReason;
    private Task sceneNavigationDrain = Task.CompletedTask;
    private WorkspacePreparationScheduler? workspacePreparation;
    private WorkspacePreparationScheduler EnsureWorkspacePreparation() => workspacePreparation ??= new();
    private int renderForegroundWork;
    private IDisposable? textureForegroundPause;
    private IDisposable BeginRenderForeground()
    {
        renderForegroundWork++; RefreshForegroundDiscoveryPause();
        return new RenderForegroundLease(this, EnsureWorkspacePreparation().EnterForeground());
    }
    private void RefreshForegroundDiscoveryPause()
    { if (renderForegroundWork > 0 && textureForegroundPause is null && textureCatalogs is not null) textureForegroundPause = textureCatalogs.PauseBackgroundDiscovery(); }
    private sealed class RenderForegroundLease(AudioWindow owner, IDisposable scheduler) : IDisposable
    {
        private AudioWindow? owner = owner;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref owner, null); if (current is null) return;
            if (--current.renderForegroundWork == 0) { current.textureForegroundPause?.Dispose(); current.textureForegroundPause = null; }
            scheduler.Dispose();
        }
    }

    public AssetModelView ModelBrowser => modelView;
    public NativeModelSession? ModelSession => nativeModels;
    public AssetMemoryBudget? RenderMemoryBudget => renderMemoryBudget;
    public AssetViewportService? ViewportService => viewportService;

    private void InitializeSceneRendering()
    {
        sceneView.AssetBudgetFailure = OfferAssetBudgetChange;
        sceneView.LinkedScriptBudgetProvider=()=>renderMemoryBudget??=new();
        sceneView.OpenLinkedScriptProvider=OpenSceneLinkedScriptAsync;
        sceneView.OpenLinkedCutsceneProvider=OpenSceneLinkedCutsceneAsync;
        sceneView.RenderProvider = LoadRenderedSceneAsync;
        sceneView.StreamingRenderProvider = LoadStreamedSceneAsync;
        sceneView.ResidentVerifier = (source, token) => VerifyResidentSceneAsync(source, token, requireIdle: false);
        sceneView.ForegroundWorkProvider = BeginRenderForeground;
        sceneView.BackgroundDrainProvider = token => workspacePreparation?.DrainAsync(token) ?? Task.CompletedTask;
        PreviewMouseDown += (_, _) => workspacePreparation?.NotifyActivity();
        PreviewKeyDown += (_, _) => workspacePreparation?.NotifyActivity();
        PreviewMouseWheel += (_, _) => workspacePreparation?.NotifyActivity();
        sceneView.RegionProviderWithLargeData = DescribeSceneRegionsAsync;
        sceneView.ModelPreviewProvider = ShowModelAsync;
        sceneView.GeometryExportProvider = ExportSceneFbxAsync;
        sceneView.TexturePreviewProvider = OpenRenderedTextureAsync;
        sceneView.LightingTexturePreviewProvider = OpenRenderedTextureAsync;
        modelView.TexturePreviewProvider = OpenRenderedTextureAsync;
        modelView.BackRequested += async (_, _) =>
        {
            try
            {
                if (currentView == "characters") DismissCharacterPreview();
                else await BackToSceneAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { NavigationError(error); }
        };
    }

    private Task<AssetViewportService>? viewportCreation;

    private async Task EnsureViewportServiceAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (closingInProgress) throw new OperationCanceledException(token);
        if (viewportService is null)
        {
            var pending = viewportCreation ??= AssetViewportService.CreateAsync(Dispatcher);
            try
            {
                var created = await pending.WaitAsync(token);
                if (closingInProgress) throw new OperationCanceledException(token);
                viewportService ??= created;
            }
            finally
            {
                if (ReferenceEquals(viewportCreation, pending) && (pending.IsFaulted || viewportService is not null))
                    viewportCreation = null;
            }
        }
        token.ThrowIfCancellationRequested();
        using var timing = AssetLoadDiagnostics.Measure("ViewportInitialize");
        viewportService.SetGpuMaximum(cache.GraphicsMaximumMiB * 1048576L);
        viewportService.ConfigureShaderBytecodeCache(cache);
        sceneView.SetViewportService(viewportService);
        modelView.SetViewportService(viewportService);
    }

    private async Task<RenderAssetSnapshot> LoadRenderedSceneAsync(SceneRenderRequest request,
        IProgress<RenderLoadProgress>? progress, CancellationToken token)
    {
        var renderer = await EnsureSceneRendererAsync(token);
        await EnsureViewportServiceAsync(token);
        return await renderer.LoadAsync(request, progress, token);
    }

    private async Task<RenderAssetSnapshot> LoadStreamedSceneAsync(SceneRenderRequest request,
        IProgress<RenderLoadProgress>? progress, Func<RenderAssetSnapshot, CancellationToken, Task> publish, CancellationToken token)
    {
        var renderer = await EnsureSceneRendererAsync(token);
        await EnsureViewportServiceAsync(token);
        return await renderer.LoadAsync(request, progress, token, publish);
    }

    private async Task<SceneRegionDiscovery> DescribeSceneRegionsAsync(SceneLoadedSection section, bool allowLargeData,
        IProgress<RenderLoadProgress>? progress, CancellationToken token)
    {
        var renderer = await EnsureSceneRendererAsync(token);
        return await renderer.DescribeRegionsAsync(section, progress, token, allowLargeData);
    }

    private async Task<SceneRenderSession> EnsureSceneRendererAsync(CancellationToken token)
    {
        using var timing = AssetLoadDiagnostics.Measure("SceneDependencies");
        var current = session ?? throw new InvalidOperationException("Open an archive first.");
        loadingRenderDependencies = true;
        try { await EnsureNativeTextureSourceAsync(current, token); }
        finally { loadingRenderDependencies = false; }
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(current, session) || closingInProgress) throw new OperationCanceledException(token);
        var textures = textureNative ?? throw new InvalidOperationException("Textures are unavailable.");
        if (nativeModels is null || !ReferenceEquals(nativeModels.Textures, textures))
        {
            renderMemoryBudget ??= new();
            nativeModels = new(textures, renderMemoryBudget, cache);
            sceneRenderer = new(current.Snapshot, nativeModels, renderMemoryBudget, cache, EnsureWorkspacePreparation());
        }
        return sceneRenderer!;
    }

    public async Task ShowModelAsync(RenderAssetSnapshot source, RenderOccurrence occurrence, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var current = session ?? throw new InvalidOperationException("Open an archive first.");
        if (source.Revision != new SourceRevision(current.Snapshot.IndexContentId, current.Snapshot.PhysicalSourceStamp))
            throw new ArchiveException("SourceChanged", "The model belongs to another archive revision.");
        var navigation = BeginNavigation();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, navigation.Token);
        await sceneNavigationDrain.WaitAsync(linked.Token);
        bool capturedScene = CaptureSceneReturnState();
        await EnsureViewportServiceAsync(linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        ShowBrowse("model");
        if (ReferenceEquals(charactersView.PreviewContent.Content, modelView)) charactersView.ResetPreviewHost();
        ScenesHost.Content = modelView;
        await modelView.LoadAsync(source, occurrence, linked.Token);
        modelView.SetBackLabel("Back to scene");
        await sceneView.ClearRenderingAsync();
        if (capturedScene)
        {
            sceneEvictionReason = "Scene released for the selected model preview to free graphics and asset memory.";
            sceneView.NoteRenderEviction(sceneEvictionReason);
        }
    }

    public Task BackToSceneAsync() => BackToSceneAsync(CancellationToken.None);

    public async Task BackToSceneAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var navigation = BeginNavigation();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, navigation.Token);
        await ShowScenesAsync(linked.Token);
    }

    private Task OpenRenderedTextureAsync(RenderTexture texture, SourceRevision revision, CancellationToken token)
    {
        var selected = RenderTextureSelection.From(texture, revision, "Texture");
        var row = session?.Snapshot.FindRecord(selected.SourceIdentity.Ordinal);
        return OpenRenderedTextureAsync(selected with { Label = row is null ? "Texture" : $"Texture {row.Id:X8}" }, token);
    }

    private async Task OpenRenderedTextureAsync(RenderTextureSelection selection, CancellationToken token)
    {
        var current = session ?? throw new InvalidOperationException("Open an archive first.");
        if (selection.Revision != new SourceRevision(current.Snapshot.IndexContentId, current.Snapshot.PhysicalSourceStamp) ||
            selection.SourceIdentity.IndexContentId != selection.Revision.IndexContentId ||
            selection.CatalogIdentity.IndexContentId != selection.Revision.IndexContentId ||
            selection.NativeIdentity.IndexContentId != selection.Revision.IndexContentId)
            throw new ArchiveException("SourceChanged", "The texture belongs to another archive revision.");
        var navigation = BeginNavigation();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, navigation.Token);
        ShowBrowse("textures", selection);
        await sceneNavigationDrain.WaitAsync(linked.Token);
        await textureNavigationDrain.WaitAsync(linked.Token);
        await EnsureNativeTextureSourceAsync(current, linked.Token);
        if (!ReferenceEquals(current, session) || navigation.Generation != navigationGeneration) return;
        var budget = renderMemoryBudget ?? throw new InvalidOperationException("The asset session is unavailable.");
        await textureExplorer.LoadNativeSelectionAsync(textureNative ?? throw new InvalidOperationException("Textures are unavailable."),
            cache, selection.SourceIdentity, selection.NativeIdentity, selection.CatalogIdentity, budget, selection.Label, linked.Token);
        if (parkedScene is not null && textureExplorer.PreviewFailure?.Code == "AssetMemoryLimit" &&
            navigation.Generation == navigationGeneration && textureExplorer.SelectedIdentity == selection.SourceIdentity)
        {
            EvictParkedScene("Scene released to free asset memory for the texture preview.");
            await sceneNavigationDrain.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (navigation.Generation != navigationGeneration || textureExplorer.SelectedIdentity != selection.SourceIdentity) return;
            await textureExplorer.LoadNativeSelectionAsync(textureNative, cache, selection.SourceIdentity,
                selection.NativeIdentity, selection.CatalogIdentity, budget, selection.Label, linked.Token);
        }
        if (ReferenceEquals(current, session) && navigation.Generation == navigationGeneration && currentView == "textures")
            _ = TrackLibraryTask(AttachLinkedTextureCatalogsAsync(current, navigation.Generation, navigation.Token));
    }

    private async Task ClearSceneRenderingAsync()
    {
        await sceneNavigationDrain;
        if (!loadingRenderDependencies) ClearSceneReturnState();
        if (nativeModels is null && sceneRenderer is null && modelView.CurrentSnapshot is null && sceneView.CurrentRenderSnapshot is null) return;
        await modelView.UnloadAsync();
        if (!loadingRenderDependencies) await sceneView.ClearRenderingAsync();
        viewportService?.ReleaseUnusedResources();
        if (sceneRenderer is not null) await sceneRenderer.DisposeAsync();
        nativeModels = null; sceneRenderer = null;
        ScenesHost.Content = sceneView;
    }

    private async Task DisposeSceneRenderingAsync()
    {
        await ClearSceneRenderingAsync();
        if (workspacePreparation is { } preparation)
        { workspacePreparation = null; await preparation.DisposeAsync(); }
        await modelView.DisposeAsync();
        await sceneView.DisposeAsync();
        if (viewportCreation is { } pending)
        {
            try { viewportService ??= await pending; }
            catch (Exception error) { WorkflowDiagnostics.Failure("Viewport.Initialize", error); }
            finally { viewportCreation = null; }
        }
        viewportService?.Dispose(); viewportService = null;
    }

    private bool CaptureSceneReturnState()
    {
        var captured = sceneView.CaptureRenderState();
        if (captured is null) return false;
        var previous = sceneReturnState; sceneReturnState = captured; previous?.Dispose();
        return true;
    }

    private async Task<bool> VerifyResidentSceneAsync(RenderAssetSnapshot source, CancellationToken token, bool requireIdle = true)
    {
        if (sceneRenderer is not { } renderer || !ReferenceEquals(renderMemoryBudget, source.MemoryBudget) ||
            !sceneView.CanRetainScene(source, requireIdle)) return false;
        await renderer.VerifyResidentAsync(source, token);
        token.ThrowIfCancellationRequested();
        return ReferenceEquals(renderer, sceneRenderer) && sceneView.CanRetainScene(source, requireIdle);
    }

    private void ForgetParkedScene()
    {
        parkedSceneTimer?.Stop();
        parkedScene = null;
    }

    private void ClearSceneReturnState()
    {
        ForgetParkedScene();
        sceneReturnState?.Dispose(); sceneReturnState = null;
        sceneEvictionReason = null;
    }

    private void PauseSceneWorkForNavigation()
    {
        // A tab switch is not an unload request. Park one exact source, keep
        // its viewport and leases, and never restart a timeout on hidden tabs.
        if (parkedScene is { } resident && ReferenceEquals(resident, sceneView.CurrentRenderSnapshot))
        {
            sceneNavigationDrain = ReleaseSceneViewsAsync(sceneNavigationDrain, Task.CompletedTask, resident);
            TrackLibraryTask(sceneNavigationDrain);
            return;
        }
        ForgetParkedScene();
        try
        {
            if (sceneRenderer is not null && sceneView.CurrentRenderSnapshot is { } source &&
                sceneView.CanRetainScene(source, requireIdle: false))
            {
                parkedScene = source;
                parkedSceneTimer ??= new(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background,
                    CheckParkedScene, Dispatcher);
                parkedSceneTimer.Start();
            }
            else if (sceneView.CurrentRenderSnapshot is not null)
            {
                // Interrupted/invalid renders cannot be retained; preserve a
                // qualified camera/tree receipt where the remaining budget permits.
                sceneEvictionReason = "Scene released because its render was not ready to retain.";
                CaptureSceneReturnState();
            }
        }
        catch (Exception error) { WorkflowDiagnostics.Failure("Scene.Retention", error); }
        var suspended = sceneView.SuspendAsync(preserveView: parkedScene is not null);
        sceneNavigationDrain = ReleaseSceneViewsAsync(sceneNavigationDrain, suspended, parkedScene);
        TrackLibraryTask(sceneNavigationDrain);
    }

    private void CheckParkedScene(object? sender, EventArgs args)
    {
        if (parkedScene is not { } source || closingInProgress) { ForgetParkedScene(); return; }
        // No elapsed-time policy. Evict only when the actual configured
        // reservation limit no longer covers the resident assets/device.
        if (source.MemoryBudget.UsedBytes > source.MemoryBudget.MaximumBytes ||
            viewportService is { } service && service.GpuBytes > service.GpuLimitBytes)
            EvictParkedScene("Scene released to stay within the asset or graphics memory budget.");
    }

    private void EvictParkedScene(string reason)
    {
        if (parkedScene is null) return;
        try { CaptureSceneReturnState(); }
        catch (Exception error) { WorkflowDiagnostics.Failure("Scene.Retention", error); }
        ForgetParkedScene();
        sceneEvictionReason = reason;
        sceneView.NoteRenderEviction(reason);
        // The parked scene is background state. Do not close a currently
        // visible character/model preview when reclaiming its memory.
        sceneNavigationDrain = ReleaseSceneViewsAsync(sceneNavigationDrain, Task.CompletedTask, releaseModel: false);
        TrackLibraryTask(sceneNavigationDrain);
    }

    private async Task ReleaseSceneViewsAsync(Task previous, Task suspended, RenderAssetSnapshot? keep = null, bool releaseModel = true)
    {
        await previous; await suspended;
        if (releaseModel) await modelView.UnloadAsync();
        if (keep is not null && ReferenceEquals(keep, parkedScene) && ReferenceEquals(keep, sceneView.CurrentRenderSnapshot))
            return;
        await sceneView.ClearRenderingAsync();
        viewportService?.ReleaseUnusedResources();
        if (sceneRenderer is not null) await sceneRenderer.DisposeAsync();
        nativeModels = null; sceneRenderer = null;
    }

    private async Task<bool> ResumeParkedSceneAsync(long navigation, CancellationToken token)
    {
        if (parkedScene is not { } source) return false;
        parkedSceneTimer?.Stop();
        try
        {
            bool valid = await VerifyResidentSceneAsync(source, token, requireIdle: false);
            if (navigation != navigationGeneration || !ReferenceEquals(source, parkedScene) || closingInProgress)
            {
                if (ReferenceEquals(source, parkedScene) && !closingInProgress) parkedSceneTimer?.Start();
                return false;
            }
            if (valid)
            {
                ClearSceneReturnState();
                AssetLoadDiagnostics.Cache("SceneResidentReturn", source.Revision.IndexContentId, true);
                return true;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(source, parkedScene) && !closingInProgress) parkedSceneTimer?.Start();
            throw;
        }
        catch
        {
            if (ReferenceEquals(source, parkedScene) && navigation == navigationGeneration)
            {
                // A changed archive cannot use either the resident snapshot or
                // a saved render receipt. Drain and retire the exact renderer
                // and its source leases before reporting the source error.
                ClearSceneReturnState();
                sceneNavigationDrain = ReleaseSceneViewsAsync(sceneNavigationDrain, Task.CompletedTask);
                await sceneNavigationDrain;
            }
            throw;
        }
        EvictParkedScene("Scene released because its resident render is no longer valid.");
        await sceneNavigationDrain.WaitAsync(token);
        return false;
    }

    private async Task RestoreSceneReturnStateAsync(long navigation, AudioExplorerSession owner, CancellationToken token)
    {
        var state = sceneReturnState;
        if (sceneEvictionReason is { } reason)
        {
            StatusText.Text = reason + (state is null ? " Reload the scene to continue." : " Restoring the scene.");
            sceneView.NoteRenderEviction(reason);
        }
        if (state is null) return;
        if (state.Revision != new SourceRevision(owner.Snapshot.IndexContentId, owner.Snapshot.PhysicalSourceStamp))
        { ClearSceneReturnState(); throw new ArchiveException("SourceChanged", "The saved scene belongs to another archive revision."); }
        if (!ReferenceEquals(renderMemoryBudget, state.MemoryBudget))
            throw new InvalidOperationException("The scene memory budget changed. Reload the scene.");
        // Clearing GPU resources does not unload the scene catalog section.
        // Verify the exact source before reusing its hierarchy and branch choices.
        var section = sceneView.CurrentSection;
        if (section?.Descriptor.Identity == state.SectionIdentity && section.Result.Revision == state.Revision &&
            section.Result.Extents.Count > 0 && section.Result.Extents.All(extent => extent.PayloadSha256 is { Length: 64 }))
        {
            await Task.Run(async () =>
            {
                using var held = await new SourceExtentVerifier().AcquireAsync(owner.Snapshot, section.Result.Extents, token,
                    SourceExtentVerifier.MaximumBytes, SourceExtentVerifier.MaximumLargeExtentCount).ConfigureAwait(false);
                held.EnsureUnchanged();
            }, token);
            if (!ReferenceEquals(sceneView.CurrentSection, section)) return;
            AssetLoadDiagnostics.Cache("SceneSectionReturn", state.SectionIdentity.Key, true);
        }
        else await sceneView.LoadSceneStructureAsync(state.SectionIdentity, token);
        token.ThrowIfCancellationRequested();
        if (navigation != navigationGeneration || !ReferenceEquals(owner, session) || currentView != "scenes") return;
        await sceneView.RestoreRenderStateAsync(state, token);
        if (ReferenceEquals(sceneReturnState, state)) ClearSceneReturnState();
    }
}
