using System.Globalization;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Export;

namespace Deviant.Cli;

public static partial class Program
{
    private enum MovieExtractStatus { Extracted, Skipped, Failed, Cancelled }

    private sealed record MovieExtractEntry(long Ordinal, uint NativeId, string Label, string Output,
        MovieExtractStatus Status, string? Error);

    private static async Task<int> RunMoviesAsync(Options options, ArchiveSnapshot snapshot, CancellationToken token)
    {
        Console.Error.WriteLine("Discovering validated Bink movies...");
        var movies = await BinkMovieCatalog.DiscoverAsync(snapshot, token);
        Console.Error.WriteLine($"Found {movies.Count.ToString(CultureInfo.InvariantCulture)} validated Bink movie(s).");
        return options.Subcommand switch
        {
            "list" => MoviesList(options, movies),
            "show" => MoviesShow(options, movies),
            "extract" => await MoviesExtractAsync(options, snapshot, movies, token),
            _ => throw new UsageException("movies requires a subcommand: list, show, or extract.")
        };
    }

    private static int MoviesList(Options options, IReadOnlyList<BinkMovie> movies)
    {
        IEnumerable<BinkMovie> filtered = movies;
        var search = options.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
            filtered = filtered.Where(movie => MovieMatchesSearch(movie, search));
        if (options.Id is uint nativeId)
            filtered = filtered.Where(movie => movie.NativeId == nativeId);
        var matches = filtered.ToArray();
        var page = options.Offset > int.MaxValue
            ? Array.Empty<BinkMovie>()
            : matches.Skip((int)options.Offset).Take(options.Limit).ToArray();
        Write(options, new
        {
            total = (long)matches.Length,
            offset = options.Offset,
            limit = options.Limit,
            movies = page
        }, () =>
        {
            foreach (var movie in page) Console.WriteLine(FormatMovieListLine(movie));
        });
        return 0;
    }

    private static int MoviesShow(Options options, IReadOnlyList<BinkMovie> movies)
    {
        BinkMovie movie;
        if (options.Ordinals.Count == 1)
        {
            var ordinal = options.Ordinals[0];
            movie = movies.FirstOrDefault(candidate => candidate.Record.Ordinal == ordinal)
                ?? throw new ArchiveException("MovieNotFound",
                    $"No validated Bink movie with record ordinal {ordinal.ToString(CultureInfo.InvariantCulture)} was found.");
        }
        else if (options.Id is uint nativeId)
        {
            var matches = movies.Where(candidate => candidate.NativeId == nativeId).ToArray();
            if (matches.Length == 0)
                throw new ArchiveException("MovieNotFound",
                    $"No validated Bink movie with native ID {nativeId.ToString(CultureInfo.InvariantCulture)} was found.");
            if (matches.Length > 1)
            {
                var ordinals = string.Join(", ", matches.Select(candidate => candidate.Record.Ordinal).OrderBy(value => value)
                    .Select(value => value.ToString(CultureInfo.InvariantCulture)));
                throw new ArchiveException("MovieIdAmbiguous",
                    $"Native movie ID {nativeId.ToString(CultureInfo.InvariantCulture)} matches multiple movies (ordinals: {ordinals}). Use --ordinal <n> to select one.");
            }
            movie = matches[0];
        }
        else
        {
            throw new UsageException("movies show requires --ordinal <n> or --id <native-id>.");
        }
        Write(options, new { movie }, () => PrintMovieDetails(movie));
        return 0;
    }

