using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace GameFactory.Web;

internal sealed record GenerationEstimate(TimeSpan Low, TimeSpan High, int Samples, int DesignSeconds)
{
    internal bool Calibrated => Samples >= 3;

    internal string Range => Low.TotalSeconds switch
    {
        >= 86400 => Bounds(Low.TotalDays, High.TotalDays, "days"),
        >= 3600 => Bounds(Low.TotalHours, High.TotalHours, "hours"),
        >= 60 => Bounds(Low.TotalMinutes, High.TotalMinutes, "min"),
        _ => Bounds(Low.TotalSeconds, High.TotalSeconds, "seconds")
    };

    private static string Bounds(double low, double high, string unit) =>
        FormattableString.Invariant($"{low:0.##}–{high:0.##} {unit}");
}

internal sealed class GenerationTimings(string studioData)
{
    private const int ApplicationId = 0x4453544D; // DSTM
    private static readonly TimeSpan Limit = TimeSpan.FromDays(7);

    private static bool Comparable(string model, int complexity, string dimension, string format) =>
        !string.IsNullOrWhiteSpace(model) && complexity is >= 1 and <= 5 && dimension is "2d" or "3d" &&
        format is "prototype" or "polish" or "graphics" or "course" or "bugfix" or "campaign" or "puzzle" or "endless" or "variant";

    // A separate local workload key keeps simulated playtime out of model
    // duration statistics and avoids a schema change on an existing computer.
    private static string TuningKey(string platform, string mechanic) => $"local tuning v1/{platform}/{mechanic}";

    internal void RecordTuning(string jobId, string dimension, string platform, string mechanic, TimeSpan duration) =>
        Record("tuning/" + jobId, TuningKey(platform, mechanic), 5, dimension, "prototype", duration, duration);

    internal GenerationEstimate EstimateTuning(string dimension, string platform, string mechanic) =>
        Estimate(TuningKey(platform, mechanic), 5, dimension, "prototype", 1);

    private static byte[] Hash(string id) => SHA256.HashData(Encoding.UTF8.GetBytes(id));

