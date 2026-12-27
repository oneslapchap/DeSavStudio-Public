#:project ../../src/GameFactory.Web/GameFactory.Web.csproj
#:property AssemblyName=GenerationTimes
#:property PublishAot=false

using System.Text;
using GameFactory.Web;
using Microsoft.Data.Sqlite;

var work = Directory.CreateTempSubdirectory("desav times ");
try
{
    const string model = "private-model-name";
    var studio = Path.Combine(work.FullName, "studio-data");
    var file = Path.Combine(studio, "local", "generation-times.sqlite3");
    var times = new GenerationTimings(studio);
    GenerationEstimate Preview(int passes = 1) => times.Estimate(model, 1, "3d", "prototype", passes);
    void Save(string id, double total, double design) => times.Record(id, model, 1, "3d", "prototype",
        TimeSpan.FromSeconds(total), TimeSpan.FromSeconds(design));

    string[] planning = ["1–5 min", "2–8 min", "2–12 min", "3–18 min", "3–25 min"];
    for (var level = 1; level <= 5; level++)
    {
        var estimate = times.Estimate(model, level, "3d", "prototype", 20);
        Check(estimate.Range == planning[level - 1] && !estimate.Calibrated, "initial total planning range");
    }
    Save("zero", 0, 0);
    Save("negative", 1, -3);
    Save("reversed", 10, 11);
    Save("invalid", 604801, 3);
    times.Record("unknown", model, 3, "custom view", "private format", TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(3));
    Check(!Directory.Exists(studio), "preview and invalid observations leave no files");
    Save("private-job-description", 20, 12);
    Save("private-job-description", 300, 240);
    Save("second", 22, 14);
    Check(Preview() is { Samples: 2, Calibrated: false, DesignSeconds: 180 }, "cold start and deduplication");
    Save("outlier", 86400, 86000);
    times = new(studio);
    var learned = Preview();
    Check(learned is { Samples: 3, Calibrated: true, DesignSeconds: 14 } &&
        learned.Low.TotalSeconds is > 15 and < 22 && learned.High.TotalSeconds is > 22 and < 30 &&
        learned.Range.Contains("seconds"), "persisted prediction resists extreme duration");
    Check(Preview(4) == (learned with { Low = learned.Low * 4, High = learned.High * 4 }), "scale only elapsed time");
    Check(times.Estimate("different", 1, "3d", "prototype", 1).Samples == 0 &&
        times.Estimate(model, 2, "3d", "prototype", 1).Samples == 0 &&
        times.Estimate(model, 1, "2d", "prototype", 1).Samples == 0 &&
        times.Estimate(model, 1, "3d", "polish", 1).Samples == 0, "compare like work only");
    for (var i = 0; i < 3; i++)
        times.RecordTuning("run-" + i, "3d", "desktop", "sail", TimeSpan.FromMinutes(100 + i));
    times = new GenerationTimings(studio);
    Check(times.EstimateTuning("3d", "desktop", "sail") is { Samples: 3, Calibrated: true, High.TotalHours: > 1 } &&
        times.EstimateTuning("3d", "mobile", "sail").Samples == 0 &&
        times.EstimateTuning("3d", "desktop", "race").Samples == 0 &&
        times.Estimate(model, 5, "3d", "prototype", 1).Samples == 0, "target-specific timing stays separate after restart");
    var bytes = Encoding.ASCII.GetString(File.ReadAllBytes(file));
    Check(!bytes.Contains(model) && !bytes.Contains("private-job-description"), "identifiers are hashed");
    for (var i = 0; i < 31; i++) Save($"recent-{i}", 5, 2);
    Check(Preview() is { Samples: 31, DesignSeconds: 2 } && Preview().High.TotalSeconds < 6, "rolling history");

    // Fill the table with unrelated synthetic jobs to exercise global pruning in one real write.
    using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<1024)
            INSERT INTO CompletedPasses SELECT randomblob(32),zeroblob(32),1,'3d','bugfix',20,12 FROM n
            """;
        cmd.ExecuteNonQuery();
        Save("after-prune", 8, 4);
        cmd.CommandText = "SELECT count(*) FROM CompletedPasses";
        Check((long)cmd.ExecuteScalar()! == 1024 && Preview().Samples == 1, "global history bound");
    }

    var custom = Path.Combine(work.FullName, "custom");
    times = new(custom);
    Save("custom", 7, 4);
    var customFile = Path.Combine(custom, "generation-times.sqlite3");
    Check(File.Exists(customFile) && Preview().Samples == 1, "custom workspace");
    using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = customFile, Pooling = false }.ToString()))
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version=99";
        cmd.ExecuteNonQuery();
        Save("future", 22, 14);
        cmd.CommandText = "SELECT count(*) FROM CompletedPasses";
        Check(Preview().Samples == 0 && (long)cmd.ExecuteScalar()! == 1, "unsupported cache version preserved");
    }
    File.WriteAllText(customFile, "preserve this damaged cache");
    Save("unavailable", 20, 10);
    Check(Preview().Samples == 0 && File.ReadAllText(customFile) == "preserve this damaged cache",
        "corruption leaves production and old bytes untouched");
    times = new(customFile);
    Save("blocked", 12, 4);
    Check(!Preview().Calibrated, "unwritable location");
    Console.WriteLine("GENERATION_TIMES_PASS");
}
finally
{
    work.Delete(recursive: true);
}

static void Check(bool success, string scenario)
{
    if (!success) throw new Exception(scenario);
}