    private static IReadOnlyList<BinkMovie> SelectMoviesForExtract(Options options, IReadOnlyList<BinkMovie> movies)
    {
        if (options.All) return movies;
        IEnumerable<BinkMovie> selected = movies;
        if (!string.IsNullOrWhiteSpace(options.Search))
        {
            var search = options.Search.Trim();
            selected = selected.Where(movie => MovieMatchesSearch(movie, search));
        }
        if (options.Id is uint nativeId)
            selected = selected.Where(movie => movie.NativeId == nativeId);
        if (options.Ordinals.Count > 0)
        {
            var existing = movies.Select(movie => movie.Record.Ordinal).ToHashSet();
            var missing = options.Ordinals.Where(ordinal => !existing.Contains(ordinal)).Distinct().OrderBy(ordinal => ordinal)
                .Select(ordinal => ordinal.ToString(CultureInfo.InvariantCulture)).ToArray();
            if (missing.Length > 0)
                throw new ArchiveException("MovieNotFound",
                    $"One or more selected ordinals are not validated Bink movies in this archive: {string.Join(", ", missing)}.");
            var wanted = options.Ordinals.ToHashSet();
            selected = selected.Where(movie => wanted.Contains(movie.Record.Ordinal));
        }
        return selected.ToArray();
    }

