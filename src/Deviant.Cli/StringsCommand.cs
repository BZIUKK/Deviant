using System.Diagnostics;
using System.Globalization;
using System.Text;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export.Localization;
using Deviant.Formats.Localization.Model;

namespace Deviant.Cli;

public static partial class Program
{
    private static async Task<int> RunStringsAsync(Options options, ArchiveSnapshot snapshot, CancellationToken token)
    {
        var cacheLocation = options.Cache ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deviant", "cache");
        var progress = new LocalizationConsoleProgress();
        await using var session = await LocalizationSession.OpenAsync(snapshot, cacheLocation, progress, token);
        ResourceIdentity? source = null;
        if (options.Subcommand is "list" or "export")
            source = ResolveLocalizationSource(session, options);
        await WaitForLocalizationAsync(session, token);
        return options.Subcommand switch
        {
            "list" => await StringsListAsync(options, session, source, token),
            "show" => await StringsShowAsync(options, session, token),
            "export" => await StringsExportAsync(options, session, source, progress, token),
            "sources" => StringsSources(options, session),
            _ => throw new UsageException("strings requires a subcommand: list, show, export, or sources.")
        };
    }

    private static async Task WaitForLocalizationAsync(LocalizationSession session, CancellationToken token)
    {
        try
        {
            await session.EnrichmentTask.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var detail = ex is ArchiveException archive ? $"{archive.Code}: {ex.Message}" : ex.Message;
            throw new ArchiveException("LocalizationIndexingFailed", $"Localization indexing failed: {detail}", ex);
        }
        token.ThrowIfCancellationRequested();
        if (!session.IsEnrichmentComplete)
            throw new ArchiveException("LocalizationUnavailable", $"Localization indexing did not complete: {session.Status}.");
    }

    private static ResourceIdentity? ResolveLocalizationSource(LocalizationSession session, Options options)
    {
        if (options.SourceOrdinal is not long ordinal) return null;
        if (!session.Resources.Any(resource => resource.Ordinal == ordinal))
            throw new UsageException($"--source {ordinal.ToString(CultureInfo.InvariantCulture)} is not a type-1016 localization resource in this archive.");
        return new ResourceIdentity(session.Snapshot.IndexContentId, ordinal);
    }

    private static LocalizationQuery BuildLocalizationQuery(Options options, ResourceIdentity? source)
    {
        var availability = options.Status switch
        {
            null => (AssetAvailability?)null,
            LocalizationRecordStatus.Complete => AssetAvailability.Available,
            LocalizationRecordStatus.Unresolved => AssetAvailability.Missing,
            LocalizationRecordStatus.Malformed => AssetAvailability.Malformed,
            LocalizationRecordStatus.Unsupported => AssetAvailability.Unsupported,
            _ => throw new InvalidOperationException("Unknown localization record status.")
        };
        return new LocalizationQuery(
            Search: options.Search,
            Language: options.Language,
            Source: source,
            Kind: options.Kind,
            Availability: availability,
            Offset: options.Offset,
            Limit: options.Limit,
            ExactKey: options.ExactKey,
            Sort: options.Sort,
            Descending: options.Descending);
    }

    private static async Task<int> StringsListAsync(Options options, LocalizationSession session, ResourceIdentity? source, CancellationToken token)
    {
        var query = BuildLocalizationQuery(options, source);
        var page = await session.QueryAsync(query, token);
        Write(options, new { total = page.Total, offset = query.Offset, limit = query.Limit, records = page.Records }, () =>
        {
            foreach (var record in page.Records) Console.WriteLine(FormatRecordLine(record));
        });
        return 0;
    }

    private static async Task<int> StringsShowAsync(Options options, LocalizationSession session, CancellationToken token)
    {
        var identity = options.Identities[0];
        if (identity.IndexContentId != session.Snapshot.IndexContentId)
            throw new ArchiveException("LocalizationRecordNotFound", $"Localization record '{identity.Key}' does not belong to this archive revision.");
        var records = await session.GetRecordsAsync([identity], token);
        if (records.Count == 0)
            throw new ArchiveException("LocalizationRecordNotFound", $"Localization record '{identity.Key}' was not found.");
        var record = records[0];
        var variants = await session.GetVariantsAsync(record.Identity, token);
        var otherOccurrences = await session.GetOtherOccurrencesAsync(record.Identity, token);
        Write(options, new { record, variants, otherOccurrences }, () => PrintRecordDetails(record, variants, otherOccurrences));
        return 0;
    }

