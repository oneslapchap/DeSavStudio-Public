using Microsoft.Data.Sqlite;

namespace GameFactory.Web;

public sealed record ToolSpendLimits(int PerGameCents = 0, int DailyCents = 0, int MonthlyCents = 0, int LifetimeCents = 0);
public sealed record ToolSpendSummary(ToolSpendLimits Limits, long GameCents, long DailyCents, long MonthlyCents, long LifetimeCents);
public sealed record ToolSpendRequest(string Id, string GameId, string VersionId, string Tool, string InputDigest, int MaximumCents);

public sealed record ToolSpendEntry(string Id, string GameId, string VersionId, string Tool, DateTimeOffset CreatedUtc,
    TimeSpan Duration, string OutputLabel, long Units, int? CostCents, int ReservedCents)
{
    public bool Pending => CostCents is null;
}

// Separate from provider dispatch attempts. No network, credentials, or implicit approval from a game brief.
public sealed class ToolSpendLedger
{
    private const int ApplicationId = 0x44535453; // DSTS
    private readonly string path;
    private readonly TimeProvider clock;

    static ToolSpendLedger() => SQLitePCL.Batteries_V2.Init();

    public ToolSpendLedger(string studioData, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studioData);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(studioData));
        if (Path.GetFileName(root) == "studio-data") root = Path.Combine(root, "local");
        path = Path.Combine(root, "tool-spend.sqlite3");
        this.clock = clock ?? TimeProvider.System;
    }

    public bool RecordLocal(string id, string gameId, string versionId, string tool, TimeSpan duration, string outputLabel, long units) =>
        Write(cmd =>
        {
            Identity(cmd, id, gameId, versionId, tool);
            Output(cmd, duration, outputLabel, units);
            cmd.Parameters.AddWithValue("$now", clock.GetUtcNow().UtcTicks);
            cmd.CommandText = """
                INSERT INTO Operations(Id,Game,Version,Tool,Created,Duration,Output,Units,Maximum,Cost)
                VALUES($id,$game,$version,$tool,$now,$duration,$output,$units,0,0)
                ON CONFLICT(Id) DO NOTHING
                """;
            return cmd.ExecuteNonQuery() == 1;
        });

    // Trusted host policy only. Changing limits withdraws approvals that have not been used.
    public void SetLimits(ToolSpendLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (Math.Min(Math.Min(limits.PerGameCents, limits.DailyCents), Math.Min(limits.MonthlyCents, limits.LifetimeCents)) < 0)
            throw new ArgumentOutOfRangeException(nameof(limits));
        Write(cmd =>
        {
            cmd.Parameters.AddWithValue("$game", limits.PerGameCents);
            cmd.Parameters.AddWithValue("$day", limits.DailyCents);
            cmd.Parameters.AddWithValue("$month", limits.MonthlyCents);
            cmd.Parameters.AddWithValue("$all", limits.LifetimeCents);
            cmd.CommandText = """
                DELETE FROM Operations WHERE Created IS NULL;
                UPDATE Limits SET PerGame=$game, Daily=$day, Monthly=$month, Lifetime=$all;
                """;
            return cmd.ExecuteNonQuery();
        });
    }

    // Only an explicit prior decision for this exact input, tool, version, operation ID and quote.
    public bool Approve(ToolSpendRequest request, DateTimeOffset expiresUtc) => Write(cmd =>
    {
        BindRequest(cmd, request);
        var now = clock.GetUtcNow();
        if (expiresUtc <= now || !Fits(Totals(cmd, now), request.MaximumCents)) return false;
        cmd.Parameters.AddWithValue("$expires", expiresUtc.UtcTicks);
        cmd.CommandText = """
            INSERT INTO Operations(Id,Game,Version,Tool,Digest,Maximum,Expires)
            VALUES($id,$game,$version,$tool,$digest,$max,$expires)
            ON CONFLICT(Id) DO NOTHING
            """;
        return cmd.ExecuteNonQuery() == 1;
    });

    // Only true permits dispatch. An interrupted or uncertain operation retains its maximum.
    public bool TryReserve(ToolSpendRequest request) => Write(cmd =>
    {
        BindRequest(cmd, request);
        var now = clock.GetUtcNow();
        if (!Fits(Totals(cmd, now), request.MaximumCents)) return false;
        cmd.Parameters.AddWithValue("$now", now.UtcTicks);
        cmd.CommandText = """
            UPDATE Operations SET Created=$now
            WHERE Id=$id AND Game=$game AND Version=$version AND Tool=$tool AND Digest=$digest AND Maximum=$max
              AND Created IS NULL AND Expires>$now
            """;
        return cmd.ExecuteNonQuery() == 1;
    });

    public bool Settle(string id, int actualCents, TimeSpan duration, string outputLabel, long units) => Write(cmd =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(actualCents);
        cmd.Parameters.AddWithValue("$id", Token(id));
        cmd.Parameters.AddWithValue("$actual", actualCents);
        Output(cmd, duration, outputLabel, units);
        cmd.CommandText = """
            UPDATE Operations SET Cost=$actual, Duration=$duration, Output=$output, Units=$units
            WHERE Id=$id AND Created IS NOT NULL AND Cost IS NULL
            RETURNING Maximum
            """;
        if (cmd.ExecuteScalar() is not long maximum) return false;
        if (actualCents > maximum)
        {
            // Keep the actual charge visible and freeze further paid work after a broken quote.
            cmd.CommandText = "UPDATE Limits SET Lifetime=0; DELETE FROM Operations WHERE Created IS NULL";
            cmd.ExecuteNonQuery();
        }
        return true;
    });

    public ToolSpendSummary Summary(string gameId)
    {
        Token(gameId);
        if (!File.Exists(path)) return new(new(), 0, 0, 0, 0);
        return Read(cmd =>
        {
            cmd.Parameters.AddWithValue("$game", gameId);
            return Totals(cmd, clock.GetUtcNow());
        });
    }

    public IReadOnlyList<ToolSpendEntry> List(string? gameId = null, int limit = 100, string? versionId = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 1000);
        if (!File.Exists(path)) return [];
        return Read(cmd =>
        {
            cmd.Parameters.AddWithValue("$game", gameId is null ? DBNull.Value : Token(gameId));
            cmd.Parameters.AddWithValue("$version", versionId is null ? DBNull.Value : Token(versionId));
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.CommandText = """
                SELECT Id,Game,Version,Tool,Created,Duration,Output,Units,Cost,Maximum FROM Operations
                WHERE Created IS NOT NULL AND ($game IS NULL OR Game=$game) AND ($version IS NULL OR Version=$version)
                ORDER BY Created DESC, rowid DESC LIMIT $limit
                """;
            using var rows = cmd.ExecuteReader();
            List<ToolSpendEntry> result = [];
            while (rows.Read())
                result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                    new(rows.GetInt64(4), TimeSpan.Zero), TimeSpan.FromTicks(rows.GetInt64(5)), rows.GetString(6),
                    rows.GetInt64(7), rows.IsDBNull(8) ? null : rows.GetInt32(8), rows.GetInt32(9)));
            return result;
        });
    }

    private static bool Fits(ToolSpendSummary totals, int cents) =>
        cents <= totals.Limits.PerGameCents - totals.GameCents && cents <= totals.Limits.DailyCents - totals.DailyCents &&
        cents <= totals.Limits.MonthlyCents - totals.MonthlyCents && cents <= totals.Limits.LifetimeCents - totals.LifetimeCents;

    private static ToolSpendSummary Totals(SqliteCommand cmd, DateTimeOffset now)
    {
        var day = now.UtcDateTime.Date;
        cmd.Parameters.AddWithValue("$day", day.Ticks);
        cmd.Parameters.AddWithValue("$month", day.AddDays(1 - day.Day).Ticks);
        cmd.CommandText = """
            WITH Spend AS (
                SELECT Game,Created,coalesce(Cost,Maximum) AS Amount FROM Operations WHERE Created IS NOT NULL AND Maximum>0
            )
            SELECT PerGame,Daily,Monthly,Lifetime,
                coalesce(sum(Amount) FILTER (WHERE Game=$game),0),
                coalesce(sum(Amount) FILTER (WHERE Created>=$day),0),
                coalesce(sum(Amount) FILTER (WHERE Created>=$month),0),
                coalesce(sum(Amount),0)
            FROM Limits LEFT JOIN Spend ON true GROUP BY Limits.Id
            """;
        using var row = cmd.ExecuteReader();
        if (!row.Read()) throw new InvalidDataException("Tool spending limits are missing.");
        return new(new(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2), row.GetInt32(3)),
            row.GetInt64(4), row.GetInt64(5), row.GetInt64(6), row.GetInt64(7));
    }

    private static void BindRequest(SqliteCommand cmd, ToolSpendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaximumCents);
        if (request.InputDigest is not { Length: 64 } || !request.InputDigest.All(Uri.IsHexDigit))
            throw new ArgumentException("Expected a SHA-256 input digest.", nameof(request));
        Identity(cmd, request.Id, request.GameId, request.VersionId, request.Tool);
        cmd.Parameters.AddWithValue("$digest", request.InputDigest);
        cmd.Parameters.AddWithValue("$max", request.MaximumCents);
    }

    private static string Token(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160 ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ':')))
            throw new ArgumentException("Expected a short tool or operation identifier.");
        return value;
    }

    private static void Identity(SqliteCommand cmd, string id, string game, string version, string tool)
    {
        cmd.Parameters.AddWithValue("$id", Token(id));
        cmd.Parameters.AddWithValue("$game", Token(game));
        cmd.Parameters.AddWithValue("$version", Token(version));
        cmd.Parameters.AddWithValue("$tool", Token(tool));
    }

    private static void Output(SqliteCommand cmd, TimeSpan duration, string label, long units)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(duration.Ticks, nameof(duration));
        ArgumentOutOfRangeException.ThrowIfNegative(units);
        if (string.IsNullOrWhiteSpace(label) || label.Length > 80 ||
            label.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ' ')))
            throw new ArgumentException("Expected a short output label.", nameof(label));
        cmd.Parameters.AddWithValue("$duration", duration.Ticks);
        cmd.Parameters.AddWithValue("$output", label);
        cmd.Parameters.AddWithValue("$units", units);
    }

    private T Write<T>(Func<SqliteCommand, T> action) => Access(action, write: true);
    private T Read<T>(Func<SqliteCommand, T> action) => Access(action, write: false);

    private T Access<T>(Func<SqliteCommand, T> action, bool write)
    {
        if (write) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (new FileInfo(path).LinkTarget is not null) throw new IOException("Tool ledger cannot be a symbolic link.");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 5,
            Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly
        }.ToString());
        db.Open();
        // An immediate writer lock keeps the cap check and reservation indivisible across workers.
        using var tx = db.BeginTransaction(deferred: !write);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA application_id";
        var id = (long)cmd.ExecuteScalar()!;
        cmd.CommandText = "PRAGMA user_version";
        var version = (long)cmd.ExecuteScalar()!;
        if (write && id == 0 && version == 0)
        {
            cmd.CommandText = "SELECT 1 FROM sqlite_schema LIMIT 1";
            if (cmd.ExecuteScalar() is not null) throw new InvalidDataException("Unexpected tool ledger contents.");
            cmd.CommandText = $"""
                PRAGMA application_id={ApplicationId};
                PRAGMA user_version=1;
                CREATE TABLE Limits(
                    Id INTEGER PRIMARY KEY CHECK(Id=1), PerGame INTEGER NOT NULL, Daily INTEGER NOT NULL,
                    Monthly INTEGER NOT NULL, Lifetime INTEGER NOT NULL
                ) STRICT;
                INSERT INTO Limits VALUES(1,0,0,0,0);
                CREATE TABLE Operations(
                    Id TEXT PRIMARY KEY, Game TEXT NOT NULL, Version TEXT NOT NULL, Tool TEXT NOT NULL,
                    Digest TEXT, Expires INTEGER, Created INTEGER,
                    Duration INTEGER NOT NULL DEFAULT 0, Output TEXT NOT NULL DEFAULT '', Units INTEGER NOT NULL DEFAULT 0,
                    Maximum INTEGER NOT NULL CHECK(Maximum>=0), Cost INTEGER CHECK(Cost>=0)
                ) STRICT;
                CREATE INDEX Recent ON Operations(Created);
                CREATE INDEX Paid ON Operations(Created) WHERE Maximum>0;
                """;
            cmd.ExecuteNonQuery();
        }
        else if (id != ApplicationId || version != 1) throw new InvalidDataException("Unsupported tool ledger.");
        var result = action(cmd);
        tx.Commit();
        return result;
    }
}
