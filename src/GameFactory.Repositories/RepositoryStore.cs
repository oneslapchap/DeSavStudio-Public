using GameFactory.Library;
using GameFactory.Storage;
using Microsoft.Data.Sqlite;

namespace GameFactory.Repositories;

internal sealed record Binding(string GameId, string Marker, string? Owner = null, string? Name = null,
    long? RepositoryId = null, string? Url = null, string? LatestCommit = null, long? SizeKiB = null,
    DateTimeOffset? LastPush = null, string State = "Pending", string? Error = null, int Failures = 0,
    DateTimeOffset? RetryAt = null)
{
    internal bool Unbound => RepositoryId is null && Url is null && LatestCommit is null;
    internal RepositoryStatus Status => new(GameId, State, Url, RepositoryId, "main", LatestCommit, SizeKiB, LastPush, Error);
}

internal sealed record Revision(string Sha, GameVersion Version);

// The immutable Versions table is the outbox. An interrupted writer cannot lose work
// between saving a game and queueing its publication. No foreign key cascades from
// Library games to remote identities, even if a game is removed from the Library.
internal sealed class RepositoryStore(string databasePath)
{
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true
        }.ToString());
        connection.Open();
        return connection;
    }

    internal void Initialize()
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = EmbeddedSchema.Read<RepositoryStore>("RepositoryMappings.sql");
        cmd.ExecuteNonQuery();
    }

    internal FileStream Acquire()
    {
        // OS releases the lock on crash. Never hold a SQLite transaction over a network call.
        try { return SqliteGameLibrary.AcquireRepositoryLease(databasePath); }
        catch (RepositoryBusyException error) { throw new RepositoryException(error.Message); }
    }

    internal Binding? Read(string gameId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT GameId,Marker,Owner,Name,RepositoryId,Url,LatestCommit,SizeKiB,LastPush,State,Error,Failures,RetryAt
            FROM GameRepositories WHERE GameId=$game
            """;
        cmd.Parameters.AddWithValue("$game", gameId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        long? Number(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
        DateTimeOffset? Date(int i) => Number(i) is long ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        return new(r.GetString(0), r.GetString(1), Text(2), Text(3), Number(4), Text(5), Text(6),
            Number(7), Date(8), r.GetString(9), Text(10), r.GetInt32(11), Date(12));
    }

    // Only skip downloading a known head when its verified versions are still present locally.
    internal bool HasLocalHistory(string gameId, string head)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT 1 FROM GameRepositoryCommits c
            WHERE c.GameId=$game AND c.CommitSha=$head AND NOT EXISTS (
                SELECT 1 FROM GameRepositoryCommits p LEFT JOIN Versions v ON v.Id=p.VersionId AND v.GameId=p.GameId
                WHERE p.GameId=$game AND v.Id IS NULL
            )
            """;
        cmd.Parameters.AddWithValue("$game", gameId);
        cmd.Parameters.AddWithValue("$head", head);
        return cmd.ExecuteScalar() is not null;
    }

    // Media can refer only to immutable versions that have a verified Git receipt.
    internal Dictionary<string, string> CommittedVersions(string gameId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT c.VersionId, c.CommitSha FROM GameRepositoryCommits c
            JOIN Versions v ON v.Id=c.VersionId AND v.GameId=c.GameId
            WHERE c.GameId=$game
            """;
        cmd.Parameters.AddWithValue("$game", gameId);
        using var rows = cmd.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (rows.Read()) result.Add(rows.GetString(0), rows.GetString(1));
        return result;
    }

    internal bool Reserved(string owner, string name, string gameId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM GameRepositories WHERE Owner=$owner AND Name=$name AND GameId<>$game";
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$game", gameId);
        return cmd.ExecuteScalar() is not null;
    }

    internal bool IsDeleted(string? gameId = null, string? url = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT 1 FROM GameVisibility v LEFT JOIN GameRepositories r ON r.GameId=v.GameId
            WHERE v.Deleted=1 AND (v.GameId=$game OR r.Url=$url COLLATE NOCASE)
            """;
        cmd.Parameters.AddWithValue("$game", (object?)gameId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$url", (object?)url ?? DBNull.Value);
        return cmd.ExecuteScalar() is not null;
    }

    internal string[] Pending(bool automatic)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT v.GameId FROM Versions v
            LEFT JOIN GameRepositories r ON r.GameId=v.GameId
            LEFT JOIN GameRepositoryCommits c ON c.GameId=v.GameId AND c.VersionId=v.Id
            WHERE (c.VersionId IS NULL OR r.State <> 'Synced')
              AND NOT EXISTS (SELECT 1 FROM GameVisibility g WHERE g.GameId=v.GameId AND g.Deleted=1)
              AND ($automatic=0 OR (
                (r.GameId IS NOT NULL OR v.Id <> 'initial-' || v.GameId)
                AND (r.State IS NULL OR r.State <> $diverged)
                AND (r.RetryAt IS NULL OR r.RetryAt <= $now)))
            ORDER BY v.GameId
            """;
        cmd.Parameters.AddWithValue("$automatic", automatic);
        cmd.Parameters.AddWithValue("$diverged", RepositoryStatus.Diverged);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.UtcTicks);
        using var rows = cmd.ExecuteReader();
        var result = new List<string>();
        while (rows.Read()) result.Add(rows.GetString(0));
        return result.ToArray();
    }

    // Finalize a restore and its receipt atomically. Inventories are append-only.
    internal void Save(Binding row, IReadOnlyList<Revision>? history = null, bool restore = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO GameRepositories
              (GameId,Marker,Owner,Name,RepositoryId,Url,LatestCommit,SizeKiB,LastPush,State,Error,Failures,RetryAt)
            VALUES ($game,$marker,$owner,$name,$id,$url,$sha,$size,$push,$state,$error,$fails,$retry)
            ON CONFLICT(GameId) DO UPDATE SET Marker=$marker,Owner=$owner,Name=$name,RepositoryId=$id,Url=$url,
              LatestCommit=$sha,SizeKiB=$size,LastPush=$push,State=$state,Error=$error,Failures=$fails,RetryAt=$retry
            WHERE (Owner IS NULL OR Owner=$owner) AND (
                (Marker=$marker AND (RepositoryId IS NULL OR RepositoryId=$id) AND (Name IS NULL OR Name=$name))
                OR ($verifiedImport=1 AND RepositoryId IS NULL AND Url IS NULL AND LatestCommit IS NULL
                    AND NOT EXISTS (SELECT 1 FROM GameRepositoryCommits WHERE GameId=$game))
            )
            """;
        void Add(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        // A verified, nonempty restore may replace a tentative reservation
        // made before another Mac published this game. Never change a binding.
        Add("$verifiedImport", restore && history is { Count: > 0 } && row.RepositoryId is > 0 &&
            row.Url is not null && row.LatestCommit == history[^1].Sha ? 1 : 0);
        Add("$game", row.GameId);
        Add("$marker", row.Marker);
        Add("$owner", row.Owner);
        Add("$name", row.Name);
        Add("$id", row.RepositoryId);
        Add("$url", row.Url);
        Add("$sha", row.LatestCommit);
        Add("$size", row.SizeKiB);
        Add("$push", row.LastPush?.UtcTicks);
        Add("$state", row.State);
        Add("$error", row.Error);
        Add("$fails", row.Failures);
        Add("$retry", row.RetryAt?.UtcTicks);
        if (cmd.ExecuteNonQuery() != 1) throw new RepositoryException("The saved game already belongs to another repository.");

        // Check the outbox inside this write transaction. A version saved while
        // the network request was running must participate in conflict detection.
        var unpublished = new HashSet<string>(StringComparer.Ordinal);
        var parents = new HashSet<string>(StringComparer.Ordinal);
        if (restore)
        {
            cmd.CommandText = """
                SELECT v.Id,v.ParentId FROM Versions v
                LEFT JOIN GameRepositoryCommits c ON c.GameId=v.GameId AND c.VersionId=v.Id
                WHERE v.GameId=$game AND c.VersionId IS NULL
                """;
            using var pending = cmd.ExecuteReader();
            while (pending.Read())
            {
                unpublished.Add(pending.GetString(0));
                if (!pending.IsDBNull(1)) parents.Add(pending.GetString(1));
            }
        }
        var addedRemote = false;
        var competingChild = false;
        foreach (var revision in history ?? [])
        {
            var v = revision.Version;
            cmd.Parameters.Clear();
            Add("$game", row.GameId);
            Add("$version", v.Id);
            if (restore)
            {
                Add("$name", v.Name);
                Add("$manifest", v.Manifest);
                Add("$parent", v.ParentId);
                Add("$time", v.Created.UtcTicks);
                cmd.CommandText = """
                    INSERT INTO Versions(Id,GameId,Name,Manifest,ParentId,Created)
                    VALUES ($version,$game,$name,$manifest,$parent,$time) ON CONFLICT(Id) DO NOTHING
                    """;
                if (cmd.ExecuteNonQuery() == 1)
                {
                    addedRemote = true;
                    // A remote may already include our push after a lost
                    // acknowledgement, plus a new sibling from another Mac.
                    if (v.ParentId is { } parent && parents.Contains(parent)) competingChild = true;
                }
                unpublished.Remove(v.Id);
                cmd.CommandText = """
                    SELECT Manifest FROM Versions WHERE Id=$version AND GameId=$game AND ParentId IS $parent
                    """;
                if (cmd.ExecuteScalar() is not string savedManifest || !GameArchive.SameManifest(savedManifest, v.Manifest))
                    throw new RepositoryException("An existing local version has different data. Nothing was replaced.");
            }
            Add("$sha", revision.Sha);
            cmd.CommandText = """
                INSERT INTO GameRepositoryCommits(GameId,VersionId,CommitSha) VALUES($game,$version,$sha)
                ON CONFLICT(GameId,VersionId) DO NOTHING
                """;
            cmd.ExecuteNonQuery();
            cmd.CommandText = "SELECT CommitSha FROM GameRepositoryCommits WHERE GameId=$game AND VersionId=$version";
            if ((string?)cmd.ExecuteScalar() != revision.Sha)
                throw new RepositoryException("A verified version has a different commit on GitHub. Review the history.");
        }
        if (addedRemote && (unpublished.Count > 0 || competingChild))
        {
            cmd.Parameters.Clear();
            Add("$game", row.GameId);
            Add("$diverged", RepositoryStatus.Diverged);
            cmd.CommandText = "UPDATE GameRepositories SET State=$diverged WHERE GameId=$game";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
