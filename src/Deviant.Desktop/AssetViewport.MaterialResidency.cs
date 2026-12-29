using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Deviant.Assets;
using Deviant.Browser;
using HelixToolkit.Maths;
using HelixToolkit.Wpf.SharpDX;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    private DispatcherTimer? materialResidencyTimer;
    private DispatcherTimer? memoryTimer;
    private long lastMaterialLimit;
    private CancellationTokenSource? materialResidencyCancellation;
    private RenderAssetSnapshot? materialResidencySource;
    private MaterialBinding[] materialBindings = [];
    private readonly HashSet<int> residentMaterialParts = [];
    private readonly List<IDisposable> residencyRetirements = [];
    private FrustumFrame? materialFrustum;
    private int materialResidencyDirty;
    private long materialPriorityGeneration;
    private long materialCursorGeneration = -1;
    private int materialResidencyCursor;
    private FrustumFrame? cursorFrame;
    private MaterialPartRank[]? materialOrder;
    private int[] visibleUses = [];
    private long lastCameraPriority;
    private DispatcherTimer? cameraPriorityTimer;
    private IDisposable? orderMemory;
    private int materialFramesPending;
    private bool materialResidencyRunning, materialResidencyPaused;
    private bool userPausedMaterials;
    private int materialDeviceGeneration;
    internal bool CanRetainScene(RenderAssetSnapshot source, bool requireIdle) =>
        !disposed && ReferenceEquals(materialResidencySource, source) && ReferenceEquals(snapshot, source) &&
        renderException is null && (!materialResidencyPaused || !requireIdle && userPausedMaterials) &&
        (!requireIdle || !IsStreamingMaterials && materialResidencyCancellation is null && loadGate.CurrentCount == 1) &&
        service is not null && materialDeviceGeneration == service.DeviceGeneration &&
        service.GpuBytes <= service.GpuLimitBytes && source.MemoryBudget.UsedBytes <= source.MemoryBudget.MaximumBytes;

    internal async Task PresentResidentSceneAsync(CancellationToken token)
    {
        MarkMaterialResidencyDirty();
        await WaitForFrameAsync(token);
    }
    private int visibleMaterialParts, residentVisibleMaterialParts, budgetDeferredMaterialParts;

    public bool IsStreamingMaterials => materialResidencySource is not null && !materialResidencyPaused &&
        (materialResidencyRunning || Volatile.Read(ref materialResidencyDirty) != 0);
    public bool MaterialStreamingPaused => materialResidencySource is not null && materialResidencyPaused;
    public int VisibleMaterialPartCount => visibleMaterialParts;
    public int ResidentVisibleMaterialPartCount => residentVisibleMaterialParts;
    public int BudgetDeferredMaterialPartCount => budgetDeferredMaterialParts;

    public void PauseMaterialStreaming()
        => StopMaterialUpdates(userRequested: false);

    internal void PauseMaterialUpdates()
    {
        if (IsStreamingMaterials) StopMaterialUpdates(userRequested: true);
    }

    private void StopMaterialUpdates(bool userRequested)
    {
        Dispatcher.VerifyAccess();
        if (materialResidencySource is null) return;
        userPausedMaterials = userRequested;
        materialResidencyPaused = true;
        cameraPriorityTimer?.Stop();
        memoryTimer?.Stop();
        materialResidencyTimer?.Stop(); materialResidencyCancellation?.Cancel();
        Volatile.Write(ref materialResidencyDirty, 0);
        MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool CanResumeMaterials(RenderAssetSnapshot source) =>
        !disposed && userPausedMaterials && MaterialStreamingPaused && renderException is null &&
        ReferenceEquals(source, snapshot) && ReferenceEquals(source, materialResidencySource) &&
        service is not null && materialDeviceGeneration == service.DeviceGeneration;

    internal bool MaterialUpdatesDraining => materialResidencyCancellation is not null;

    internal void ResumeMaterials(RenderAssetSnapshot source)
    {
        Dispatcher.VerifyAccess();
        if (!IsVisible || !IsLoaded || !CanResumeMaterials(source) || MaterialUpdatesDraining) return;
        materialResidencyPaused = userPausedMaterials = false;
        // A cancellation can land between advancing the cursor and binding a
        // material. Rank again from the current camera and keep resident parts.
        Volatile.Write(ref materialFrustum, null);
        materialCursorGeneration = -1;
        memoryTimer!.Start();
        MarkMaterialResidencyDirty();
        MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
    }

    public int DeferredMaterialPartCount => materialBindings.Count(binding => binding.Material is not null &&
        !residentMaterialParts.Contains(binding.Index));
    public int ResidentMaterialPartCount => residentMaterialParts.Count;
    public event EventHandler? MaterialResidencyChanged;

    private void InitializeMaterialResidency()
    {
        materialResidencyTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background,
            async (_, _) => await RefreshMaterialResidencyAsync(), Dispatcher);
        materialResidencyTimer.Stop();
        memoryTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => CheckMaterialPressure(), Dispatcher);
        memoryTimer.Stop();
        cameraPriorityTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        cameraPriorityTimer.Tick += (_, _) => PublishCameraPriority();
        RenderView.CameraChanged += (_, _) => QueueCameraPriority();
        RenderView.SizeChanged += (_, _) => MarkMaterialResidencyDirty();
        RenderView.OnRendered += (_, _) =>
        {
            if (Volatile.Read(ref materialResidencyDirty) != 0 && RenderView.RenderContext is { } context)
            {
                long requested = Volatile.Read(ref materialPriorityGeneration);
                if (Volatile.Read(ref materialFramesPending) > 0) Interlocked.Decrement(ref materialFramesPending);
                Volatile.Write(ref materialFrustum, new(context.BoundingFrustum, requested, context.ViewMatrixInv.Translation));
            }
        };
        Loaded += (_, _) =>
        {
            if (materialResidencySource is null || materialResidencyPaused) return;
            memoryTimer.Start();
            MarkMaterialResidencyDirty();
        };
        Unloaded += (_, _) => { cameraPriorityTimer.Stop(); memoryTimer.Stop(); materialResidencyTimer.Stop(); materialResidencyCancellation?.Cancel(); };
    }

    private void QueueCameraPriority()
    {
        if (materialResidencySource is null || materialResidencyPaused || !IsLoaded || !IsVisible) return;
        // Keep camera integration at the display rate. Give the current upload
        // batch a chance to finish and always sample the final camera position.
        var remaining = TimeSpan.FromMilliseconds(75) - Stopwatch.GetElapsedTime(lastCameraPriority);
        if (lastCameraPriority == 0 || remaining <= TimeSpan.Zero) PublishCameraPriority();
        else if (!cameraPriorityTimer!.IsEnabled)
        {
            cameraPriorityTimer.Interval = remaining;
            cameraPriorityTimer.Start();
        }
    }

    private void PublishCameraPriority()
    {
        cameraPriorityTimer!.Stop();
        lastCameraPriority = Stopwatch.GetTimestamp();
        MarkMaterialResidencyDirty();
    }

    private void CheckMaterialPressure()
    {
        if (disposed || service is null || materialResidencySource is null || materialResidencyPaused ||
            !IsVisible || materialResidencyRunning || loadGate.CurrentCount == 0) return;
        try
        {
            long limit = service.GpuLimitBytes;
            if (limit < service.GpuBytes && limit < lastMaterialLimit ||
                (budgetDeferredMaterialParts > 0 || ReducedMaterialPartCount > 0) &&
                limit - lastMaterialLimit >= 16L * 1024 * 1024)
            {
                lastMaterialLimit = limit;
                MarkMaterialResidencyDirty();
            }
        }
        catch (Exception error)
        {
            memoryTimer?.Stop();
            WorkflowDiagnostics.Failure("Viewport.GraphicsMemory", error);
        }
    }

    private void MarkMaterialResidencyDirty()
    {
        if (materialResidencySource is null || materialResidencyPaused) return;
        Interlocked.Increment(ref materialPriorityGeneration);
        Interlocked.Exchange(ref materialFramesPending, 2);
        Volatile.Write(ref materialResidencyDirty, 1); RenderView.InvalidateRender();
        if (IsLoaded && !materialResidencyRunning) materialResidencyTimer?.Start();
    }

    private void StopMaterialResidency()
    {
        cameraPriorityTimer?.Stop();
        lastCameraPriority = 0;
        if (service is not null) service.GraphicsLimitChanged -= MarkMaterialResidencyDirty;
        memoryTimer?.Stop();
        materialResidencyTimer?.Stop(); materialResidencyCancellation?.Cancel();
        foreach (var binding in materialBindings)
            if (binding.Placeholder is { } placeholder) residencyRetirements.Add(placeholder);
        materialResidencySource = null; materialBindings = []; residentMaterialParts.Clear();
        Volatile.Write(ref materialResidencyDirty, 0); Volatile.Write(ref materialFrustum, null);
        materialCursorGeneration = -1; materialResidencyCursor = 0;
        cursorFrame = null;
        materialOrder = null; visibleUses = [];
        orderMemory?.Dispose(); orderMemory = null;
        Interlocked.Exchange(ref materialFramesPending, 0);
        materialResidencyPaused = userPausedMaterials = false;
        visibleMaterialParts = residentVisibleMaterialParts = budgetDeferredMaterialParts = 0;
        ReducedMaterialPartCount = ResizedMaterialPartCount = 0;
        MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task InitializeSceneMaterialsAsync(RenderAssetSnapshot source, long current, CancellationToken token,
        bool preparedUpload)
    {
        StopMaterialResidency();
        await FlushMaterialRetirementsAsync(token);
        materialResidencySource = source;
        materialDeviceGeneration = service!.DeviceGeneration;
        service!.GraphicsLimitChanged += MarkMaterialResidencyDirty;
        leases.Add(source.MemoryBudget.Reserve(checked(parts.Count * 128L + 4096), "material residency"));
        var groups = new Dictionary<ResourceIdentity, int>();
        materialBindings = parts.Select((part, index) =>
        {
            if (part.GeometryKey is null || part.Submesh is null || !source.Meshes.TryGetValue(part.GeometryKey, out var mesh))
                throw new InvalidOperationException("The streamed mesh is unavailable.");
            var primitive = mesh.Geometry.Primitives.Single(value => value.Key == part.PrimitiveKey);
            RenderMaterial? material = null;
            if (mesh.MaterialsByPrimitive?.TryGetValue(primitive.Key, out var identity) == true)
                source.Materials.TryGetValue(identity, out material);
            int group = -1;
            if (material is not null && !groups.TryGetValue(material.Asset.Identity, out group))
                groups.Add(material.Asset.Identity, group = groups.Count);
            return new MaterialBinding(index, mesh, primitive, material, group);
        }).ToArray();
        visibleUses = new int[groups.Count];
        foreach (var binding in materialBindings)
        {
            CheckMaterialGeneration(current, token);
            if (binding.Material is null) { residentMaterialParts.Add(binding.Index); continue; }
            if (preparedUpload && parts[binding.Index].MaterialLease is { } existing)
            {
                binding.Placeholder = existing.Retain();
                leases.Add(binding.Placeholder);
                continue;
            }
            var material = await service!.AcquireMaterialAsync(source, binding.Material, binding.Primitive, token, deferred: true, scenePreview: true);
            binding.Placeholder = material.Retain(); leases.Add(binding.Placeholder);
            await BindPartMaterialAsync(source, binding, material, prepareGeometry: false, current, token);
            if ((binding.Index + 1) % 32 == 0 || binding.Index == materialBindings.Length - 1)
                LoadProgressChanged?.Invoke(this, new("Preparing material bindings", binding.Index + 1,
                    materialBindings.Length, source.MemoryBudget.UsedBytes));
            if ((binding.Index + 1) % 64 == 0) await FlushMaterialRetirementsAsync(token);
            else if ((binding.Index + 1) % 8 == 0) await Dispatcher.Yield(DispatcherPriority.Input);
        }
        MarkMaterialResidencyDirty();
        await FlushMaterialRetirementsAsync(token);
        await WaitForFrameAsync(token);
        await using (var initial = new MaterialQueue(service, source, token))
            await UpdateMaterialResidencyAsync(source, current, initial, token);
        CheckMaterialGeneration(current, token);
        memoryTimer!.Start();
        if (IsStreamingMaterials) materialResidencyTimer!.Start();
    }

    private async Task RefreshMaterialResidencyAsync()
    {
        if (disposed || !IsLoaded || !IsVisible || materialResidencyPaused || materialResidencySource is not { } source ||
            Volatile.Read(ref materialResidencyDirty) == 0 || !await loadGate.WaitAsync(0)) return;
        var current = generation;
        using var own = new CancellationTokenSource(); materialResidencyCancellation = own;
        try
        {
            await using var queue = new MaterialQueue(service!, source, own.Token);
            do
            {
                await UpdateMaterialResidencyAsync(source, current, queue, own.Token);
                if (!IsStreamingMaterials || !IsLoaded || !IsVisible || materialResidencyCursor >= materialBindings.Length ||
                    materialCursorGeneration != Volatile.Read(ref materialPriorityGeneration))
                    break;
                // A completed batch has already waited for presentation. Let input
                // run, then continue pending uploads without waiting for another tick.
                using (AssetLoadDiagnostics.Measure("MaterialBatchYield"))
                    await Dispatcher.Yield(DispatcherPriority.Input);
                CheckMaterialGeneration(current, own.Token);
                if (materialCursorGeneration != Volatile.Read(ref materialPriorityGeneration)) break;
            }
            while (IsLoaded && IsVisible);
            UpdateVisibleStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            materialResidencyTimer?.Stop();
            Volatile.Write(ref materialResidencyDirty, 0);
            WorkflowDiagnostics.Failure("Viewport.MaterialResidency", error, source.Revision.IndexContentId);
            StatusText.Text = error.Message; RenderFailed?.Invoke(this, error);
        }
        finally
        {
            try
            {
                if (materialResidencyPaused && residencyRetirements.Count > 0)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await FlushMaterialRetirementsAsync(cleanup.Token); }
                    catch (OperationCanceledException) when (cleanup.IsCancellationRequested) { }
                    catch (Exception error) { WorkflowDiagnostics.Failure("Viewport.MaterialRetirement", error, source.Revision.IndexContentId); }
                }
            }
            finally
            {
                if (ReferenceEquals(materialResidencyCancellation, own)) materialResidencyCancellation = null;
                loadGate.Release();
                if (userPausedMaterials) MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private async Task UpdateMaterialResidencyAsync(RenderAssetSnapshot source, long current, MaterialQueue prepared, CancellationToken token)
    {
        materialResidencyRunning = true;
        MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
        MaterialPartRank[]? ordered = null;
        try
        {
            using var batchTiming = AssetLoadDiagnostics.Measure("MaterialBatch");
            using var scratch = source.MemoryBudget.Reserve(checked(parts.Count * 192L + 4096), "material residency sorting");
            await FlushMaterialRetirementsAsync(token);
            var frame = Volatile.Read(ref materialFrustum);
            for (int attempt = 0; attempt < 2 && frame is null; attempt++)
            { await WaitForFrameAsync(token); frame = Volatile.Read(ref materialFrustum); }
            CheckMaterialGeneration(current, token);
            if (frame is null)
            { Volatile.Write(ref materialResidencyDirty, 1); return; }
            Interlocked.Exchange(ref materialResidencyDirty, 0);
            long priorityGeneration = frame.Generation;
            // Layout can change the frustum again before the second presentation
            // without a new camera generation. A cursor belongs to one ordering.
            if (materialCursorGeneration != priorityGeneration || cursorFrame != frame || materialOrder is null)
            {
                using var ordering = AssetLoadDiagnostics.Measure("MaterialOrder");
                orderMemory ??= source.MemoryBudget.Reserve(checked(parts.Count * 64L + 4096), "visible material order");
                materialOrder ??= new MaterialPartRank[materialBindings.Length];
                OrderMaterials(frame, materialOrder);
                PlanSceneMips(source, materialOrder, service!.GpuLimitBytes);
                materialCursorGeneration = priorityGeneration;
                materialResidencyCursor = 0;
                cursorFrame = frame;
                budgetDeferredMaterialParts = 0;
            }
            ordered = materialOrder;
            visibleMaterialParts = ordered.Count(row => (row.InView || row.Selected) && materialBindings[row.Index].Material is not null);
            residentVisibleMaterialParts = ordered.Count(row => (row.InView || row.Selected) &&
                materialBindings[row.Index].Material is not null && residentMaterialParts.Contains(row.Index));
            lastMaterialLimit = service!.GpuLimitBytes;
            if (service.GpuBytes > lastMaterialLimit)
            {
                await prepared.DrainAsync();
                service.ReleaseUnusedResources();
                int retired = 0;
                for (int i = ordered.Length - 1; i >= 0 && service.GpuBytes > lastMaterialLimit; i--)
                {
                    CheckMaterialGeneration(current, token);
                    var index = ordered[i].Index;
                    var victim = materialBindings[index];
                    if (victim.Placeholder is null || !residentMaterialParts.Contains(index)) continue;
                    await BindPartMaterialAsync(source, victim, victim.Placeholder.Retain(), false, current, token);
                    residentMaterialParts.Remove(index);
                    if (++retired % 16 == 0) await FlushMaterialRetirementsAsync(token);
                    if (retired == 64) break;
                }
                await FlushMaterialRetirementsAsync(token);
                CheckMaterialGeneration(current, token);
                materialResidencyCursor = 0;
                if (retired == 64 && service.GpuBytes > lastMaterialLimit)
                {
                    residentVisibleMaterialParts = ordered.Count(row => (row.InView || row.Selected) &&
                        materialBindings[row.Index].Material is not null && residentMaterialParts.Contains(row.Index));
                    Volatile.Write(ref materialResidencyDirty, 1); return;
                }
            }
            int promoted = 0;
            var ahead = prepared.Ahead;
            int nextRead = materialResidencyCursor;
            var batchClock = Stopwatch.StartNew();
            long lastYieldMs = 0;
            while (materialResidencyCursor < ordered.Length)
            {
                CheckMaterialGeneration(current, token);
                if (promoted >= 96 || batchClock.ElapsedMilliseconds >= 75 ||
                    promoted > 0 && priorityGeneration != Volatile.Read(ref materialPriorityGeneration))
                { Volatile.Write(ref materialResidencyDirty, 1); break; }
                var row = ordered[materialResidencyCursor++];
                if (!row.InView && !row.Selected) continue;
                var binding = materialBindings[row.Index];
                if (binding.Material is null || residentMaterialParts.Contains(row.Index) &&
                    binding.ResidentEdge == binding.TargetEdge) continue;
                while (!ahead.Full && nextRead < Math.Min(ordered.Length, materialResidencyCursor + 12))
                {
                    var upcoming = ordered[nextRead++];
                    if ((upcoming.InView || upcoming.Selected) && materialBindings[upcoming.Index].TargetEdge > 0 &&
                        (!residentMaterialParts.Contains(upcoming.Index) ||
                         materialBindings[upcoming.Index].ResidentEdge != materialBindings[upcoming.Index].TargetEdge))
                        prepared.ScheduleMips(materialBindings[upcoming.Index]);
                    if ((upcoming.InView || upcoming.Selected) && materialBindings[upcoming.Index].TargetEdge == 0 &&
                        !residentMaterialParts.Contains(upcoming.Index) &&
                        materialBindings[upcoming.Index].Material is { } candidate)
                        ahead.Schedule(candidate);
                }
                if (prepared.CanSchedule)
                {
                    for (int i = materialResidencyCursor - 1; i < Math.Min(ordered.Length, materialResidencyCursor + 5) && prepared.CanSchedule; i++)
                    {
                        var upcoming = ordered[i];
                        if ((upcoming.InView || upcoming.Selected) && materialBindings[upcoming.Index].TargetEdge == 0 &&
                            !residentMaterialParts.Contains(upcoming.Index))
                            prepared.Schedule(materialBindings[upcoming.Index]);
                    }
                }
                while (true)
                {
                    try
                    {
                        var material = await prepared.TakeAsync(binding);
                        await BindPartMaterialAsync(source, binding, material, prepareGeometry: true, current, token);
                        binding.ResidentEdge = binding.TargetEdge;
                        residentMaterialParts.Add(row.Index);
                        promoted++;
                        foreach (var diagnostic in material.Diagnostics)
                        {
                            var issue = new RenderIssue(binding.Material!.Asset.Identity,
                                material.IsUnavailable ? AssetViewportService.UnsupportedMaterialPassIssueCode : "MaterialRenderer", diagnostic);
                            if (!rendererIssues.Contains(issue)) rendererIssues.Add(issue);
                        }
                        break;
                    }
                    catch (ViewportGpuBudgetException)
                    {
                        await prepared.DrainAsync();
                        if (residencyRetirements.Count > 0)
                        { await FlushMaterialRetirementsAsync(token); continue; }
                        // Keep an existing lower-resolution material during a failed upgrade.
                        if (residentMaterialParts.Contains(row.Index) && binding.ResidentEdge > 0 &&
                            (binding.TargetEdge == 0 || binding.TargetEdge > binding.ResidentEdge)) break;
                        int victim = ordered.Length - 1;
                        while (victim >= materialResidencyCursor &&
                            (!residentMaterialParts.Contains(ordered[victim].Index) ||
                             materialBindings[ordered[victim].Index].Material is null)) victim--;
                        if (victim < materialResidencyCursor) { budgetDeferredMaterialParts++; break; }
                        var victimBinding = materialBindings[ordered[victim].Index];
                        var placeholder = victimBinding.Placeholder!.Retain();
                        await BindPartMaterialAsync(source, victimBinding, placeholder, prepareGeometry: false, current, token);
                        residentMaterialParts.Remove(victimBinding.Index);
                        await FlushMaterialRetirementsAsync(token);
                    }
                }
                if (residencyRetirements.Count >= 128) await FlushMaterialRetirementsAsync(token);
                else if (batchClock.ElapsedMilliseconds - lastYieldMs >= 12)
                {
                    using (AssetLoadDiagnostics.Measure("MaterialInputYield"))
                        await Dispatcher.Yield(DispatcherPriority.Input);
                    lastYieldMs = batchClock.ElapsedMilliseconds;
                }
            }
            await FlushMaterialRetirementsAsync(token);
            CheckMaterialGeneration(current, token);
            if (priorityGeneration != Volatile.Read(ref materialPriorityGeneration) || Volatile.Read(ref materialFramesPending) > 0 ||
                frame != Volatile.Read(ref materialFrustum))
                Volatile.Write(ref materialResidencyDirty, 1);
            if (Volatile.Read(ref materialResidencyDirty) != 0) RenderView.InvalidateRender();
            residentVisibleMaterialParts = ordered.Count(row => (row.InView || row.Selected) &&
                materialBindings[row.Index].Material is not null && residentMaterialParts.Contains(row.Index));
            ReducedMaterialPartCount = ordered.Count(row => (row.InView || row.Selected) &&
                parts[row.Index].MaterialLease is { ReducedTextures: > 0 });
            ResizedMaterialPartCount = ordered.Count(row => (row.InView || row.Selected) &&
                parts[row.Index].MaterialLease is { ResizedTextures: > 0 });
            if (materialResidencyCursor >= ordered.Length && Volatile.Read(ref materialResidencyDirty) == 0 &&
                visibleMaterialParts == residentVisibleMaterialParts)
            {
                await service.SaveVisibleShadersAsync(source, token);
                CheckMaterialGeneration(current, token);
            }
            LoadProgressChanged?.Invoke(this, new("Streaming materials", residentVisibleMaterialParts,
                visibleMaterialParts, source.MemoryBudget.UsedBytes));
            AssetLoadDiagnostics.Counters("MaterialResidency", source.Revision.IndexContentId,
                new Dictionary<string, long> { ["ResidentParts"] = ResidentMaterialPartCount,
                    ["DeferredParts"] = DeferredMaterialPartCount, ["GpuBytes"] = service!.GpuBytes });
        }
        finally
        {
            materialResidencyRunning = false;
            if (!IsStreamingMaterials) materialResidencyTimer?.Stop();
            if (materialResidencySource is not null && ordered is not null && materialResidencyCursor >= ordered.Length &&
                Volatile.Read(ref materialResidencyDirty) == 0 && !materialResidencyPaused)
            {
                if (visibleMaterialParts > residentVisibleMaterialParts && budgetDeferredMaterialParts == 0)
                    MarkMaterialResidencyDirty();
                else budgetDeferredMaterialParts = Math.Max(0, visibleMaterialParts - residentVisibleMaterialParts);
            }
            MaterialResidencyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OrderMaterials(FrustumFrame frame, MaterialPartRank[] rows)
    {
        // A single upload can cover many nearby uses of the same material.
        Array.Clear(visibleUses);
        foreach (var binding in materialBindings)
        {
            var row = RankMaterialPart(binding, frame, frame.Position);
            rows[binding.Index] = row;
            if (row.InView && binding.Group >= 0) visibleUses[binding.Group]++;
        }
        foreach (var binding in materialBindings)
        {
            if (binding.Group < 0 || visibleUses[binding.Group] <= 1) continue;
            ref var row = ref rows[binding.Index];
            row = row with { Distance = row.Distance / visibleUses[binding.Group] };
        }
        Array.Sort(rows);
    }

    private MaterialPartRank RankMaterialPart(MaterialBinding binding, FrustumFrame frame, System.Numerics.Vector3 position)
    {
        bool selected = false, inView = false; float distance = float.PositiveInfinity;
        foreach (var occurrence in parts[binding.Index].Occurrences)
        {
            if (!visibility.IsVisible(occurrence.Key)) continue;
            selected |= IsSelected(occurrence.Key, binding.Primitive.Key);
            var bounds = occurrence.WorldBounds;
            var closest = System.Numerics.Vector3.Clamp(position, bounds.Minimum, bounds.Maximum);
            float nextDistance = System.Numerics.Vector3.DistanceSquared(position, closest);
            if (!float.IsFinite(nextDistance)) { inView = true; continue; }
            distance = Math.Min(distance, nextDistance);
            inView |= frame.Frustum.Contains(new BoundingBox(bounds.Minimum, bounds.Maximum)) != ContainmentType.Disjoint;
        }
        return new(binding.Index, selected, inView, distance);
    }

    private async Task BindPartMaterialAsync(RenderAssetSnapshot source, MaterialBinding binding,
        AssetViewportService.MaterialLease material, bool prepareGeometry, long current, CancellationToken token)
    {
        AssetViewportService.GeometryLease? geometry = null;
        try
        {
            CheckMaterialGeneration(current, token);
            var old = parts[binding.Index];
            if (prepareGeometry) geometry = await service!.AcquireGeometryAsync(source, binding.Mesh, binding.Primitive,
                old.Submesh!, material.UvSet, material.NormalMapped, token);
            CheckMaterialGeneration(current, token);
            if (material.RequiresSceneDepth)
            {
                previousDepthMsaa ??= RenderView.MSAA;
                if (RenderView.MSAA == HelixToolkit.SharpDX.MSAALevel.Disable) RenderView.MSAA = HelixToolkit.SharpDX.MSAALevel.Two;
            }
            using var timing = AssetLoadDiagnostics.Measure("MaterialNodeReplacement");
            var model = new SurfaceInstancingModel(material.TechniqueName, RefractionFor(material), material.SuppressCoverage)
            {
                Geometry = geometry?.Geometry ?? old.Model.Geometry, Material = material.Material, IsTransparent = material.IsTransparent,
                Instances = old.Model.Instances, InstanceParamArray = old.Model.InstanceParamArray, InstanceIdentifiers = old.Model.InstanceIdentifiers,
                Visibility = old.Model.Visibility, FillMode = old.Model.FillMode,
                OctreeManager = new InstancingModel3DOctreeManager(), CullMode = old.Model.CullMode, IsHitTestVisible = !material.SuppressCoverage
            };
            // Rebinding an already displayed material must preserve its draw
            // order, including equal-depth surfaces and transparent layers.
            int previous = binding.WasResident ? RenderView.Items.IndexOf(old.Model) : -1;
            RenderView.Items.Remove(old.Model); old.Model.Dispose();
            if (streamedInstanceAllocations.Remove(old.Model, out var allocation))
            { allocation.Model = model; streamedInstanceAllocations.Add(model, allocation); }
            leases.Add(material);
            if (geometry is not null) leases.Add(geometry);
            if (old.MaterialLease is not null) residencyRetirements.Add(old.MaterialLease);
            if (geometry is not null && old.GeometryLease is not null) residencyRetirements.Add(old.GeometryLease);
            var updated = old with { Model = model, MaterialLease = material, GeometryLease = geometry ?? old.GeometryLease };
            // Visibility, inspection mode and per-instance tint already belong
            // to the current part. Changing its pass does not change the instances.
            parts[binding.Index] = updated;
            if (previous >= 0) RenderView.Items.Insert(previous, model);
            else RenderView.Items.Add(model);
            binding.WasResident |= prepareGeometry;
        }
        catch { material.Dispose(); geometry?.Dispose(); throw; }
    }

    private async Task FlushMaterialRetirementsAsync(CancellationToken token)
    {
        if (residencyRetirements.Count == 0) return;
        await WaitForFrameAsync(token);
        // Compact the lease list once per presented frame while preserving
        // the reverse-disposal order of the remaining resources.
        using var timing = AssetLoadDiagnostics.Measure("MaterialRetirement");
        var released = new HashSet<IDisposable>(residencyRetirements, ReferenceEqualityComparer.Instance);
        foreach (var retired in residencyRetirements) retired.Dispose();
        leases.RemoveAll(released.Contains);
        residencyRetirements.Clear();
    }

    private void CheckMaterialGeneration(long current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (disposed || materialResidencyPaused || current != generation) throw new OperationCanceledException(token);
    }

    private sealed record MaterialBinding(int Index, RenderMesh Mesh, MeshPrimitive Primitive, RenderMaterial? Material, int Group)
    {
        public AssetViewportService.MaterialLease? Placeholder { get; set; }
        public int ResidentEdge { get; set; }
        public int TargetEdge { get; set; }
        public bool WasResident { get; set; }
    }
    private readonly record struct MaterialPartRank(int Index, bool Selected, bool InView, float Distance)
        : IComparable<MaterialPartRank>
    {
        public int CompareTo(MaterialPartRank other)
        {
            if (Selected != other.Selected) return Selected ? -1 : 1;
            if (InView != other.InView) return InView ? -1 : 1;
            int distance = Distance.CompareTo(other.Distance);
            return distance != 0 ? distance : Index.CompareTo(other.Index);
        }
    }
    private sealed record FrustumFrame(BoundingFrustum Frustum, long Generation, System.Numerics.Vector3 Position);
}
