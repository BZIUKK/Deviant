using System.IO;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export;
using Deviant.Export.Audio;
using Deviant.Export.Models;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private void ValidateJob(ExportJob job, AudioExplorerSession owner)
    {
        job.Validate();
        var archive = owner.Snapshot;
        if (job.Revision != RevisionOf(owner)) throw new InvalidOperationException("Open the matching archive revision.");
        var destination = Path.GetFullPath(job.Destination);
        if (destination.StartsWith(@"\\?\", StringComparison.Ordinal) || destination.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            destination.AsSpan(Path.GetPathRoot(destination)!.Length).Contains(':'))
            throw new IOException("Choose a regular export path.");
        if (DirectoryBoundary.IsWithin(destination, aliases.LibraryRoot) || DirectoryBoundary.IsWithin(destination, cache.Location) ||
            DirectoryBoundary.IsWithin(destination, AppContext.BaseDirectory))
            throw new IOException("Choose a destination outside the library, cache and application folders.");
        if (job.Audio is not null) OutputSafety.ValidateOutputRoot(destination, archive.SourceRoot);
        else
        {
            OutputSafety.ValidateFilePath(destination, archive.SourceRoot);
            if (File.Exists(destination)) throw new IOException("The destination exists. Choose another name or use direct export to replace it.");
        }
    }

    private async Task<string> ExecuteQueuedAsync(ExportJob job, AudioExplorerSession owner,
        IProgress<RenderLoadProgress> progress, CancellationToken token)
    {
        var budget = renderMemoryBudget ?? throw new InvalidOperationException("The asset budget is unavailable.");
        var archive = owner.Snapshot;
        var resident = job.Scene is { } scene ? sceneView.MatchingExportSnapshot(scene, job.Revision) : null;
        using var retained = resident?.AcquireLease();
        return await Task.Run(async () =>
        {
            ValidateJob(job, owner);
            progress.Report(new("Checking archive", 0, 0, budget.UsedBytes));
            await using var source = ArchiveSourceSession.Acquire(archive, budget.Reserve);
            await source.Session.ValidateIndexAsync(token);
            var stamps = new FileRevisionProvider();
            foreach (var volume in archive.Volumes)
            {
                token.ThrowIfCancellationRequested();
                if (!SourceIdentity.SameStamp(volume.Stamp, stamps.Capture(volume.FilePath)))
                    throw new ArchiveException("SourceChanged", "The game files changed. Refresh the workspace before exporting.");
            }
            if (job.Texture is { } texture)
                return await WriteQueuedTextureAsync(archive, texture, job.Destination, token);
            if (job.Audio is { } audio)
            {
                using var checkpoint = new QueuedAudioCheckpoint(aliases.LibraryRoot, job);
                return await WriteQueuedAudioAsync(owner, audio, job.CompletedAudio, checkpoint, progress, token);
            }

            // Independent reader lifetimes let the viewer navigate while a job runs.
            // All readers still use the same archive pins, cache and CPU admission budget.
            await using var references = new CatalogReferenceProvider(archive, budget);
            await using var catalogs = new TextureCatalogSession(archive, job.Revision, referenceProvider: references);
            await using var textures = new NativeTextureSession(catalogs);
            var models = new NativeModelSession(textures, budget, cache);
            FbxGeometryExportReport report;
            if (job.Model is { } model)
                report = await WriteQueuedModelAsync(models, references, model, job.Destination, progress, token);
            else
            {
                var saved = job.Scene!;
                using var capacity = saved.Large ? budget.AllowLargeSceneLoad() : null;
                using var loaded = resident is null ? await LoadQueuedSceneAsync(models, saved, progress, token) : null;
                var snapshot = resident ?? loaded!;
                var request = saved.Request;
                if (saved.AllRegions)
                {
                    if (snapshot.Coverage.OutsideOccurrences != 0 || snapshot.Coverage.TestedOccurrences != snapshot.Occurrences.Count)
                        throw new InvalidDataException("The all-region scene is incomplete.");
                    request = request with { Selection = snapshot.Occurrences.Where(o => request.IncludeHidden || o.SourceVisible)
                        .Select(o => new RenderMeshSelection(o.Key)).ToArray() };
                }
                else
                {
                    var occurrences = snapshot.Occurrences.ToDictionary(o => o.Key, StringComparer.Ordinal);
                    foreach (var pick in request.Selection)
                        if (!occurrences.TryGetValue(pick.OccurrenceKey, out var occurrence) || !request.IncludeHidden && !occurrence.SourceVisible)
                            throw new InvalidDataException("A queued scene selection is no longer available.");
                }
                report = await WriteSceneFbxAsync(owner, models, snapshot, request, job.Destination, false, progress, token);
            }
            return $"{report.MeshCount:N0} {(report.MeshCount == 1 ? "mesh" : "meshes")} · {report.Losses.Count:N0} notices · SHA-256 {report.OutputSha256}";
        }, token);
    }

    private async Task<RenderAssetSnapshot> LoadQueuedSceneAsync(NativeModelSession models, SceneExportSource saved,
        IProgress<RenderLoadProgress> progress, CancellationToken token)
    {
        await using var catalog = await SceneCatalogSession.OpenAsync(models.Snapshot, cache, aliases, token: token);
        var section = await catalog.LoadAsync(saved.Section, token);
        await using var renderer = new SceneRenderSession(models.Snapshot, models, models.MemoryBudget, cache);
        return await renderer.LoadAsync(new(section, saved.Branch, saved.Region, saved.Scope)
            { AllowLargeData = saved.Large, MaximumPreviewDimension = saved.Dimension }, progress, token);
    }

    private async Task<FbxGeometryExportReport> WriteQueuedModelAsync(NativeModelSession models,
        CatalogReferenceProvider references, ModelExportSource saved, string destination,
        IProgress<RenderLoadProgress> progress, CancellationToken token)
    {
        var budget = models.MemoryBudget;
        progress.Report(new("Reading model binding", 0, 0, budget.UsedBytes));
        using var container = await NativeContainerLease.OpenMetadataAsync(models.Snapshot,
            saved.Member with { MemberPath = null }, budget, token);
        using var catalog = await references.ReadAsync(saved.Catalog, token);
        await references.RevalidateAsync(catalog.Result, token);
        var descriptor = new AssetDescriptor(saved.Member, models.Revision, "character-model", "Model", null,
            AssetAvailability.Available, AssetCompleteness.Unverified, AssetCapabilities.None, [], container.SourceExtents);
        var binding = new CharacterModelBindingReader().Read(container, descriptor, saved.Catalog, catalog.Result, token: token);
        if (binding.Diagnostic is not null || binding.CatalogContainerResolution.Status != ReferenceStatus.Unique ||
            (binding.Rig is { MatrixCount: > 0 }) != saved.Rigged ||
            binding.Lods.Count(lod => lod.LodOrdinal == saved.Lod && lod.Selection == saved.Mesh && lod.Diagnostic is null &&
                lod.MeshDataResolution.Status == ReferenceStatus.Unique) != 1)
            throw new InvalidDataException("The queued mesh, rig or detail level no longer matches the source.");
        using var rig = saved.Rigged
            ? await NativeSkeletonBindingSession.FromContainerAsync(container, binding, models.Revision, token) : null;
        using var skeleton = rig?.AcquireLease();
        using var snapshot = await models.LoadSnapshotAsync(container, saved.Catalog, [saved.Mesh], progress, token, bindRig: skeleton);
        var mesh = snapshot.Meshes.Values.Single();
        var options = new FbxGeometryExportOptions(MediaPackaging: FbxMediaPackaging.Embedded);
        Task Check(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            container.EnsureUnchanged();
            skeleton?.EnsureUnchanged();
            return Task.CompletedTask;
        }
        Task<NativeModelFbxMaterialInputs> Prepare(RenderMesh item, CancellationToken ct) =>
            models.CreateFbxMaterialInputsAsync(container, saved.Catalog, item, snapshot.Materials, ct, options,
                bakeCache: new MaterialBakeCache(cache), preparationCache: new NativeModelExportPreparationCache(cache));
        progress.Report(new("Preparing model materials", 0, 0, budget.UsedBytes));
        if (skeleton is null)
        {
            if (mesh.SkinAttributes is not null) throw new InvalidDataException("The selected mesh requires a rig.");
            return await new SceneFbxExportCoordinator().ExportAsync(snapshot,
                new(snapshot.Occurrences.Select(o => new RenderMeshSelection(o.Key)).ToArray()),
                models.Snapshot.SourceRoot, destination, Prepare, Check, progress, options, token);
        }
        var selection = new NativeModelFbxExportSelection(mesh.Key, mesh.Identity, mesh.GroupIndex, saved.Lod,
            new(mesh.Identity, mesh.Key, saved.Lod, mesh.GroupIndex));
        return await new NativeModelFbxExportCoordinator().ExportAsync(snapshot, models.Revision, selection,
            (item, _, ct) => Prepare(item, ct), Check, models.Snapshot.SourceRoot, destination, options, token,
            (item, shared, ct) => Task.FromResult(NativeModelBindFbxInputs.Create(container, item, skeleton, shared, ct)));
    }

    private static async Task<string> WriteQueuedTextureAsync(ArchiveSnapshot archive, TextureExportSource saved,
        string destination, CancellationToken token)
    {
        var record = archive.RequireRecord(saved.Identity.Ordinal);
        if (record.Type != saved.Type || record.Id != saved.Id || record.Validity != ResourceValidity.Valid)
            throw new InvalidDataException("The queued texture no longer matches the source.");
        var exporter = new RawExportService();
        var plan = exporter.Plan(archive, new(Path.GetDirectoryName(destination)!), [record], token);
        plan = plan with { Items = [plan.Items.Single() with { RelativeOutput = Path.GetFileName(destination) }] };
        var report = await exporter.RunAsync(plan, cancellationToken: token);
        var entry = report.Manifest.Entries.Single();
        if (entry.Status == ExportStatus.Cancelled) throw new OperationCanceledException(token);
        if (entry.Status != ExportStatus.Completed) throw new IOException(entry.Error ?? "Texture export failed.");
        return $"Original bytes · SHA-256 {entry.Sha256}";
    }

    private static async Task<string> WriteQueuedAudioAsync(AudioExplorerSession owner, AudioExportSourceSet saved,
        AudioReceipt[] previous, IAudioExportCheckpoint checkpoint, IProgress<RenderLoadProgress> progress, CancellationToken token)
    {
        var pending = saved.Keys.ToHashSet(StringComparer.Ordinal);
        // Older JSON jobs only contain output hashes. New jobs are checked against
        // the resolved payload and the file inside the audio exporter.
        int verified = 0;
        foreach (var receipt in previous)
        {
            token.ThrowIfCancellationRequested();
            var path = OutputSafety.ResolveOutputPath(saved.Options.OutputDirectory, receipt.RelativeFile);
            if (!File.Exists(path)) continue;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous);
            if (file.Length != receipt.Bytes || !string.Equals(receipt.Sha256,
                Convert.ToHexString(await SHA256.HashDataAsync(file, token)), StringComparison.OrdinalIgnoreCase))
                throw new IOException("A completed audio file changed. Move it before resuming this export.");
            pending.Remove(receipt.Key);
            verified++;
        }
        if (pending.Count == 0) return $"{verified:N0} verified files";
        var report = await owner.ExportQueuedSelectionAsync(saved.Keys.Where(pending.Contains).ToArray(),
            saved.Options, checkpoint, new QueueAudioProgress(progress), token);
        verified += report.Manifest.Entries.Count(entry => entry.Status == AudioExportStatus.Completed);
        if (verified != saved.Keys.Length)
        {
            if (report.Manifest.Cancelled) throw new OperationCanceledException(token);
            var reason = report.Manifest.Entries.FirstOrDefault(e => e.Status != AudioExportStatus.Completed)?.Diagnostic;
            throw new IOException($"{verified:N0} of {saved.Keys.Length:N0} exported. {reason} Check {report.ManifestPath}");
        }
        var recovered = report.Manifest.Entries.Count(entry => entry.Recovered);
        return $"{verified:N0} exported" + (recovered > 0 ? $" · {recovered:N0} recovered" : "") + $" · {report.ManifestPath}";
    }

    private sealed class QueueAudioProgress(IProgress<RenderLoadProgress> progress) : IProgress<AudioProgress>
    {
        public void Report(AudioProgress value) => progress.Report(new(value.Phase, value.Completed, value.Total, 0));
    }
}
