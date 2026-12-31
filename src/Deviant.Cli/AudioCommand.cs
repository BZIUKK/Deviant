using System.Diagnostics;
using System.Globalization;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Audio;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Export;
using Deviant.Export.Audio;
using Deviant.Formats.Audio.Model;

namespace Deviant.Cli;

public static partial class Program
{
    private static async Task<int> RunAudioAsync(Options options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var indexPath = ArchiveReader.ResolveIndex(options.Input!);
        var cacheLocation = options.Cache ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deviant", "cache");
        var tools = ResolveAudioTools(options);
        if (options.Subcommand == "export")
            PreflightAudioExportTools(tools, options.AudioFormat);
        using var cache = new CacheManager(initial: new CacheSettings(cacheLocation));
        var aliases = new AliasStore();
        var progress = new AudioConsoleProgress();
        AudioExplorerSession session;
        try
        {
            session = await AudioExplorerSession.OpenStagedAsync(indexPath, cache, aliases, tools, progress, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (ArchiveException)
        {
            throw;
        }
        catch (AudioToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ArchiveException("AudioIndexingFailed", $"Audio indexing failed: {ex.Message}", ex);
        }
        await using (session)
        {
            await WaitForAudioAsync(session, token);
            return options.Subcommand switch
            {
                "banks" => AudioBanks(options, session),
                "list" => await AudioListAsync(options, session, token),
                "show" => await AudioShowAsync(options, session, token),
                "export" => await AudioExportAsync(options, session, progress, token),
                "export-bank" => await AudioExportBankAsync(options, session, token),
                _ => throw new UsageException("audio requires a subcommand: banks, list, show, export, or export-bank.")
            };
        }
    }

    private static AudioToolPaths ResolveAudioTools(Options options)
    {
        var configured = options.AudioTools;
        if (string.IsNullOrWhiteSpace(configured))
            configured = Environment.GetEnvironmentVariable("DEVIANT_AUDIO_TOOLS");
        return string.IsNullOrWhiteSpace(configured)
            ? AudioToolPaths.Discover(applicationDirectory: AppContext.BaseDirectory)
            : AudioToolPaths.Discover(configured, applicationDirectory: AppContext.BaseDirectory);
    }

    private static bool HasAudioTool(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    private static void PreflightAudioExportTools(AudioToolPaths tools, AudioExportFormat format)
    {
        if (format == AudioExportFormat.Original) return;
        if (format == AudioExportFormat.Wav)
        {
            if (HasAudioTool(tools.VgmstreamCli)) return;
            throw new AudioToolException("WAV export requires vgmstream-cli (vgmstream-cli.exe), but it was not found. " +
                "Use --audio-tools <directory>, set DEVIANT_AUDIO_TOOLS, or keep the published tools bundle next to the executable.");
        }
        var hasFfmpeg = HasAudioTool(tools.Ffmpeg);
        var hasRemux = HasAudioTool(tools.Ww2Ogg) && HasAudioTool(tools.Revorb);
        var hasDecode = HasAudioTool(tools.VgmstreamCli);
        if (hasFfmpeg && (hasRemux || hasDecode)) return;
        var missing = new List<string>();
        if (!hasFfmpeg) missing.Add("ffmpeg");
        if (!hasRemux && !hasDecode) missing.Add("vgmstream-cli (or both ww2ogg and revorb)");
        throw new AudioToolException($"OGG export requires {string.Join(" and ", missing)}, but required audio tools were not found. " +
            "Use --audio-tools <directory>, set DEVIANT_AUDIO_TOOLS, or keep the published tools bundle next to the executable.");
    }

    private static async Task WaitForAudioAsync(AudioExplorerSession session, CancellationToken token)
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
            throw new ArchiveException("AudioIndexingFailed", $"Audio indexing failed: {detail}", ex);
        }
        token.ThrowIfCancellationRequested();
        if (!session.IsEnrichmentComplete)
        {
            var phase = session.CurrentProgress.Phase;
            throw new ArchiveException("AudioUnavailable", $"Audio indexing did not complete: {phase}.");
        }
    }

    private static int AudioBanks(Options options, AudioExplorerSession session)
    {
        var banks = session.Banks.Select(bank => new
        {
            key = bank.Key,
            id = bank.Id,
            name = bank.Name,
            label = bank.Label,
            mediaCount = bank.MediaCount,
            canExportOriginal = bank.CanExportOriginal,
            reason = bank.Reason
        }).ToArray();
        var value = new
        {
            indexContentId = session.Snapshot.IndexContentId,
            total = banks.Length,
            recordCount = session.Snapshot.Records.Count,
            mediaCount = session.MediaCount,
            languages = session.Languages,
            codecs = session.Codecs,
            categories = session.Categories,
            channelCounts = session.ChannelCounts,
            banks
        };
        Write(options, value, () =>
        {
            Console.WriteLine($"Index content ID: {session.Snapshot.IndexContentId}");
            Console.WriteLine($"Records: {session.Snapshot.Records.Count.ToString(CultureInfo.InvariantCulture)}; media: {session.MediaCount.ToString(CultureInfo.InvariantCulture)}; banks: {banks.Length.ToString(CultureInfo.InvariantCulture)}");
            Console.WriteLine($"Languages: {(session.Languages.Count == 0 ? "(none)" : string.Join(", ", session.Languages.Select(EscapeControl)))}");
            Console.WriteLine($"Codecs: {(session.Codecs.Count == 0 ? "(none)" : string.Join(", ", session.Codecs.Select(EscapeControl)))}");
            Console.WriteLine($"Categories: {(session.Categories.Count == 0 ? "(none)" : string.Join(", ", session.Categories.Select(EscapeControl)))}");
            Console.WriteLine($"Channels: {(session.ChannelCounts.Count == 0 ? "(none)" : string.Join(", ", session.ChannelCounts.Select(count => count.ToString(CultureInfo.InvariantCulture))))}");
            Console.WriteLine($"Banks ({banks.Length.ToString(CultureInfo.InvariantCulture)}):");
            foreach (var bank in banks)
            {
                var reason = string.IsNullOrWhiteSpace(bank.reason) ? "" : $"\treason={EscapeControl(bank.reason)}";
                Console.WriteLine($"key={EscapeControl(bank.key)}\tid={bank.id.ToString(CultureInfo.InvariantCulture)}" +
                    $"\tname={EscapeControl(bank.name)}\tlabel={EscapeControl(bank.label)}" +
                    $"\tmedia={bank.mediaCount.ToString(CultureInfo.InvariantCulture)}" +
                    $"\tcanExportOriginal={(bank.canExportOriginal ? "true" : "false")}{reason}");
            }
        });
        return 0;
    }

    private static async Task<int> AudioListAsync(Options options, AudioExplorerSession session, CancellationToken token)
    {
        var query = BuildAudioQuery(options, forSelection: false);
        var page = await session.QueryAsync(query, token);
        var media = page.Rows.Select(row =>
        {
            var descriptor = row.Descriptor;
            var source = row.SourceMedia;
            var capabilities = descriptor.Capabilities;
            object? originalSlice = source?.OriginalSlice is { } original
                ? new { volume = Path.GetFileName(original.FilePath), offset = original.Offset, length = original.Length }
                : (object?)null;
            object? didxExtent = source?.DidxExtent is { } didx
                ? new { volume = Path.GetFileName(didx.FilePath), offset = didx.Offset, length = didx.Length }
                : (object?)null;
            object? sourceDetails = source is null ? null : new
            {
                id = source.Id,
                idHex = "0x" + source.Id.ToString("X8", CultureInfo.InvariantCulture),
                idText = source.IdText,
                name = source.Name,
                displayLabel = source.DisplayLabel,
                bankName = source.BankName,
                bankKey = source.BankKey,
                state = source.State,
                containerValidity = source.ContainerValidity,
                sampleRate = source.SampleRate,
                resolutionDetails = source.ResolutionDetails,
                volume = Path.GetFileName(source.Slice.FilePath),
                slice = new { volume = Path.GetFileName(source.Slice.FilePath), offset = source.Slice.Offset, length = source.Slice.Length },
                originalSlice,
                didxExtent
            };
            return new
            {
                identity = row.Identity.Key,
                ordinal = row.Identity.Ordinal,
                memberPath = row.Identity.MemberPath,
                label = row.Label,
                userAlias = row.UserAlias,
                bank = row.Bank,
                bankKey = source?.BankKey ?? descriptor.GroupKey,
                category = row.Category,
                language = descriptor.Language ?? source?.Language,
                codec = descriptor.Codec ?? source?.Codec,
                duration = descriptor.DurationSeconds ?? source?.Duration,
                durationText = row.DurationText,
                channels = descriptor.Channels ?? source?.Channels,
                availability = descriptor.Availability,
                completeness = FormatCompleteness(source?.Completeness ?? DescriptorCompleteness(descriptor.Completeness)),
                hydrated = row.IsHydrated,
                capabilities = new
                {
                    original = capabilities.HasFlag(AssetCapabilities.Original),
                    wav = capabilities.HasFlag(AssetCapabilities.Wav),
                    ogg = capabilities.HasFlag(AssetCapabilities.Ogg),
                    preview = capabilities.HasFlag(AssetCapabilities.Preview),
                    partialPreview = capabilities.HasFlag(AssetCapabilities.PartialPreview)
                },
                source = sourceDetails
            };
        }).ToArray();
        Write(options, new { total = page.Total, offset = query.Offset, limit = query.Limit, media }, () =>
        {
            foreach (var row in page.Rows) Console.WriteLine(FormatAudioListLine(row));
        });
        return 0;
    }

    private static async Task<int> AudioShowAsync(Options options, AudioExplorerSession session, CancellationToken token)
    {
        var identity = options.Identities[0];
        if (identity.IndexContentId != session.Snapshot.IndexContentId)
            throw new ArchiveException("AudioMediaNotFound", $"Audio media '{identity.Key}' does not belong to this archive revision.");
        AudioExplorerRow row;
        try
        {
            row = await session.PrepareSelectedMediaAsync(identity, token);
        }
        catch (ArchiveException ex) when (ex.Code is "MissingMedia" or "InvalidIdentity")
        {
            throw new ArchiveException("AudioMediaNotFound", $"Audio media '{identity.Key}' was not found in this archive revision.", ex);
        }
        Write(options, new { media = row }, () => PrintAudioDetails(row));
        return 0;
    }

    private static async Task<int> AudioExportAsync(Options options, AudioExplorerSession session,
        IProgress<AudioExplorerProgress> audioProgress, CancellationToken token)
    {
        var outputRoot = Path.GetFullPath(options.Output!);
        OutputSafety.ValidateOutputRoot(outputRoot, session.Snapshot.SourceRoot);
        IReadOnlyList<AudioExplorerRow> rows;
        if (options.Identities.Count > 0)
        {
            var foreign = options.Identities.FirstOrDefault(identity => identity.IndexContentId != session.Snapshot.IndexContentId);
            if (foreign is not null)
                throw new ArchiveException("AudioMediaNotFound", $"Audio media '{foreign.Key}' does not belong to this archive revision.");
            try
            {
                rows = await session.ReadSelectionAsync(options.Identities.Select(identity => identity.Key), token);
            }
            catch (ArchiveException ex) when (ex.Code == "MissingMedia")
            {
                throw new ArchiveException("AudioMediaNotFound", ex.Message, ex);
            }
        }
        else if (options.All)
        {
            rows = await session.ReadMatchingAsync(new AudioExplorerQuery(), audioProgress, token);
        }
        else
        {
            var query = BuildAudioQuery(options, forSelection: true);
            rows = await session.ReadMatchingAsync(query, audioProgress, token);
        }
        if (rows.Count == 0)
            throw new ArchiveException("EmptySelection", "The selection contains no audio resources to export.");
        var review = session.Review(rows);
        var exportOptions = new AudioExportOptions(outputRoot, options.AudioFormat, options.AudioWavFormat,
            options.Overwrite, options.AllowPartialOriginal, options.ConversionWorkers);
        var progress = new AudioExportConsoleProgress();
        var report = await session.ExportAsync(review, exportOptions, progress, token);
        Write(options, new { report }, () => PrintAudioExportReport(report));
        return AudioExportExitCode(report);
    }

    private static async Task<int> AudioExportBankAsync(Options options, AudioExplorerSession session, CancellationToken token)
    {
        var bank = session.Banks.FirstOrDefault(candidate => string.Equals(candidate.Key, options.BankKey, StringComparison.Ordinal))
            ?? throw new ArchiveException("AudioBankNotFound",
                $"Audio bank '{options.BankKey}' was not found in this archive. Use 'deviant audio banks' to list banks.");
        if (!bank.CanExportOriginal)
            throw new ArchiveException("AudioBankUnavailable",
                $"Audio bank '{bank.Key}' has no exportable container: {bank.Reason ?? "the bank payload is unavailable"}.");
        var outputRoot = Path.GetFullPath(options.Output!);
        OutputSafety.ValidateOutputRoot(outputRoot, session.Snapshot.SourceRoot);
        var report = await session.ExportBankAsync(bank.Key, outputRoot, options.Overwrite, token);
        Write(options, new { report }, () => PrintAudioExportReport(report));
        return AudioExportExitCode(report);
    }

    private static AudioExplorerQuery BuildAudioQuery(Options options, bool forSelection)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return new AudioExplorerQuery(
            Search: Clean(options.Search),
            BankKey: Clean(options.BankKey),
            Language: Clean(options.Language),
            Codec: Clean(options.Codec),
            MinimumDuration: options.MinimumDuration,
            MaximumDuration: options.MaximumDuration,
            Channels: options.Channels,
            Availability: options.Availability,
            Completeness: options.Completeness,
            Offset: forSelection ? 0 : options.Offset,
            Limit: forSelection ? 128 : options.Limit,
            Sort: options.Sort,
            Descending: options.Descending,
            Category: Clean(options.Category));
    }

