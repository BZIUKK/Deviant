using Deviant.Assets;
using Deviant.Core;
using Microsoft.Data.Sqlite;

namespace Deviant.Catalog;

public sealed record TextureProjectionOwnerRebuild(ResourceIdentity Identity, long RequestId);

public sealed partial class FeatureStore
{
    private void EnsureTextureRebuildSchema(SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS texture_projection_owner_rebuilds(request_id INTEGER PRIMARY KEY AUTOINCREMENT,
                revision TEXT NOT NULL,profile TEXT NOT NULL,identity TEXT NOT NULL,index_content_id TEXT NOT NULL,ordinal INTEGER NOT NULL,
                UNIQUE(revision,profile,identity));
            CREATE TABLE IF NOT EXISTS texture_rebuild_targets(
                request_id INTEGER NOT NULL,texture TEXT NOT NULL,
                PRIMARY KEY(request_id,texture)) WITHOUT ROWID;
            CREATE TRIGGER IF NOT EXISTS texture_rebuild_complete AFTER DELETE ON texture_projection_owner_rebuilds
                BEGIN DELETE FROM texture_rebuild_targets WHERE request_id=old.request_id; END;
            """;
        command.ExecuteNonQuery();
    }

    private bool CanQueueTextureOwnerRebuild(string profile, ResourceIdentity owner,
        Func<ResourceIdentity, bool>? canRebuild, SqliteTransaction transaction)
    {
        if (canRebuild is not null) return canRebuild(owner);
        using var command = TextureCommand("SELECT 1 FROM texture_projection_owners WHERE revision=$revision AND profile=$profile AND identity=$identity", profile, transaction);
        command.Parameters.AddWithValue("$identity", owner.Key); return command.ExecuteScalar() is not null;
    }

    private void QueueTextureOwnerRebuilds(string profile, Dictionary<ResourceIdentity, HashSet<string>> owners,
        SqliteTransaction transaction, CancellationToken token)
    {
        foreach (var (owner, targets) in owners)
        {
            token.ThrowIfCancellationRequested();
            // Empty target sets are legacy requests for a full owner scan. A new
            // repair must not narrow an older request that is still outstanding.
            using var previous = TextureCommand("""
                SELECT t.texture FROM texture_projection_owner_rebuilds r
                LEFT JOIN texture_rebuild_targets t ON t.request_id=r.request_id
                WHERE r.revision=$revision AND r.profile=$profile AND r.identity=$identity
                """, profile, transaction);
            previous.Parameters.AddWithValue("$identity", owner.Key);
            using (var rows = previous.ExecuteReader())
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (rows.IsDBNull(0)) { targets.Clear(); break; }
                    targets.Add(rows.GetString(0));
                }
            using var command = TextureCommand("""
                DELETE FROM texture_projection_owner_rebuilds WHERE revision=$revision AND profile=$profile AND identity=$identity;
                INSERT INTO texture_projection_owner_rebuilds(revision,profile,identity,index_content_id,ordinal)
                VALUES($revision,$profile,$identity,$index,$ordinal) RETURNING request_id;
                """, profile, transaction);
            command.Parameters.AddWithValue("$identity", owner.Key); command.Parameters.AddWithValue("$index", owner.IndexContentId);
            command.Parameters.AddWithValue("$ordinal", owner.Ordinal);
            var requestId = (long)command.ExecuteScalar()!;
            using var add = connection.CreateCommand();
            add.Transaction = transaction;
            add.CommandText = "INSERT INTO texture_rebuild_targets VALUES($request,$texture)";
            add.Parameters.AddWithValue("$request", requestId);
            var texture = add.Parameters.Add("$texture", SqliteType.Text);
            foreach (var key in targets)
            {
                token.ThrowIfCancellationRequested();
                texture.Value = key;
                add.ExecuteNonQuery();
            }
        }
    }

    public IReadOnlySet<string> TextureRebuildTargets(string profile, ResourceIdentity owner,
        long requestId, CancellationToken token = default)
    {
        lock (gate) return CatalogService.ExecuteInterruptible(connection, token, () =>
        {
            EnsureTextureSchema();
            using var read = TextureCommand("""
                SELECT t.texture FROM texture_projection_owner_rebuilds r JOIN texture_rebuild_targets t ON t.request_id=r.request_id
                WHERE r.revision=$revision AND r.profile=$profile AND r.identity=$identity AND r.request_id=$request
                """, profile);
            read.Parameters.AddWithValue("$identity", owner.Key);
            read.Parameters.AddWithValue("$request", requestId);
            using var rows = read.ExecuteReader();
            var targets = new HashSet<string>(StringComparer.Ordinal);
            while (rows.Read()) { token.ThrowIfCancellationRequested(); targets.Add(rows.GetString(0)); }
            return targets;
        });
    }

    public IReadOnlyList<TextureProjectionOwnerRebuild> LoadTextureProjectionOwnerRebuilds(string profile, CancellationToken token = default)
    {
        lock (gate) return CatalogService.ExecuteInterruptible(connection, token, () =>
        {
            EnsureTextureSchema(); using var command = TextureCommand("SELECT index_content_id,ordinal,request_id FROM texture_projection_owner_rebuilds " +
                "WHERE revision=$revision AND profile=$profile ORDER BY ordinal", profile);
            var result = new List<TextureProjectionOwnerRebuild>(); using var rows = command.ExecuteReader();
            while (rows.Read()) { token.ThrowIfCancellationRequested(); result.Add(new(new(rows.GetString(0), rows.GetInt64(1)), rows.GetInt64(2))); }
            return (IReadOnlyList<TextureProjectionOwnerRebuild>)result;
        });
    }

    public long? TextureProjectionOwnerRebuildRequest(string profile, ResourceIdentity owner, CancellationToken token = default)
    {
        lock (gate) return CatalogService.ExecuteInterruptible(connection, token, () =>
        {
            EnsureTextureSchema(); using var command = TextureCommand("SELECT request_id FROM texture_projection_owner_rebuilds " +
                "WHERE revision=$revision AND profile=$profile AND identity=$identity", profile);
            command.Parameters.AddWithValue("$identity", owner.Key); return command.ExecuteScalar() is long request ? (long?)request : null;
        });
    }

    private void CompleteTextureOwnerRebuild(string profile, ResourceIdentity owner, long? completedRequest,
        SqliteTransaction transaction)
    {
        if (completedRequest is null) return;
        using var command = TextureCommand("DELETE FROM texture_projection_owner_rebuilds WHERE revision=$revision AND profile=$profile " +
            "AND identity=$identity AND request_id<=$request", profile, transaction);
        command.Parameters.AddWithValue("$identity", owner.Key); command.Parameters.AddWithValue("$request", completedRequest.Value);
        command.ExecuteNonQuery();
    }
}
