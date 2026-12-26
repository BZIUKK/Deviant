using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Export.Audio;
using Deviant.Formats.Audio.Model;

CheckDialogueEvents();
CheckEventNameEvidence();

static void CheckEventNameEvidence()
{
    var candidate = new AudioEvent { Key = "guess", Id = 14, Name = "ExampleCandidate", Behavior = EventBehavior.Playback };
    candidate.Names.Add(new(candidate.Name, "WwiseEvent", candidate.Id, NameKind.Candidate, "Executable data"));
    var stored = new AudioEvent { Key = "stored", Id = 15, Name = "StoredEvent", Behavior = EventBehavior.Playback };
    stored.Names.Add(new(stored.Name, "WwiseEvent", stored.Id, NameKind.Stored, "source"));
    var clip = new MediaEntry { Id = 2, Key = "clip", EventKeys = ["guess", "stored"] };
    var catalog = new AudioCatalog { Events = [candidate, stored], Media = [clip] };
    AudioEventNameRecovery.Apply(catalog);
    AudioMediaNaming.Apply(catalog);
    Require(candidate.Name == "14" && candidate.Names.Count == 1 && clip.DisplayLabel == "StoredEvent",
        "executable evidence does not replace a stored event");
    clip.Names.Add(new("ExampleCandidate", "MediaLabel", clip.Id, NameKind.Description, "Executable data"));
    clip.DisplayLabel = "ExampleCandidate";
    Require(AudioMediaNaming.PreferredCachedEventLabel(clip) == "StoredEvent", "legacy candidate label");
    candidate.Names.Add(new("ExampleCandidate", "WwiseEvent", candidate.Id, NameKind.Stored, "source"));
    AudioEventNameRecovery.Apply(catalog);
    Require(candidate.Name == "ExampleCandidate", "corroborated candidate label");
}

static void CheckDialogueEvents()
{
    var dialogue = new AudioEvent { Key = "line", IsDialogue = true };
    var other = new AudioEvent { Key = "other", IsDialogue = true, MediaKeys = ["obsolete"] };
    var catalog = new AudioCatalog
    {
        Events = [dialogue, other],
        Media =
        [
            new() { Key = "second", EventKeys = ["line", "line"] },
            new() { Key = "first", EventKeys = ["line", "missing"] }
        ]
    };
    CatalogRelationships.Build(catalog);
    Require(dialogue.LinkStatus == EventLinkStatus.Resolved &&
        dialogue.MediaKeys.SequenceEqual(["first", "second"]) &&
        dialogue.MediaLinks.SequenceEqual([new EventMediaLink("first", EventLinkKind.Direct),
            new EventMediaLink("second", EventLinkKind.Direct)]), "dialogue clip links");
    Require(other.LinkStatus == EventLinkStatus.Empty && other.MediaKeys.Count == 0, "stale dialogue links");
    var playback = new AudioEvent { Key = "play", MediaKeys = ["other clip"] };
    catalog.Events.Add(playback);
    dialogue.MediaKeys.Clear();
    dialogue.MediaLinks.Clear();
    CatalogRelationships.RestoreDialogueLinks(catalog);
    Require(dialogue.MediaKeys.SequenceEqual(["first", "second"]) && dialogue.MediaLinks.Count == 2 &&
        playback.MediaKeys.SequenceEqual(["other clip"]), "restore without rewriting bank links");
    catalog.Media.Clear();
    CatalogRelationships.RestoreDialogueLinks(catalog);
    Require(dialogue.LinkStatus == EventLinkStatus.Empty && dialogue.MediaLinks.Count == 0, "removed occurrences");
}

