using Deviant.Assets;
using Deviant.Core;

namespace Deviant.Browser;

public sealed partial class TextureDiscoverySession
{
    // A matching SQLite projection needs only the count. Generate names and search
    // text when seeding a new projection, repairing a row or browsing without SQL.
    private sealed class TextureBaseline(ArchiveSnapshot archive) : IReadOnlyList<TextureDiscoveryEntry>
    {
        private readonly ResourceRecord[] rows = OrderedRows(archive);
        private readonly Func<long, uint, uint, TextureNameDecision> fallback =
            TextureNamePolicy.CreateFallbackFactory(archive.IndexContentId);

        private static bool IsTexture(ResourceRecord row) =>
            row.Validity == ResourceValidity.Valid && row.Type is 2229 or 2230;

        private static ResourceRecord[] OrderedRows(ArchiveSnapshot snapshot)
        {
            var textures = snapshot.Records.Where(IsTexture).ToArray();
            for (int i = 1; i < textures.Length; i++)
                if (textures[i - 1].Ordinal > textures[i].Ordinal)
                {
                    Array.Sort(textures, (a, b) => a.Ordinal.CompareTo(b.Ordinal));
                    break;
                }
            return textures;
        }

        public bool Contains(ResourceIdentity identity) =>
            identity.MemberPath is null && identity.IndexContentId == archive.IndexContentId &&
            archive.FindRecord(identity.Ordinal) is { } row && IsTexture(row);

        public int Count => rows.Length;
        public int LodCount => rows.Count(row => row.Type == 2230);
        public uint TypeAt(int index) => rows[index].Type;
        public ResourceIdentity Identity(int index) => new(archive.IndexContentId, rows[index].Ordinal);
        public TextureDiscoveryEntry this[int index] => Create(Identity(index), rows[index]);
        public TextureDiscoveryEntry Create(ResourceIdentity identity) => Create(identity, archive.RequireRecord(identity.Ordinal));

        private TextureDiscoveryEntry Create(ResourceIdentity identity, ResourceRecord row)
        {
            var decision = fallback(identity.Ordinal, row.Type, row.Id);
            var search = $"{decision.Label}\n\n{identity.Key}\n0x{row.Id:X8}\n{row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n";
            return new TextureDiscoveryEntry(identity, row.Id, row.Type, decision.Label, decision.Kind,
                null, null, null, null, null, null, null, [], [], [], [], [], [], decision.ExportStem, search)
                { Kind = row.Type == 2230 ? TextureKind.LodBuffer : TextureKind.Image };
        }

        public IEnumerator<TextureDiscoveryEntry> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // A new archive has no names or catalog relationships yet. Retain a stable
    // sequence of matching row indices, independent of subsequent enrichment.
    private sealed class InitialTextureRows(TextureBaseline source, int[] indices,
        IReadOnlyDictionary<ResourceIdentity, string> aliases) : IReadOnlyList<TextureDiscoveryEntry>
    {
        public int Count => indices.Length;
        public TextureDiscoveryEntry this[int index]
        {
            get
            {
                var entry = source[indices[index]];
                return aliases.TryGetValue(entry.Identity, out string? alias)
                    ? entry with { Alias = alias, SearchText = entry.SearchText + "\n" + alias } : entry;
            }
        }
        public int Locate(ResourceIdentity identity)
        {
            int first = 0, last = indices.Length - 1;
            while (first <= last)
            {
                int mid = first + (last - first) / 2;
                var candidate = source.Identity(indices[mid]);
                if (candidate.Ordinal == identity.Ordinal) return candidate == identity ? mid : -1;
                if (candidate.Ordinal < identity.Ordinal) first = mid + 1;
                else last = mid - 1;
            }
            return -1;
        }
        public IEnumerator<TextureDiscoveryEntry> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private Dictionary<ResourceIdentity, string> CaptureTextureAliases(CancellationToken token)
    {
        var active = new Dictionary<ResourceIdentity, string>();
        foreach (var (key, value) in aliases.ReadAll(Snapshot.IndexContentId))
        {
            token.ThrowIfCancellationRequested();
            var tail = key.AsSpan(Snapshot.IndexContentId.Length + 1);
            if (tail.IsEmpty || tail[^1] != ':' || !long.TryParse(tail[..^1], out var ordinal)) continue;
            var identity = new ResourceIdentity(Snapshot.IndexContentId, ordinal);
            if (identity.Key == key && baseline.Contains(identity)) active.Add(identity, value);
        }
        return active;
    }

    private TextureBrowseResponse? InitialTexturePage(TextureDiscoveryQuery query, CancellationToken token)
    {
        if (query.SortByName || !string.IsNullOrWhiteSpace(query.Search) || query.Width.HasValue || query.Height.HasValue ||
            query.Format is not null || query.VerifiedRole is not null || query.HasVerifiedOwner.HasValue ||
            query.ContextKey is not null || query.CatalogKey is not null) return null;
        lock (gate) if (entries.Count != 0) return null;
        var active = CaptureTextureAliases(token);
        var indices = new List<int>();
        int lod = 0;
        for (int i = 0; i < baseline.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            bool buffer = baseline.TypeAt(i) == 2230;
            if (buffer) lod++;
            if (query.Kind != TextureKindFilter.Lighting && (!buffer ||
                query.IncludeLodBuffers && query.Kind == TextureKindFilter.All)) indices.Add(i);
        }
        var rows = new InitialTextureRows(baseline, indices.ToArray(), active);
        return new(new(Revision, ProjectionProfile + "/memory", Interlocked.Increment(ref memoryBrowseGeneration)),
            new(rows, rows.Count, 0), new([], [], [], []),
            new(baseline.Count, 0, 0, 0, 0, baseline.Count, active.Count, 0, baseline.Count - lod, 0, lod, 0));
    }

    // Called under gate. Keep the selected entry stable across evidence validation.
    private TextureDiscoveryEntry? GetOrCreateEntry(ResourceIdentity identity)
    {
        if (entries.TryGetValue(identity, out var entry)) return entry;
        if (!baseline.Contains(identity)) return null;
        return entries[identity] = baseline.Create(identity);
    }

    private TextureDiscoveryEntry[] SnapshotEntries(CancellationToken token)
    {
        var result = new TextureDiscoveryEntry[baseline.Count];
        for (int i = 0; i < result.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            result[i] = entries.TryGetValue(baseline.Identity(i), out var entry) ? entry : baseline[i];
        }
        return result;
    }
}
