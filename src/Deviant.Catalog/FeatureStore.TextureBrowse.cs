using Deviant.Assets;
using Deviant.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Deviant.Catalog;

public sealed class TextureBrowseEvidenceException(IReadOnlyList<ResourceIdentity> identities, long? generation = null)
    : IOException("Some texture index entries need repair.")
{
    public IReadOnlyList<ResourceIdentity> Identities { get; } = identities;
    public long? Generation { get; } = generation;
}

public sealed partial class FeatureStore
{
    public long CommitNamedTextureProjectionCatalog(string profile, SourceRevision sourceRevision, ResourceIdentity catalog,
        string tableSha256, IReadOnlyList<ResourceIdentity> members, string label, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (label.Length > 4096) throw new ArgumentOutOfRangeException(nameof(label));
        return CommitTextureProjectionCatalogCore(profile, sourceRevision, catalog, tableSha256, members, label, token);
    }

    public TextureBrowseReadLease AcquireTextureBrowseReadLease(string profile, SourceRevision sourceRevision,
        long? generation = null, CancellationToken token = default,
        Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator = null,
        bool rebindUnpublished = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(sourceRevision);
        if (rebindUnpublished && generation is not null) throw new ArgumentException("An explicit generation cannot be replaced.", nameof(generation));
        if (SourceIdentity.DerivedCacheKey(sourceRevision.IndexContentId, sourceRevision.PhysicalSourceStamp) != revision)
            throw new ArchiveException("TextureBrowseSourceMismatch", "The texture index belongs to a different archive revision.");
        TextureBrowseReadLease? lease = null;
        RegisterTextureBrowseLease(profile, generation, token, registration =>
        {
            lock (textureReadLifetimeGate)
            {
                ObjectDisposedException.ThrowIf(textureReadDisposed, this);
                lease = new(this, new(sourceRevision, profile, registration.Generation), registration.Retention,
                    evidenceValidator, rebindUnpublished);
                textureBrowseLeases.Add(lease);
            }
        });
        return lease!;
    }

    private T WithTextureBrowseConnection<T>(CancellationToken token,
        Func<SqliteConnection, SqliteTransaction, CancellationToken, T> action)
    {
        SqliteConnection read;
        CancellationTokenSource own;
        lock (textureReadLifetimeGate)
        {
            ObjectDisposedException.ThrowIf(textureReadDisposed, this);
            own = CancellationTokenSource.CreateLinkedTokenSource(token, textureReadLifetime.Token);
            read = CreateReaderConnection();
            activeTextureReadConnections.Add(read);
        }
        try
        {
            own.Token.ThrowIfCancellationRequested();
            read.Open();
            read.CreateFunction<string, string, bool>("deviant_contains",
                static (text, term) => text.Contains(term, StringComparison.OrdinalIgnoreCase), isDeterministic: true);
            return CatalogService.ExecuteInterruptible(read, own.Token, () =>
            {
                using (var pragmas = read.CreateCommand())
                {
                    pragmas.CommandText = "PRAGMA busy_timeout=5000; PRAGMA query_only=ON;";
                    pragmas.ExecuteNonQuery();
                }
                using var transaction = read.BeginTransaction(deferred: true);
                var result = action(read, transaction, own.Token);
                own.Token.ThrowIfCancellationRequested();
                transaction.Commit();
                return result;
            });
        }
        finally
        {
            ReleaseTextureReadConnection(read);
            own.Dispose();
        }
    }

    private long ValidateTextureBrowseGeneration(SqliteConnection read, SqliteTransaction transaction,
        string profile, long? generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long current = ReadTextureProjectionHead(read, transaction, profile, generation);
        using var head = ReadTextureCommand(read, transaction,
            "SELECT 1 WHERE EXISTS(SELECT 1 FROM texture_projection_alias_migrations WHERE version=1) " +
            "AND NOT EXISTS(SELECT 1 FROM texture_projection_history_dirty WHERE revision=$revision AND profile=$profile)", revision, profile);
        if (head.ExecuteScalar() is null) throw TextureGenerationUnavailable();
        return generation ?? current;
    }