    private string DatabasePath()
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(studioData));
        if (Path.GetFileName(root) == "studio-data") root = Path.Combine(root, "local");
        return Path.Combine(root, "generation-times.sqlite3");
    }

    private static SqliteConnection Connection(string path, SqliteOpenMode mode) => new(new SqliteConnectionStringBuilder
    {
        DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 1
    }.ToString());

    // A missing, locked or corrupt cache must never fail production or block a preview.
    private static bool Unavailable(Exception error) => error is IOException or SqliteException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or
        InvalidCastException or FormatException or OverflowException;

    private static void Match(SqliteCommand cmd, string model, int complexity, string dimension, string format)
    {
        cmd.Parameters.AddWithValue("$model", Hash(model));
        cmd.Parameters.AddWithValue("$complexity", complexity);
        cmd.Parameters.AddWithValue("$dimension", dimension);
        cmd.Parameters.AddWithValue("$format", format);
    }

    // Called only for a verified, saved pass. Duplicate notifications keep the original observation.
    internal void Record(string jobId, string model, int complexity, string dimension, string format,
        TimeSpan elapsed, TimeSpan design)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !Comparable(model, complexity, dimension, format) ||
            elapsed > Limit || design <= TimeSpan.Zero || design > elapsed) return;
        try
        {
            var path = DatabasePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (new FileInfo(path).LinkTarget is not null) return;
            using var db = Connection(path, SqliteOpenMode.ReadWriteCreate);
            db.Open();
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "PRAGMA application_id";
            var id = (long)cmd.ExecuteScalar()!;
            cmd.CommandText = "PRAGMA user_version";
            var version = (long)cmd.ExecuteScalar()!;
            if (id == 0 && version == 0)
            {
                cmd.CommandText = "SELECT 1 FROM sqlite_schema LIMIT 1";
                if (cmd.ExecuteScalar() is not null) return;
                var owner = typeof(GenerationTimings);
                using var stream = owner.Assembly.GetManifestResourceStream(owner, "GenerationTimings.sql");
                if (stream is null) return;
                using var reader = new StreamReader(stream);
                cmd.CommandText = reader.ReadToEnd() + $"\nPRAGMA application_id={ApplicationId};";
                cmd.ExecuteNonQuery();
            }
            else if (id != ApplicationId || version != 1) return;
            Match(cmd, model, complexity, dimension, format);
            cmd.Parameters.AddWithValue("$job", Hash(jobId));
            cmd.Parameters.AddWithValue("$elapsed", elapsed.Ticks);
            cmd.Parameters.AddWithValue("$design", design.Ticks);
            cmd.CommandText = """
                INSERT INTO CompletedPasses(JobHash,ModelHash,Complexity,Dimension,Format,ElapsedTicks,DesignTicks)
                VALUES ($job,$model,$complexity,$dimension,$format,$elapsed,$design)
                ON CONFLICT(JobHash) DO NOTHING;
                DELETE FROM CompletedPasses WHERE rowid <=
                    (SELECT rowid FROM CompletedPasses ORDER BY rowid DESC LIMIT 1 OFFSET 1024);
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        catch (Exception error) when (Unavailable(error)) { }
    }

    internal static GenerationEstimate Planning(int complexity)
    {
        var (low, high) = complexity switch
        {
            2 => (2, 8), 3 => (2, 12), 4 => (3, 18), 5 => (3, 25), _ => (1, 5)
        };
        return new(TimeSpan.FromMinutes(low), TimeSpan.FromMinutes(high), 0, 180);
    }

    internal GenerationEstimate Estimate(string model, int complexity, string dimension, string format, int passes)
    {
        // Cold-start ranges describe the whole plan. Measured durations describe one pass.
        var plan = Planning(complexity);
        if (!Comparable(model, complexity, dimension, format) || passes < 1) return plan;
        var durations = new List<long>();
        var designs = new List<long>();
        try
        {
            var path = DatabasePath();
            if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null) return plan;
            using var db = Connection(path, SqliteOpenMode.ReadOnly);
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA application_id";
            if ((long)cmd.ExecuteScalar()! != ApplicationId) return plan;
            cmd.CommandText = "PRAGMA user_version";
            if ((long)cmd.ExecuteScalar()! != 1) return plan;
            Match(cmd, model, complexity, dimension, format);
            cmd.Parameters.AddWithValue("$limit", Limit.Ticks);
            cmd.CommandText = """
                SELECT ElapsedTicks, DesignTicks FROM CompletedPasses
                WHERE ModelHash=$model AND Complexity=$complexity AND Dimension=$dimension AND Format=$format
                  AND DesignTicks BETWEEN 1 AND ElapsedTicks AND ElapsedTicks <= $limit
                ORDER BY rowid DESC LIMIT 31
                """;
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                durations.Add(rows.GetInt64(0));
                designs.Add(rows.GetInt64(1));
            }
        }
        catch (Exception error) when (Unavailable(error)) { return plan; }

        plan = plan with { Samples = durations.Count };
        if (!plan.Calibrated) return plan;
        durations.Sort();
        designs.Sort();
        // Trim both tails, always dropping an isolated extreme even in a three-pass sample.
        var trim = Math.Max(1, durations.Count / 5);
        var center = (designs[(designs.Count - 1) / 2] + designs[designs.Count / 2]) / 2.0;
        TimeSpan Total(long ticks, decimal margin) =>
            TimeSpan.FromTicks((long)Math.Clamp(ticks * margin * passes, 1, long.MaxValue));
        return new(Total(durations[trim], 0.85m), Total(durations[^(trim + 1)], 1.15m),
            durations.Count, Math.Max(1, (int)Math.Round(center / TimeSpan.TicksPerSecond)));
    }
}