// No game installation or codec tools required. Exercise publication through the
// real archive reader with deterministic data and independently computed digests.
var root = Directory.CreateTempSubdirectory("Deviant-audio-checks-");
try
{
    var folder = root.CreateSubdirectory("source").FullName;
    var output = root.CreateSubdirectory("output").FullName;
    var index = Path.Combine(folder, "test.idx");
    var volume = Path.Combine(folder, "test.dat");
    const int count = 12, size = 4096;
    byte[] data = new byte[count * size];
    new Random(426).NextBytes(data);
    byte[] header = new byte[IndexLayout.HeaderLength + count * IndexLayout.RecordLength];
    IndexLayout.Magic.CopyTo(header);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), IndexLayout.SupportedVersion);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(101), count);
    for (int i = 0; i < count; i++)
    {
        var row = header.AsSpan(IndexLayout.HeaderLength + i * IndexLayout.RecordLength);
        BinaryPrimitives.WriteUInt32BigEndian(row, 1033);
        BinaryPrimitives.WriteUInt32BigEndian(row[8..], (uint)(i + 1));
        BinaryPrimitives.WriteUInt32BigEndian(row[12..], (uint)(i * size));
        BinaryPrimitives.WriteUInt32BigEndian(row[16..], size);
    }
    File.WriteAllBytes(index, header);
    File.WriteAllBytes(volume, data);
    CheckLinkedPages(await new ArchiveReader().OpenAsync(index), root.CreateSubdirectory("cache").FullName);
    var service = new AudioExportService(new AudioService(new(null, null, null, null, null, null, null)), "fixture");
    var options = new AudioExportOptions(output, AudioExportFormat.Original, ConversionWorkers: 4);
    var store = new TestCheckpoint();
    async Task<AudioExportRequest> Request()
    {
        var archive = await new ArchiveReader().OpenAsync(index);
        var sources = archive.Records.Select(row =>
        {
            var id = new ResourceIdentity(archive.IndexContentId, row.Ordinal);
            var slice = new DataSlice(volume, row.Offset, row.StoredSize);
            var digest = Convert.ToHexString(SHA256.HashData(data.AsSpan((int)row.Offset, size)));
            return new AudioExportSource(id, new MediaEntry
            {
                Identity = id, PayloadIdentity = id, Key = id.Key, Id = row.Id, Slice = slice,
                Availability = SourceAvailability.Available, State = MediaState.CompleteExternal,
                Completeness = MediaCompleteness.Complete, SourceDeclarationProcessingComplete = true,
                MetadataReadCoverageComplete = true, MetadataReadDigests = [new(slice, digest, Owner: id)]
            });
        }).ToArray();
        return new(archive, sources, true) { Checkpoint = store };
    }
    var request = await Request();
    using var stop = new CancellationTokenSource();
    store.BeforeRename = _ => stop.Cancel();
    var cancelled = await service.ExportAsync(request, options, cancellationToken: stop.Token);
    Require(cancelled.Manifest.Cancelled && store.Count > 0 && cancelled.Manifest.Entries.All(e =>
        e.Status == AudioExportStatus.Cancelled && !File.Exists(Path.Combine(output, e.RelativeOutput))), "cancel before rename");
    Require(!Directory.EnumerateFiles(output, "*.tmp", SearchOption.AllDirectories).Any(), "temporary cleanup");
    store.BeforeRename = null;
    var first = await service.ExportAsync(request, options);
    Require(store.Count == count && first.Manifest.Entries.All(e => e.Status == AudioExportStatus.Completed &&
        e.SourceSha256 == e.Sha256 && !e.Recovered), "parallel publication");
    var sample = first.Manifest.Entries[0];
    string path = Path.Combine(output, sample.RelativeOutput);
    var timestamp = File.GetLastWriteTimeUtc(path);
    var replay = await service.ExportAsync(request, options);
    Require(replay.Manifest.Entries.All(e => e.Recovered && e.Status == AudioExportStatus.Completed) &&
        File.GetLastWriteTimeUtc(path) == timestamp, "verified recovery");
    var direct = await service.ExportAsync(request with { Checkpoint = null }, options);
    Require(direct.Manifest.Entries.All(e => e.Status == AudioExportStatus.Skipped && !e.Recovered), "unrelated destination");
    var changed = File.ReadAllBytes(path);
    changed[^1] ^= 1;
    File.WriteAllBytes(path, changed);
    var tamper = await service.ExportAsync(request, options);
    Require(tamper.Manifest.Entries[0].Status == AudioExportStatus.Failed &&
        tamper.Manifest.Entries.Skip(1).All(e => e.Recovered) && File.ReadAllBytes(path).SequenceEqual(changed), "changed output");
    File.Delete(path);
    var repaired = await service.ExportAsync(request, options);
    Require(repaired.Manifest.Entries.Count(e => e.Recovered) == count - 1 &&
        File.ReadAllBytes(path).AsSpan().SequenceEqual(data.AsSpan(0, size)), "missing output");
    data[0] ^= 1;
    File.WriteAllBytes(volume, data);
    var replaced = await service.ExportAsync(await Request(), options);
    Require(replaced.Manifest.Entries[0].ErrorCode == "AudioCheckpointMismatch" &&
        replaced.Manifest.Entries.Skip(1).All(e => e.Recovered), "changed source with unchanged index");
}
finally { root.Delete(recursive: true); }