    private TextureBrowseToken ResolveTextureBrowsePin(SqliteConnection read, SqliteTransaction transaction,
        TextureBrowseToken pin, bool rebindUnpublished, CancellationToken token)
    {
        try { ValidateTextureBrowseGeneration(read, transaction, pin.Profile, pin.Generation, token); return pin; }
        catch (ArchiveException error) when (rebindUnpublished && error.Code == "TextureBrowseGenerationUnavailable")
        { return pin with { Generation = ValidateTextureBrowseGeneration(read, transaction, pin.Profile, null, token) }; }
    }

    private TextureBrowseResponse ReadTextureBrowse(TextureBrowseToken pin, TextureDiscoveryQuery query,
        Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator,
        CancellationToken token, bool rebindUnpublished = false)
        => WithTextureBrowseConnection(token, (read, transaction, cancellation) => ReadTextureBrowseSnapshot(
            ResolveTextureBrowsePin(read, transaction, pin, rebindUnpublished, cancellation), query,
            evidenceValidator, read, transaction, cancellation));

    private TextureBrowseResponse? LocateTextureBrowse(TextureBrowseToken pin, ResourceIdentity identity, TextureDiscoveryQuery query,
        Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator,
        CancellationToken token, bool rebindUnpublished)
        => WithTextureBrowseConnection<TextureBrowseResponse?>(token, (read, transaction, cancellation) =>
        {
            pin = ResolveTextureBrowsePin(read, transaction, pin, rebindUnpublished, cancellation);
            var offset = FindTextureBrowseOffsetSnapshot(pin, identity, query, read, transaction);
            return offset is null ? null : ReadTextureBrowseSnapshot(pin, query with { Offset = offset.Value },
                evidenceValidator, read, transaction, cancellation);
        });

    public TextureDiscoveryEntry? ReadPublishedTextureDetails(string profile, SourceRevision sourceRevision,
        ResourceIdentity identity, Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool> evidenceValidator,
        CancellationToken token = default)
    {
        if (identity.IndexContentId != sourceRevision.IndexContentId ||
            SourceIdentity.DerivedCacheKey(sourceRevision.IndexContentId, sourceRevision.PhysicalSourceStamp) != revision)
            throw new ArchiveException("TextureBrowseSourceMismatch", "The texture belongs to another archive revision.");
        return WithTextureBrowseConnection(token, (read, transaction, cancellation) =>
        {
            long generation = ValidateTextureBrowseGeneration(read, transaction, profile, null, cancellation);
            var checkpoints = new Dictionary<ResourceIdentity, TextureProjectionOwnerCheckpoint?>();
            bool Valid(TextureEvidence evidence) => evidenceValidator(evidence,
                ReadBrowseCheckpoint(read, transaction, profile, evidence.Source, checkpoints));
            if (InvalidTextureProjectionRows(profile, generation, [identity], Valid, false, cancellation, read, transaction).Count > 0)
                throw new TextureBrowseEvidenceException([identity], generation);
            return ReadTextureDetails(read, transaction, profile, generation, identity);
        });
    }

    private TextureProjectionOwnerCheckpoint? ReadBrowseCheckpoint(SqliteConnection read, SqliteTransaction transaction,
        string profile, ResourceIdentity source, Dictionary<ResourceIdentity, TextureProjectionOwnerCheckpoint?> checkpoints)
    {
        if (checkpoints.TryGetValue(source, out var checkpoint)) return checkpoint;
        using var owner = ReadTextureCommand(read, transaction,
            "SELECT CASE WHEN length(payload)<=16384 THEN payload END FROM texture_projection_owners WHERE revision=$revision AND profile=$profile AND identity=$identity",
            revision, profile);
        owner.Parameters.AddWithValue("$identity", source.Key);
        if (owner.ExecuteScalar() is string json) checkpoint = ReadTextureCheckpoint(json, source.Key);
        return checkpoints[source] = checkpoint;
    }

