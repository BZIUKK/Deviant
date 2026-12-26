using System.Buffers.Binary;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public sealed partial class CharacterCatalogSession
{
    // Archive order is useful for finding likely companions, never for resolving
    // them. Only the normal catalog reader and inventory pass publish results.
    public async Task<IReadOnlyList<int>> GetCharacterPriorityAsync(CancellationToken token = default)
    {
        EnsureAvailable();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        var cancellation = linked.Token;
        using var timing = AssetLoadDiagnostics.Measure("CharacterDirectoryPriority");
        using var shared = ArchiveSourceSession.TryAcquire(snapshot);
        if (shared is null) return [];
        const int probes = 256;
        const int prefixBytes = 32 * 1024;
        const int workers = 4;
        using var scratch = memoryBudget.Reserve(256 * 1024 + workers * 384 * 1024, "character directory hints");
        var requests = new List<(int Index, ResourceRecord Owner)>(probes);
        int catalog = -1;
        var identities = references.CatalogIdentities;
        foreach (var row in snapshot.Records)
        {
            cancellation.ThrowIfCancellationRequested();
            if (catalog + 1 < identities.Count && identities[catalog + 1].Ordinal == row.Ordinal)
            {
                catalog++;
                continue;
            }
            // Prefer substantial metadata and a separate large data buffer.
            // These thresholds bound speculative I/O only. The ordinary sweep
            // below the priority queue still includes every other catalog.
            if (catalog < 0 || row.Type != 29 || row.Validity != ResourceValidity.Valid ||
                row.AlternativeSize < 2 * 1024 * 1024 || row.StoredSize - row.AlternativeSize < 1024 * 1024 ||
                row.StoredSize > NativeContainerLease.MaximumStoredBytes) continue;
            requests.Add((catalog, row));
            if (requests.Count == probes) break;
        }

        var priority = new double[requests.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, requests.Count),
            new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancellation },
            async (index, ct) =>
            {
                var row = requests[index].Owner;
                try
                {
                    var bytes = await shared.Session.ReadAsync(new(snapshot.IndexContentId, row.Ordinal),
                        0, prefixBytes, ct).ConfigureAwait(false);
                    var prefix = SegsContainerReader.FirstChunkHint(bytes, row.StoredSize);
                    int textures = RigTextureCount(prefix.Span);
                    priority[index] = textures * ((double)(row.StoredSize - row.AlternativeSize) / row.StoredSize);
                }
                catch (InvalidDataException) { /* Unreadable hint. Leave it for normal inventory. */ }
                catch (ArchiveException error) when (!IsSourceChanged(error)) { }
            }).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        ValidateCurrentSourceStamps();
        return Enumerable.Range(0, requests.Count).Where(i => priority[i] > 0)
            .OrderByDescending(i => priority[i]).Select(i => requests[i].Index).Distinct().ToArray();
    }

    private static int RigTextureCount(ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length < 40 || !prefix[..8].SequenceEqual("DC_INFO "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(prefix[8..]) != 3) return 0;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(prefix[20..]);
        if (count > (prefix.Length - 40) / 8 || BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]) != 8 + count * 8)
            return 0;
        int end = 24 + (int)count * 8;
        if (!prefix.Slice(end, 8).SequenceEqual("DC_DATA "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(prefix[(end + 8)..]) is not (22 or 23)) return 0;
        uint? rig = null, nodes = null;
        int textures = 0;
        for (int offset = 24; offset < end; offset += 8)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(prefix[offset..]);
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(prefix[(offset + 4)..]);
            if (type == 2013) rig = id;
            if (type == NativeNodeArrayReader.NativeType) nodes = id;
            if (type == 2137) textures++;
        }
        return rig.HasValue && rig == nodes ? textures : 0;
    }
}
