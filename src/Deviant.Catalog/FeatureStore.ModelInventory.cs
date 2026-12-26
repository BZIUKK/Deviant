using Deviant.Assets;
using Microsoft.Data.Sqlite;

namespace Deviant.Catalog;

public sealed partial class FeatureStore
{
    // A catalog may own several containers and a container may occur in several
    // catalogs. Keep the reverse lookup small by indexing owners, not mesh rows.
    private void InitializeModelInventory()
    {
        using var schema = connection.CreateCommand();
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS model_inventory_groups(
                revision TEXT NOT NULL, catalog TEXT NOT NULL, profile TEXT NOT NULL,
                PRIMARY KEY(revision,catalog)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS model_inventory_owners(
                revision TEXT NOT NULL, catalog TEXT NOT NULL, owner TEXT NOT NULL,
                PRIMARY KEY(revision,catalog,owner)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS model_inventory_reverse ON model_inventory_owners(revision,owner,catalog);
            CREATE TRIGGER IF NOT EXISTS model_inventory_remove AFTER DELETE ON model_inventory_groups BEGIN
                DELETE FROM model_inventory_owners WHERE revision=old.revision AND catalog=old.catalog;
            END;
            """;
        schema.ExecuteNonQuery();

        // The immutable source revision partitions all keys. Replacing or losing
        // one seed invalidates its owners, never unrelated groups or library data.
        foreach (var operation in new[] { "DELETE", "UPDATE" })
        {
            var suffix = operation == "UPDATE" ? "update" : "delete";
            schema.CommandText = $"""
                CREATE TRIGGER IF NOT EXISTS model_inventory_feature_{suffix} AFTER {operation} ON asset_features
                WHEN old.feature GLOB 'character-name-index/*' BEGIN
                    DELETE FROM model_inventory_groups WHERE revision=old.revision AND catalog IN (
                        SELECT catalog FROM model_inventory_owners WHERE revision=old.revision AND
                        owner=substr(old.feature,instr(old.feature,'/item/')+6,
                            instr(old.feature,':dc-object/')-instr(old.feature,'/item/')-5)
                        AND instr(old.feature,'/item/')>0 AND instr(old.feature,':dc-object/')>0
                    );
                    DELETE FROM model_inventory_groups WHERE revision=old.revision AND catalog=
                        CASE WHEN instr(old.feature,'/catalog/')>0 THEN substr(old.feature,instr(old.feature,'/catalog/')+9)
                             WHEN instr(old.feature,'/owner/')>0 THEN substr(old.feature,instr(old.feature,'/owner/')+7,
                               instr(substr(old.feature,instr(old.feature,'/owner/')+7),'/')-1) END;
                END;
                """;
            schema.ExecuteNonQuery();
            foreach (var table in new[] { "assets_v2", "character_projection_models" })
            {
                string family = table == "assets_v2" ? "old.family='character-model' AND " : "";
                schema.CommandText = $"""
                    CREATE TRIGGER IF NOT EXISTS model_inventory_{table}_{suffix} AFTER {operation} ON {table}
                    WHEN {family}instr(old.identity,':dc-object/')>0 BEGIN
                        DELETE FROM model_inventory_groups WHERE revision=old.revision AND catalog IN (
                            SELECT catalog FROM model_inventory_owners WHERE revision=old.revision AND
                            owner=substr(old.identity,1,instr(old.identity,':dc-object/'))
                        );
                    END;
                    """;
                schema.ExecuteNonQuery();
            }
        }
    }

    public void SaveModelInventoryGroup(ResourceIdentity catalog, IReadOnlyList<ResourceIdentity> owners,
        string profile, IReadOnlyList<BoundedFeatureWrite> writes, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        if (writes.Count != owners.Count + 1 || catalog.MemberPath is not null ||
            owners.Any(o => o.IndexContentId != catalog.IndexContentId || o.MemberPath is not null))
            throw new ArgumentException("Invalid catalog membership.");
        SaveBoundedBatchCore(writes, transaction =>
        {
            if (!characterProjectionReady) return;
            using var mark = connection.CreateCommand();
            mark.Transaction = transaction;
            mark.CommandText = """
                DELETE FROM model_inventory_groups WHERE revision=$revision AND catalog=$catalog;
                INSERT INTO model_inventory_groups(revision,catalog,profile) VALUES($revision,$catalog,$profile);
                """;
            mark.Parameters.AddWithValue("$revision", revision);
            mark.Parameters.AddWithValue("$catalog", catalog.Key);
            mark.Parameters.AddWithValue("$profile", profile);
            mark.ExecuteNonQuery();
            using var write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "INSERT INTO model_inventory_owners(revision,catalog,owner) VALUES($revision,$catalog,$owner)";
            write.Parameters.AddWithValue("$revision", revision);
            write.Parameters.AddWithValue("$catalog", catalog.Key);
            var owner = write.Parameters.Add("$owner", SqliteType.Text);
            foreach (var item in owners)
            {
                token.ThrowIfCancellationRequested();
                owner.Value = item.Key;
                write.ExecuteNonQuery();
            }
        }, token);
    }

    // Selection revalidates an existing member against its native container.
    // It enriches that single row without changing the container's member list.
    // Keep the old receipt only if it was still valid inside this transaction.
    public bool PublishVerifiedModelDetails(BoundedFeatureAssetWrite write, BoundedFeatureWrite detail,
        string profile, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        var asset = write.Asset;
        var suffix = $"/{asset.Revision.IndexContentId}/{asset.Revision.PhysicalSourceStamp}/item/{asset.Identity.Key}";
        if (asset.Family != "character-model" || asset.Identity.IndexContentId != asset.Revision.IndexContentId ||
            write.Feature.Key != "character-name-index" + suffix || detail.Key != "character-model-catalog-entries" + suffix)
            throw new ArgumentException("The detail and inventory row must identify one model.");
        return PublishBoundedAssetsCore([write], [detail], token, profile).Contains(asset.Identity);
    }

    private List<(string Catalog, string Owner)>? CaptureModelGroups(SqliteTransaction transaction,
        ResourceIdentity identity, string profile, CancellationToken token)
    {
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = """
            SELECT o.catalog,o.owner FROM model_inventory_owners m
            JOIN model_inventory_groups g ON g.revision=m.revision AND g.catalog=m.catalog
            JOIN model_inventory_owners o ON o.revision=g.revision AND o.catalog=g.catalog
            WHERE m.revision=$revision AND m.owner=$owner AND g.profile=$profile LIMIT 129
            """;
        read.Parameters.AddWithValue("$revision", revision);
        read.Parameters.AddWithValue("$owner", (identity with { MemberPath = null }).Key);
        read.Parameters.AddWithValue("$profile", profile);
        using var rows = read.ExecuteReader();
        var groups = new List<(string, string)>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (groups.Count == 128) return null;
            groups.Add((rows.GetString(0), rows.GetString(1)));
        }
        return groups;
    }

    private void RestoreModelGroups(SqliteTransaction transaction,
        List<(string Catalog, string Owner)> groups, string profile, CancellationToken token)
    {
        using var restore = connection.CreateCommand();
        restore.Transaction = transaction;
        restore.CommandText = """
            INSERT OR IGNORE INTO model_inventory_groups(revision,catalog,profile) VALUES($revision,$catalog,$profile);
            INSERT OR IGNORE INTO model_inventory_owners(revision,catalog,owner) VALUES($revision,$catalog,$owner);
            """;
        restore.Parameters.AddWithValue("$revision", revision);
        restore.Parameters.AddWithValue("$profile", profile);
        var catalog = restore.Parameters.Add("$catalog", SqliteType.Text);
        var owner = restore.Parameters.Add("$owner", SqliteType.Text);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            catalog.Value = group.Catalog;
            owner.Value = group.Owner;
            restore.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<int> ReadModelInventoryGroups(IReadOnlyList<ResourceIdentity> catalogs, string profile,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!characterProjectionReady || catalogs.Count == 0) return [];
        return WithLinkedRead(token, (read, transaction, cancellation) =>
        {
            var positions = new Dictionary<string, int>(catalogs.Count, StringComparer.Ordinal);
            for (int i = 0; i < catalogs.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                positions.Add(catalogs[i].Key, i);
            }
            using var command = read.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT g.catalog FROM model_inventory_groups g JOIN character_projection_state s ON s.revision=g.revision
                WHERE g.revision=$revision AND g.profile=$profile AND s.version=$schema
                """;
            command.Parameters.AddWithValue("$revision", revision);
            command.Parameters.AddWithValue("$profile", profile);
            command.Parameters.AddWithValue("$schema", CharacterProjectionVersion);
            using var rows = command.ExecuteReader();
            var indexes = new List<int>();
            while (rows.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (positions.TryGetValue(rows.GetString(0), out var index)) indexes.Add(index);
            }
            return indexes;
        });
    }
}