    private TextureBrowseResponse ReadTextureBrowseSnapshot(TextureBrowseToken pin, TextureDiscoveryQuery query,
        Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator,
        SqliteConnection read, SqliteTransaction transaction, CancellationToken cancellation)
    {
        AssetLoadDiagnostics.Counters("TextureBrowser.Store.BrowseSnapshot", pin.Profile,
            new Dictionary<string, long> { ["Generation"] = pin.Generation });
        cancellation.ThrowIfCancellationRequested();
        TextureBrowseSummary summary;
        using (AssetLoadDiagnostics.Measure("TextureBrowser.Store.Summary", pin.Profile))
            summary = ReadTextureBrowseSummary(pin, read, transaction, cancellation);
        long total;
        using (AssetLoadDiagnostics.Measure("TextureBrowser.Store.MatchedCount", pin.Profile))
        {
            if (string.IsNullOrWhiteSpace(query.Search) && query is { Width: null, Height: null, Format: null,
                VerifiedRole: null, HasVerifiedOwner: null, ContextKey: null, CatalogKey: null })
            {
                var coverage = summary.Coverage;
                total = query.Kind switch
                {
                    TextureKindFilter.Images => coverage.Images,
                    TextureKindFilter.All => coverage.Resources - (query.IncludeLodBuffers ? 0 : coverage.LodBuffers),
                    _ => coverage.Lighting
                };
            }
            else
            {
                using var count = TextureFilter(pin.Profile, pin.Generation, query, "COUNT(*)", false, transaction, read);
                total = Convert.ToInt64(count.ExecuteScalar());
            }
        }
        var entries = new List<TextureDiscoveryEntry>();
        var checkpoints = new Dictionary<ResourceIdentity, TextureProjectionOwnerCheckpoint?>();
        var invalid = new List<ResourceIdentity>();
        bool Valid(TextureEvidence evidence) => evidenceValidator!(evidence,
            ReadBrowseCheckpoint(read, transaction, pin.Profile, evidence.Source, checkpoints));

        // Limit the indexed identity scan before reading row payloads and proofs.
        // Alias-only versions keep the original data generation.
        // Use only the covering index to find a page of sparse lighting records.
        // Joining the full history row before LIMIT reads unrelated metadata.
        using (AssetLoadDiagnostics.Measure("TextureBrowser.Store.PageRead", pin.Profile))
        using (var page = TextureFilter(pin.Profile, pin.Generation, query, "p.row_id", false, transaction, read))
        {
            string order = TextureOrder(query);
            page.CommandText = "WITH page AS MATERIALIZED (" + page.CommandText + " ORDER BY " + order +
                " LIMIT $limit OFFSET $offset) SELECT p.ordinal,p.identity,p.alias,r.thin,r.label,r.name_kind,r.search," +
                "(SELECT json_group_array(m.catalog) FROM texture_projection_catalog_members m WHERE " + TextureDirectMembership + ")," +
                "e.sha256,n.evidence_sha256,n.sha256,CASE WHEN length(n.payload)<=$maximum THEN n.payload END," +
                "(e.identity IS NOT NULL OR r.has_metadata=1 OR r.has_owner=1 OR r.name_kind!=4) " +
                "FROM page CROSS JOIN texture_projection_history_index p ON p.row_id=page.row_id " +
                "LEFT JOIN texture_projection_rows r ON r.revision=p.revision AND r.profile=p.profile AND r.identity=p.identity AND r.generation=" + HistoricalTextureDataGeneration + " " +
                "LEFT JOIN texture_projection_name_proofs n ON n.revision=r.revision AND n.profile=r.profile AND n.identity=r.identity AND n.generation=r.generation " +
                "LEFT JOIN texture_projection_evidence e ON e.revision=r.revision AND e.profile=r.profile AND e.identity=r.identity AND e.generation=r.generation " +
                "ORDER BY " + order;
            page.Parameters.AddWithValue("$maximum", MaximumTextureNameProofBytes);
            page.Parameters.AddWithValue("$limit", query.Limit); page.Parameters.AddWithValue("$offset", query.Offset);
            using var rows = page.ExecuteReader();
            while (rows.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                var identity = new ResourceIdentity(pin.Revision.IndexContentId, rows.GetInt64(0));
                string key = rows.GetString(1);
                if (rows.IsDBNull(3)) { invalid.Add(identity); continue; }
                string json = rows.GetString(3);
                TextureDiscoveryEntry? entry;
                try { entry = JsonSerializer.Deserialize<TextureDiscoveryEntry>(json); }
                catch (JsonException) { entry = null; }
                if (entry is null || entry.Identity != identity || key != identity.Key ||
                    entry.Label != rows.GetString(4) || (int)entry.NameKind != rows.GetInt32(5) || entry.SearchText != rows.GetString(6) ||
                    rows.GetBoolean(12) && !CheckProof())
                {
                    invalid.Add(identity);
                    continue;
                }
                entries.Add(entry with
                {
                    Alias = rows.IsDBNull(2) ? null : rows.GetString(2),
                    CatalogKeys = entry.CatalogKeys.Concat(JsonSerializer.Deserialize<string[]>(rows.GetString(7)) ?? [])
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
                });
                bool CheckProof()
                {
                    if (rows.IsDBNull(8) || rows.IsDBNull(9) || rows.IsDBNull(10) || rows.IsDBNull(11) ||
                        rows.GetString(8) != rows.GetString(9) || json.Length > MaximumTextureEvidenceBytes) return false;
                    var bytes = (byte[])rows.GetValue(11);
                    if (!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(bytes)), rows.GetString(10))) return false;
                    if (bytes.AsSpan().StartsWith(TextureNameProofHeader))
                        return ValidCompactTextureNameProof(bytes, entry!, evidenceValidator is null ? null : Valid, json);
                    return ValidTextureNameProof(bytes, json, key, rows.GetString(4), rows.GetInt32(5), rows.GetString(6),
                        evidenceValidator is null ? null : Valid);
                }
            }
        }
        if (invalid.Count > 0) throw new TextureBrowseEvidenceException(invalid, pin.Generation);
        return new(pin, new(entries, total, query.Offset), summary.Options, summary.Coverage);
    }

    private readonly object textureBrowseSummaryGate = new();
    private readonly Dictionary<TextureBrowseToken, TextureBrowseSummarySlot> textureBrowseSummaries = [];
    private long textureBrowseSummaryUse;
    private const int MaximumTextureBrowseSummaries = 4;
    private sealed record TextureBrowseSummary(TextureDiscoveryFilterOptions Options, TextureBrowseIndexCoverage Coverage);
    private sealed class TextureBrowseSummarySlot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public TextureBrowseSummary? Value;
        public long LastUse;
        public int Readers;
    }

    private TextureBrowseSummary ReadTextureBrowseSummary(TextureBrowseToken pin, SqliteConnection read,
        SqliteTransaction transaction, CancellationToken cancellation)
    {
        TextureBrowseSummarySlot slot;
        lock (textureBrowseSummaryGate)
        {
            if (!textureBrowseSummaries.TryGetValue(pin, out slot!))
                textureBrowseSummaries.Add(pin, slot = new());
            slot.LastUse = ++textureBrowseSummaryUse;
            slot.Readers++;
        }
        bool entered = false;
        try
        {
            AssetLoadDiagnostics.Counters("TextureBrowser.Store.BrowseSummaryWait", pin.Profile,
                new Dictionary<string, long> { ["Generation"] = pin.Generation });
            slot.Gate.Wait(cancellation); entered = true;
            cancellation.ThrowIfCancellationRequested();
            if (slot.Value is { } cached) return cached;
            AssetLoadDiagnostics.Counters("TextureBrowser.Store.BrowseSummary", pin.Profile,
                new Dictionary<string, long> { ["Generation"] = pin.Generation });
            var summary = BuildTextureBrowseSummary(pin, read, transaction, cancellation);
            lock (textureBrowseSummaryGate) slot.Value = summary;
            return summary;
        }
        finally
        {
            if (entered) slot.Gate.Release();
            lock (textureBrowseSummaryGate)
            {
                slot.Readers--;
                if (slot.Readers == 0 && slot.Value is null)
                {
                    textureBrowseSummaries.Remove(pin);
                    slot.Gate.Dispose();
                }
                foreach (var item in textureBrowseSummaries.Where(item => item.Value.Readers == 0)
                    .OrderBy(item => item.Value.LastUse).Take(Math.Max(0, textureBrowseSummaries.Count - MaximumTextureBrowseSummaries))
                    .ToArray())
                {
                    textureBrowseSummaries.Remove(item.Key);
                    item.Value.Gate.Dispose();
                }
            }
        }
    }

    private TextureBrowseSummary BuildTextureBrowseSummary(TextureBrowseToken pin, SqliteConnection read,
        SqliteTransaction transaction, CancellationToken cancellation)
    {
        var catalogs = new List<TextureContextOption>();
        using (var choices = ReadTextureCommand(read, transaction,
            "SELECT c.catalog,c.label FROM texture_projection_catalogs c WHERE c.revision=$revision AND c.profile=$profile " +
            "AND c.generation=(SELECT MAX(v.generation) FROM texture_projection_catalogs v WHERE v.revision=c.revision " +
            "AND v.profile=c.profile AND v.catalog=c.catalog AND v.generation<=$generation) ORDER BY c.label,c.catalog", revision, pin.Profile))
        {
            choices.Parameters.AddWithValue("$generation", pin.Generation);
            using var rows = choices.ExecuteReader();
            while (rows.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                catalogs.Add(new(rows.GetString(0), rows.IsDBNull(1) ? "Catalog " + IdentityOrdinal(rows.GetString(0)) : rows.GetString(1)));
            }
        }
        if (TryReadPreparedTextureBrowseSummary(pin.Profile, pin.Generation, read, transaction, cancellation) is { } prepared)
            return prepared with { Options = prepared.Options with { Catalogs = Array.AsReadOnly(catalogs.ToArray()) } };
        var options = ReadTextureProjectionOptions(read, transaction, pin.Profile, pin.Generation, false, cancellation)
            with { Catalogs = catalogs };
        using var coverage = ReadTextureCommand(read, transaction, TextureHistoricalLatest +
            "SELECT COUNT(*),COALESCE(SUM(has_metadata),0),COALESCE(SUM(name_kind IN(0,1)),0)," +
            "COALESCE(SUM(name_kind=2),0),COALESCE(SUM(name_kind=3),0),COALESCE(SUM(name_kind=4),0)," +
            "COALESCE(SUM(alias IS NOT NULL),0),COALESCE(SUM(has_conflict),0)," +
            "COALESCE(SUM(kind=0),0),COALESCE(SUM(kind=1),0),COALESCE(SUM(kind=2),0)," +
            "(SELECT COUNT(DISTINCT l.link_key) FROM latest p JOIN texture_projection_links l " +
            "ON l.revision=p.revision AND l.profile=p.profile AND l.identity=p.identity AND l.generation=" +
            HistoricalTextureDataGeneration + " WHERE l.relation=3) FROM latest", revision, pin.Profile);
        coverage.Parameters.AddWithValue("$generation", pin.Generation);
        using var values = coverage.ExecuteReader(); values.Read();
        var indexed = new TextureBrowseIndexCoverage(values.GetInt64(0), values.GetInt64(1), values.GetInt64(2), values.GetInt64(3),
            values.GetInt64(4), values.GetInt64(5), values.GetInt64(6), values.GetInt64(7), values.GetInt64(8), values.GetInt64(9),
            values.GetInt64(10), values.GetInt64(11));
        cancellation.ThrowIfCancellationRequested();
        return new(options with
        {
            Dimensions = Array.AsReadOnly(options.Dimensions.ToArray()),
            Formats = Array.AsReadOnly(options.Formats.ToArray()),
            VerifiedRoles = Array.AsReadOnly(options.VerifiedRoles.ToArray()),
            Contexts = Array.AsReadOnly(options.Contexts.ToArray()),
            Catalogs = Array.AsReadOnly(options.Catalogs.ToArray())
        }, indexed);
    }

    private long? FindTextureBrowseOffset(TextureBrowseToken pin, ResourceIdentity identity, TextureDiscoveryQuery query,
        CancellationToken token) => WithTextureBrowseConnection<long?>(token, (read, transaction, cancellation) =>
    {
        ValidateTextureBrowseGeneration(read, transaction, pin.Profile, pin.Generation, cancellation);
        return FindTextureBrowseOffsetSnapshot(pin, identity, query, read, transaction);
    });

    private long? FindTextureBrowseOffsetSnapshot(TextureBrowseToken pin, ResourceIdentity identity, TextureDiscoveryQuery query,
        SqliteConnection read, SqliteTransaction transaction)
    {
        using var locate = TextureFilter(pin.Profile, pin.Generation, query,
            "p.identity,ROW_NUMBER() OVER(ORDER BY " + TextureOrder(query) + ")-1 AS position", false, transaction, read);
        locate.CommandText = "SELECT position FROM (" + locate.CommandText + ") WHERE identity=$identity";
        locate.Parameters.AddWithValue("$identity", identity.Key);
        var position = locate.ExecuteScalar();
        return position is null or DBNull ? null : Convert.ToInt64(position) / query.Limit * query.Limit;
    }

    public sealed class TextureBrowseReadLease : IDisposable
    {
        private readonly FeatureStore owner;
        private readonly Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator;
        private readonly object gate = new(), drainGate = new(), generationGate = new();
        private readonly CancellationTokenSource cancellation = new();
        private readonly HashSet<Task> reads = [];
        private bool disposed;
        private readonly bool rebindUnpublished;
        private bool published;
        private readonly IDisposable retention;
        internal TextureBrowseReadLease(FeatureStore owner, TextureBrowseToken token, IDisposable retention,
            Func<TextureEvidence, TextureProjectionOwnerCheckpoint?, bool>? evidenceValidator, bool rebindUnpublished)
        { this.owner = owner; Token = token; this.retention = retention; this.evidenceValidator = evidenceValidator; this.rebindUnpublished = rebindUnpublished; }
        public TextureBrowseToken Token { get; private set; }
        public Task<TextureBrowseResponse> ReadAsync(TextureDiscoveryQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query.Offset < 0 || query.Limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(query));
            return StartRead(cancellation => Publish(owner.ReadTextureBrowse(Token, query, evidenceValidator,
                cancellation, rebindUnpublished && !published)), token);
        }
        public Task<long?> FindPageOffsetAsync(ResourceIdentity identity, TextureDiscoveryQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(identity); ArgumentNullException.ThrowIfNull(query);
            if (query.Offset < 0 || query.Limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(query));
            if (identity.IndexContentId != Token.Revision.IndexContentId) throw new ArgumentException("The texture belongs to a different archive.", nameof(identity));
            return StartRead(cancellation => owner.FindTextureBrowseOffset(Token, identity, query, cancellation), token);
        }
        public Task<TextureBrowseResponse?> LocateAsync(ResourceIdentity identity, TextureDiscoveryQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(identity); ArgumentNullException.ThrowIfNull(query);
            if (query.Offset < 0 || query.Limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(query));
            if (identity.IndexContentId != Token.Revision.IndexContentId) throw new ArgumentException("The texture belongs to a different archive.", nameof(identity));
            return StartRead(cancellation =>
            {
                var response = owner.LocateTextureBrowse(Token, identity, query, evidenceValidator,
                    cancellation, rebindUnpublished && !published);
                return response is null ? null : Publish(response);
            }, token);
        }
        private TextureBrowseResponse Publish(TextureBrowseResponse response)
        { Token = response.Token; published = true; return response; }
        private Task<T> StartRead<T>(Func<CancellationToken, T> read, CancellationToken token)
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var task = Task.Run(() =>
                {
                    using var own = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation.Token);
                    if (!rebindUnpublished) return read(own.Token);
                    lock (generationGate) { own.Token.ThrowIfCancellationRequested(); return read(own.Token); }
                });
                reads.Add(task);
                _ = task.ContinueWith(completed => { lock (gate) reads.Remove(completed); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return task;
            }
        }
        public void Dispose()
        {
            lock (drainGate)
            {
                Task[] active;
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true;
                    cancellation.Cancel();
                    active = reads.ToArray();
                }
                try { Task.WhenAll(active).GetAwaiter().GetResult(); }
                catch { /* Read failures remain on the callers' tasks. */ }
                try { retention.Dispose(); }
                finally
                {
                    cancellation.Dispose();
                    lock (owner.textureReadLifetimeGate) owner.textureBrowseLeases.Remove(this);
                }
            }
        }
    }
}
