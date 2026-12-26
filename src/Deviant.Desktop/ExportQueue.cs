using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Export.Audio;

namespace Deviant.Desktop;

internal enum ExportJobState { Waiting, Running, Paused, Completed, Failed }

internal sealed record SceneExportSource(ResourceIdentity Section, ResourceIdentity Branch,
    SceneRenderScope Scope, GeometryBounds Region, int Dimension, bool Large, bool AllRegions,
    SceneFbxExportRequest Request);
internal sealed record ModelExportSource(ResourceIdentity Member, ResourceIdentity Catalog,
    NativeModelSelection Mesh, int Lod, bool Rigged);
internal sealed record TextureExportSource(ResourceIdentity Identity, uint Type, uint Id);
internal sealed record AudioExportSourceSet(string[] Keys, AudioExportOptions Options);
internal sealed record AudioReceipt(string Key, string RelativeFile, long Bytes, string Sha256);

// Store source coordinates only. Viewer objects, buffers, live handles and overwrite
// permission must never be carried over into a later process.
internal sealed record ExportJob(Guid Id, SourceRevision Revision, string Label, string Destination,
    SceneExportSource? Scene = null, ModelExportSource? Model = null,
    TextureExportSource? Texture = null, AudioExportSourceSet? Audio = null)
{
    public ExportJobState State { get; init; }
    public string? Result { get; init; }
    public AudioReceipt[] CompletedAudio { get; init; } = [];
    [JsonIgnore]
    public string OutputName => Path.GetFileName(Path.TrimEndingDirectorySeparator(Destination));
    [JsonIgnore]
    public string Kind => Scene is { } scene
        ? scene.AllRegions ? "All regions · FBX" : $"{scene.Request.Selection.Count:N0} selected · {(scene.Request.Merge ? "Merged FBX" : "FBX")}"
        : Model is { } model ? $"{(model.Rigged ? "Rigged" : "Static")} · LOD {model.Lod} · FBX"
        : Audio is { } audio ? $"{audio.Keys.Length:N0} audio · {audio.Options.Format}" : "Original texture";

    public void Validate()
    {
        if (Id == Guid.Empty || !Enum.IsDefined(State) || string.IsNullOrWhiteSpace(Revision?.IndexContentId) ||
            string.IsNullOrWhiteSpace(Revision.PhysicalSourceStamp) || string.IsNullOrWhiteSpace(Label) ||
            Label.Length > 4096 || !Path.IsPathFullyQualified(Destination) ||
            (Scene is null ? 0 : 1) + (Model is null ? 0 : 1) + (Texture is null ? 0 : 1) + (Audio is null ? 0 : 1) != 1)
            throw new InvalidDataException("Invalid export job.");
        bool Matches(ResourceIdentity? id) => id is { Ordinal: >= 0 } && id.IndexContentId == Revision.IndexContentId;
        if (Scene is { } s && (!Matches(s.Section) || !Matches(s.Branch) || !Enum.IsDefined(s.Scope) ||
            s.Dimension is < 1 or > 16384 || s.Region is null || s.Request?.Selection is not { Count: <= 65536 } picks ||
            !Enum.IsDefined(s.Request.Placement) || s.AllRegions != (picks.Count == 0) ||
            s.AllRegions && s.Scope != SceneRenderScope.Scene ||
            picks.Any(p => p is null || string.IsNullOrEmpty(p.OccurrenceKey))))
            throw new InvalidDataException("Invalid scene selection.");
        if (Model is { } m && (!Matches(m.Member) || !Matches(m.Catalog) || !Matches(m.Mesh?.MeshIdentity) ||
            m.Mesh!.GroupIndex < 0 || m.Lod < 0))
            throw new InvalidDataException("Invalid model selection.");
        if (Texture is { } t && (!Matches(t.Identity) || t.Identity.MemberPath is not null || t.Type is not (2229 or 2230)))
            throw new InvalidDataException("Invalid texture selection.");
        if (Audio is { } a)
        {
            if (a.Options is null || a.Options.Overwrite || a.Options.OutputDirectory != Destination ||
                !Enum.IsDefined(a.Options.Format) || !Enum.IsDefined(a.Options.WavFormat) ||
                a.Keys is not { Length: > 0 and <= 10000 } || a.Keys.Distinct(StringComparer.Ordinal).Count() != a.Keys.Length ||
                a.Keys.Any(key => key is null || !key.StartsWith(Revision.IndexContentId + ":", StringComparison.Ordinal)))
                throw new InvalidDataException("Invalid audio selection.");
            var keys = a.Keys.ToHashSet(StringComparer.Ordinal);
            if (CompletedAudio is null || CompletedAudio.Any(r => r is null || !keys.Remove(r.Key) ||
                string.IsNullOrWhiteSpace(r.RelativeFile) || r.Bytes < 0 || r.Sha256 is not { Length: 64 }))
                throw new InvalidDataException("Invalid audio checkpoint.");
        }
        else if (!string.Equals(Path.GetExtension(Destination), Texture is null ? ".fbx" : ".bin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the correct file extension for this export.");
    }
}

internal sealed class ExportQueueStore(string libraryRoot) : IDisposable
{
    private const int MaximumBytes = 16 * 1024 * 1024;
    private const int MaximumJobs = 512;
    private readonly string path = Path.Combine(libraryRoot, "export-queue-v1.json");
    private FileStream? ownership;
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, MaxDepth = 24, Converters = { new JsonStringEnumConverter() }
    };
    private sealed record Document(int Version, ExportJob[] Jobs);

    public ExportJob[] Load()
    {
        ownership ??= new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (!File.Exists(path)) return [];
        using var file = File.OpenRead(path);
        if (file.Length > MaximumBytes) throw new InvalidDataException("The saved export queue exceeds the supported size.");
        var document = JsonSerializer.Deserialize<Document>(file, Options);
        if (document is not { Version: 1, Jobs.Length: <= MaximumJobs } ||
            document.Jobs.Any(job => job is null) || document.Jobs.DistinctBy(job => job.Id).Count() != document.Jobs.Length)
            throw new InvalidDataException("The saved export queue is invalid. The original file has been preserved.");
        foreach (var job in document.Jobs) job.Validate();
        return document.Jobs.Select(job => job.State == ExportJobState.Running
            ? job with { State = ExportJobState.Paused, Result = "Interrupted. Check the destination before resuming." }
            : job).ToArray();
    }

    public void Save(ExportJob[] jobs)
    {
        if (ownership is null) throw new InvalidOperationException("Open the export queue first.");
        if (jobs.Length > MaximumJobs) throw new InvalidOperationException("Remove completed jobs before adding more.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new Document(1, jobs), Options);
                if (file.Length > MaximumBytes) throw new InvalidDataException("The queue is full. Remove completed jobs or queue fewer items.");
                file.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Dispose() => ownership?.Dispose();
}
