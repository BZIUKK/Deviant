using System.IO;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Microsoft.Win32;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly SemaphoreSlim queueWrites = new(1, 1);
    private ExportQueueStore? queueStore;
    private ExportJob[] jobs = [];
    private CancellationTokenSource? queueStop;
    private Task queueRun = Task.CompletedTask;
    private string? queueActivity;
    private string? queueError;
    private RenderLoadProgress? queueProgress;
    private bool displayingQueueProgress;
    private readonly SemaphoreSlim exportWriter = new(1, 1);

    private async Task<IDisposable> AcquireExportWriterAsync(CancellationToken token)
    {
        await exportWriter.WaitAsync(token);
        return new WriterLease(exportWriter);
    }

    private sealed class WriterLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
    internal Func<string, string?>? QueueFilePicker { get; set; }
    internal Func<string?>? AudioExportFolderPicker { get; set; }

    private static SourceRevision RevisionOf(AudioExplorerSession owner) =>
        new(owner.Snapshot.IndexContentId, owner.Snapshot.PhysicalSourceStamp);

    private void InitializeExportQueue()
    {
        sceneView.QueueRequested += (source, revision, label) =>
            PickQueuedFile(label, revision, source, null, null);
        charactersView.QueueModel.Click += (_, _) =>
        {
            if (charactersView.SelectedDescriptor is not { } selected || charactersView.ModelBinding is not { } binding ||
                charactersView.SelectedModelLod is not { Selection: { } mesh } detail ||
                binding.SelectedIdentity != selected.Identity || binding.Revision != selected.Revision) return;
            if (HasCurrentCharacterPose(selected, binding, detail))
            {
                charactersView.SetStatus("Use Export FBX for an imported pose. The queue supports bind poses.");
                return;
            }
            PickQueuedFile(charactersView.SelectedDisplayName, selected.Revision, null,
                new(selected.Identity, binding.CatalogIdentity, mesh, detail.LodOrdinal, binding.Rig is { MatrixCount: > 0 }), null);
        };
        textureExplorer.QueueOriginal.Click += (_, _) =>
        {
            if (textureExplorer.SelectedEntry is not { } entry || textureExplorer.LoadedRevision is not { } revision) return;
            PickQueuedFile(entry.ExportStem, revision, null, null, new(entry.Identity, entry.ResourceType, entry.ResourceId),
                textureExplorer.SelectedLabel);
        };
        RefreshQueueActions();
        Loaded += async (_, _) =>
        {
            if (!File.Exists(Path.Combine(aliases.LibraryRoot, "export-queue-v1.json"))) return;
            try { await UpdateQueueAsync(null); }
            catch (Exception error) { ShowQueueError(error); }
        };
    }

    private async void PickQueuedFile(string label, SourceRevision revision, SceneExportSource? scene,
        ModelExportSource? model, TextureExportSource? texture, string? displayName = null)
    {
        try
        {
            var invalid = Path.GetInvalidFileNameChars();
            var stem = string.Concat(label.Take(120).Select(c => invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(stem)) stem = "Asset";
            var destination = ChooseQueueFile(stem + (texture is null ? ".fbx" : ".bin"), texture is not null);
            if (destination is null) return;
            await EnqueueObservedAsync(new(Guid.NewGuid(), revision,
                string.IsNullOrWhiteSpace(displayName) ? stem : displayName, destination, scene, model, texture));
        }
        catch (Exception error) { ShowQueueError(error); }
    }

    private string? ChooseQueueFile(string name, bool texture)
    {
        if (QueueFilePicker is { } picker) return picker(name);
        var dialog = new SaveFileDialog
        {
            Title = "Queue export to a new file", FileName = name,
            Filter = texture ? "Original resource (*.bin)|*.bin" : "FBX model (*.fbx)|*.fbx",
            OverwritePrompt = false, AddExtension = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void ShowQueueError(Exception error)
    {
        WorkflowDiagnostics.Failure("Export.Queue", error);
        queueError = error.Message;
        ExportQueuePanel.Visibility = Visibility.Visible;
        RefreshQueueActions();
    }

    private void RefreshQueueActions()
    {
        if (QueueRows is null || RunQueue is null || QueueMessage is null) return;
        bool running = queueStop is not null;
        var revision = session is { } current && IsWorkspaceValidated ? RevisionOf(current) : null;
        var selected = QueueRows.SelectedItem as ExportJob;
        var waiting = jobs.Count(job => job.State == ExportJobState.Waiting && job.Revision == revision);
        var unfinished = jobs.Count(job => job.State != ExportJobState.Completed);
        RunQueue.IsEnabled = !running && waiting > 0;
        RetryExport.IsEnabled = !running && selected is { State: ExportJobState.Failed or ExportJobState.Paused }
            && selected.Revision == revision;
        RemoveExport.IsEnabled = !running && selected is not null;
        ChangeExportPath.IsEnabled = !running && selected is { State: not ExportJobState.Completed } &&
            selected.Revision == revision;
        RetryExport.Content = selected?.State == ExportJobState.Failed ? "Retry selected" : "Resume selected";
        StopQueue.IsEnabled = queueStop is { IsCancellationRequested: false };
        ExportQueueToggle.Content = running ? "Exports · running" : unfinished > 0 ? $"Exports ({unfinished:N0})" : "Exports";
        QueueSummary.Text = queueActivity ?? $"{waiting:N0} waiting · {jobs.Count(j => j.State == ExportJobState.Paused):N0} paused · {jobs.Count(j => j.State == ExportJobState.Failed):N0} failed";
        QueueMessage.Text = queueError ?? (selected is not null && selected.Revision != revision
            ? "Open the matching archive revision to resume this job."
            : selected is not null ? $"{selected.Result ?? "Existing files will be kept."}  ·  {selected.Destination}"
            : "Add jobs from Scenes, Characters, Textures or audio export review. Existing files are kept.");
    }

    private void QueueSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshQueueActions();

    private async void ExportQueue_Click(object sender, RoutedEventArgs e)
    {
        if (ExportQueuePanel.Visibility == Visibility.Visible) { ExportQueuePanel.Visibility = Visibility.Collapsed; return; }
        ExportQueuePanel.Visibility = Visibility.Visible;
        try { await UpdateQueueAsync(null); }
        catch (Exception error) { ShowQueueError(error); }
    }

    // Serialize journal changes and reflect them in the UI only after the durable rename.
    private async Task UpdateQueueAsync(Func<ExportJob[], ExportJob[]>? edit, Guid? select = null)
    {
        await queueWrites.WaitAsync();
        try
        {
            if (closingInProgress && queueStop is null) return;
            var store = queueStore ?? new ExportQueueStore(aliases.LibraryRoot);
            if (queueStore is null)
            {
                try { jobs = await Task.Run(store.Load); queueStore = store; }
                catch { store.Dispose(); throw; }
            }
            if (edit is not null)
            {
                var next = edit(jobs);
                await Task.Run(() =>
                {
                    store.Save(next);
                    foreach (var old in jobs.Where(row => row.Audio is not null && row.State != ExportJobState.Completed))
                    {
                        if (next.Any(row => row.Id == old.Id && row.Destination == old.Destination && row.State != ExportJobState.Completed)) continue;
                        try { QueuedAudioCheckpoint.Remove(aliases.LibraryRoot, old.Id); }
                        catch (Exception error) { WorkflowDiagnostics.Failure("Export.CheckpointCleanup", error, old.Id.ToString()); }
                    }
                });
                jobs = next;
            }
            queueError = null;
            var id = select ?? (QueueRows.SelectedItem as ExportJob)?.Id;
            if (!ReferenceEquals(QueueRows.ItemsSource, jobs)) QueueRows.ItemsSource = jobs;
            QueueRows.SelectedItem = jobs.FirstOrDefault(job => job.Id == id) ?? jobs.FirstOrDefault();
            if (select is not null && QueueRows.SelectedItem is { } selected && QueueRows.IsVisible)
                QueueRows.ScrollIntoView(selected);
            RefreshQueueActions();
        }
        finally { queueWrites.Release(); }
    }

    private async Task EnqueueObservedAsync(ExportJob job)
    {
        try
        {
            var owner = session ?? throw new InvalidOperationException("Open an archive first.");
            await Task.Run(() => ValidateJob(job, owner));
            await UpdateQueueAsync(entries =>
            {
                if (!IsWorkspaceValidated || owner != session) throw new InvalidOperationException("The workspace changed.");
                CheckDuplicate(entries, job);
                return [.. entries, job];
            }, job.Id);
            ExportQueuePanel.Visibility = Visibility.Visible;
        }
        catch (Exception error) { ShowQueueError(error); }
    }

    private static void CheckDuplicate(IEnumerable<ExportJob> entries, ExportJob job)
    {
        if (entries.Any(other => other.Id != job.Id && other.State != ExportJobState.Completed &&
            string.Equals(other.Destination, job.Destination, StringComparison.OrdinalIgnoreCase) &&
            (other.Audio is null || job.Audio is null || other.Audio.Keys.Intersect(job.Audio.Keys).Any())))
            throw new InvalidOperationException("That destination already has a pending export. Choose a different name.");
    }

    private async void ChangeExportPath_Click(object sender, RoutedEventArgs e)
    {
        if (queueStop is not null || session is not { } owner || QueueRows.SelectedItem is not ExportJob selected) return;
        try
        {
            string? path;
            if (selected.Audio is not null)
            {
                var folder = new OpenFolderDialog { Title = "Choose a folder for the complete audio selection" };
                path = folder.ShowDialog(this) == true ? folder.FolderName : null;
            }
            else path = ChooseQueueFile(selected.OutputName, selected.Texture is not null);
            if (path is null || string.Equals(path, selected.Destination, StringComparison.OrdinalIgnoreCase)) return;
            var updated = selected with
            {
                Destination = path, State = ExportJobState.Waiting, Result = null, CompletedAudio = [],
                Audio = selected.Audio is { } audio ? audio with { Options = audio.Options with { OutputDirectory = path } } : null
            };
            await Task.Run(() => ValidateJob(updated, owner));
            await UpdateQueueAsync(entries =>
            {
                if (queueStop is not null || owner != session || !entries.Contains(selected))
                    throw new InvalidOperationException("The job changed. Select it again.");
                CheckDuplicate(entries, updated);
                return entries.Select(row => row.Id == selected.Id ? updated : row).ToArray();
            }, updated.Id);
        }
        catch (Exception error) { ShowQueueError(error); }
    }

    private async void RemoveExport_Click(object sender, RoutedEventArgs e)
    {
        if (queueStop is not null || QueueRows.SelectedItem is not ExportJob selected) return;
        try { await UpdateQueueAsync(entries => queueStop is null
            ? entries.Where(job => job.Id != selected.Id).ToArray()
            : throw new InvalidOperationException("Pause the queue before removing an entry.")); }
        catch (Exception error) { ShowQueueError(error); }
    }

    private void RunQueue_Click(object sender, RoutedEventArgs e) => StartQueue(null);
    private void RetryExport_Click(object sender, RoutedEventArgs e)
    {
        if (QueueRows.SelectedItem is ExportJob selected) StartQueue(selected.Id);
    }
    private void StopQueue_Click(object sender, RoutedEventArgs e) => RequestQueuePause();

    private void StartQueue(Guid? only)
    {
        if (queueStop is not null || !IsWorkspaceValidated || session is not { } owner) return;
        var batch = jobs.Where(job => job.Revision == RevisionOf(owner) && (only is null
            ? job.State == ExportJobState.Waiting : job.Id == only && job.State is ExportJobState.Paused or ExportJobState.Failed)).ToArray();
        if (batch.Length == 0) return;
        queueStop = new();
        queueRun = RunQueueAsync(owner, batch, queueStop);
    }

    private async Task<bool> ConfirmQueuedLargeSceneAsync(CancellationToken token)
    {
        const string message = "This batch contains large scenes. Allow the shared 2 GiB asset budget while exporting?";
        if (sceneView.LargeDataConfirmationProvider is { } confirm) return await confirm(message, token).WaitAsync(token);
        return MessageBox.Show(this, message, "Run export queue", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private async Task RunQueueAsync(AudioExplorerSession owner, ExportJob[] batch, CancellationTokenSource stop)
    {
        try
        {
            RefreshQueueActions();
            await Task.Yield();
            if (stop.IsCancellationRequested || !IsWorkspaceValidated || owner != session) return;
            if (batch.Any(job => job.Scene?.Large == true) && !await ConfirmQueuedLargeSceneAsync(stop.Token)) return;
            stop.Token.ThrowIfCancellationRequested();
            using var foreground = BeginRenderForeground();
            await EnsureWorkspacePreparation().DrainAsync(stop.Token);
            foreach (var job in batch)
            {
                if (stop.IsCancellationRequested || owner != session || !IsWorkspaceValidated) break;
                queueActivity = "Starting " + job.Label;
                queueProgress = null;
                await SetState(ExportJobState.Running, null);
                using var progress = new CoalescedDispatcherProgress<RenderLoadProgress>(Dispatcher, update =>
                {
                    if (stop.IsCancellationRequested) return;
                    queueProgress = update;
                    queueActivity = FormatActivity(update.Stage, update.Completed, update.Total);
                    RefreshQueueActions();
                });
                string result;
                try
                {
                    using var writer = await AcquireExportWriterAsync(stop.Token);
                    result = await ExecuteQueuedAsync(job, owner, progress, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    await SetState(ExportJobState.Paused, "Paused. Resume to reuse verified preparation.");
                    break;
                }
                catch (Exception error)
                {
                    WorkflowDiagnostics.Failure("Export.QueueJob", error, job.Id.ToString());
                    await SetState(ExportJobState.Failed, error.Message);
                    continue;
                }
                await SetState(ExportJobState.Completed, result);

                Task SetState(ExportJobState state, string? detail) => UpdateQueueAsync(entries =>
                {
                    if (!entries.Any(row => row.Id == job.Id)) throw new InvalidOperationException("The queued job was removed.");
                    return entries.Select(row => row.Id == job.Id ? row with
                    {
                        State = state, Result = detail,
                        CompletedAudio = state == ExportJobState.Completed ? [] : row.CompletedAudio
                    } : row).ToArray();
                }, job.Id);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { ShowQueueError(error); }
        finally
        {
            // A failed journal commit leaves the previous on-disk state intact.
            // Keep interrupted jobs actionable without claiming a successful save.
            if (jobs.Any(job => job.State == ExportJobState.Running))
            {
                jobs = jobs.Select(job => job.State == ExportJobState.Running
                    ? job with { State = ExportJobState.Paused, Result = "Check the destination before resuming." }
                    : job).ToArray();
                QueueRows.ItemsSource = jobs;
            }
            queueActivity = null;
            queueProgress = null;
            queueStop = null;
            stop.Dispose();
            if (jobs.FirstOrDefault(job => job.Revision == RevisionOf(owner) &&
                job.State is ExportJobState.Paused or ExportJobState.Failed) is { } attention)
            {
                QueueRows.SelectedItem = attention;
                if (QueueRows.IsVisible) QueueRows.ScrollIntoView(attention);
            }
            RefreshQueueActions();
            RefreshActivity();
        }
    }

    private void RequestQueuePause()
    {
        if (queueStop is not { IsCancellationRequested: false } stop) return;
        queueActivity = "Pausing export…";
        queueProgress = null;
        stop.Cancel();
        RefreshQueueActions();
        RefreshActivity();
    }

    private async Task PauseQueueAsync()
    {
        RequestQueuePause();
        await queueRun;
    }

    private async Task CloseExportQueueAsync()
    {
        await PauseQueueAsync();
        await queueWrites.WaitAsync();
        try { queueStore?.Dispose(); queueStore = null; }
        finally { queueWrites.Release(); }
    }
}
