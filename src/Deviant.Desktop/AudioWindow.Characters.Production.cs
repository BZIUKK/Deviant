using Deviant.Assets;
using Deviant.Browser;
using System.Windows.Threading;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private CharacterCatalogSession? productionCharacters;
    private CharacterCatalogAssetPage? characterAssetPage;
    private CharacterCatalogAssetPage? characterVariantPage;
    private CharacterCatalogSession? characterProvidersOwner;
    private AssetMemoryBudget.Reservation? characterFocusReservation;
    private IReadOnlyList<AssetDescriptor> characterFocusDescriptors = [];
    private long characterResultsRefreshGeneration;
    private int nextCharacterCatalogIndex;
    private readonly HashSet<int> inventoriedCharacterCatalogs = [];
    private IReadOnlyList<int>? characterPriority;
    private const int CharacterResultsPageSize = 200;
    private long characterResultsOffset;
    private long? characterPageBoundary;
    private CancellationTokenSource? modelSearchPreparation;
    private bool modelSearchPrepared;
    private readonly DispatcherTimer characterSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };

    private void InitializeProductionCharacterSearch()
    {
        charactersView.BrowserQueryChanged += async (_, _) =>
        {
            characterSearchTimer.Stop();
            characterResultsOffset = 0;
            characterPageBoundary = null;
            if (currentView == "characters") await ShowCharactersCoreAsync(CancellationToken.None);
        };
        charactersView.VariantProviderAsync = async (descriptor, token) =>
        {
            var key = descriptor.Metadata.GetValueOrDefault("character.key") ?? descriptor.Metadata.GetValueOrDefault("character.candidate-key");
            if (key is null || productionCharacters is not { } catalog) return [descriptor];
            var result = await catalog.QueryPreparedPageAsync(new(Family: "character-model", Sort: AssetSort.Name, Limit: 512)
                { CharacterGroup = key, ModelNameProfile = catalog.NameProfile, MaximumCatalogRow = characterPageBoundary }, true, token);
            if (token.IsCancellationRequested || !ReferenceEquals(catalog, productionCharacters))
            { result.Page.Dispose(); token.ThrowIfCancellationRequested(); return []; }
            characterVariantPage?.Dispose(); characterVariantPage = result.Page;
            return result.Page.Assets;
        };
        charactersView.SelectedResourceChanged += (_, _) =>
        {
            if (charactersView.SelectedDescriptor is null) { characterVariantPage?.Dispose(); characterVariantPage = null; }
            RefreshCharacterFocusRetention();
        };
        charactersView.RefreshResultsRequested += async (_, _) =>
        {
            if (currentView != "characters" || !IsWorkspaceValidated || session is not { } owner ||
                productionCharacters is not { } catalog) return;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(navigationCancellation.Token,
                characterCatalogCancellation?.Token ?? CancellationToken.None);
            var query = CurrentCharacterResultsQuery();
            var task = PublishCharacterResultsAsync(owner, catalog, query, navigationGeneration,
                characterCatalogGeneration, refreshBoundary: true, cancellation.Token);
            characterCatalogTasks.Add(task);
            try { await task; }
            catch (OperationCanceledException) { }
            catch (Exception error) { NavigationError(error); }
            finally { characterCatalogTasks.Remove(task); }
        };
        charactersView.SearchRequested += (_, _) =>
        {
            if (characterCatalogProviderConfigured || currentView != "characters") return;
            // Invalidate in-flight pages immediately, including during the debounce.
            ++characterResultsRefreshGeneration;
            characterSearchTimer.Stop(); characterSearchTimer.Start();
            characterCatalogCancellation?.Cancel();
            characterResultsOffset = 0;
            characterPageBoundary = null;
        };
        charactersView.PageRequested += async direction =>
        {
            if (characterCatalogProviderConfigured || currentView != "characters" || !IsWorkspaceValidated) return;
            if (characterSearchTimer.IsEnabled) return;
            characterResultsOffset = Math.Max(0, characterResultsOffset + direction * CharacterResultsPageSize);
            try { await ShowCharactersAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { NavigationError(error); }
        };
        characterSearchTimer.Tick += async (_, _) =>
        {
            characterSearchTimer.Stop();
            if (characterCatalogProviderConfigured || currentView != "characters" || !IsWorkspaceValidated) return;
            try { await ShowCharactersAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { NavigationError(error); }
        };
    }

    public CharacterCatalogSession? CharacterCatalog => productionCharacters;

    private CharacterCatalogSession EnsureProductionCharacters(AudioExplorerSession owner)
    {
        if (productionCharacters is { } existing)
        {
            if (!ReferenceEquals(existing.Snapshot, owner.Snapshot)) throw new InvalidOperationException("The model catalog belongs to another workspace.");
            return existing;
        }
        var references = EnsureSharedCatalogReferences(owner);
        var budget = renderMemoryBudget ?? throw new InvalidOperationException("The asset session is unavailable.");
        return productionCharacters = new(owner.Snapshot, references, budget, aliases, catalogFeatureStoreLease!.Store,
            options: new(MaximumCatalogsPerBatch: 16));
    }

    private async Task LoadProductionCharactersAsync(AudioExplorerSession owner, long navigation,
        long generation, bool indexMore, ResourceIdentity? requestedIdentity, CancellationToken token)
    {
        var priorPageBoundary = characterPageBoundary;
        var priorPage = characterAssetPage;
        bool published = false;
        try
        {
            var catalog = EnsureProductionCharacters(owner);
            if (!ReferenceEquals(characterProvidersOwner, catalog))
            {
                CharacterBindingsProvider = ReadProductionCharacterBindingsAsync;
                CharacterModelProvider = ReadProductionCharacterModelAsync;
                charactersView.RigProvider = ReadProductionCharacterRigAsync;
                charactersView.PoseImportProvider = ImportProductionCharacterPoseAsync; charactersView.CompatibleClipProvider = LoadCompatibleClipAsync;
                characterProvidersOwner = catalog;
            }
            charactersView.ExportProvider ??= ExportProductionCharacterFbxAsync;
            var references = sharedCatalogReferences!;
            if (indexMore) characterIndexingCancelledByUser = false;
            if (indexMore) characterPageBoundary = null;
            if (requestedIdentity is not null) { characterResultsOffset = 0; characterPageBoundary = null; }
            var query = new AssetQuery(Search: requestedIdentity is null ? charactersView.SearchQuery : null,
                Offset: requestedIdentity is null ? characterResultsOffset : 0, Limit: CharacterResultsPageSize,
                Sort: charactersView.CatalogSort, Descending: charactersView.CatalogSortDescending,
                ExactKey: requestedIdentity?.Key);
            await catalogFeatureStoreLease!.Store.PrepareCharacterProjectionsAsync(token);
            await PublishPageAsync();
            if (requestedIdentity is null && IsCurrent() && !modelSearchPrepared && modelSearchPreparation is null && !characterIndexingCancelledByUser)
            {
                var preparation = PrepareModelSearchAsync(catalogFeatureStoreLease.Store);
                characterCatalogTasks.Add(preparation);
                _ = ObserveModelSearchAsync(preparation);
            }
            if (characterIndexingCancelledByUser)
            {
                charactersView.SetStatus("Indexing paused");
                return;
            }
            int total = references.CatalogIdentities.Count;
            if (requestedIdentity is null && !indexMore && inventoriedCharacterCatalogs.Count == 0)
            {
                var restored = await Task.Run(() => catalog.ReadInventoryCoverageAsync(token), token);
                token.ThrowIfCancellationRequested();
                if (!IsCurrent()) return;
                inventoriedCharacterCatalogs.UnionWith(restored);
                if (inventoriedCharacterCatalogs.Count == total)
                {
                    nextCharacterCatalogIndex = total;
                    charactersView.SetStatus($"{total:N0} of {total:N0} groups indexed");
                    return;
                }
            }
            var attemptedCatalogs = new HashSet<int>(inventoriedCharacterCatalogs);
            if (requestedIdentity is null && !charactersView.ShowsModels && characterPriority is null &&
                attemptedCatalogs.Count < total)
            {
                charactersView.SetIndexingState(true, true);
                charactersView.SetStatus("Locating rigged models…");
                characterCatalogActivity = new(true, "Locating rigged models");
                RefreshActivity();
                IReadOnlyList<int> priority;
                try { priority = await Task.Run(() => catalog.GetCharacterPriorityAsync(token), token); }
                catch (Deviant.Core.ArchiveException error) when (error.Code == "AssetMemoryLimit")
                {
                    // Optional read-ahead must not prevent the sequential inventory.
                    priority = [];
                }
                token.ThrowIfCancellationRequested();
                if (!IsCurrent()) return;
                characterPriority = priority;
            }
            var queue = new Queue<int>(charactersView.ShowsModels ? [] : characterPriority ?? []);
            int NextCatalog()
            {
                while (queue.TryPeek(out int index))
                {
                    if (!attemptedCatalogs.Contains(index)) return index;
                    queue.Dequeue();
                }
                return FirstUncoveredCharacterCatalog(references, attemptedCatalogs);
            }
            nextCharacterCatalogIndex = NextCatalog();
            int failedCatalogs = 0;
            var lastPublication = System.Diagnostics.Stopwatch.StartNew();
            charactersView.SetIndexingState(true, requestedIdentity is null && nextCharacterCatalogIndex < references.CatalogIdentities.Count);
            while (requestedIdentity is null && nextCharacterCatalogIndex < references.CatalogIdentities.Count)
            {
                token.ThrowIfCancellationRequested();
                var catalogIndex = nextCharacterCatalogIndex;
                bool priorityPass = queue.Count > 0;
                var batchSize = 1;
                while (!priorityPass && batchSize < 16 && catalogIndex + batchSize < total &&
                    !attemptedCatalogs.Contains(catalogIndex + batchSize)) batchSize++;
                string phase = priorityPass ? "Checking rigged models" : "Indexing names";
                int checkedGroups = attemptedCatalogs.Count;
                charactersView.SetStatus($"{phase} · {checkedGroups:N0} of {total:N0} groups checked");
                characterCatalogActivity = new(true, phase, checkedGroups, total);
                RefreshActivity();
                try
                {
                    using var batch = await Task.Run(() => catalog.InventoryNextBatchAsync(catalogIndex, batchSize, token: token), token);
                    token.ThrowIfCancellationRequested();
                    if (!IsCurrent()) return;
                    if (batch.NextCatalogIndex <= catalogIndex)
                        throw new System.IO.InvalidDataException("The model catalog did not advance.");
                    var checkpointedCatalogs = batch.CheckpointedCatalogs.ToHashSet();
                    for (var index = catalogIndex; index < batch.NextCatalogIndex; index++)
                    {
                        attemptedCatalogs.Add(index);
                        if (checkpointedCatalogs.Contains(references.CatalogIdentities[index]))
                            inventoriedCharacterCatalogs.Add(index);
                        else
                            failedCatalogs++;
                    }
                    nextCharacterCatalogIndex = NextCatalog();
                    bool foundName = batch.Models.Any(model => model.Descriptor.Metadata.ContainsKey("character.key") ||
                        model.Descriptor.Metadata.ContainsKey("character.candidate-key"));
                    if ((!published || lastPublication.ElapsedMilliseconds >= 1000 ||
                        foundName && !charactersView.ShowsModels && (characterAssetPage?.Assets.Count == 0 ||
                            lastPublication.ElapsedMilliseconds >= 150)) && characterResultsOffset == 0)
                    {
                        characterPageBoundary = null;
                        await PublishPageAsync();
                        lastPublication.Restart();
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && IsCurrent())
                {
                    await catalog.WaitForForegroundSelectionsAsync(token);
                }
                catch (Exception error) when (error is Deviant.Core.ArchiveException archive && !archive.Code.EndsWith("SourceChanged", StringComparison.Ordinal) ||
                    error is System.IO.InvalidDataException or System.Text.Json.JsonException)
                {
                    System.Diagnostics.Trace.TraceError(error.ToString());
                    if (!attemptedCatalogs.Add(catalogIndex)) throw;
                    failedCatalogs++;
                    nextCharacterCatalogIndex = NextCatalog();
                }
            }
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            nextCharacterCatalogIndex = FirstUncoveredCharacterCatalog(references, attemptedCatalogs);
            if (!published || characterResultsOffset == 0)
            { characterPageBoundary = null; await PublishPageAsync(); }
            charactersView.SetStatus($"{attemptedCatalogs.Count:N0} of {references.CatalogIdentities.Count:N0} groups checked" +
                (failedCatalogs == 0 ? "" : $" · {failedCatalogs:N0} groups unavailable"));

            async Task PublishPageAsync()
            {
                published |= await PublishCharacterResultsAsync(owner, catalog, query, navigation, generation,
                    refreshBoundary: false, token);
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent() && !characterSearchTimer.IsEnabled)
            {
                if (!published && ReferenceEquals(characterAssetPage, priorPage)) characterPageBoundary = priorPageBoundary;
                charactersView.SetStatus("Indexing cancelled");
            }
        }
        catch (Exception error) { Deviant.Assets.WorkflowDiagnostics.Failure("Characters.Load", error); System.Diagnostics.Trace.TraceError(error.ToString()); if (IsCurrent()) charactersView.SetStatus(error.Message); }
        finally
        {
            if (IsCurrent()) charactersView.SetIndexingState(true, false, characterIndexingCancelledByUser);
        }
        bool IsCurrent() => !closingInProgress && workspaceTransitionDepth == 0 && ReferenceEquals(owner, session) &&
            navigation == navigationGeneration && generation == characterCatalogGeneration && currentView == "characters";
    }

    private async Task PrepareModelSearchAsync(Deviant.Catalog.FeatureStore store)
    {
        using var own = CancellationTokenSource.CreateLinkedTokenSource(navigationCancellation.Token);
        modelSearchPreparation = own;
        try
        {
            await store.PrepareModelSearchIndexAsync(own.Token);
            modelSearchPrepared = true;
        }
        catch (OperationCanceledException) when (own.IsCancellationRequested) { }
        catch (Exception error) { WorkflowDiagnostics.Failure("Characters.SearchIndex", error); }
        finally { modelSearchPreparation = null; }
    }

    private async Task ObserveModelSearchAsync(Task preparation)
    {
        try { await preparation; }
        finally { characterCatalogTasks.Remove(preparation); RefreshActivity(); }
    }

    private AssetQuery CurrentCharacterResultsQuery() => new(Search: charactersView.SearchQuery,
        Offset: characterResultsOffset, Limit: CharacterResultsPageSize, Sort: charactersView.CatalogSort,
        Descending: charactersView.CatalogSortDescending);

    private async Task<bool> PublishCharacterResultsAsync(AudioExplorerSession owner, CharacterCatalogSession catalog,
        AssetQuery query, long navigation, long generation, bool refreshBoundary, CancellationToken token)
    {
        var refresh = ++characterResultsRefreshGeneration;
        var store = catalogFeatureStoreLease!.Store;
        var boundary = refreshBoundary || characterPageBoundary is null
            ? await store.CaptureCharacterPageBoundaryAsync(token) : characterPageBoundary.Value;
        var bounded = query with { Family = "character-model", ModelNameProfile = catalog.NameProfile, MaximumCatalogRow = boundary };
        while (true)
        {
            var result = await catalog.QueryPreparedPageAsync(bounded, charactersView.ShowsModels || query.ExactKey is not null, token);
            CharacterCatalogAssetPage? page = result.Page;
            try
            {
                token.ThrowIfCancellationRequested();
                if (closingInProgress || workspaceTransitionDepth != 0 || !ReferenceEquals(owner, session) ||
                    !ReferenceEquals(catalog, productionCharacters) || navigation != navigationGeneration ||
                    generation != characterCatalogGeneration || refresh != characterResultsRefreshGeneration ||
                    currentView != "characters") return false;
                if (bounded.Offset > 0 && bounded.Offset >= result.Total)
                {
                    bounded = bounded with { Offset = Math.Max(0, ((result.Total - 1) / CharacterResultsPageSize) * CharacterResultsPageSize) };
                    continue;
                }
                RefreshCharacterFocusRetention();
                characterResultsOffset = bounded.Offset;
                characterPageBoundary = boundary;
                charactersView.SetEntries(page.Assets, catalog.Revision, preserveSearch: true, preserveSelection: true);
                charactersView.SetResultPage(bounded.Offset, page.Assets.Count, result.Total);
                var oldPage = characterAssetPage; characterAssetPage = page; page = null; oldPage?.Dispose();
                return true;
            }
            finally { page?.Dispose(); }
        }
    }

    private void RefreshCharacterFocusRetention()
    {
        var focused = charactersView.FocusDescriptors;
        if (focused.Count == characterFocusDescriptors.Count &&
            focused.Zip(characterFocusDescriptors).All(pair => ReferenceEquals(pair.First, pair.Second))) return;
        var bytes = focused.Sum(descriptor => checked(4096L + descriptor.Extents.Count * 512L +
            (descriptor.Label.Length + (descriptor.SearchTerms?.Length ?? 0) + (descriptor.LookupKey?.Length ?? 0) +
             descriptor.Names.Sum(name => name.Text.Length + name.Source.Length) +
             descriptor.Metadata.Sum(pair => pair.Key.Length + pair.Value.Length)) * 8L));
        var reservation = bytes > 0 ? renderMemoryBudget?.Reserve(bytes, "focused character descriptors") : null;
        characterFocusReservation?.Dispose();
        characterFocusReservation = reservation;
        characterFocusDescriptors = focused;
    }

    private async Task<(IReadOnlyList<CharacterModelBindingResult> Bindings, IDisposable Retention)> ReadProductionCharacterBindingsAsync(
        AssetDescriptor selected, AssetMemoryBudget budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var catalog = productionCharacters ?? throw new InvalidOperationException("The model catalog is unavailable.");
        if (!ReferenceEquals(budget, renderMemoryBudget)) throw new InvalidOperationException("The model budget changed.");
        var snapshot = await Task.Run(() => catalog.HaveModelEntryForSelectionAsync(selected.Identity, selected.Revision, token), token)
            ?? throw new InvalidOperationException("The model details are unavailable.");
        return (snapshot.Entry.Bindings, snapshot);
    }

    private async Task<RenderAssetSnapshot> ReadProductionCharacterModelAsync(AssetDescriptor selected,
        AssetMemoryBudget budget, CancellationToken token)
    {
        var owner = session ?? throw new InvalidOperationException("Open an archive first.");
        var binding = charactersView.ModelBinding ?? throw new InvalidOperationException("Choose a resource group.");
        var detail = charactersView.SelectedModelLod ?? throw new InvalidOperationException("Choose a detail level.");
        var selection = detail.Selection ?? throw new InvalidOperationException("The selected detail is unavailable.");
        if (binding.SelectedIdentity != selected.Identity || binding.Revision != selected.Revision || !ReferenceEquals(budget, renderMemoryBudget))
            throw new InvalidOperationException("The model selection changed.");
        if (HasCurrentCharacterPose(selected, binding, detail))
        {
            using var pose = characterPoseOwner!.AcquireLease();
            return await ReadPosedCharacterModelAsync(owner, selected, binding, detail, pose, budget, token);
        }
        await EnsureSceneRendererAsync(token);
        var models = nativeModels ?? throw new InvalidOperationException("The model loader is unavailable.");
        return await WithCharacterContainerAsync(owner, binding, budget, async (container, cancellation) =>
        {
            if (binding.Rig is not { MatrixCount: > 0 })
                return await models.LoadSnapshotAsync(container, binding.CatalogIdentity, [selection], token: cancellation);
            using var rig = await AcquireCharacterRigAsync(container, binding, cancellation);
            return await models.LoadSnapshotAsync(container, binding.CatalogIdentity, [selection], token: cancellation, bindRig: rig);
        }, token);
    }

    private async Task ClearProductionCharactersAsync()
    {
        ++characterResultsRefreshGeneration;
        characterFocusReservation?.Dispose(); characterFocusReservation = null;
        characterFocusDescriptors = [];
        characterProvidersOwner = null;
        characterAssetPage?.Dispose(); characterAssetPage = null;
        characterVariantPage?.Dispose(); characterVariantPage = null;
        characterSearchTimer.Stop();
        var catalog = productionCharacters; productionCharacters = null;
        nextCharacterCatalogIndex = 0;
        characterIndexingCancelledByUser = false;
        modelSearchPrepared = false;
        inventoriedCharacterCatalogs.Clear();
        characterPriority = null;
        characterCoverageRestoreCursor = 0;
        coveredCharacterCatalogs.Clear();
        characterCoverageRetention?.Dispose(); characterCoverageRetention = null;
        characterResultsOffset = 0;
        characterPageBoundary = null;
        charactersView.SetIndexingState(false, false);
        if (catalog is not null) await catalog.DisposeAsync();
    }
}
