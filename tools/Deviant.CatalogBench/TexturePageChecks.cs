using Deviant.Assets;
using Deviant.Catalog;
using Deviant.Core;

internal static class TexturePageChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("deviant-texture-pages-");
        try
        {
            const string profile = "generated";
            var revision = new SourceRevision(new string('a', 64), new string('b', 64));
            var snapshot = new ArchiveSnapshot(Path.Combine(root.FullName, "source", "test.idx"), revision.IndexContentId,
                1, 0, [], 0, [], [], new(false, "", 0, 0, 0, false), revision.PhysicalSourceStamp, []);
            using var store = FeatureStore.Open(snapshot, Path.Combine(root.FullName, "cache"));
            var entries = Enumerable.Range(0, 160).Select(i =>
            {
                uint id = (uint)(i % 40);
                var label = $"Texture {i:D3}";
                var kind = i < 80 ? TextureKind.Image : i < 120 ? TextureKind.Lighting : TextureKind.LodBuffer;
                return new TextureDiscoveryEntry(new(revision.IndexContentId, i), id, kind == TextureKind.LodBuffer ? 2230u : 2229u,
                    label, TextureNameKind.Fallback, null, null, null, 32, 32, "test", null, [], [], [], [], [], [],
                    label, $"{label}\n0x{id:X8}\nowner 0x0000001C") { Kind = kind };
            }).ToArray();
            store.InitializeTextureProjections(profile, entries);
            store.PrepareTextureProjectionIndexes(profile);
            await store.PrepareTextureBrowseSummaryAsync(profile);
            using var original = store.AcquireTextureBrowseReadLease(profile, revision);
            using var indexed = store.AcquireTextureBrowseReadLease(profile, revision,
                exactIdLookup: (id, _) => entries.Where(e => e.ResourceId == id).Select(e => e.Identity.Ordinal).ToArray());
            var query = new TextureDiscoveryQuery("id:0x1c", SortByName: false, Limit: 2, IncludeLodBuffers: true);
            foreach (var filter in new[]
            {
                query, query with { Offset = 2 }, query with { SortByName = true, Kind = TextureKindFilter.Lighting },
                query with { Kind = TextureKindFilter.Images }, query with { Search = "ID:0000001C" },
                query with { Search = "id:ffffffff" }, query with { Search = "id:1c Texture" },
                query with { Search = "owner", Limit = 160 }, query with { Format = "absent" }
            })
            {
                var expected = await original.ReadAsync(filter);
                var actual = await indexed.ReadAsync(filter);
                if (expected.Page.Total != actual.Page.Total || expected.Token != actual.Token ||
                    !actual.Page.Entries.Select(e => e.Identity).SequenceEqual(expected.Page.Entries.Select(e => e.Identity)))
                    throw new InvalidDataException("Indexed texture lookup changed results.");
            }
            var last = entries[148].Identity;
            if ((await indexed.ReadAsync(query)).Page.Total != 4 ||
                await indexed.FindPageOffsetAsync(last, query) != 2 ||
                (await indexed.LocateAsync(last, query))?.Page.Entries.Last().Identity != last)
                throw new InvalidDataException("A repeated ID lost a source occurrence.");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { await indexed.ReadAsync(query, cancelled.Token); throw new InvalidDataException("Expected cancellation."); }
            catch (OperationCanceledException) { }
            Console.WriteLine("Texture page, repeated ID, owner collision, filter, ordering, locate and cancellation checks passed.");
        }
        finally { root.Delete(recursive: true); }
    }
}
