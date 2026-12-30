using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Localization;
using Deviant.Formats.Localization.Model;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>Reads only the unique type-1016 resource explicitly referenced by a selected flowchart menu.</summary>
public static class FlowchartLocalizationReader
{
    public const int MaximumLocalizationBytes = 2 * 1024 * 1024;
    public const int MaximumMenuBytes = 8 * 1024 * 1024;
    public const int MaximumRecords = 50_000;

    public static async Task<FlowchartLocalizationResult> ReadAsync(ArchiveSnapshot snapshot,
        ResourceRecord menuRecord, byte[] menuBytes, FlowchartMenuDocument chart,
        AssetMemoryBudget? budget = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(menuRecord);
        ArgumentNullException.ThrowIfNull(menuBytes);
        ArgumentNullException.ThrowIfNull(chart);
        cancellationToken.ThrowIfCancellationRequested();
        if (menuRecord.Type != 18002 || menuRecord.Validity != ResourceValidity.Valid ||
            menuRecord.StoredSize != menuBytes.LongLength || menuBytes.Length is < 1 or > MaximumMenuBytes ||
            !snapshot.Records.Any(row => row == menuRecord) ||
            snapshot.Records.Count(row => row.Ordinal == menuRecord.Ordinal) != 1)
            throw new InvalidDataException("Selected flowchart menu does not belong to the current archive.");
        string menuSha = Convert.ToHexString(SHA256.HashData(menuBytes)).ToLowerInvariant();
        if (!string.Equals(menuSha, chart.InputSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selected flowchart does not match its menu bytes.");
        var resource = FindLocalizationResource(snapshot, menuBytes, cancellationToken);
        var menuVolume = GetVolume(snapshot, menuRecord);
        var locVolume = GetVolume(snapshot, resource);
        // Conservatively admit parser scratch before reading, including densely packed pointer rows.
        // The retained compact map is charged separately by reducing this reservation after parsing.
        var reservation = (budget ?? new AssetMemoryBudget(1024L * 1024 * 1024))
            .Reserve(checked(1024L * 1024 + 256L * resource.StoredSize), "Flowchart localization");
        SourceExtentVerificationLease? lease = null;
        try
        {
            var parsed = await new LocalizationSnapshotReader().ReadResourceAsync(snapshot, resource, cancellationToken)
                .ConfigureAwait(false);
            if (!parsed.Supported || parsed.Diagnostics.Count != 0 || parsed.Records.Count > MaximumRecords ||
                parsed.InputSha256 is not { Length: 64 } locSha)
                throw new InvalidDataException("Referenced localization resource is incomplete, unsupported or exceeds the record limit.");
            var maps = BuildMaps(parsed.Records, cancellationToken);
            var locIdentity = new ResourceIdentity(snapshot.IndexContentId, resource.Ordinal);
            if (parsed.ResourceIdentity != locIdentity || parsed.RelativeSource != locVolume.RelativeName)
                throw new InvalidDataException("Localization source identity does not match the selected archive.");
            lease = await new SourceExtentVerifier().AcquireAsync(snapshot,
                [new SourceExtent(menuVolume.RelativeName, menuRecord.Offset, menuRecord.StoredSize, menuSha),
                 new SourceExtent(locVolume.RelativeName, resource.Offset, resource.StoredSize, locSha)],
                 cancellationToken, maximumBytes: MaximumMenuBytes + MaximumLocalizationBytes, maximumExtentCount: 2)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lease.EnsureUnchanged();
            long retained = 4096;
            foreach (var (language, map) in maps)
            {
                retained = checked(retained + 512 + language.Length * 2L);
                foreach (var (key, value) in map)
                    retained = checked(retained + 160 + key.Length * 2L + (value?.Length ?? 0) * 2L);
            }
            reservation.ReduceTo(retained);
            var result = new FlowchartLocalizationResult(resource, menuSha, locSha, parsed.Records.Count,
                maps, lease, reservation);
            lease = null;
            reservation = null!;
            return result;
        }
        finally { lease?.Dispose(); reservation?.Dispose(); }
    }

    public static ResourceRecord FindLocalizationResource(ArchiveSnapshot snapshot, byte[] menuBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (menuBytes.Length is < 1 or > MaximumMenuBytes)
            throw new InvalidDataException("Flowchart menu exceeds the bounded read limit.");
        var refs = MovieCinematicBulkIndex.ParseOuterReferences(menuBytes, out _);
        var pairs = refs.Where(pair => pair.Key.Item1 == 1016).ToArray();
        if (pairs.Length != 1 || pairs[0].Value != 1)
            throw new InvalidDataException("Flowchart menu must reference exactly one unique localization resource.");
        var found = snapshot.Records.Where(row => row.Type == 1016 && row.Id == pairs[0].Key.Item2).Take(2).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (found.Length != 1 || found[0].Validity != ResourceValidity.Valid ||
            found[0].StoredSize is < 1 or > MaximumLocalizationBytes ||
            snapshot.Records.Count(row => row.Ordinal == found[0].Ordinal) != 1)
            throw new InvalidDataException("Referenced localization resource is missing, ambiguous or exceeds the bounded read limit.");
        _ = GetVolume(snapshot, found[0]);
        return found[0];
    }

    private static VolumeSource GetVolume(ArchiveSnapshot snapshot, ResourceRecord row)
    {
        var found = snapshot.Volumes.Where(volume => volume.Package == row.Package).Take(2).ToArray();
        if (found.Length != 1 || !found[0].Stamp.Exists || row.VolumeName != found[0].RelativeName ||
            row.Offset < 0 || row.StoredSize < 1 || row.Offset > found[0].Stamp.Length - row.StoredSize)
            throw new InvalidDataException("Referenced resource is outside its current source volume.");
        return found[0];
    }

    // A duplicate occurrence (even identical text) is not unique. A pointer/unavailable row
    // with a key also blocks that key; no unrelated occurrence can be substituted.
    internal static Dictionary<string, Dictionary<string, string?>> BuildMaps(
        IReadOnlyList<LocalizationRecord> records, CancellationToken token)
    {
        var maps = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(record.Language)) continue;
            if (!maps.TryGetValue(record.Language, out var keys))
                maps.Add(record.Language, keys = new(StringComparer.Ordinal));
            if (string.IsNullOrEmpty(record.Key)) continue;
            string? value = record.Kind == LocalizationRecordKind.Text && record.Status == LocalizationRecordStatus.Complete &&
                !string.IsNullOrWhiteSpace(record.Text) ? record.Text : null;
            if (!keys.TryAdd(record.Key, value)) keys[record.Key] = null;
        }
        return maps;
    }

