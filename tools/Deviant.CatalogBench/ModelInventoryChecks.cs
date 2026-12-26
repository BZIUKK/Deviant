using Deviant.Assets;
using Deviant.Catalog;
using Deviant.Core;

internal static class ModelInventoryChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("deviant-inventory-");
        try
        {
            var index = new string('1', 64);
            var stamp = new string('2', 64);
            var snapshot = new ArchiveSnapshot(Path.Combine(root.FullName, "source", "test.idx"), index,
                1, 0, [], 0, [], [], new(false, "", 0, 0, 0, false), stamp, []);
            var directory = Path.Combine(root.FullName, "catalog");
            ResourceIdentity[] catalogs = [new(index, 1), new(index, 2), new(index, 3)];
            ResourceIdentity owner = new(index, 10);
            var model = owner with { MemberPath = "dc-object/0/2013/1" };
            var prefix = $"character-name-index/{index}/{stamp}";
            var item = $"{prefix}/item/{model.Key}";
            var detail = $"character-model-catalog-entries/{index}/{stamp}/item/{model.Key}";
            const string profile = "fixture-v1";
            static BoundedFeatureWrite Write(string key, string value = "fixture") =>
                BoundedFeatureWrite.Create(key, "v1", value, 1024);
            void Publish(FeatureStore store, int i, CancellationToken token = default)
            {
                var catalog = catalogs[i];
                var checkpoint = Write($"{prefix}/catalog/{catalog.Key}");
                if (i == 2)
                    store.SaveModelInventoryGroup(catalog, [], profile, [checkpoint], token);
                else
                    store.SaveModelInventoryGroup(catalog, [owner], profile,
                        [Write($"{prefix}/owner/{catalog.Key}/{owner.Key}"), checkpoint], token);
            }
            void Verify(FeatureStore store, params int[] expected)
            {
                var observed = store.ReadModelInventoryGroups(catalogs, profile);
                if (!observed.Order().SequenceEqual(expected))
                    throw new InvalidDataException($"Expected {string.Join(',', expected)}, got {string.Join(',', observed)}");
            }
            var asset = new AssetDescriptor(model, new(index, stamp), "character-model", "Test", null,
                AssetAvailability.Available, AssetCompleteness.Unverified, AssetCapabilities.None, [], []);
            using (var initial = FeatureStore.Open(snapshot, directory))
            {
                await initial.PrepareCharacterProjectionsAsync();
                initial.PublishBoundedAssetsBatch([new(Write(item), asset)]);
                Verify(initial);
                Publish(initial, 0);
                Publish(initial, 1);
                Publish(initial, 2);
                Verify(initial, 0, 1, 2);
            }
            using var store = FeatureStore.Open(snapshot, directory);
            await store.PrepareCharacterProjectionsAsync();
            Verify(store, 0, 1, 2);
            if (store.ReadModelInventoryGroups(catalogs, "fixture-v2").Count != 0)
                throw new InvalidDataException("Accepted a stale parser profile.");
            store.SaveBoundedBatch([Write(item)]);
            Verify(store, 0, 1, 2);
            if (!store.PublishVerifiedModelDetails(new(Write(item, "enriched"), asset with { Label = "Verified" }),
                Write(detail), profile)) throw new InvalidDataException("Detail update was rejected.");
            Verify(store, 0, 1, 2);
            store.SaveBoundedBatch([Write(item, "changed")]);
            Verify(store, 2);
            store.PublishVerifiedModelDetails(new(Write(item, "enriched"), asset), Write(detail), profile);
            Verify(store, 2);
            try { Publish(store, 0, new CancellationToken(true)); throw new InvalidDataException("Expected cancellation."); }
            catch (OperationCanceledException) { }
            Verify(store, 2);
            Publish(store, 0);
            Publish(store, 1);
            store.SaveBoundedBatch([Write($"{prefix}/owner/{catalogs[0].Key}/{owner.Key}", "changed")]);
            Verify(store, 1, 2);
            store.UpsertAssets([asset with { Label = "new label" }]);
            Verify(store, 2);
            store.SaveBoundedBatch([Write($"{prefix}/catalog/{catalogs[2].Key}", "changed")]);
            Verify(store);
            Console.WriteLine("Model inventory receipts passed reopen, version, shared owner, cancellation, empty group and evidence changes.");
        }
        finally { root.Delete(recursive: true); }
    }
}