    private static string FormatAudioListLine(AudioExplorerRow row)
    {
        var descriptor = row.Descriptor;
        var media = row.SourceMedia;
        var codec = descriptor.Codec ?? media?.Codec;
        var language = descriptor.Language ?? media?.Language;
        var duration = descriptor.DurationSeconds ?? media?.Duration;
        var channels = descriptor.Channels ?? media?.Channels;
        var completeness = media?.Completeness ?? DescriptorCompleteness(descriptor.Completeness);
        return $"{EscapeControl(row.Identity.Key)}" +
            $"\tcodec={DisplayValue(codec)}" +
            $"\tlanguage={DisplayValue(language)}" +
            $"\tduration={(duration is { } value ? value.ToString("0.###", CultureInfo.InvariantCulture) : "")}" +
            $"\tchannels={(channels is { } count ? count.ToString(CultureInfo.InvariantCulture) : "")}" +
            $"\tavailability={descriptor.Availability}" +
            $"\tcompleteness={FormatCompleteness(completeness)}" +
            $"\tbank={EscapeControl(row.Bank)}" +
            $"\tlabel={EscapeControl(row.Label)}";
    }

    private static void PrintAudioDetails(AudioExplorerRow row)
    {
        var descriptor = row.Descriptor;
        Console.WriteLine($"Identity: {EscapeControl(row.Identity.Key)}");
        Console.WriteLine($"Label: {EscapeControl(row.Label)}");
        Console.WriteLine($"User alias: {DisplayValue(row.UserAlias)}");
        Console.WriteLine($"Bank: {EscapeControl(row.Bank)}");
        Console.WriteLine($"Category: {DisplayValue(row.Category)}");
        Console.WriteLine("Descriptor:");
        Console.WriteLine($"  Revision: {EscapeControl(descriptor.Revision.IndexContentId)}; physical source stamp {EscapeControl(descriptor.Revision.PhysicalSourceStamp)}");
        Console.WriteLine($"  Family: {descriptor.Family}; group key: {DisplayValue(descriptor.GroupKey)}");
        Console.WriteLine($"  Availability: {descriptor.Availability}; completeness: {DescriptorCompleteness(descriptor.Completeness)}");
        Console.WriteLine($"  Capabilities: {FormatCapabilities(descriptor.Capabilities)}");
        Console.WriteLine($"  Language: {DisplayValue(descriptor.Language ?? row.SourceMedia?.Language)}; codec: {DisplayValue(descriptor.Codec ?? row.SourceMedia?.Codec)}");
        Console.WriteLine($"  Duration: {(descriptor.DurationSeconds is { } duration ? duration.ToString("0.###", CultureInfo.InvariantCulture) + " s" : "(unknown)")}; channels: {(descriptor.Channels is { } channels ? channels.ToString(CultureInfo.InvariantCulture) : "(unknown)")}");
        Console.WriteLine($"  Reason: {DisplayValue(descriptor.Reason)}");
        if (row.SourceMedia is not { } media)
        {
            Console.WriteLine("Source media: (not loaded)");
            return;
        }
        Console.WriteLine("Source media:");
        Console.WriteLine($"  Identity: {EscapeControl(media.Identity?.Key)}; payload identity: {DisplayValue(media.PayloadIdentity?.Key)}");
        Console.WriteLine($"  ID: {media.IdText}; key: {DisplayValue(media.Key)}; name: {DisplayValue(media.Name)}; display label: {DisplayValue(media.DisplayLabel)}");
        Console.WriteLine($"  Bank: {DisplayValue(media.BankName)}; bank key: {DisplayValue(media.BankKey)}");
        Console.WriteLine($"  Language: {EscapeControl(media.Language)}; category: {DisplayValue(media.Category)}; codec: {DisplayValue(media.Codec)}; MIDI: {(media.Midi is null ? "(none)" : $"{media.Midi.Format}/{media.Midi.TrackCount} tracks, division {media.Midi.Division}")}");
        Console.WriteLine($"  State: {media.State}; completeness: {FormatCompleteness(media.Completeness)}; container: {media.ContainerValidity}; availability: {media.Availability}; source declarations complete: {(media.SourceDeclarationProcessingComplete ? "true" : "false")}");
        Console.WriteLine($"  Sample rate: {media.SampleRate.ToString(CultureInfo.InvariantCulture)} Hz; channels: {media.Channels.ToString(CultureInfo.InvariantCulture)}; duration: {(media.Duration is { } value ? value.ToString("0.###", CultureInfo.InvariantCulture) + " s" : "(unknown)")}; measured duration: {(media.MeasuredDuration is { } measured ? measured.ToString("0.###", CultureInfo.InvariantCulture) + " s" : "(unknown)")}");
        Console.WriteLine($"  Slice: {FormatAudioSlice(media.Slice)}");
        Console.WriteLine($"  Original slice: {(media.OriginalSlice is null ? "(none)" : FormatAudioSlice(media.OriginalSlice))}");
        Console.WriteLine($"  DIDX extent: {(media.DidxExtent is null ? "(none)" : FormatAudioSlice(media.DidxExtent))}");
        Console.WriteLine($"  RIFF: {(media.IsRiff ? "true" : "false")}; name kind: {media.NameKind}; subtitle: {DisplayValue(media.Subtitle)}; resolution: {DisplayValue(media.ResolutionDetails)}");
        Console.WriteLine($"  Events ({media.EventKeys.Count.ToString(CultureInfo.InvariantCulture)}): {(media.EventKeys.Count == 0 ? "(none)" : string.Join(", ", media.EventKeys.Select(EscapeControl)))}");
        Console.WriteLine($"  Aliases ({media.Aliases.Count.ToString(CultureInfo.InvariantCulture)}): {(media.Aliases.Count == 0 ? "(none)" : string.Join(", ", media.Aliases.Select(EscapeControl)))}");
        Console.WriteLine($"  Names ({media.Names.Count.ToString(CultureInfo.InvariantCulture)}): {(media.Names.Count == 0 ? "(none)" : string.Join(", ", media.Names.Select(name => $"{EscapeControl(name.Text)} [{name.Kind}; {EscapeControl(name.Namespace)}; {EscapeControl(name.Source)}]")))}");
        Console.WriteLine($"  Source evidence: {media.SourceEvidence.Count.ToString(CultureInfo.InvariantCulture)}; candidates: {media.Candidates.Count.ToString(CultureInfo.InvariantCulture)}; rejected candidates: {media.CandidateRejections.Count.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Unavailable reason: {DisplayValue(row.UnavailableReason)}");
    }

    private static void PrintAudioExportReport(AudioExportReport report)
    {
        var manifest = report.Manifest;
        var completed = manifest.Entries.Count(entry => entry.Status == AudioExportStatus.Completed);
        var skipped = manifest.Entries.Count(entry => entry.Status == AudioExportStatus.Skipped);
        var failed = manifest.Entries.Count(entry => entry.Status == AudioExportStatus.Failed);
        var cancelled = manifest.Entries.Count(entry => entry.Status == AudioExportStatus.Cancelled);
        Console.WriteLine($"Manifest: {report.ManifestPath}");
        Console.WriteLine($"Source index: {EscapeControl(manifest.SourceIndex)}");
        Console.WriteLine($"Index content ID: {manifest.IndexContentId}");
        Console.WriteLine($"Physical source stamp: {manifest.PhysicalSourceStamp}");
        Console.WriteLine($"Format: {manifest.Options.Format}; WAV format: {manifest.Options.WavFormat}; overwrite={manifest.Options.Overwrite}; allowPartialOriginal={manifest.Options.AllowPartialOriginal}; conversionWorkers={manifest.Options.ConversionWorkers}; cancelled={manifest.Cancelled}");
        Console.WriteLine($"Started: {manifest.StartedAt.ToString("O", CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Finished: {manifest.FinishedAt.ToString("O", CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Entries: {manifest.Entries.Count.ToString(CultureInfo.InvariantCulture)}; completed: {completed.ToString(CultureInfo.InvariantCulture)}; skipped: {skipped.ToString(CultureInfo.InvariantCulture)}; failed: {failed.ToString(CultureInfo.InvariantCulture)}; cancelled: {cancelled.ToString(CultureInfo.InvariantCulture)}");
        foreach (var entry in manifest.Entries)
        {
            var detail = entry.ErrorCode is null
                ? ""
                : $" ({EscapeControl(entry.ErrorCode)}{(string.IsNullOrWhiteSpace(entry.Diagnostic) ? "" : ": " + EscapeControl(entry.Diagnostic))})";
            Console.WriteLine($"{EscapeControl(entry.Identity)}\t{entry.Status}\t{EscapeControl(entry.RelativeOutput)}{detail}");
        }
    }

    private static int AudioExportExitCode(AudioExportReport report)
    {
        var manifest = report.Manifest;
        if (manifest.Cancelled)
        {
            Console.Error.WriteLine("Export cancelled; the manifest was written.");
            return 130;
        }
        var failed = manifest.Entries.Count(entry => entry.Status is AudioExportStatus.Failed or AudioExportStatus.Cancelled);
        if (failed > 0)
        {
            Console.Error.WriteLine($"Export completed with {failed.ToString(CultureInfo.InvariantCulture)} failed entries.");
            return 2;
        }
        return 0;
    }

    private static MediaCompleteness DescriptorCompleteness(AssetCompleteness completeness) => completeness switch
    {
        AssetCompleteness.Complete => MediaCompleteness.Complete,
        AssetCompleteness.Partial => MediaCompleteness.Fragment,
        _ => MediaCompleteness.Unverified
    };

    private static string FormatCompleteness(MediaCompleteness completeness) => completeness switch
    {
        MediaCompleteness.Complete => "Complete",
        MediaCompleteness.Fragment => "Partial",
        _ => "Unclassified"
    };

    private static string FormatCapabilities(AssetCapabilities capabilities)
    {
        var names = new List<string>();
        if (capabilities.HasFlag(AssetCapabilities.Original)) names.Add("original");
        if (capabilities.HasFlag(AssetCapabilities.Wav)) names.Add("wav");
        if (capabilities.HasFlag(AssetCapabilities.Ogg)) names.Add("ogg");
        if (capabilities.HasFlag(AssetCapabilities.Preview)) names.Add("preview");
        if (capabilities.HasFlag(AssetCapabilities.PartialPreview)) names.Add("partial-preview");
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }

    private static string FormatAudioSlice(DataSlice slice) =>
        $"{EscapeControl(Path.GetFileName(slice.FilePath))}@{slice.Offset.ToString(CultureInfo.InvariantCulture)}+{slice.Length.ToString(CultureInfo.InvariantCulture)}";

    private sealed class AudioConsoleProgress : IProgress<AudioExplorerProgress>
    {
        private readonly object gate = new();
        private string? lastPhase;
        private int lastPercent = -1;
        private long lastTimestamp = Stopwatch.GetTimestamp();

        public void Report(AudioExplorerProgress value)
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
                var detail = string.IsNullOrWhiteSpace(value.Detail) ? "" : $"; {EscapeControl(value.Detail)}";
                Console.Error.WriteLine($"{EscapeControl(value.Phase)}: {percent.ToString(CultureInfo.InvariantCulture)}% ({completed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}{detail})");
                lastPhase = value.Phase;
                lastPercent = percent;
                lastTimestamp = now;
            }
        }
    }

    private sealed class AudioExportConsoleProgress : IProgress<AudioProgress>
    {
        private readonly object gate = new();
        private string? lastPhase;
        private int lastPercent = -1;
        private long lastTimestamp = Stopwatch.GetTimestamp();

        public void Report(AudioProgress value)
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
                var detail = string.IsNullOrWhiteSpace(value.Detail) ? "" : $"; {EscapeControl(value.Detail)}";
                Console.Error.WriteLine($"{EscapeControl(value.Phase)}: {percent.ToString(CultureInfo.InvariantCulture)}% ({completed.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)}{detail})");
                lastPhase = value.Phase;
                lastPercent = percent;
                lastTimestamp = now;
            }
        }
    }
}