static void Require(bool ok, string name)
{
    if (!ok) throw new InvalidDataException($"Failed {name}");
    Console.WriteLine($"Passed {name}");
}

static void CheckLinkedPages(ArchiveSnapshot snapshot, string cache)
{
    var scope = new LinkedFeatureScope("clips", "v1", "audio.media", "v1", "audio.media");
    var revision = new SourceRevision(snapshot.IndexContentId, snapshot.PhysicalSourceStamp);
    var rows = Enumerable.Range(0, 3).Select(i => new AssetDescriptor(
        new ResourceIdentity(snapshot.IndexContentId, i), revision, scope.Family, $"clip{i}", null,
        AssetAvailability.Available, AssetCompleteness.Complete, AssetCapabilities.None, [], [],
        Language: i == 0 ? "A" : "B")).ToArray();
    var links = rows.Select((row, index) => new LinkedFeatureReference(row.Identity,
        $"audio.media/item/{index:D12}")).ToArray();
    using var store = FeatureStore.Open(snapshot, cache);
    store.UpsertAssets(rows);
    var deps = store.SaveLinkedFeatureItems(scope, rows.Select(row => row.Label));
    var first = store.PublishLinkedFeatureProjection(deps, links, "initial");
    Require(first.HasValue && store.ReadLinkedFeaturePage<string, string>(scope, new(Limit: 1))?.Total == 3, "published count");
    store.UpsertAssets([rows[0] with { Label = "edited" }]);
    Require(store.ReadLinkedFeatureHead<string>(scope) is null &&
        store.PublishLinkedFeatureProjection(deps, links, "stale") is null, "stale dependency fence");
    deps = store.CaptureLinkedFeatureDependencies(scope);
    var second = store.PublishLinkedFeatureProjection(deps, links, "updated");
    var page = store.ReadLinkedFeaturePage<string, string>(scope, new(Language: "A"), second);
    Require(second > first && page?.Total == 1 && page.Rows.Single().Feature == "clip0" &&
        page.Rows.Single().Asset.Label == "edited" &&
        store.ReadRetainedLinkedFeatureEvidence<string>(scope, [rows[0].Identity], 1024).Single().Feature == "clip0",
        "changed label with stable evidence mapping");
    try
    {
        store.ReadLinkedFeaturePage<string, string>(scope, new(), first);
        throw new InvalidDataException("Old generation was accepted.");
    }
    catch (ArchiveException error) when (error.Code == "LinkedFeatureGenerationUnavailable") { }
    (links[0], links[1]) = (links[0] with { FeatureKey = links[1].FeatureKey }, links[1] with { FeatureKey = links[0].FeatureKey });
    var third = store.PublishLinkedFeatureProjection(deps, links, "remapped");
    Require(third > second && store.ReadLinkedFeaturePage<string, string>(scope, new(Language: "A"), third)?
        .Rows.Single().Feature == "clip1", "same count with changed evidence mapping");
}

sealed class TestCheckpoint : IAudioExportCheckpoint
{
    private readonly ConcurrentDictionary<string, AudioExportEntry> receipts = new();
    public int Count => receipts.Count;
    public Action<AudioExportEntry>? BeforeRename { get; set; }
    public AudioExportEntry? Find(string identity) => receipts.GetValueOrDefault(identity);
    public void Prepare(AudioExportEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        receipts[entry.Identity] = entry;
        BeforeRename?.Invoke(entry);
    }
}