    private static async Task<int> MoviesExtractAsync(Options options, ArchiveSnapshot snapshot,
        IReadOnlyList<BinkMovie> movies, CancellationToken token)
    {
        var selected = SelectMoviesForExtract(options, movies);
        if (selected.Count == 0)
            throw new UsageException("The selection contains no movies to extract.");
        var outputRoot = Path.GetFullPath(options.Output!);
        OutputSafety.ValidateOutputRoot(outputRoot, snapshot.SourceRoot);
        Directory.CreateDirectory(outputRoot);
        using var rootPin = OutputSafety.PinDirectory(outputRoot);
        var entries = new List<MovieExtractEntry>(selected.Count);
        var total = selected.Count;
        for (var i = 0; i < total; i++)
        {
            var movie = selected[i];
            var ordinal = movie.Record.Ordinal;
            var fileName = MovieFileName(movie);
            var destination = Path.Combine(outputRoot, fileName);
            if (token.IsCancellationRequested)
            {
                entries.Add(new MovieExtractEntry(ordinal, movie.NativeId, movie.Label, destination,
                    MovieExtractStatus.Cancelled, "Cancelled before extraction."));
                Console.Error.WriteLine($"[{i + 1}/{total}] Cancelled ordinal {ordinal.ToString(CultureInfo.InvariantCulture)}.");
                continue;
            }

            var status = MovieExtractStatus.Cancelled;
            string? error = "Cancelled before completion.";
            string? temporary = null;
            var temporaryOwned = false;
            var committed = false;
            try
            {
                destination = OutputSafety.ResolveOutputPath(outputRoot, fileName);
                OutputSafety.ValidateFilePath(destination, snapshot.SourceRoot);
                if (File.Exists(destination) && !options.Overwrite)
                {
                    status = MovieExtractStatus.Skipped;
                    error = null;
                    Console.Error.WriteLine($"[{i + 1}/{total}] Skipped ordinal {ordinal.ToString(CultureInfo.InvariantCulture)}: {fileName} already exists.");
                    entries.Add(new MovieExtractEntry(ordinal, movie.NativeId, movie.Label, destination, status, error));
                    continue;
                }
                Console.Error.WriteLine($"[{i + 1}/{total}] Extracting ordinal {ordinal.ToString(CultureInfo.InvariantCulture)} ({EscapeControl(movie.Label)}) to {fileName}...");
                temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
                {
                    temporaryOwned = true;
                    await BinkMovieCatalog.ExtractAsync(snapshot, movie, stream, token);
                    await stream.FlushAsync(token);
                    stream.Flush(flushToDisk: true);
                }
                token.ThrowIfCancellationRequested();
                OutputSafety.ValidateFilePath(destination, snapshot.SourceRoot);
                File.Move(temporary, destination, options.Overwrite);
                committed = true;
                status = MovieExtractStatus.Extracted;
                error = null;
                Console.Error.WriteLine($"[{i + 1}/{total}] Extracted ordinal {ordinal.ToString(CultureInfo.InvariantCulture)} to {fileName}.");
            }
            catch (OperationCanceledException)
            {
                status = MovieExtractStatus.Cancelled;
                error = "Cancelled before completion.";
                Console.Error.WriteLine($"[{i + 1}/{total}] Cancelled ordinal {ordinal.ToString(CultureInfo.InvariantCulture)}.");
            }
            catch (Exception ex)
            {
                status = MovieExtractStatus.Failed;
                error = FormatExtractError(ex);
                Console.Error.WriteLine($"[{i + 1}/{total}] Failed ordinal {ordinal.ToString(CultureInfo.InvariantCulture)}: {error}");
            }
            finally
            {
                if (temporaryOwned && !committed && temporary is not null)
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        status = MovieExtractStatus.Failed;
                        error = error is null
                            ? $"Temporary file could not be removed: {ex.Message}"
                            : $"{error} Temporary file could not be removed: {ex.Message}";
                    }
                }
            }
            entries.Add(new MovieExtractEntry(ordinal, movie.NativeId, movie.Label, destination, status, error));
        }

        var extracted = entries.Count(entry => entry.Status == MovieExtractStatus.Extracted);
        var skipped = entries.Count(entry => entry.Status == MovieExtractStatus.Skipped);
        var failed = entries.Count(entry => entry.Status == MovieExtractStatus.Failed);
        var cancelled = entries.Count(entry => entry.Status == MovieExtractStatus.Cancelled);
        var report = new
        {
            outputDirectory = outputRoot,
            total = entries.Count,
            extracted,
            skipped,
            failed,
            cancelled,
            entries = entries.Select(entry => new
            {
                ordinal = entry.Ordinal,
                nativeId = entry.NativeId,
                label = entry.Label,
                output = entry.Output,
                status = entry.Status,
                error = entry.Error
            }).ToArray()
        };
        Write(options, report, () => PrintMovieExtractReport(outputRoot, entries));
        if (token.IsCancellationRequested || cancelled > 0) return 130;
        return failed > 0 ? 2 : 0;
    }

    private static string MovieFileName(BinkMovie movie) =>
        $"m{movie.Record.Ordinal.ToString("D8", CultureInfo.InvariantCulture)}_id_{movie.NativeId.ToString(CultureInfo.InvariantCulture)}.bk2";

    private static bool MovieMatchesSearch(BinkMovie movie, string search)
    {
        var nativeId = movie.NativeId.ToString(CultureInfo.InvariantCulture);
        var ordinal = movie.Record.Ordinal.ToString(CultureInfo.InvariantCulture);
        return movie.Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               (movie.StoredName is not null && movie.StoredName.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
               nativeId.Contains(search, StringComparison.Ordinal) ||
               ordinal.Contains(search, StringComparison.Ordinal);
    }

    private static string FormatMovieListLine(BinkMovie movie)
    {
        var fps = movie.FpsNumerator / (double)movie.FpsDenominator;
        return $"{movie.Record.Ordinal.ToString(CultureInfo.InvariantCulture)}" +
               $"\tid={movie.NativeId.ToString(CultureInfo.InvariantCulture)} (0x{movie.NativeId:X8})" +
               $"\tname={EscapeControl(movie.Label)}" +
               $"\t{movie.Width.ToString(CultureInfo.InvariantCulture)}x{movie.Height.ToString(CultureInfo.InvariantCulture)}" +
               $"\t{fps.ToString("0.##", CultureInfo.InvariantCulture)}fps" +
               $"\t{movie.Duration.ToString("0.00", CultureInfo.InvariantCulture)}s" +
               $"\taudio={movie.AudioTracks.ToString(CultureInfo.InvariantCulture)}" +
               $"\tstored={movie.Record.StoredSize.ToString(CultureInfo.InvariantCulture)}" +
               $"\tpayload={movie.PayloadLength.ToString(CultureInfo.InvariantCulture)}" +
               $"\t{movie.Signature}";
    }

    private static void PrintMovieDetails(BinkMovie movie)
    {
        var record = movie.Record;
        var fps = movie.FpsNumerator / (double)movie.FpsDenominator;
        Console.WriteLine($"Label: {EscapeControl(movie.Label)}");
        Console.WriteLine($"Stored name: {DisplayValue(movie.StoredName)}");
        Console.WriteLine($"Native ID: {movie.NativeId.ToString(CultureInfo.InvariantCulture)} (0x{movie.NativeId:X8})");
        Console.WriteLine($"Signature: {movie.Signature}");
        Console.WriteLine("Record:");
        Console.WriteLine($"  Ordinal: {record.Ordinal.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Package: {record.Package.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Volume: {EscapeControl(record.VolumeName)}");
        Console.WriteLine($"  Offset: {record.Offset.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Type: {record.Type.ToString(CultureInfo.InvariantCulture)} (0x{record.Type:X8})");
        Console.WriteLine($"  Resource ID: {record.Id.ToString(CultureInfo.InvariantCulture)} (0x{record.Id:X8})");
        Console.WriteLine($"  Flags: 0x{record.Flags:X8}");
        Console.WriteLine($"  Stored size: {record.StoredSize.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Alternative size: {record.AlternativeSize.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Validity: {record.Validity}");
        Console.WriteLine($"  Diagnostic: {DisplayValue(record.Diagnostic)}");
        Console.WriteLine("Payload:");
        Console.WriteLine($"  Offset: {movie.PayloadOffset.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Length: {movie.PayloadLength.ToString(CultureInfo.InvariantCulture)} bytes");
        Console.WriteLine($"  Header length: {movie.HeaderLength.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Metadata suffix length: {movie.MetadataSuffixLength.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine("Video:");
        Console.WriteLine($"  Resolution: {movie.Width.ToString(CultureInfo.InvariantCulture)}x{movie.Height.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Frame rate: {fps.ToString("0.##", CultureInfo.InvariantCulture)} fps ({movie.FpsNumerator.ToString(CultureInfo.InvariantCulture)}/{movie.FpsDenominator.ToString(CultureInfo.InvariantCulture)})");
        Console.WriteLine($"  Frame count: {movie.FrameCount.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Duration: {movie.Duration.ToString("0.00", CultureInfo.InvariantCulture)}s");
        Console.WriteLine($"  Audio tracks: {movie.AudioTracks.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"  Frame table offset: {movie.FrameTableOffset.ToString(CultureInfo.InvariantCulture)}");
    }

    private static void PrintMovieExtractReport(string outputDirectory, IReadOnlyList<MovieExtractEntry> entries)
    {
        foreach (var entry in entries)
        {
            var detail = entry.Error is null ? "" : $"\terror={EscapeControl(entry.Error)}";
            Console.WriteLine($"{entry.Ordinal.ToString(CultureInfo.InvariantCulture)}" +
                              $"\tid={entry.NativeId.ToString(CultureInfo.InvariantCulture)}" +
                              $"\t{entry.Status}" +
                              $"\t{EscapeControl(entry.Label)}" +
                              $"\t{entry.Output}{detail}");
        }
        var extracted = entries.Count(entry => entry.Status == MovieExtractStatus.Extracted);
        var skipped = entries.Count(entry => entry.Status == MovieExtractStatus.Skipped);
        var failed = entries.Count(entry => entry.Status == MovieExtractStatus.Failed);
        var cancelled = entries.Count(entry => entry.Status == MovieExtractStatus.Cancelled);
        Console.WriteLine($"Output directory: {outputDirectory}");
        Console.WriteLine($"Total: {entries.Count.ToString(CultureInfo.InvariantCulture)}; extracted: {extracted.ToString(CultureInfo.InvariantCulture)}; skipped: {skipped.ToString(CultureInfo.InvariantCulture)}; failed: {failed.ToString(CultureInfo.InvariantCulture)}; cancelled: {cancelled.ToString(CultureInfo.InvariantCulture)}");
    }

    private static string FormatExtractError(Exception exception) =>
        exception is ArchiveException archive ? $"{archive.Code}: {archive.Message}" : exception.Message;
}
