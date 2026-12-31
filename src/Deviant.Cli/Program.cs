using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Export;
using Deviant.Export.Audio;
using Deviant.Export.Localization;
using Deviant.Formats.Localization.Model;
using MediaCompleteness = Deviant.Formats.Audio.Model.MediaCompleteness;
using System.Diagnostics;

namespace Deviant.Cli;

public static partial class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        using var timer = new Timer(_ => cancellation.Cancel(), null, Timeout.Infinite, Timeout.Infinite);
        Options? parsedOptions = null;
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            var options = parsedOptions = Options.Parse(args);
            if (options.Help)
            {
                Console.Out.WriteLine(options.HelpText());
                return 0;
            }
            if (options.CancelAfterMilliseconds is int delay) timer.Change(delay, Timeout.Infinite);
            return await RunAsync(options, cancellation.Token);
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Options.Usage);
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation cancelled.");
            return 130;
        }
        catch (ManifestWriteException ex)
        {
            var failure = new { error = "ManifestWriteFailed", message = "Outputs were retained, but the export manifest could not be finalized.", ex.ManifestPath, ex.Manifest };
            if (parsedOptions?.Json == true) Console.Error.WriteLine(JsonSerializer.Serialize(failure, JsonOptions));
            else
            {
                Console.Error.WriteLine($"Manifest finalization failed at {ex.ManifestPath}; completed outputs were retained.");
                foreach (var entry in ex.Manifest.Entries)
                    Console.Error.WriteLine($"{entry.Ordinal}: {entry.Status} {entry.RelativeOutput}");
            }
            return 2;
        }
        catch (LocalizationManifestWriteException ex)
        {
            var failure = new { error = "LocalizationManifestWriteFailed", message = "The localization data output was retained, but the export manifest could not be finalized.", ex.DataPath, ex.ManifestPath, ex.Manifest };
            if (parsedOptions?.Json == true) Console.Error.WriteLine(JsonSerializer.Serialize(failure, JsonOptions));
            else
            {
                Console.Error.WriteLine($"Manifest finalization failed at {ex.ManifestPath}; data output was retained at {ex.DataPath}.");
                Console.Error.WriteLine($"Matched: {ex.Manifest.MatchedCount}; completed: {ex.Manifest.CompletedCount}; failed: {ex.Manifest.FailedCount}; cancelled: {ex.Manifest.CancelledCount}.");
                if (ex.Manifest.FailureDiagnostic is not null) Console.Error.WriteLine(ex.Manifest.FailureDiagnostic);
            }
            return 2;
        }
        catch (AudioManifestWriteException ex)
        {
            var failure = new { error = "AudioManifestWriteFailed", message = "Exported audio outputs were retained, but the audio export manifest could not be finalized.", ex.ManifestPath, ex.Manifest };
            if (parsedOptions?.Json == true) Console.Error.WriteLine(JsonSerializer.Serialize(failure, JsonOptions));
            else
            {
                Console.Error.WriteLine($"Audio manifest finalization failed at {ex.ManifestPath}; completed audio outputs were retained.");
                foreach (var entry in ex.Manifest.Entries)
                    Console.Error.WriteLine($"{entry.Identity}: {entry.Status} {entry.RelativeOutput}");
            }
            return 2;
        }
        catch (AudioToolException ex)
        {
            Console.Error.WriteLine($"Audio tool error: {ex.Message}");
            if (!string.IsNullOrWhiteSpace(ex.Diagnostic)) Console.Error.WriteLine(ex.Diagnostic);
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static async Task<int> RunAsync(Options options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (options.Command == "audio")
            return await RunAudioAsync(options, token);
        var reader = new ArchiveReader();
        var snapshot = await reader.OpenAsync(options.Input!, new ConsoleProgress(), token);
        if (options.Command == "strings")
            return await RunStringsAsync(options, snapshot, token);
        if (options.Command == "movies")
            return await RunMoviesAsync(options, snapshot, token);
        using var catalog = CatalogService.Open(snapshot, options.Cache, token);
        switch (options.Command)
        {
            case "list":
            {
                var query = options.Query();
                var rows = catalog.Query(query, token);
                Write(options, new { total = catalog.Count(query with { Offset = 0, Limit = 10_000 }), offset = query.Offset, limit = query.Limit, resources = rows },
                    () => PrintRows(rows));
                return rows.Any(r => r.Validity != ResourceValidity.Valid) ? 2 : 0;
            }
            case "inspect":
                return Inspect(options, snapshot, catalog, token);
            case "verify":
                return await VerifyAsync(options, snapshot, catalog, token);
            case "extract":
                return await ExtractAsync(options, snapshot, catalog, token);
            default:
                throw new UsageException("Command must be list, inspect, extract, verify, strings, movies, or audio.");
        }
    }

    private static int Inspect(Options options, ArchiveSnapshot snapshot, IResourceCatalog catalog, CancellationToken token)
    {
        if (options.Ordinals.Count > 0)
        {
            var wanted = options.Ordinals.ToHashSet();
            var rows = QueryAll(catalog, options.Query() with { Limit = 10_000, Offset = 0 }, token)
                .Where(r => wanted.Contains(r.Ordinal)).ToArray();
            if (rows.Length != wanted.Count)
                throw new UsageException("One or more selected ordinals are not present in the current query result.");
            Write(options, new { resources = rows }, () => PrintRows(rows));
            return rows.Any(r => r.Validity != ResourceValidity.Valid) ? 2 : 0;
        }

        var report = new
        {
            index = Path.GetFileName(snapshot.IndexPath), snapshot.IndexContentId, snapshot.Version,
            snapshot.UnknownHeaderWord, snapshot.DeclaredCount, actualRecords = snapshot.Records.Count,
            volumes = snapshot.Volumes.Select(v => new { v.Package, v.RelativeName, exists = v.Stamp.Exists, v.Stamp.Length, v.Stamp.Reliable, v.Stamp.Error }),
            diagnostics = snapshot.Diagnostics,
            catalog = new { catalog.CacheKey, catalog.ReusedIndexRows, count = catalog.Count(new ResourceQuery(Limit: 10_000)) }
        };
        Write(options, report, () =>
        {
            Console.WriteLine($"Index: {Path.GetFileName(snapshot.IndexPath)}");
            Console.WriteLine($"Content ID: {snapshot.IndexContentId}");
            Console.WriteLine($"Version: {snapshot.Version}; declared records: {snapshot.DeclaredCount}; parsed records: {snapshot.Records.Count}");
            foreach (var volume in snapshot.Volumes)
                Console.WriteLine($"Volume {volume.Package}: {volume.RelativeName}; exists={volume.Stamp.Exists}; length={volume.Stamp.Length}; reliable={volume.Stamp.Reliable}");
            foreach (var diagnostic in snapshot.Diagnostics) Console.WriteLine($"Diagnostic {diagnostic.Code}: {diagnostic.Message}");
        });
        return snapshot.Diagnostics.Count > 0 || snapshot.Records.Any(r => r.Validity != ResourceValidity.Valid) ? 2 : 0;
    }

    private static async Task<int> VerifyAsync(Options options, ArchiveSnapshot snapshot, IResourceCatalog catalog, CancellationToken token)
    {
        var rows = QueryAll(catalog, new ResourceQuery(Limit: 10_000), token);
        var invalid = rows.Count(r => r.Validity != ResourceValidity.Valid);
        if (options.FullContent)
        {
            var verified = await ArchiveVerifier.VerifyContentAsync(snapshot, new ConsoleProgress(), token);
            Write(options, new { mode = "full-content", result = verified, invalidResources = invalid }, () =>
            {
                Console.WriteLine($"Full content verification completed for {verified.Files.Count} files.");
                Console.WriteLine($"Index content ID: {verified.IndexContentId}");
                Console.WriteLine($"Archive content ID: {verified.ArchiveContentId}");
            });
        }
        else
        {
            var bounds = new
            {
                mode = "bounds-summary", total = rows.Count, valid = rows.Count - invalid, invalid,
                diagnostics = snapshot.Diagnostics, volumes = snapshot.Volumes.Select(v => new { v.Package, v.RelativeName, exists = v.Stamp.Exists, v.Stamp.Length })
            };
            Write(options, bounds, () => Console.WriteLine($"Bounds summary: {rows.Count - invalid}/{rows.Count} records valid; {snapshot.Diagnostics.Count} diagnostics."));
        }
        return invalid > 0 || snapshot.Diagnostics.Count > 0 ? 2 : 0;
    }

    private static async Task<int> ExtractAsync(Options options, ArchiveSnapshot snapshot, IResourceCatalog catalog, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(options.Output)) throw new UsageException("extract requires --output <directory>.");
        var hasFilters = options.Type is not null || options.Id is not null || options.Package is not null ||
                         !string.IsNullOrWhiteSpace(options.Search) || options.Ordinals.Count > 0;
        if (!options.All && !hasFilters) throw new UsageException("extract requires --all or at least one selection filter.");
        var query = options.Query() with { Offset = options.Ordinals.Count > 0 || options.All ? 0 : options.Offset,
            Limit = options.All || options.Ordinals.Count > 0 ? 10_000 : options.Limit };
        var selected = options.All || options.Ordinals.Count > 0
            ? QueryAll(catalog, query with { Offset = 0, Limit = 10_000 }, token)
            : catalog.Query(query, token);
        if (options.Ordinals.Count > 0)
        {
            var ordinals = options.Ordinals.ToHashSet();
            selected = selected.Where(r => ordinals.Contains(r.Ordinal)).ToArray();
            if (selected.Count != ordinals.Count) throw new UsageException("One or more selected ordinals are not present in the current filtered result.");
        }
        if (selected.Count == 0) throw new UsageException("The selection contains no resources to extract.");
        OutputSafety.ValidateOutputRoot(options.Output, snapshot.SourceRoot);
        var service = new RawExportService();
        var plan = service.Plan(snapshot, new ExportOptions(options.Output, options.Overwrite), selected);
        Console.Error.WriteLine($"Exporting {plan.Items.Count} resources...");
        var report = await service.RunAsync(plan, new ExportConsoleProgress(), token);
        Write(options, new { report.Manifest, report.ManifestPath }, () =>
        {
            Console.WriteLine($"Export manifest: {report.ManifestPath}");
            foreach (var entry in report.Manifest.Entries)
                Console.WriteLine($"{entry.Ordinal}: {entry.Status} {entry.RelativeOutput}{(entry.ErrorCode is null ? "" : " (" + entry.ErrorCode + ")")}");
        });
        return ExportExitCode(report.Manifest);
    }

    public static int ExportExitCode(ExportManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Cancelled) return 130;
        return manifest.Entries.Any(e => e.Status is ExportStatus.Failed or ExportStatus.Cancelled) ? 2 : 0;
    }

    private static IReadOnlyList<ResourceRecord> QueryAll(IResourceCatalog catalog, ResourceQuery query, CancellationToken token)
    {
        var count = catalog.Count(query with { Limit = 10_000, Offset = 0 });
        var result = new List<ResourceRecord>(checked((int)Math.Min(count, int.MaxValue)));
        for (long offset = 0; offset < count; offset += 10_000)
        {
            token.ThrowIfCancellationRequested();
            result.AddRange(catalog.Query(query with { Limit = 10_000, Offset = offset }, token));
        }
        return result;
    }

    private static void Write<T>(Options options, T value, Action text)
    {
        if (options.Json) Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
        else text();
    }

    private static void PrintRows(IEnumerable<ResourceRecord> rows)
    {
        foreach (var row in rows)
            Console.WriteLine($"{row.Ordinal}\ttype=0x{row.Type:X8}\tflags=0x{row.Flags:X8}\tid=0x{row.Id:X8} ({row.Id})\tpackage={row.Package}\toffset={row.Offset}\tstored={row.StoredSize}\talt={row.AlternativeSize}\t{row.VolumeName}\t{row.Validity}");
    }

    private sealed class ConsoleProgress : IProgress<ArchiveProgress>
    {
        private readonly object gate = new();
        private readonly Dictionary<string, (int Percent, long Timestamp)> states = new(StringComparer.Ordinal);
        public void Report(ArchiveProgress value)
        {
            lock (gate)
            {
                var now = Stopwatch.GetTimestamp();
                var percent = value.Total <= 0 ? 100 : (int)Math.Clamp((double)value.Completed * 100d / value.Total, 0, 100);
                if (!states.TryGetValue(value.Phase, out var previous))
                {
                    Console.Error.WriteLine($"{value.Phase}...");
                    states[value.Phase] = (percent, now);
                    return;
                }
                var elapsedMilliseconds = Stopwatch.GetElapsedTime(previous.Timestamp, now).TotalMilliseconds;
                if (percent < 100 && (percent < previous.Percent + 5 || elapsedMilliseconds < 1000)) return;
                Console.Error.WriteLine($"{value.Phase}: {percent}% ({value.Completed}/{value.Total})");
                states[value.Phase] = (percent, now);
            }
        }
    }

    private sealed class ExportConsoleProgress : IProgress<ExportProgress>
    {
        private readonly object gate = new();
        private int lastPercent;
        private long lastTimestamp = Stopwatch.GetTimestamp();

        public void Report(ExportProgress value)
        {
            lock (gate)
            {
                var now = Stopwatch.GetTimestamp();
                var total = Math.Max(1, value.TotalFiles);
                var fraction = value.Length <= 0 ? 1d : Math.Clamp((double)value.BytesWritten / value.Length, 0d, 1d);
                var position = Math.Clamp((value.CompletedFiles + fraction) / total, 0d, 1d);
                var percent = (int)(position * 100d);
                var complete = value.TotalFiles > 0 && value.CompletedFiles >= value.TotalFiles;
                var elapsedMilliseconds = Stopwatch.GetElapsedTime(lastTimestamp, now).TotalMilliseconds;
                if (!complete && (percent < lastPercent + 5 || elapsedMilliseconds < 1000)) return;
                Console.Error.WriteLine($"Export: {value.CompletedFiles}/{value.TotalFiles} files; resource {value.Ordinal}, {value.BytesWritten}/{value.Length} bytes ({percent}%).");
                lastPercent = percent;
                lastTimestamp = now;
            }
        }
    }

    public sealed class Options
    {
        private static readonly string[] StringOnlyOptions = ["--language", "--kind", "--status", "--source", "--exact-key", "--sort", "--descending", "--format", "--identity"];
        private static readonly string[] QueryFilterOptions = ["--search", "--language", "--kind", "--status", "--source", "--exact-key", "--sort", "--descending"];
        private static readonly string[] CommonOptions = ["--input", "--cache", "--json", "--cancel-after"];
        private static readonly string[] AudioOnlyOptions = ["--audio-tools", "--bank", "--codec", "--min-duration", "--max-duration", "--channels", "--availability", "--completeness", "--category", "--wav-format", "--allow-partial-original", "--conversion-workers"];
        private static readonly string[] AudioCommonOptions = ["--input", "--cache", "--json", "--cancel-after", "--audio-tools"];
        private static readonly string[] AudioFilterOptions = ["--search", "--bank", "--language", "--codec", "--min-duration", "--max-duration", "--channels", "--availability", "--completeness", "--category"];
        private static readonly string[] AudioQueryOptions = ["--search", "--bank", "--language", "--codec", "--min-duration", "--max-duration", "--channels", "--availability", "--completeness", "--category", "--sort", "--descending"];

        public required string Command { get; init; }
        public string? Subcommand { get; private set; }
        public bool Help { get; private set; }
        public string? Input { get; private set; }
        public string? Cache { get; private set; }
        public bool Json { get; private set; }
        public uint? Type { get; private set; }
        public uint? Id { get; private set; }
        public uint? Package { get; private set; }
        public string? Search { get; private set; }
        public long Offset { get; private set; }
        public int Limit { get; private set; } = 100;
        public string? Output { get; private set; }
        public bool All { get; private set; }
        public bool Overwrite { get; private set; }
        public bool FullContent { get; private set; }
        public int? CancelAfterMilliseconds { get; private set; }
        public List<long> Ordinals { get; } = [];
        public string? Language { get; private set; }
        public LocalizationRecordKind? Kind { get; private set; }
        public LocalizationRecordStatus? Status { get; private set; }
        public long? SourceOrdinal { get; private set; }
        public string? ExactKey { get; private set; }
        public AssetSort Sort { get; private set; } = AssetSort.Default;
        public bool Descending { get; private set; }
        public LocalizationExportFormat Format { get; private set; } = LocalizationExportFormat.Json;
        public List<ResourceIdentity> Identities { get; } = [];
        public string? AudioTools { get; private set; }
        public string? BankKey { get; private set; }
        public string? Codec { get; private set; }
        public string? Category { get; private set; }
        public double? MinimumDuration { get; private set; }
        public double? MaximumDuration { get; private set; }
        public int? Channels { get; private set; }
        public AssetAvailability? Availability { get; private set; }
        public MediaCompleteness? Completeness { get; private set; }
        public AudioExportFormat AudioFormat { get; private set; } = AudioExportFormat.Original;
        public WavFormat AudioWavFormat { get; private set; } = WavFormat.Pcm16;
        public bool AllowPartialOriginal { get; private set; }
        public int ConversionWorkers { get; private set; }

        public ResourceQuery Query() => new(Type, Id, Package, Search, Offset, Limit);

        public static string Usage =>
            """
            Usage: deviant <list|inspect|extract|verify> --input <index> [--cache <dir>] [--json] [--type <uint>] [--id <uint>] [--package <uint>] [--search <text>] [--offset <n>] [--limit <1..10000>] [--ordinal <n[,n...]>] [--all] [--output <dir>] [--overwrite] [--full-content] [--cancel-after <ms>]
                   deviant strings list --input <index> [--search <text>] [--language <code>] [--kind <Text|Pointer|Opaque>] [--status <Complete|Unresolved|Malformed|Unsupported>] [--source <ordinal>] [--exact-key <key>] [--sort <Default|Name|Language|Codec|Availability>] [--descending] [--offset <n>] [--limit <1..10000>] [--cache <dir>] [--json] [--cancel-after <ms>]
                   deviant strings show --input <index> --identity <identity-key> [--cache <dir>] [--json] [--cancel-after <ms>]
                   deviant strings export --input <index> --output <file> [--format <json|csv>] [filters] [--identity <key>[,<key>...]] [--cache <dir>] [--json] [--cancel-after <ms>]
                   deviant strings sources --input <index> [--cache <dir>] [--json] [--cancel-after <ms>]
                   deviant movies list --input <index> [--search <text>] [--id <native-id>] [--offset <n>] [--limit <1..10000>] [--json] [--cancel-after <ms>]
                   deviant movies show --input <index> (--ordinal <n> | --id <native-id>) [--json] [--cancel-after <ms>]
                   deviant movies extract --input <index> --output <directory> (--all | [--search <text>] [--id <native-id>] [--ordinal <n[,n...]>]) [--overwrite] [--json] [--cancel-after <ms>]
                   deviant audio banks --input <index> [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]
                   deviant audio list --input <index> [filters] [--sort <Default|Name|Language|Codec|Duration|Channels|Availability|Completeness>] [--descending] [--offset <n>] [--limit <1..10000>] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]
                   deviant audio show --input <index> --identity <identity-key> [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]
                   deviant audio export --input <index> --output <directory> [--format <Original|Wav|Ogg>] (--all | --identity <key>[,<key>...] | [filters]) [--overwrite] [--allow-partial-original] [--wav-format <Pcm16|Pcm24|Float32>] [--conversion-workers <n>] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]
                   deviant audio export-bank --input <index> --bank <bank-key> --output <directory> [--overwrite] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]
            """;

        public string HelpText() => Command switch
        {
            "strings" => Subcommand switch
            {
                "list" => """
                    Usage: deviant strings list --input <index-or-folder> [--search <text>] [--language <code>] [--kind <Text|Pointer|Opaque>] [--status <Complete|Unresolved|Malformed|Unsupported>] [--source <resource-ordinal>] [--exact-key <stored-key>] [--sort <Default|Name|Language|Codec|Availability>] [--descending] [--offset <n>] [--limit <1..10000>] [--cache <dir>] [--json] [--cancel-after <ms>]

                    Search or list localized records after localization indexing completes.
                    --search matches localization keys, text, language codes, and diagnostics.
                    --status Complete maps to available records, Unresolved to missing, and Malformed/Unsupported to their status.
                    """,
                "show" => """
                    Usage: deviant strings show --input <index-or-folder> --identity <identity-key> [--cache <dir>] [--json] [--cancel-after <ms>]

                    Show one localized record, same-resource same-key language variants, and occurrences in other localization resources.
                    The identity key format is <IndexContentId>:<Ordinal>:<MemberPath>.
                    """,
                "export" => """
                    Usage: deviant strings export --input <index-or-folder> --output <file> [--format <json|csv>] [--search <text>] [--language <code>] [--kind <Text|Pointer|Opaque>] [--status <Complete|Unresolved|Malformed|Unsupported>] [--source <resource-ordinal>] [--exact-key <stored-key>] [--sort <Default|Name|Language|Codec|Availability>] [--descending] [--identity <key>[,<key>...]] [--cache <dir>] [--json] [--cancel-after <ms>]

                    Export all matching localized records or selected identities to a JSON or CSV data file.
                    A manifest is written next to the data file as <output>.manifest.json. With no filters or identities, all records are exported.
                    --identity is repeatable and comma-separated; it cannot be combined with query filters. --offset and --limit are not export options.
                    """,
                "sources" => """
                    Usage: deviant strings sources --input <index-or-folder> [--cache <dir>] [--json] [--cancel-after <ms>]

                    List localization source choices (ordinal, identity, label, volume, package, count), languages, and index summary details.
                    """,
                _ => """
                    Usage: deviant strings <list|show|export|sources> --input <index-or-folder> [options]

                    Subcommands:
                      list    Search or list localized records with filters and pagination.
                      show    Show one record with language variants and other occurrences.
                      export  Export matching records or selected identities as JSON or CSV.
                      sources List localization sources and languages.

                    Run 'deviant strings <subcommand> --help' for command-specific options.
                    """
            },
            "movies" => Subcommand switch
            {
                "list" => """
                    Usage: deviant movies list --input <index-or-folder> [--search <text>] [--id <native-id>] [--offset <n>] [--limit <1..10000>] [--json] [--cancel-after <ms>]

                    List validated KB2j/VIDEORES movies ordered by stored name/label then record ordinal.
                    --search matches stored name/label, native ID (decimal), and record ordinal (decimal), case-insensitively.
                    --id filters by exact native movie ID (decimal or 0x hexadecimal). Zero matches is not an error.
                    """,
                "show" => """
                    Usage: deviant movies show --input <index-or-folder> (--ordinal <n> | --id <native-id>) [--json] [--cancel-after <ms>]

                    Show validated movie metadata and record details. Provide exactly one of --ordinal or --id.
                    --id must identify exactly one movie; if multiple movies share the native ID, use --ordinal instead.
                    """,
                "extract" => """
                    Usage: deviant movies extract --input <index-or-folder> --output <directory> (--all | [--search <text>] [--id <native-id>] [--ordinal <n[,n...]>]) [--overwrite] [--json] [--cancel-after <ms>]

                    Extract selected validated KB2j/VIDEORES movies as raw Bink .bk2 streams.
                    --all cannot be combined with selection filters. Without --all, provide at least one of --search, --id, or --ordinal.
                    --ordinal narrows other filters and every requested ordinal must be a validated movie in the archive.
                    --offset and --limit are not supported. Existing files are skipped unless --overwrite is given.
                    Output files are named m<ordinal>_id_<native-id>.bk2 using the raw Bink stream; no MP4 conversion is performed.
                    """,
                _ => """
                    Usage: deviant movies <list|show|extract> --input <index-or-folder> [options]

                    Subcommands:
                      list     List validated Bink movies with search, ID filter, and pagination.
                      show     Show full metadata for one validated Bink movie.
                      extract  Extract selected validated Bink movies as raw .bk2 streams.

                    Only validated KB2j/VIDEORES movies stored in the archive are included.
                    Raw Bink extraction does not transcode to MP4; play or convert .bk2 files with an external tool.
                    Run 'deviant movies <subcommand> --help' for command-specific options.
                    """
            },
            "audio" => Subcommand switch
            {
                "banks" => """
                    Usage: deviant audio banks --input <index-or-folder> [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]

                    List audio banks (key, ID, name, label, media count, original-export capability) and an audio index summary
                    with languages, codecs, categories, and channel counts after audio indexing completes.
                    """,
                "list" => """
                    Usage: deviant audio list --input <index-or-folder> [--search <text>] [--bank <bank-key>] [--language <code>] [--codec <codec>] [--category <category>] [--min-duration <seconds>] [--max-duration <seconds>] [--channels <n>] [--availability <Available|Missing|Ambiguous|Unsupported|Malformed>] [--completeness <Complete|Unclassified|Partial>] [--sort <Default|Name|Language|Codec|Duration|Channels|Availability|Completeness>] [--descending] [--offset <n>] [--limit <1..10000>] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]

                    Search or list indexed audio clips with filters, sorting, and pagination.
                    --search matches clip labels, stored names, aliases, event names, bank names, IDs, and identity keys.
                    Metadata and name search is supported; audio transcripts and waveforms are not searchable.
                    """,
                "show" => """
                    Usage: deviant audio show --input <index-or-folder> --identity <identity-key> [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]

                    Show one audio clip with its descriptor and hydrated source media details.
                    The identity key format is <IndexContentId>:<Ordinal>:<MemberPath>.
                    """,
                "export" => """
                    Usage: deviant audio export --input <index-or-folder> --output <directory> [--format <Original|Wav|Ogg>] [--search <text>] [--bank <bank-key>] [--language <code>] [--codec <codec>] [--category <category>] [--min-duration <seconds>] [--max-duration <seconds>] [--channels <n>] [--availability <Available|Missing|Ambiguous|Unsupported|Malformed>] [--completeness <Complete|Unclassified|Partial>] [--sort <Default|Name|Language|Codec|Duration|Channels|Availability|Completeness>] [--descending] [--identity <key>[,<key>...]] [--all] [--overwrite] [--allow-partial-original] [--wav-format <Pcm16|Pcm24|Float32>] [--conversion-workers <n>] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]

                    Export selected audio clips as original .wem/.mid bytes (default), WAV, or OGG.
                    Select with --all, --identity, or at least one query filter. With no selector, nothing is exported.
                    --identity is repeatable and comma-separated; it cannot be combined with --all or query filters.
                    --offset and --limit are pagination options for audio list only.
                    Original export needs no audio tools. WAV requires vgmstream-cli. OGG requires ffmpeg plus either
                    ww2ogg and revorb or vgmstream-cli. A JSON manifest is written in the output directory.
                    """,
                "export-bank" => """
                    Usage: deviant audio export-bank --input <index-or-folder> --bank <bank-key> --output <directory> [--overwrite] [--cache <dir>] [--audio-tools <dir>] [--json] [--cancel-after <ms>]

                    Export one audio bank's original container bytes (.bnk) to the output directory.
                    Find bank keys with 'deviant audio banks'. Original bank export needs no audio tools.
                    A JSON manifest is written in the output directory.
                    """,
                _ => """
                    Usage: deviant audio <banks|list|show|export|export-bank> --input <index-or-folder> [options]

                    Subcommands:
                      banks        List audio banks and index summary after audio indexing completes.
                      list         Search or list audio clips with filters, sorting, and pagination.
                      show         Show one clip with descriptor and hydrated source media details.
                      export       Export selected clips as original bytes, WAV, or OGG with a manifest.
                      export-bank  Export one audio bank's original container bytes with a manifest.

                    Shared options: --cache <dir>, --audio-tools <dir>, --json, --cancel-after <ms>.
                    --audio-tools selects a verified audio tools bundle (otherwise DEVIANT_AUDIO_TOOLS or a tools folder
                    next to the executable is used). Original exports need no audio tools.
                    Run 'deviant audio <subcommand> --help' for command-specific options.
                    """
            },
            "list" => "Usage: deviant list --input <index> [filters] [--offset 0] [--limit 100] [--cache <dir>] [--json] [--cancel-after <ms>]",
            "inspect" => "Usage: deviant inspect --input <index> [filters] [--ordinal <n[,n...]>] [--cache <dir>] [--json] [--cancel-after <ms>]",
            "extract" => "Usage: deviant extract --input <index> --output <directory> (--all | filters) [--ordinal <n[,n...]>] [--overwrite] [--cache <dir>] [--json] [--cancel-after <ms>]",
            "verify" => "Usage: deviant verify --input <index> [--full-content] [--cache <dir>] [--json] [--cancel-after <ms>]",
            _ => Usage
        };

        public static Options Parse(string[] args)
        {
            if (args.Length == 0) throw new UsageException("A command is required.");
            var command = args[0].ToLowerInvariant();
            if (command is "--help" or "-h") return new Options { Command = "help", Help = true };
            if (command is not ("list" or "inspect" or "extract" or "verify" or "strings" or "movies" or "audio"))
                throw new UsageException("Unknown command: " + args[0]);
            string? subcommand = null;
            var start = 1;
            if (command == "strings")
            {
                if (args.Length == 1) throw new UsageException("strings requires a subcommand: list, show, export, or sources.");
                var candidate = args[1].ToLowerInvariant();
                if (candidate is "--help" or "-h")
                    return new Options { Command = command, Help = true };
                if (candidate is not ("list" or "show" or "export" or "sources"))
                    throw new UsageException("Unknown strings subcommand: " + args[1] + ". Expected list, show, export, or sources.");
                subcommand = candidate;
                start = 2;
            }
            else if (command == "movies")
            {
                if (args.Length == 1) throw new UsageException("movies requires a subcommand: list, show, or extract.");
                var candidate = args[1].ToLowerInvariant();
                if (candidate is "--help" or "-h")
                    return new Options { Command = command, Help = true };
                if (candidate is not ("list" or "show" or "extract"))
                    throw new UsageException("Unknown movies subcommand: " + args[1] + ". Expected list, show, or extract.");
                subcommand = candidate;
                start = 2;
            }
            else if (command == "audio")
            {
                if (args.Length == 1) throw new UsageException("audio requires a subcommand: banks, list, show, export, or export-bank.");
                var candidate = args[1].ToLowerInvariant();
                if (candidate is "--help" or "-h")
                    return new Options { Command = command, Help = true };
                if (candidate is not ("banks" or "list" or "show" or "export" or "export-bank"))
                    throw new UsageException("Unknown audio subcommand: " + args[1] + ". Expected banks, list, show, export, or export-bank.");
                subcommand = candidate;
                start = 2;
            }
            var result = new Options { Command = command, Subcommand = subcommand };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = start; i < args.Length; i++)
            {
                var option = args[i];
                if (option is "--help" or "-h")
                    return new Options { Command = command, Subcommand = subcommand, Help = true };
                seen.Add(option);
                string Value()
                {
                    if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException($"{option} requires a value.");
                    return args[i];
                }
                switch (option)
                {
                    case "--input": result.Input = Value(); break;
                    case "--cache": result.Cache = Value(); break;
                    case "--json": result.Json = true; break;
                    case "--type": result.Type = ParseUInt(Value(), option); break;
                    case "--id": result.Id = ParseUInt(Value(), option); break;
                    case "--package": result.Package = ParseUInt(Value(), option); break;
                    case "--search": result.Search = Value(); break;
                    case "--offset": result.Offset = ParseLong(Value(), option); if (result.Offset < 0) throw new UsageException("--offset must be zero or greater."); break;
                    case "--limit": result.Limit = ParseBoundedInt(Value(), option, 1, 10_000); break;
                    case "--output": result.Output = Value(); break;
                    case "--ordinal":
                        foreach (var entry in Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var ordinal = ParseLong(entry, option);
                            if (ordinal < 0) throw new UsageException("Ordinals must be zero or greater.");
                            result.Ordinals.Add(ordinal);
                        }
                        break;
                    case "--all": result.All = true; break;
                    case "--overwrite": result.Overwrite = true; break;
                    case "--full-content": result.FullContent = true; break;
                    case "--cancel-after": result.CancelAfterMilliseconds = ParseBoundedInt(Value(), option, 0, int.MaxValue); break;
                    case "--language": result.Language = Value(); break;
                    case "--kind":
                        result.Kind = ParseEnumName(Value(), option, LocalizationRecordKind.Text, LocalizationRecordKind.Pointer, LocalizationRecordKind.Opaque);
                        break;
                    case "--status":
                        result.Status = ParseEnumName(Value(), option, LocalizationRecordStatus.Complete, LocalizationRecordStatus.Unresolved,
                            LocalizationRecordStatus.Malformed, LocalizationRecordStatus.Unsupported);
                        break;
                    case "--source":
                        var sourceOrdinal = ParseLong(Value(), option);
                        if (sourceOrdinal < 0) throw new UsageException("--source must be zero or greater.");
                        result.SourceOrdinal = sourceOrdinal;
                        break;
                    case "--exact-key": result.ExactKey = Value(); break;
                    case "--sort":
                        result.Sort = command == "audio"
                            ? ParseEnumName(Value(), option, AssetSort.Default, AssetSort.Name, AssetSort.Language, AssetSort.Codec,
                                AssetSort.Duration, AssetSort.Channels, AssetSort.Availability, AssetSort.Completeness)
                            : ParseEnumName(Value(), option, AssetSort.Default, AssetSort.Name, AssetSort.Language, AssetSort.Codec, AssetSort.Availability);
                        break;
                    case "--descending": result.Descending = true; break;
                    case "--format":
                        if (command == "audio")
                        {
                            result.AudioFormat = ParseEnumName(Value(), option, AudioExportFormat.Original, AudioExportFormat.Wav, AudioExportFormat.Ogg);
                            break;
                        }
                        var format = Value();
                        result.Format = format.Equals("json", StringComparison.OrdinalIgnoreCase) ? LocalizationExportFormat.Json
                            : format.Equals("csv", StringComparison.OrdinalIgnoreCase) ? LocalizationExportFormat.Csv
                            : throw new UsageException("--format must be json or csv.");
                        break;
                    case "--audio-tools": result.AudioTools = Value(); break;
                    case "--bank": result.BankKey = Value(); break;
                    case "--codec": result.Codec = Value(); break;
                    case "--category": result.Category = Value(); break;
                    case "--min-duration": result.MinimumDuration = ParseDuration(Value(), option); break;
                    case "--max-duration": result.MaximumDuration = ParseDuration(Value(), option); break;
                    case "--channels": result.Channels = ParseBoundedInt(Value(), option, 1, int.MaxValue); break;
                    case "--availability":
                        result.Availability = ParseEnumName(Value(), option, AssetAvailability.Available, AssetAvailability.Missing,
                            AssetAvailability.Ambiguous, AssetAvailability.Unsupported, AssetAvailability.Malformed);
                        break;
                    case "--completeness": result.Completeness = ParseCompleteness(Value(), option); break;
                    case "--wav-format":
                        result.AudioWavFormat = ParseEnumName(Value(), option, WavFormat.Pcm16, WavFormat.Pcm24, WavFormat.Float32);
                        break;
                    case "--allow-partial-original": result.AllowPartialOriginal = true; break;
                    case "--conversion-workers": result.ConversionWorkers = ParseBoundedInt(Value(), option, 0, int.MaxValue); break;
                    case "--identity":
                        var entries = Value().Split(',');
                        foreach (var rawEntry in entries)
                        {
                            var entry = rawEntry.Trim();
                            if (entry.Length == 0) throw new UsageException("--identity contains an empty identity key.");
                            result.Identities.Add(ParseIdentityKey(entry, option));
                        }
                        break;
                    default: throw new UsageException("Unknown option: " + option);
                }
            }
            if (string.IsNullOrWhiteSpace(result.Input)) throw new UsageException("--input is required.");
            if (command == "strings") ValidateStringsOptions(result, seen);
            else if (command == "movies") ValidateMoviesOptions(result, seen);
            else if (command == "audio") ValidateAudioOptions(result, seen);
            else ValidateLegacyOptions(result, seen);
            return result;
        }

        private static void ValidateLegacyOptions(Options result, HashSet<string> seen)
        {
            foreach (var option in AudioOnlyOptions)
                if (seen.Contains(option)) throw new UsageException($"{option} applies only to audio.");
            foreach (var option in StringOnlyOptions)
                if (seen.Contains(option)) throw new UsageException($"{option} applies only to strings.");
            if (result.Ordinals.Distinct().Count() != result.Ordinals.Count) throw new UsageException("An ordinal was selected more than once.");
            if (result.Command != "extract" && (result.Output is not null || result.Overwrite || result.All)) throw new UsageException("--output, --overwrite, and --all apply only to extract.");
            if (result.Command == "extract" && string.IsNullOrWhiteSpace(result.Output)) throw new UsageException("extract requires --output <directory>.");
            if (result.Command == "extract" && !result.All && result.Type is null && result.Id is null && result.Package is null &&
                string.IsNullOrWhiteSpace(result.Search) && result.Ordinals.Count == 0)
                throw new UsageException("extract requires --all or at least one selection filter.");
            if (result.Command != "verify" && result.FullContent) throw new UsageException("--full-content applies only to verify.");
        }

        private static void ValidateStringsOptions(Options result, HashSet<string> seen)
        {
            foreach (var option in new[] { "--type", "--id", "--package", "--ordinal" })
                if (seen.Contains(option)) throw new UsageException($"{option} is not supported by strings commands.");
            if (seen.Contains("--overwrite")) throw new UsageException("--overwrite applies only to extract.");
            if (seen.Contains("--all")) throw new UsageException("--all applies only to extract.");
            if (seen.Contains("--full-content")) throw new UsageException("--full-content applies only to verify.");

            var allowed = new HashSet<string>(CommonOptions, StringComparer.Ordinal);
            switch (result.Subcommand)
            {
                case "list":
                    allowed.UnionWith(QueryFilterOptions);
                    allowed.UnionWith(["--offset", "--limit"]);
                    break;
                case "show":
                    allowed.Add("--identity");
                    break;
                case "export":
                    allowed.UnionWith(QueryFilterOptions);
                    allowed.UnionWith(["--output", "--format", "--identity"]);
                    break;
                case "sources":
                    break;
            }
            foreach (var option in seen)
            {
                if (allowed.Contains(option)) continue;
                if (result.Subcommand == "export" && (option is "--offset" or "--limit"))
                    throw new UsageException($"{option} is a pagination option for strings list and cannot be used with strings export.");
                throw new UsageException($"{option} does not apply to strings {result.Subcommand}.");
            }

            if (result.Identities.Distinct().Count() != result.Identities.Count)
                throw new UsageException("An identity was selected more than once.");
            if (result.Subcommand == "show" && result.Identities.Count == 0)
                throw new UsageException("strings show requires --identity <identity-key>.");
            if (result.Subcommand == "show" && result.Identities.Count > 1)
                throw new UsageException("strings show accepts exactly one --identity.");
            if (result.Subcommand == "export" && string.IsNullOrWhiteSpace(result.Output))
                throw new UsageException("strings export requires --output <file>.");
            if (result.Subcommand == "export" && result.Identities.Count > 0)
            {
                var filter = QueryFilterOptions.FirstOrDefault(seen.Contains);
                if (filter is not null)
                    throw new UsageException($"--identity cannot be combined with query filter option {filter}.");
            }
        }

        private static void ValidateMoviesOptions(Options result, HashSet<string> seen)
        {
            var allowed = new HashSet<string>(["--input", "--json", "--cancel-after"], StringComparer.Ordinal);
            switch (result.Subcommand)
            {
                case "list":
                    allowed.UnionWith(["--search", "--id", "--offset", "--limit"]);
                    break;
                case "show":
                    allowed.UnionWith(["--ordinal", "--id"]);
                    break;
                case "extract":
                    allowed.UnionWith(["--output", "--all", "--overwrite", "--search", "--id", "--ordinal"]);
                    break;
            }
            foreach (var option in seen)
            {
                if (allowed.Contains(option)) continue;
                if (result.Subcommand == "extract" && option is "--offset" or "--limit")
                    throw new UsageException($"{option} is a pagination option for movies list and cannot be used with movies extract.");
                throw new UsageException($"{option} does not apply to movies {result.Subcommand}.");
            }

            if (result.Ordinals.Distinct().Count() != result.Ordinals.Count)
                throw new UsageException("An ordinal was selected more than once.");

            switch (result.Subcommand)
            {
                case "list":
                    break;
                case "show":
                    if (result.Ordinals.Count > 0 && result.Id is not null)
                        throw new UsageException("movies show accepts either --ordinal or --id, not both.");
                    if (result.Ordinals.Count == 0 && result.Id is null)
                        throw new UsageException("movies show requires --ordinal <n> or --id <native-id>.");
                    if (result.Ordinals.Count > 1)
                        throw new UsageException("movies show accepts exactly one --ordinal.");
                    break;
                case "extract":
                    if (string.IsNullOrWhiteSpace(result.Output))
                        throw new UsageException("movies extract requires --output <directory>.");
                    var hasSearch = seen.Contains("--search");
                    if (hasSearch && string.IsNullOrWhiteSpace(result.Search))
                        throw new UsageException("movies extract --search requires non-empty text.");
                    var hasSelector = hasSearch || result.Id is not null || result.Ordinals.Count > 0;
                    if (result.All && hasSelector)
                        throw new UsageException("--all cannot be combined with --search, --id, or --ordinal.");
                    if (!result.All && !hasSelector)
                        throw new UsageException("movies extract requires --all or at least one of --search, --id, or --ordinal.");
                    break;
            }
        }

        private static void ValidateAudioOptions(Options result, HashSet<string> seen)
        {
            var allowed = new HashSet<string>(AudioCommonOptions, StringComparer.Ordinal);
            switch (result.Subcommand)
            {
                case "banks":
                    break;
                case "list":
                    allowed.UnionWith(AudioQueryOptions);
                    allowed.UnionWith(["--offset", "--limit"]);
                    break;
                case "show":
                    allowed.Add("--identity");
                    break;
                case "export":
                    allowed.UnionWith(AudioQueryOptions);
                    allowed.UnionWith(["--output", "--all", "--overwrite", "--identity", "--format", "--wav-format",
                        "--allow-partial-original", "--conversion-workers"]);
                    break;
                case "export-bank":
                    allowed.UnionWith(["--bank", "--output", "--overwrite"]);
                    break;
            }
            foreach (var option in seen)
            {
                if (allowed.Contains(option)) continue;
                if (result.Subcommand is "export" or "export-bank" && option is "--offset" or "--limit")
                    throw new UsageException($"{option} is a pagination option for audio list and cannot be used with audio {result.Subcommand}.");
                throw new UsageException($"{option} does not apply to audio {result.Subcommand}.");
            }

            foreach (var textOption in new[] { "--search", "--bank", "--language", "--codec", "--category" })
            {
                if (!seen.Contains(textOption)) continue;
                var value = textOption switch
                {
                    "--search" => result.Search,
                    "--bank" => result.BankKey,
                    "--language" => result.Language,
                    "--codec" => result.Codec,
                    _ => result.Category
                };
                if (string.IsNullOrWhiteSpace(value))
                    throw new UsageException($"audio {result.Subcommand} {textOption} requires a non-empty value.");
            }
            if (result.MinimumDuration is { } minimum && result.MaximumDuration is { } maximum && minimum > maximum)
                throw new UsageException("--min-duration cannot exceed --max-duration.");
            if (result.Identities.Distinct().Count() != result.Identities.Count)
                throw new UsageException("An identity was selected more than once.");

            switch (result.Subcommand)
            {
                case "show":
                    if (result.Identities.Count == 0)
                        throw new UsageException("audio show requires --identity <identity-key>.");
                    if (result.Identities.Count > 1)
                        throw new UsageException("audio show accepts exactly one --identity.");
                    break;
                case "export":
                    if (string.IsNullOrWhiteSpace(result.Output))
                        throw new UsageException("audio export requires --output <directory>.");
                    if (seen.Contains("--wav-format") && result.AudioFormat != AudioExportFormat.Wav)
                        throw new UsageException("--wav-format applies only to WAV export (--format Wav).");
                    if (seen.Contains("--allow-partial-original") && result.AudioFormat != AudioExportFormat.Original)
                        throw new UsageException("--allow-partial-original applies only to Original export (--format Original).");
                    if (result.All && result.Identities.Count > 0)
                        throw new UsageException("--all cannot be combined with --identity.");
                    if (result.Identities.Count > 0)
                    {
                        var queryOption = AudioQueryOptions.FirstOrDefault(seen.Contains);
                        if (queryOption is not null)
                            throw new UsageException($"--identity cannot be combined with query option {queryOption}.");
                    }
                    if (result.All)
                    {
                        var filter = AudioFilterOptions.FirstOrDefault(seen.Contains);
                        if (filter is not null)
                            throw new UsageException($"--all cannot be combined with query filter option {filter}.");
                    }
                    var hasFilter = AudioFilterOptions.Any(seen.Contains);
                    if (!result.All && result.Identities.Count == 0 && !hasFilter)
                        throw new UsageException("audio export requires --all, --identity, or at least one query filter.");
                    break;
                case "export-bank":
                    if (string.IsNullOrWhiteSpace(result.BankKey))
                        throw new UsageException("audio export-bank requires --bank <bank-key>.");
                    if (string.IsNullOrWhiteSpace(result.Output))
                        throw new UsageException("audio export-bank requires --output <directory>.");
                    break;
            }
        }

        private static double ParseDuration(string text, string option)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value < 0)
                throw new UsageException($"{option} must be a finite number of seconds zero or greater.");
            return value;
        }

        private static MediaCompleteness ParseCompleteness(string text, string option)
        {
            if (text.Equals("Complete", StringComparison.OrdinalIgnoreCase)) return MediaCompleteness.Complete;
            if (text.Equals("Unclassified", StringComparison.OrdinalIgnoreCase) || text.Equals("Unverified", StringComparison.OrdinalIgnoreCase))
                return MediaCompleteness.Unverified;
            if (text.Equals("Partial", StringComparison.OrdinalIgnoreCase) || text.Equals("Fragment", StringComparison.OrdinalIgnoreCase))
                return MediaCompleteness.Fragment;
            throw new UsageException($"{option} must be one of: Complete, Unclassified, Partial.");
        }

        private static TEnum ParseEnumName<TEnum>(string text, string option, params TEnum[] allowed) where TEnum : struct, Enum
        {
            foreach (var candidate in allowed)
                if (string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase)) return candidate;
            throw new UsageException($"{option} must be one of: {string.Join(", ", allowed.Select(value => value.ToString()))}.");
        }

        private static ResourceIdentity ParseIdentityKey(string text, string option)
        {
            var first = text.IndexOf(':');
            var second = first < 0 ? -1 : text.IndexOf(':', first + 1);
            if (first <= 0 || second < 0)
                throw new UsageException($"{option} must use the identity key format <IndexContentId>:<Ordinal>:<MemberPath>.");
            var indexContentId = text[..first];
            if (string.IsNullOrWhiteSpace(indexContentId))
                throw new UsageException($"{option} has an empty index content ID.");
            var ordinalText = text[(first + 1)..second];
            if (!long.TryParse(ordinalText, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) || ordinal < 0)
                throw new UsageException($"{option} has an invalid resource ordinal: {ordinalText}.");
            var memberPath = text[(second + 1)..];
            if (memberPath.Length == 0)
                throw new UsageException($"{option} has an empty member path.");
            return new ResourceIdentity(indexContentId, ordinal, memberPath);
        }

        private static uint ParseUInt(string text, string option)
        {
            var parsed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? value : (uint?)null
                : uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decimalValue) ? decimalValue : (uint?)null;
            return parsed ?? throw new UsageException($"{option} must be an unsigned 32-bit decimal or 0x-prefixed hexadecimal value.");
        }

        private static long ParseLong(string text, string option) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : throw new UsageException($"{option} must be an integer.");

        private static int ParseBoundedInt(string text, string option, int minimum, int maximum)
        {
            var value = ParseLong(text, option);
            if (value < minimum || value > maximum) throw new UsageException($"{option} must be between {minimum} and {maximum}.");
            return (int)value;
        }
    }

    private sealed class UsageException(string message) : Exception(message);
}
