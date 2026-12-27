using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var directory = Directory.CreateTempSubdirectory("desav-storage-");
try
{
    var databasePath = Path.Combine(directory.FullName, "active", "arcade.db");
    var store = new SqliteGameLibrary(databasePath);
    string backup = Path.Combine(directory.FullName, "backups", "arcade.db");
    string restoredPath = Path.Combine(directory.FullName, "restored", "arcade.db");
    string gameId = "lantern-orchard";
    var saved = new GameVersion("orchard/original", gameId, "Lantern Orchard",
        ArcadeSpecs.Generate(gameId, 42), null, DateTimeOffset.UtcNow);
    var variant = saved with { Id = "orchard/fork", ParentId = saved.Id, Manifest = ArcadeSpecs.Generate(gameId, 43) };
    var review = new GameReview(saved.Id, 9, "A moth’s best route isn't always obvious.");
    var draft = new StudioDraft("draft/first", "Wind over the orchard", "Awaiting review", DateTimeOffset.UtcNow);
    var settings = new StudioSettings("Orchard Lab", "DeSav Games", "Manual", true, "Economy");

    var initial = await store.ReadAsync();
    Check(initial.Versions.Count == 0 && initial.DeletedGameIds.Count == 0 &&
        initial.Settings == new StudioSettings(), "empty library has safe defaults");
    await ExpectAsync<ArgumentException>(() => store.SetGameDeletedAsync(gameId, true),
        "unknown game cannot be removed preemptively");

    await store.SaveVersionAsync(saved);
    await store.SaveVersionAsync(variant);
    await store.SaveReviewAsync(new GameReview(saved.Id, 3, "Initial feedback"));
    await store.SaveReviewAsync(review);
    await store.SaveDraftAsync(draft);
    await store.SaveSettingsAsync(settings);
    await store.SetGameAdsDisabledAsync(gameId, true);

    await ExpectAsync<DbUpdateException>(() => store.SaveVersionAsync(saved with { Name = "Attempted replacement" }),
        "duplicate version rejected");
    await ExpectAsync<InvalidDataException>(() => store.SaveVersionAsync(variant with { Id = "invalid", ParentId = "missing" }),
        "missing parent rejected");
    await ExpectAsync<SqliteException>(() => store.SaveReviewAsync(new GameReview("missing", 5, "Fault injection")),
        "foreign key validation rejects missing version");
    await ExpectAsync<ArgumentOutOfRangeException>(() => store.SaveReviewAsync(review with { Rating = 11 }),
        "out-of-range rating rejected");

    var reopened = await new SqliteGameLibrary(databasePath).ReadAsync();
    Check(reopened.Reviews.SequenceEqual([review]), "reopened store keeps latest review and original version binding");
    Check(reopened.Drafts.SequenceEqual([draft]) && reopened.Settings == settings && reopened.PerGameAdsDisabled[gameId],
        "reopened store preserves idea and preferences");
    Check(reopened.Versions.Single(version => version.Id == saved.Id) == saved &&
          reopened.Versions.Single(version => version.Id == variant.Id) == variant,
          "reopened store preserves immutable original and fork");
    var preview = await store.PreviewStorageAsync();
    Check(preview.DatabaseBytes > 0 && preview.VersionCount == 2 && preview.ReviewCount == 1, "storage dry run reads counts");

    // Reopen a copy with the original v1 schema. Preserve unrelated tables.
    var legacyPath = Path.Combine(directory.FullName, "legacy.db");
    await store.BackupAsync(legacyPath);
    await using (var legacy = new SqliteConnection($"Data Source={legacyPath};Pooling=False"))
    {
        await legacy.OpenAsync();
        await using var mutation = legacy.CreateCommand();
        mutation.CommandText = """
            ALTER TABLE GameVisibility RENAME TO UnrelatedExtension;
            ALTER TABLE PreferredVersions RENAME TO UnrelatedPreferences;
            ALTER TABLE BugFixAttempts RENAME TO UnrelatedAttempts;
            ALTER TABLE BugReports RENAME TO UnrelatedReports;
            """;
        await mutation.ExecuteNonQueryAsync();
    }
    var upgraded = await new SqliteGameLibrary(legacyPath).ReadAsync();
    Check(upgraded.DeletedGameIds.Count == 0 && upgraded.PreferredVersionIds.Count == 0 &&
        upgraded.BugReports.Count == 0 && upgraded.VisibleVersions.SequenceEqual(reopened.Versions),
        "older libraries retain all games on upgrade");
    await TestCompetingBugFixesAsync(legacyPath, saved);

    var other = new GameVersion("other", "tidal-post", "Tidal Post",
        ArcadeSpecs.Generate("tidal-post", 80), null, DateTimeOffset.UtcNow);
    await store.SaveVersionAsync(other);
    await store.SetPreferredVersionAsync(gameId, variant.Id);
    await store.SetPreferredVersionAsync(gameId, saved.Id);
    await store.SetPreferredVersionAsync(other.GameId, other.Id);
    await ExpectAsync<ArgumentException>(() => store.SetPreferredVersionAsync(gameId, other.Id), "reject foreign pin");
    await ExpectAsync<ArgumentException>(() => store.SetPreferredVersionAsync(gameId, "missing"), "reject missing version");
    await ExpectAsync<ArgumentException>(() => store.SetPreferredVersionAsync("missing", null), "reject missing game");
    var report = await TestBugReportsAsync(databasePath, saved, variant, other);
    await store.SetGameDeletedAsync(gameId, true);
    await store.SetGameDeletedAsync(gameId, true);
    await ExpectAsync<ArgumentException>(() => store.SetPreferredVersionAsync(gameId, null), "Trash retains its pin");
    await ExpectAsync<ArgumentException>(() => store.ReportBugAsync(saved.Id, "wrong", "right", ""), "report on Trash");
    await ExpectAsync<InvalidOperationException>(() => store.RetestBugAsync(report.Id, report.CandidateVersionId!, true),
        "no retest while removed");
    await ExpectAsync<InvalidOperationException>(() => store.SaveBugFixAsync(report.Id, variant), "no fix while removed");
    var removed = await new SqliteGameLibrary(databasePath).ReadAsync();
    Check(removed.DeletedGameIds.SetEquals([gameId]) && removed.VisibleVersions.SequenceEqual([other]) &&
        removed.Versions.Count == 5 && removed.Reviews.Single() == review && removed.PerGameAdsDisabled[gameId] &&
        removed.PreferredVersionIds[gameId] == saved.Id && removed.BugReports.Contains(report),
        "removal hides only the selected game after restart and preserves all data");
    await store.BackupAsync(backup);
    await store.SetGameDeletedAsync(gameId, false);
    await store.SaveReviewAsync(review with { Rating = 6 });
    await ExpectAsync<IOException>(() => store.BackupAsync(backup), "backup never overwrites an earlier checkpoint");

    await using (var faulty = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
    {
        await faulty.OpenAsync();
        await using var mutation = faulty.CreateCommand();
        mutation.CommandText = "PRAGMA user_version = 99";
        await mutation.ExecuteNonQueryAsync();
    }
    await ExpectAsync<InvalidDataException>(() => new SqliteGameLibrary(databasePath).ReadAsync(), "unsupported schema rejected");
    var badDestination = Path.Combine(directory.FullName, "bad-restore", "arcade.db");
    await ExpectAsync<InvalidDataException>(() => SqliteGameLibrary.RestoreAsync(databasePath, badDestination),
        "unsupported schema cannot be restored");
    Check(!File.Exists(badDestination), "failed restore leaves no checkpoint");

    await SqliteGameLibrary.RestoreAsync(backup, restoredPath);
    var restored = await new SqliteGameLibrary(restoredPath).ReadAsync();
    Check(restored.Reviews.SequenceEqual([review]) && restored.Drafts.SequenceEqual([draft]) &&
          restored.Settings == settings && restored.PerGameAdsDisabled[gameId], "restore keeps point-in-time state");
    Check(restored.Versions.Any(version => version.Id == variant.Id && version.ParentId == saved.Id &&
          ArcadeSpecs.Validate(version.Manifest).Json == variant.Manifest), "restored manifest retains component and asset pins");
    Check(restored.VisibleVersions.SequenceEqual([other]) && restored.DeletedGameIds.SetEquals([gameId]),
        "backup preserves removal independently of later edits");
    var recovery = new SqliteGameLibrary(restoredPath);
    await recovery.SetGameDeletedAsync(gameId, false);
    await recovery.SetGameDeletedAsync(gameId, false);
    var visible = await new SqliteGameLibrary(restoredPath).ReadAsync();
    Check(visible.DeletedGameIds.Count == 0 && visible.VisibleVersions.SequenceEqual(removed.Versions) &&
        visible.Reviews.SequenceEqual([review]), "local restoration returns all versions and reviews exactly once");
    Check(visible.BugReports.SequenceEqual(removed.BugReports) && visible.PreferredVersionIds[gameId] == saved.Id,
        "backup retains reports, replay link, fix history and pin");
    await recovery.SetPreferredVersionAsync(gameId, null);
    var cleared = await recovery.ReadAsync();
    Check(cleared.PreferredVersionIds.Count == 1 && cleared.PreferredVersionIds[other.GameId] == other.Id,
        "clearing one game's preference leaves another game's pin");
    await recovery.RetestBugAsync(report.Id, report.CandidateVersionId!, true);
    var second = visible.Versions.Single(v => v.Id == report.CandidateVersionId);
    await recovery.SaveBugFixAsync(report.Id, second, "fix-1");
    await ExpectAsync<InvalidOperationException>(() => recovery.RetestBugAsync(report.Id, second.Id, false),
        "cannot overturn an already fixed outcome");
    await ExpectAsync<InvalidOperationException>(() => recovery.SaveBugFixAsync(report.Id, second with { Id = "fix-three" }, second.Id),
        "cannot replace a fixed candidate");
    Check((await recovery.ReadAsync()).BugReports.Contains(report with { Status = "Fixed" }),
        "replaying a verified candidate cannot reset user confirmation");
    Console.WriteLine("STORAGE_TEST_PASS immutable_version restart review draft settings preview backup restore invalid_schema reversible_removal preferred_version bug_report retest");
}
finally
{
    directory.Delete(recursive: true);
}

static async Task TestCompetingBugFixesAsync(string path, GameVersion source)
{
    var left = new SqliteGameLibrary(path);
    var right = new SqliteGameLibrary(path);
    var report = await left.ReportBugAsync(source.Id, "stuck", "moves", "");
    static async Task<bool> TryAsync(Func<Task> action)
    {
        try { await action(); return true; }
        catch (InvalidOperationException) { return false; }
    }
    var outcomes = await Task.WhenAll(
        Task.Run(() => TryAsync(() => left.SaveBugFixAsync(report.Id, Candidate(source, 1)))),
        Task.Run(() => TryAsync(() => right.SaveBugFixAsync(report.Id, Candidate(source, 2)))));
    var saved = await left.ReadAsync();
    Check(outcomes.Count(ok => ok) == 1 && saved.Versions.Count == 3, "one competing save commits");
    var id = saved.BugReports.Single().CandidateVersionId!;
    var retests = await Task.WhenAll(
        Task.Run(() => TryAsync(() => left.RetestBugAsync(report.Id, id, true))),
        Task.Run(() => TryAsync(() => right.RetestBugAsync(report.Id, id, false))));
    Check(retests.Count(ok => ok) == 1 && (await left.ReadAsync()).BugReports.Single().Status ==
        (retests[0] ? "Fixed" : "Still happening"), "one competing retest wins");
}

static GameVersion Candidate(GameVersion source, int adjustment)
{
    var settings = System.Text.Json.Nodes.JsonNode.Parse(source.Manifest)!;
    var wind = settings["windInterval"]!.GetValue<int>();
    settings["windInterval"] = 4 + (wind - 4 + adjustment) % 5;
    return source with { Id = $"fix-{adjustment}", ParentId = source.Id,
        Manifest = ArcadeSpecs.Validate(settings.ToJsonString()).Json, Created = DateTimeOffset.UtcNow };
}

static async Task<BugReport> TestBugReportsAsync(string path, GameVersion source, GameVersion sibling, GameVersion other)
{
    var store = new SqliteGameLibrary(path);
    var limit = string.Concat(Enumerable.Repeat("🎮", 400));
    var tooLong = limit + "!";
    foreach (var (actual, expected, steps) in new[]
    {
        (" ", "goal", ""), ("error", "\t", ""), (tooLong, "goal", ""), ("error", tooLong, ""),
        ("error", "goal", tooLong), ("error", "goal", "\0"), ("error", "goal", "\ud800")
    })
        await ExpectAsync<ArgumentException>(() => store.ReportBugAsync(source.Id, actual, expected, steps), "invalid report");
    await ExpectAsync<ArgumentException>(() => store.ReportBugAsync("missing", "bug", "goal", ""), "missing source");
    foreach (var invalid in new[] { "../replay", "", new string('A', 32), new string('x', 32), new string('1', 31) })
        await ExpectAsync<ArgumentException>(() => store.ReportBugAsync(source.Id, "bug", "goal", "", invalid), "invalid replay ID");
    var replayId = Guid.NewGuid().ToString("N");
    var report = await store.ReportBugAsync(source.Id, $" {limit} ", " Continue ", " Pause\nResume ", replayId);
    var unrelated = await store.ReportBugAsync(source.Id, "Another issue", "Continue", "  ");
    Check(report.Actual == limit && report.Expected == "Continue" && report.Steps == "Pause\nResume" &&
        report.ReplayId == replayId && report.Status == "Open" && report.CandidateVersionId is null &&
        Guid.TryParseExact(report.Id, "N", out _) && unrelated.Steps == "" && unrelated.ReplayId is null,
        "trimmed report, Unicode boundary and optional replay");
    var first = Candidate(source, 1);
    var second = Candidate(source, 2);
    await ExpectAsync<InvalidOperationException>(() => store.RetestBugAsync(report.Id, sibling.Id, true), "manual outcome requires fix");
    foreach (var invalid in new[] { first with { ParentId = sibling.Id }, first with { GameId = other.GameId },
        first with { Manifest = other.Manifest }, first with { Manifest = source.Manifest }, first with { Manifest = "{}" } })
        await ExpectAsync<ArgumentException>(() => store.SaveBugFixAsync(report.Id, invalid), "wrong or identical fix");
    await ExpectAsync<InvalidOperationException>(() => store.SaveBugFixAsync(report.Id, sibling), "unrelated existing version");

    await using (var fault = new SqliteConnection($"Data Source={path};Pooling=False"))
    {
        await fault.OpenAsync();
        await using var mutation = fault.CreateCommand();
        mutation.CommandText = """
            CREATE TRIGGER Fault BEFORE UPDATE ON BugReports WHEN NEW.CandidateVersionId='rollback'
            BEGIN SELECT RAISE(ABORT,'simulated interruption'); END
            """;
        await mutation.ExecuteNonQueryAsync();
    }
    await ExpectAsync<SqliteException>(() => store.SaveBugFixAsync(report.Id, first with { Id = "rollback" }),
        "interrupted report linkage");
    var pending = await store.ReadAsync();
    Check(pending.Versions.Count == 3 && pending.BugReports.Contains(report), "failed link rolls back the version");
    await store.SaveBugFixAsync(report.Id, first);
    var reopened = new SqliteGameLibrary(path);
    await reopened.SaveBugFixAsync(report.Id, first with { Created = DateTimeOffset.UtcNow });
    await ExpectAsync<InvalidOperationException>(() => reopened.SaveBugFixAsync(report.Id, first with { Manifest = second.Manifest }),
        "idempotency checks stored manifest");
    await ExpectAsync<InvalidOperationException>(() => reopened.SaveBugFixAsync(unrelated.Id, first), "wrong report replay");
    await ExpectAsync<InvalidOperationException>(() => reopened.SaveBugFixAsync(report.Id, second), "another fix awaiting retest");
    await ExpectAsync<InvalidOperationException>(() => reopened.RetestBugAsync(report.Id, second.Id, false), "wrong candidate");
    await reopened.RetestBugAsync(report.Id, first.Id, false);
    await reopened.SaveBugFixAsync(report.Id, first);
    Check((await reopened.ReadAsync()).BugReports.Contains(report with { Status = "Still happening", CandidateVersionId = first.Id }),
        "replay preserves unsuccessful retest");
    await ExpectAsync<InvalidOperationException>(() => reopened.SaveBugFixAsync(report.Id, second), "stale approval after retest");
    await ExpectAsync<ArgumentException>(() => reopened.SaveBugFixAsync(report.Id, first with { Id = "repeat" }, first.Id),
        "retry cannot repeat a failed candidate");
    await reopened.SaveBugFixAsync(report.Id, second, first.Id);
    await reopened.SaveBugFixAsync(report.Id, first);
    await ExpectAsync<InvalidOperationException>(() => reopened.RetestBugAsync(report.Id, first.Id, true), "stale retest");
    var result = await reopened.ReadAsync();
    var active = report with { CandidateVersionId = second.Id, Status = "Retest" };
    Check(result.Versions.Contains(first) && result.Versions.Contains(second) && result.Versions.Count == 5 &&
        result.BugReports.Contains(active) && result.BugReports.Contains(unrelated), "prior versions and other reports survive retry");
    return active;
}

static void Check(bool success, string scenario)
{
    if (!success)
    {
        throw new InvalidOperationException(scenario);
    }
}

static async Task ExpectAsync<TException>(Func<Task> run, string scenario) where TException : Exception
{
    try
    {
        await run();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException(scenario);
}