    private static async Task<int> StringsExportAsync(Options options, LocalizationSession session, ResourceIdentity? source,
        IProgress<LocalizationReadProgress> progress, CancellationToken token)
    {
        var selection = options.Identities.Count > 0
            ? LocalizationExportSelection.Selected(options.Identities)
            : LocalizationExportSelection.Matching(BuildLocalizationQuery(options, source) with { Offset = 0, Limit = 10_000 });
        var report = await session.ExportAsync(selection, options.Format, options.Output!, progress, token);
        Write(options, new { report }, () => PrintLocalizationExportReport(report));
        if (report.Manifest.Cancelled)
        {
            Console.Error.WriteLine("Export cancelled; the manifest was written.");
            return 130;
        }
        if (report.Manifest.FailedCount > 0 || report.Manifest.FailureDiagnostic is not null)
        {
            var detail = report.Manifest.FailureDiagnostic is null ? "" : ": " + report.Manifest.FailureDiagnostic;
            Console.Error.WriteLine($"Export completed with {report.Manifest.FailedCount} failed entries{detail}");
            return 2;
        }
        return 0;
    }

    private static int StringsSources(Options options, LocalizationSession session)
    {
        var languages = session.Languages;
        var summary = session.Summary;
        var sources = session.Sources;
        var value = new
        {
            indexContentId = session.Snapshot.IndexContentId,
            metadataContentId = session.MetadataContentId,
            recordCount = session.RecordCount,
            languages,
            summary,
            sources = sources.Select(item => new
            {
                ordinal = item.Identity.Ordinal,
                identityKey = item.Identity.Key,
                label = item.Label,
                volume = item.RelativeName,
                package = item.Package,
                count = item.RecordCount
            }).ToArray()
        };
        Write(options, value, () =>
        {
            Console.WriteLine($"Index content ID: {session.Snapshot.IndexContentId}");
            Console.WriteLine($"Metadata content ID: {session.MetadataContentId ?? "(none)"}");
            Console.WriteLine($"Record count: {session.RecordCount.ToString(CultureInfo.InvariantCulture)}");
            Console.WriteLine($"Languages: {(languages.Count == 0 ? "(none)" : string.Join(", ", languages.Select(EscapeControl)))}");
            Console.WriteLine($"Summary: kinds={FormatCounts(summary.KindCounts)}; statuses={FormatCounts(summary.StatusCounts)}; versions={FormatCounts(summary.VersionCounts)}; diagnostics={FormatCounts(summary.DiagnosticCounts)}");
            Console.WriteLine($"Sources ({sources.Count.ToString(CultureInfo.InvariantCulture)}):");
            foreach (var item in sources)
                Console.WriteLine($"ordinal={item.Identity.Ordinal.ToString(CultureInfo.InvariantCulture)}\tidentityKey={EscapeControl(item.Identity.Key)}\tlabel={EscapeControl(item.Label)}\tvolume={EscapeControl(item.RelativeName)}\tpackage={item.Package.ToString(CultureInfo.InvariantCulture)}\tcount={item.RecordCount.ToString(CultureInfo.InvariantCulture)}");
        });
        return 0;
    }

    private static void PrintRecordDetails(LocalizationRecord record,
        IReadOnlyList<LocalizationRecord> variants, IReadOnlyList<LocalizationRecord> otherOccurrences)
    {
        Console.WriteLine("Record:");
        PrintRecordFull(record);
        Console.WriteLine($"Variants ({variants.Count.ToString(CultureInfo.InvariantCulture)}):");
        if (variants.Count == 0) Console.WriteLine("  (none)");
        else foreach (var variant in variants) Console.WriteLine("  " + FormatRecordLine(variant));
        Console.WriteLine($"Other occurrences ({otherOccurrences.Count.ToString(CultureInfo.InvariantCulture)}):");
        if (otherOccurrences.Count == 0) Console.WriteLine("  (none)");
        else foreach (var occurrence in otherOccurrences) Console.WriteLine("  " + FormatRecordLine(occurrence));
    }

    private static void PrintRecordFull(LocalizationRecord record)
    {
        Console.WriteLine($"  Identity: {EscapeControl(record.Identity.Key)}");
        Console.WriteLine($"  Resource: {EscapeControl(record.ResourceIdentity.Key)}; ordinal={record.ResourceOrdinal.ToString(CultureInfo.InvariantCulture)}; type={record.ResourceType.ToString(CultureInfo.InvariantCulture)}; version={record.Version.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Language: {DisplayValue(record.Language)}; raw={DisplayValue(record.RawLanguageCode)}; index={record.LanguageIndex.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Kind: {record.Kind}; status: {record.Status}");
        Console.WriteLine($"  Key: {DisplayValue(record.Key)}");
        Console.WriteLine($"  Text: {DisplayValue(record.Text)}");
        Console.WriteLine($"  Encoding: {DisplayValue(record.Encoding)}");
        Console.WriteLine($"  Record: offset={record.RecordOffset.ToString(CultureInfo.InvariantCulture)}; keyIndex={record.KeyIndex.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  RecordExtent: source={EscapeControl(record.RecordExtent.RelativeSource)}; offset={record.RecordExtent.Offset.ToString(CultureInfo.InvariantCulture)}; length={record.RecordExtent.Length.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  FieldExtents: {FormatExtents(record.FieldExtents)}");
        Console.WriteLine($"  UnknownFields: {FormatUnknownFields(record.UnknownFields)}");
        Console.WriteLine($"  PointerKind: {(record.PointerKind is int kind ? kind.ToString(CultureInfo.InvariantCulture) : "(none)")}");
        Console.WriteLine($"  PointerPayloadBase64: {DisplayValue(record.PointerPayloadBase64)}");
        Console.WriteLine($"  Diagnostic: {DisplayValue(record.Diagnostic)}");
    }

