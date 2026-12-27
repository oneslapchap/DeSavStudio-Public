using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Storage;
using GameFactory.Web;
using Microsoft.Extensions.Logging.Abstractions;

var workspace = Directory.CreateTempSubdirectory("desav-library-");
try
{
    var database = Path.Combine(workspace.FullName, "library.sqlite3");
    var storage = new SqliteGameLibrary(database);
    var studio = new Studio(storage, workspace.FullName, workspace.FullName, NullLogger<Studio>.Instance);
    await studio.InitializeAsync();
    await studio.InitializeAsync();
    var initial = await studio.ReadAsync();
    Check(initial.Versions.Count == ArcadeSpecs.Titles.Count() && initial.Settings.AdsDisabled, "three titles, one initial version each, ads disabled");
    var original = initial.Versions.Single(game => game.GameId == "lantern-orchard");
    var fork = await studio.ForkAsync(original.Id, 7);
    Check(fork.ParentId == original.Id && fork.Manifest.Contains("\"dangerLimit\": 7"), "edited fork with its own identity");
    var restored = await studio.RestoreAsync(fork.Id, original.Id);
    Check(restored.ParentId == fork.Id && restored.Manifest == original.Manifest, "restored configuration");
    await studio.RateAsync(original.Id, 8, "Switching after bloom feels right.");
    await studio.RateAsync(fork.Id, 5, "Longer warning window.");
    await studio.CreateDraftAsync("A paper kite follows the wind through a tiled skyline.");
    await studio.SaveSettingsAsync(initial.Settings with { Publisher = "DeSav Games", ModelPreference = "Economy" });
    await studio.SetGameAdsDisabledAsync("tidal-post", true);
    var restarted = new SqliteGameLibrary(database);
    var afterRestart = await restarted.ReadAsync();
    Check(afterRestart.Reviews.Single(review => review.VersionId == original.Id).Rating == 8 &&
          afterRestart.Reviews.Single(review => review.VersionId == fork.Id).Rating == 5, "independent ratings after restart");
    Check(afterRestart.Drafts.Single().Status.StartsWith("Draft", StringComparison.Ordinal) &&
          afterRestart.Settings.ModelPreference == "Economy" &&
          afterRestart.PerGameAdsDisabled["tidal-post"], "draft, preferences and game settings after restart");

    try
    {
        await studio.ForkAsync(original.Id, 99);
        throw new Exception("Invalid fork should have failed.");
    }
    catch (InvalidDataException)
    {
        Check((await restarted.ReadAsync()).Versions.Count == initial.Versions.Count + 2, "invalid fork preserved versions");
    }

    var backup = await studio.BackupAsync();
    var destination = Path.Combine(workspace.FullName, "restored.sqlite3");
    await SqliteGameLibrary.RestoreAsync(Path.Combine(workspace.FullName, "backups", backup), destination);
    var recovered = await new SqliteGameLibrary(destination).ReadAsync();
    var recoveredVersion = recovered.Versions.Single(version => version.Id == original.Id);
    Check(recovered.Reviews.Any(review => review.VersionId == original.Id && review.Feedback.StartsWith("Switching", StringComparison.Ordinal))
        && recoveredVersion.Manifest == original.Manifest && ArcadeSpecs.Validate(recoveredVersion.Manifest).GameId == "lantern-orchard",
        "backup restored locked assets, original game and rating");
    var preview = await studio.PreviewStorageAsync();
    Check(preview.DatabaseBytes > 0 && preview.VersionCount == initial.Versions.Count + 2 && preview.ReviewCount == 2, "cleanup dry run counts");
    if (args is [var replayPath])
    {
        await File.WriteAllTextAsync(replayPath, recoveredVersion.Manifest);
    }
    Console.WriteLine("LIBRARY_TEST_PASS init fork restore restart independent_reviews draft settings backup cleanup");
}
finally
{
    workspace.Delete(recursive: true);
}

static void Check(bool condition, string check)
{
    if (!condition)
    {
        throw new Exception("Library assertion failed: " + check);
    }
}
