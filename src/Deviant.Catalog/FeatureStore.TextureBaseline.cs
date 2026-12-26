using System.Text.Json;
using Deviant.Assets;
using Microsoft.Data.Sqlite;

namespace Deviant.Catalog;

public sealed partial class FeatureStore
{
    // Only for the immutable, ordinal-ordered archive baseline. The revision
    // pins the source and the profile pins the fallback projection format.
    public long InitializeTextureBaseline(string profile, IReadOnlyList<TextureDiscoveryEntry> baseline,
        CancellationToken token = default, Action<int>? onBatchCommitted = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(baseline);
        const int batchSize = 2048;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int completed = 0;
            lock (gate)
            {
                var result = CatalogService.ExecuteInterruptible(connection, token, () =>
                {
                    EnsureTextureSchema();
                    using var transaction = connection.BeginTransaction();
                    using var head = TextureCommand("SELECT generation FROM texture_projection_heads WHERE revision=$revision AND profile=$profile", profile, transaction);
                    // A published or replaced baseline follows the existing atomic migration path.
                    if (head.ExecuteScalar() is long) return -1;
                    using var schema = TextureCommand("""
                        CREATE TABLE IF NOT EXISTS texture_baseline_progress(
                            revision TEXT NOT NULL, profile TEXT NOT NULL, total INTEGER NOT NULL, completed INTEGER NOT NULL,
                            PRIMARY KEY(revision,profile)) WITHOUT ROWID;
                        """, profile, transaction);
                    schema.ExecuteNonQuery();
                    using var cursor = TextureCommand("SELECT total,completed FROM texture_baseline_progress WHERE revision=$revision AND profile=$profile", profile, transaction);
                    using (var rows = cursor.ExecuteReader())
                    {
                        if (rows.Read())
                        {
                            if (rows.GetInt32(0) != baseline.Count) return -1;
                            completed = rows.GetInt32(1);
                            if (completed < 0 || completed > baseline.Count) return -1;
                        }
                    }
                    if (completed == 0)
                    {
                        using var prior = TextureCommand("""
                            SELECT 1 WHERE EXISTS(SELECT 1 FROM texture_projection_rows WHERE revision=$revision AND profile=$profile)
                                OR EXISTS(SELECT 1 FROM texture_projection_alias_versions WHERE revision=$revision AND profile=$profile)
                            """, profile, transaction);
                        if (prior.ExecuteScalar() is not null) return -1;
                        using var state = TextureCommand("""
                            INSERT INTO texture_browse_summary_state(revision,profile,version,metadata_count)
                            VALUES($revision,$profile,1,0)
                            """, profile, transaction);
                        state.ExecuteNonQuery();
                    }
                    using var work = AssetLoadDiagnostics.Measure("TextureBrowser.Seed.Batch", profile);
                    int end = completed + Math.Min(batchSize, baseline.Count - completed);
                    WriteTextureBaselineBatch(profile, baseline, completed, end, transaction, token);
                    completed = end;
                    bool publish = end == baseline.Count;
                    using var advance = TextureCommand(publish ? """
                        INSERT INTO texture_projection_current_role_state VALUES($revision,$profile,-1,'',1);
                        UPDATE texture_browse_summary_state SET seed_complete=1 WHERE revision=$revision AND profile=$profile;
                        INSERT INTO texture_projection_heads(revision,profile,generation,baseline_count,minimum_generation)
                            VALUES($revision,$profile,1,$total,1);
                        DELETE FROM texture_baseline_progress WHERE revision=$revision AND profile=$profile;
                        """ : """
                        INSERT OR REPLACE INTO texture_baseline_progress VALUES($revision,$profile,$total,$completed)
                        """, profile, transaction);
                    advance.Parameters.AddWithValue("$total", baseline.Count);
                    if (!publish) advance.Parameters.AddWithValue("$completed", end);
                    advance.ExecuteNonQuery();
                    token.ThrowIfCancellationRequested();
                    using (AssetLoadDiagnostics.Measure("TextureBrowser.Seed.Commit", profile)) transaction.Commit();
                    return publish ? 1 : 0;
                });
                if (result < 0) return InitializeTextureProjections(profile, baseline, token);
                if (result > 0) return result;
            }
            onBatchCommitted?.Invoke(completed);
            AssetLoadDiagnostics.Counters("TextureBrowser.Seed.Progress", profile,
                new Dictionary<string, long> { ["Completed"] = completed, ["Total"] = baseline.Count });
        }
    }

    private void WriteTextureBaselineBatch(string profile, IReadOnlyList<TextureDiscoveryEntry> baseline,
        int start, int end, SqliteTransaction transaction, CancellationToken token)
    {
        using var insert = TextureCommand("""
            INSERT INTO texture_projection_rows VALUES($revision,$profile,$identity,1,$ordinal,4,$kind,$label,
                $sort,$search,NULL,NULL,NULL,NULL,NULL,0,0,0,$thin)
            """, profile, transaction);
        var identity = insert.Parameters.Add("$identity", SqliteType.Text);
        var ordinal = insert.Parameters.Add("$ordinal", SqliteType.Integer);
        var kind = insert.Parameters.Add("$kind", SqliteType.Integer);
        var label = insert.Parameters.Add("$label", SqliteType.Text);
        var sort = insert.Parameters.Add("$sort", SqliteType.Text);
        var search = insert.Parameters.Add("$search", SqliteType.Text);
        var thin = insert.Parameters.Add("$thin", SqliteType.Text);
        insert.Prepare();
        int buffers = 0;
        using (AssetLoadDiagnostics.Measure("TextureBrowser.Seed.Rows", profile))
        for (int i = start; i < end; ++i)
        {
            token.ThrowIfCancellationRequested();
            var entry = baseline[i];
            if (entry.NameKind != TextureNameKind.Fallback || entry.Kind is not (TextureKind.Image or TextureKind.LodBuffer) ||
                entry.Alias is not null || entry.Width is not null || entry.Height is not null || entry.Format is not null ||
                entry.ContextKey is not null || entry.ContextLabel is not null || entry.ConflictLines.Count != 0 ||
                entry.Owners.Count != 0 || entry.Related.Count != 0 || entry.NameCandidates.Count != 0 ||
                entry.MetadataIdentities.Count != 0 || entry.MetadataContexts.Count != 0 || entry.CatalogKeys.Count != 0)
                throw new InvalidDataException("TextureProjectionBaselineInvalid");
            if (entry.Kind == TextureKind.LodBuffer) buffers++;
            identity.Value = entry.Identity.Key;
            ordinal.Value = entry.Identity.Ordinal;
            kind.Value = (int)entry.Kind;
            label.Value = entry.Label;
            sort.Value = NaturalOrder.Key(TextureNameDisplay.Project(entry.Label));
            search.Value = entry.SearchText;
            thin.Value = JsonSerializer.Serialize(entry);
            insert.ExecuteNonQuery();
        }
        // The rows and their summary contributions share the same transaction
        // and cursor. No head exists from which a reader could obtain a lease.
        using var prepare = TextureCommand("""
            INSERT INTO texture_projection_history_index(revision,profile,identity,generation,next_generation,ordinal,name_kind,kind,label,sort_key,search,
                width,height,format,context_key,context_label,has_owner,has_conflict,has_metadata,alias,name_rank,effective_sort,search_fold,data_generation)
            SELECT r.revision,r.profile,r.identity,1,NULL,r.ordinal,4,r.kind,r.label,r.sort_key,r.search,
                NULL,NULL,NULL,NULL,NULL,0,0,0,NULL,4,r.sort_key,deviant_texture_fold(r.search||char(10)),1
            FROM texture_projection_history_dirty d CROSS JOIN texture_projection_rows r
                ON r.revision=d.revision AND r.profile=d.profile AND r.identity=d.identity AND r.generation=1
            WHERE d.revision=$revision AND d.profile=$profile;
            INSERT INTO texture_projection_current_role_rows
                SELECT revision,profile,identity,1 FROM texture_projection_history_dirty WHERE revision=$revision AND profile=$profile;
            INSERT INTO texture_browse_summary_members
                SELECT d.revision,d.profile,d.identity,0,CASE f.value WHEN 0 THEN 'resources' WHEN 1 THEN 'fallback'
                    ELSE CASE r.kind WHEN 2 THEN 'lod' ELSE 'images' END END,''
                FROM texture_projection_history_dirty d CROSS JOIN texture_projection_rows r
                    ON r.revision=d.revision AND r.profile=d.profile AND r.identity=d.identity AND r.generation=1
                CROSS JOIN (SELECT 0 value UNION ALL SELECT 1 UNION ALL SELECT 2) f
                WHERE d.revision=$revision AND d.profile=$profile;
            DELETE FROM texture_projection_history_dirty WHERE revision=$revision AND profile=$profile;
            DELETE FROM texture_browse_summary_dirty WHERE revision=$revision AND profile=$profile;
            """, profile, transaction);
        using (AssetLoadDiagnostics.Measure("TextureBrowser.Seed.History", profile)) prepare.ExecuteNonQuery();
        foreach (var (key, count) in new[] { ("resources", end-start), ("fallback", end-start),
            ("images", end-start-buffers), ("lod", buffers) })
        {
            if (count == 0) continue;
            using var add = TextureCommand("""
                INSERT INTO texture_browse_summary_values VALUES($revision,$profile,0,$key,'',$count)
                ON CONFLICT(revision,profile,facet,key_value,qualifier) DO UPDATE SET reference_count=reference_count+$count
                """, profile, transaction);
            add.Parameters.AddWithValue("$key", key);
            add.Parameters.AddWithValue("$count", count);
            add.ExecuteNonQuery();
        }
    }
}
