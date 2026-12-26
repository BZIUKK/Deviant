using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Core;
using Deviant.Export.Audio;
using Deviant.Formats.Audio.Model;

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
