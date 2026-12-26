using Deviant.Assets;
using Deviant.Catalog;
using Deviant.Core;
using Microsoft.Data.Sqlite;

namespace Deviant.Browser;

public sealed partial class TextureDiscoverySession
{
    private sealed record PendingOwner(ResourceIdentity Identity, ResourceRecord Row, SourceExtent Extent,
        string Membership, ContainerFeatures Features);

    // Merge resolved archive rows only. Native IDs are local to each owner.
    private sealed class TextureOwnerBatch(TextureDiscoverySession session) : IDisposable
    {
        private readonly List<PendingOwner> pending = [];
        private readonly List<IDisposable> reservations = [];
        private long bytes;
        private int bindings;

        public async Task AddAsync(PendingOwner item, CancellationToken token)
        {
            const long limit = 16L * 1024 * 1024;
            long estimate = checked(4096L + item.Features.Bindings.Count * 2048L + item.Features.Owners.Count * 2048L);
            if (pending.Count >= 12 || bindings + item.Features.Bindings.Count > 2048 || bytes + estimate > limit)
                await FlushAsync(token).ConfigureAwait(false);
            var budget = session.catalogs.ReferenceProvider.SharedMemoryBudget;
            if (estimate > Math.Min(limit, budget.MaximumBytes - budget.UsedBytes))
            {
                await FlushAsync(token).ConfigureAwait(false);
                session.PublishContainer(item.Identity, item.Row, item.Extent, item.Membership, item.Features, true, token);
                session.PublishUpdate();
                return;
            }
            reservations.Add(budget.Reserve(estimate, "pending texture owner records"));
            bytes += estimate;
            bindings += item.Features.Bindings.Count;
            pending.Add(item);
        }

        public async Task FlushAsync(CancellationToken token)
        {
            if (pending.Count == 0) return;
            try { await PublishAsync(pending, token).ConfigureAwait(false); }
            finally { Clear(); }
        }

        private async Task PublishAsync(List<PendingOwner> items, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var pin = await new SourceExtentVerifier().AcquireAsync(session.Snapshot,
                    items.Select(x => x.Extent).ToArray(), token, maximumBytes: SourceExtentVerifier.MaximumBytes).ConfigureAwait(false);
                session.PublishOwnerBatch(items, pin, token);
                session.PublishUpdate();
            }
            catch (Exception error) when (error is not ArchiveException { Code: "SourceChanged" } &&
                error is IOException or InvalidDataException or ArgumentException or OverflowException or SqliteException { SqliteErrorCode: 19 })
            {
                token.ThrowIfCancellationRequested();
                if (items.Count == 1)
                {
                    WorkflowDiagnostics.Failure("Textures.Owner", error, items[0].Identity.Key, partial: true);
                    lock (session.gate) session.blockers.Add("Container read: " + error.Message);
                    return;
                }
                // Isolate a failed transaction without reparsing sources or
                // including uncommitted data in another owner's evidence.
                int split = items.Count / 2;
                await PublishAsync(items.GetRange(0, split), token).ConfigureAwait(false);
                await PublishAsync(items.GetRange(split, items.Count - split), token).ConfigureAwait(false);
            }
        }

        private void Clear()
        {
            pending.Clear();
            foreach (var reservation in reservations) reservation.Dispose();
            reservations.Clear();
            bindings = 0;
            bytes = 0;
        }
        public void Dispose() => Clear();
    }

    private void PublishOwnerBatch(List<PendingOwner> items, SourceExtentVerificationLease pin, CancellationToken token)
    {
        lock (projectionStoreGate)
        {
            var store = features ?? throw new ObjectDisposedException(nameof(TextureDiscoverySession));
            using var timing = AssetLoadDiagnostics.Measure("TextureBrowser.Restore.PublishBatch");
            var checkpoints = new List<TextureProjectionOwnerCheckpoint>(items.Count);
            var staged = new Dictionary<ResourceIdentity, TextureDiscoveryEntry>();
            var contributors = new Dictionary<ResourceIdentity, HashSet<ResourceIdentity>>();
            HydrateProjectionTargets(items.SelectMany(x => x.Features.Bindings), token);
            foreach (var item in items)
            {
                var data = item.Features;
                checkpoints.Add(new(Revision, item.Identity, item.Row.StoredSize, item.Row.AlternativeSize, item.Extent,
                    item.Membership, data.DirectoryParsed, data.Bindings.Count != 0, data.Diagnostics.FirstOrDefault(), true));
                foreach (var entry in PrepareContainerEntries(data, data.Bindings, token, staged))
                {
                    staged[entry.Identity] = entry;
                    if (!contributors.TryGetValue(entry.Identity, out var sources))
                        contributors.Add(entry.Identity, sources = []);
                    sources.Add(item.Identity);
                }
            }
            var catalogsByImage = staged.ToDictionary(x => x.Key, x => ParseCatalogKeys(x.Value.CatalogKeys).ToHashSet());
            store.CommitTextureProjectionOwners(ProjectionProfile, checkpoints, staged.Values.ToArray(), contributors,
                token, validateSource: pin.EnsureUnchanged);
            lock (gate)
            {
                foreach (var (identity, entry) in staged)
                {
                    entries[identity] = entry;
                    supportingCatalogs[identity] = catalogsByImage[identity];
                }
                foreach (var item in items)
                {
                    foreach (var diagnostic in item.Features.Diagnostics) blockers.Add(diagnostic);
                    ownerContainers[item.Identity] = new(item.Features.SourceSha256, item.Features.DirectoryParsed,
                        item.Membership.Length > 0, item.Features.Diagnostics.FirstOrDefault());
                    if (inspectedContainers.Add(item.Identity)) containersInspected++;
                    if (!projectionRebuildOwners.Contains(item.Identity)) processedMemberships[item.Identity] = item.Membership;
                }
            }
        }
    }
}
