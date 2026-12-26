using System.IO;
using System.Text.Json;
using Deviant.Core;
using Deviant.Export;
using Deviant.Export.Audio;
using Microsoft.Data.Sqlite;

namespace Deviant.Desktop;

/// <summary>One durable intent per clip. The queue owner holds the library lock.
/// Parallel codec workers serialize only the small receipt transactions.</summary>
internal sealed class QueuedAudioCheckpoint : IAudioExportCheckpoint, IDisposable
{
    private readonly object gate = new();
    private readonly SqliteConnection connection;
    private readonly string scope;
    private readonly HashSet<string> keys;
    private readonly IDisposable directory;

    internal QueuedAudioCheckpoint(string library, ExportJob job)
    {
        var saved = job.Audio ?? throw new ArgumentException("An audio job is required.", nameof(job));
        keys = saved.Keys.ToHashSet(StringComparer.Ordinal);
        scope = SourceIdentity.HashFields("queue-audio-v1", [job.Id.ToString("N"), job.Revision.IndexContentId,
            job.Revision.PhysicalSourceStamp, Path.GetFullPath(saved.Options.OutputDirectory),
            saved.Options.Format.ToString(), saved.Options.WavFormat.ToString(), saved.Options.AllowPartialOriginal.ToString()]);
        var path = OutputSafety.ResolveOutputPath(library, "audio-checkpoints-" + job.Id.ToString("N") + ".sqlite3");
        connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString());
        directory = OutputSafety.PinDirectory(library);
        try
        {
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = """
                PRAGMA trusted_schema=OFF;
                PRAGMA synchronous=FULL;
                PRAGMA journal_mode=DELETE;
                CREATE TABLE IF NOT EXISTS Receipt(
                    identity TEXT PRIMARY KEY, scope TEXT NOT NULL, entry TEXT NOT NULL
                ) WITHOUT ROWID;
                """;
            create.ExecuteNonQuery();
        }
        catch { Dispose(); throw; }
    }

    public AudioExportEntry? Find(string identity)
    {
        lock (gate)
        {
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT entry FROM Receipt WHERE identity=$key AND scope=$scope AND length(entry)<=65536";
            read.Parameters.AddWithValue("$key", identity);
            read.Parameters.AddWithValue("$scope", scope);
            if (read.ExecuteScalar() is not string json) return null;
            try
            {
                return JsonSerializer.Deserialize<AudioExportEntry>(json)
                    ?? throw new IOException("The saved audio receipt is empty.");
            }
            catch (JsonException error) { throw new IOException("The saved audio receipt is unreadable.", error); }
        }
    }

    public void Prepare(AudioExportEntry entry, CancellationToken token)
    {
        if (!keys.Contains(entry.Identity) || entry.Status != AudioExportStatus.Pending ||
            entry.Sha256 is not { Length: 64 } || entry.SourceSha256 is not { Length: 64 } || entry.OutputLength is not >= 0)
            throw new InvalidDataException("The pending audio receipt is incomplete.");
        string json = JsonSerializer.Serialize(entry);
        if (json.Length > 65536) throw new InvalidDataException("The audio receipt is too large.");
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            using var save = connection.CreateCommand();
            save.CommandText = "INSERT OR REPLACE INTO Receipt(identity, scope, entry) VALUES($key,$scope,$entry)";
            save.Parameters.AddWithValue("$key", entry.Identity);
            save.Parameters.AddWithValue("$scope", scope);
            save.Parameters.AddWithValue("$entry", json);
            save.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        try { connection.Dispose(); }
        finally { directory.Dispose(); }
    }

    internal static void Remove(string library, Guid id)
    {
        // Only after a durable completion, removal or destination change.
        using var pin = OutputSafety.PinDirectory(library);
        var file = "audio-checkpoints-" + id.ToString("N") + ".sqlite3";
        File.Delete(OutputSafety.ResolveOutputPath(library, file));
        File.Delete(OutputSafety.ResolveOutputPath(library, file + "-journal"));
    }
}