    /// <summary>The observed UI marker is exactly one leading dollar. No other normalization.</summary>
    public static string? ExactStoredKey(string authoredKey) =>
        authoredKey.Length > 1 && authoredKey[0] == '$' && authoredKey[1] != '$' ? authoredKey[1..] : null;
}

public sealed class FlowchartLocalizationResult : IDisposable
{
    private readonly Dictionary<string, Dictionary<string, string?>> maps;
    private SourceExtentVerificationLease? lease;
    private AssetMemoryBudget.Reservation? reservation;
    internal FlowchartLocalizationResult(ResourceRecord localizationResource, string menuSha256,
        string localizationSha256, int recordCount, Dictionary<string, Dictionary<string, string?>> maps,
        SourceExtentVerificationLease lease, AssetMemoryBudget.Reservation reservation)
    {
        LocalizationResource = localizationResource; MenuSha256 = menuSha256; LocalizationSha256 = localizationSha256;
        RecordCount = recordCount; this.maps = maps; this.lease = lease; this.reservation = reservation;
        Languages = Array.AsReadOnly(maps.Keys.Order(StringComparer.Ordinal).ToArray());
    }
    public ResourceRecord LocalizationResource { get; }
    public string MenuSha256 { get; }
    public string LocalizationSha256 { get; }
    public int RecordCount { get; }
    public IReadOnlyList<string> Languages { get; }

    public void EnsureUnchanged() => (lease ?? throw new ObjectDisposedException(nameof(FlowchartLocalizationResult))).EnsureUnchanged();

    public IReadOnlyDictionary<string, string> Resolve(FlowchartMenuDocument chart, string language)
    {
        ArgumentNullException.ThrowIfNull(chart);
        EnsureUnchanged();
        if (!string.Equals(chart.InputSha256, MenuSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selected flowchart belongs to a different menu.");
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (maps.TryGetValue(language, out var keys))
            foreach (var node in chart.Nodes)
                if (node.LocalizationKey is { } authored && FlowchartLocalizationReader.ExactStoredKey(authored) is { } stored &&
                    keys.TryGetValue(stored, out var text) && text is not null)
                    labels.TryAdd(authored, text);
        EnsureUnchanged();
        return new ReadOnlyDictionary<string, string>(labels);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref lease, null)?.Dispose();
        Interlocked.Exchange(ref reservation, null)?.Dispose();
        maps.Clear();
    }
}