    private static string FormatRecordLine(LocalizationRecord record) =>
        $"{EscapeControl(record.Identity.Key)}\tordinal={record.ResourceOrdinal.ToString(CultureInfo.InvariantCulture)}\tlanguage={EscapeControl(record.Language)}\tkind={record.Kind}\tstatus={record.Status}\tkey={EscapeControl(record.Key)}\ttext={EscapeControl(record.Text)}";

    private static void PrintLocalizationExportReport(LocalizationExportReport report)
    {
        var manifest = report.Manifest;
        Console.WriteLine($"Data: {report.DataPath}");
        Console.WriteLine($"Manifest: {report.ManifestPath}");
        Console.WriteLine($"Schema version: {manifest.SchemaVersion.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Source index: {EscapeControl(manifest.SourceIndex)}");
        Console.WriteLine($"Index content ID: {manifest.IndexContentId}");
        Console.WriteLine($"Physical source stamp: {manifest.PhysicalSourceStamp}");
        Console.WriteLine($"Format: {manifest.Format}; cancelled={manifest.Cancelled}");
        Console.WriteLine($"Started: {manifest.StartedAt.ToString("O", CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Finished: {manifest.FinishedAt.ToString("O", CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Matched: {manifest.MatchedCount.ToString(CultureInfo.InvariantCulture)}; completed: {manifest.CompletedCount.ToString(CultureInfo.InvariantCulture)}; failed: {manifest.FailedCount.ToString(CultureInfo.InvariantCulture)}; cancelled: {manifest.CancelledCount.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Data SHA-256: {manifest.DataSha256 ?? "(none)"}");
        if (manifest.FailureDiagnostic is not null) Console.WriteLine($"Failure: {EscapeControl(manifest.FailureDiagnostic)}");
    }

    private static string FormatExtents(IReadOnlyList<LocalizationExtent> extents) =>
        extents.Count == 0 ? "(none)" : string.Join(", ", extents.Select(extent =>
            $"{EscapeControl(extent.Field)}={EscapeControl(extent.RelativeSource)}@{extent.Offset.ToString(CultureInfo.InvariantCulture)}+{extent.Length.ToString(CultureInfo.InvariantCulture)}"));

    private static string FormatUnknownFields(IReadOnlyDictionary<string, string> fields) =>
        fields.Count == 0 ? "(none)" : string.Join(", ", fields.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{EscapeControl(pair.Key)}={EscapeControl(pair.Value)}"));

    private static string FormatCounts(IReadOnlyDictionary<string, long> counts) =>
        counts.Count == 0 ? "(none)" : string.Join(", ", counts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{EscapeControl(pair.Key)}={pair.Value.ToString(CultureInfo.InvariantCulture)}"));

    private static string DisplayValue(string? value) => value is null ? "(none)" : EscapeControl(value);

    private static string EscapeControl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '\r': builder.Append("\\r"); break;
                case '\n': builder.Append("\\n"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (char.IsControl(character) || character is '\u2028' or '\u2029')
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(character);
                    break;
            }
        }
        return builder.ToString();
    }

    private sealed class LocalizationConsoleProgress : IProgress<LocalizationReadProgress>
    {
        private readonly object gate = new();
        private string? lastPhase;
        private int lastPercent = -1;
        private long lastTimestamp = Stopwatch.GetTimestamp();

        public void Report(LocalizationReadProgress value)
        {
            lock (gate)
            {
                var now = Stopwatch.GetTimestamp();
                var total = Math.Max(0, value.Total);
                var completed = Math.Max(0, value.Completed);
                var percent = total <= 0 ? 0 : (int)Math.Clamp(completed * 100d / total, 0, 100);
                var phaseChanged = !string.Equals(lastPhase, value.Phase, StringComparison.Ordinal);
                var complete = total > 0 && completed >= total;
                var elapsedMilliseconds = Stopwatch.GetElapsedTime(lastTimestamp, now).TotalMilliseconds;
                if (!phaseChanged && (complete ? lastPercent == 100 : (percent < lastPercent + 5 || elapsedMilliseconds < 1000))) return;
                var recordPart = value.Records > 0 ? $"; {value.Records.ToString(CultureInfo.InvariantCulture)} records" : "";
                Console.Error.WriteLine($"{value.Phase}: {percent.ToString(CultureInfo.InvariantCulture)}% ({completed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}{recordPart})");
                lastPhase = value.Phase;
                lastPercent = percent;
                lastTimestamp = now;
            }
        }
    }
}
