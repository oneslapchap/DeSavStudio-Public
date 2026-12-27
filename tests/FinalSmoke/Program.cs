using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Monetization;
using GameFactory.Production;
using GameFactory.Routing;
using GameFactory.Storage;
using GameFactory.Web;
using Microsoft.Extensions.Logging.Abstractions;

if (args is not [var replayPath])
{
    throw new ArgumentException("Supply an output path for the restored replay.");
}

var directory = Directory.CreateTempSubdirectory("desav-final-");
try
{
    var queue = new ProductionQueue(Path.Combine(directory.FullName, "queue"));
    Check((await queue.SnapshotAsync()).Paused, "queue defaults to paused");
    await queue.EnqueueAsync("final-orchard", "lantern-orchard", 137, approved: true);
    await queue.ResumeAsync(ProductionMode.Manual);
    var completed = await queue.StepAsync();
    await queue.StopAsync();
    Check(completed.Status == ProductionStepStatus.Completed && completed.Job?.ArtifactPath is not null &&
        (await queue.SnapshotAsync()).Paused, "one local generated artifact");
    var candidate = ArcadeSpecs.Validate(await File.ReadAllTextAsync(completed.Job!.ArtifactPath!));

    var libraryPath = Path.Combine(directory.FullName, "local.sqlite3");
    var library = new SqliteGameLibrary(libraryPath);
    var studio = new Studio(library, directory.FullName, directory.FullName, NullLogger<Studio>.Instance);
    await studio.InitializeAsync();
    var version = new GameVersion("final-orchard", candidate.GameId, "Final smoke Orchard", candidate.Json,
        "initial-lantern-orchard", DateTimeOffset.UtcNow);
    await library.SaveVersionAsync(version);
    await studio.RateAsync(version.Id, 8, "Simulation: clear bloom cue.");
    var original = System.Text.Json.Nodes.JsonNode.Parse(candidate.Json)!["dangerLimit"]!.GetValue<int>();
    var variant = await studio.ForkAsync(version.Id, original == 7 ? 4 : 7);

    var backup = await studio.BackupAsync();
    var restored = Path.Combine(directory.FullName, "recovered.sqlite3");
    await SqliteGameLibrary.RestoreAsync(Path.Combine(directory.FullName, "backups", backup), restored);
    var snapshot = await new SqliteGameLibrary(restored).ReadAsync();
    Check(snapshot.Settings.AdsDisabled && snapshot.Reviews.Any(review => review.VersionId == version.Id && review.Rating == 8),
        "recovered review and OFF setting");
    var recovered = snapshot.Versions.Single(item => item.Id == variant.Id);
    Check(recovered.ParentId == version.Id && recovered.Manifest != version.Manifest, "recovered derivative version");
    var locked = ArcadeSpecs.Validate(recovered.Manifest);
    await File.WriteAllTextAsync(replayPath, locked.Json);

    var basic = new RecordingModel("fixture-basic");
    var advanced = new RecordingModel("fixture-advanced");
    var router = new OfflineRouter(
        [new(basic.Provider, "fake/basic", Capability.Text, 1000, 1, 1),
         new(advanced.Provider, "fake/advanced", Capability.Text | Capability.Code, 3000, 2, 2)],
        [basic, advanced]);
    var task = new RouteTask("final-smoke", Capability.Text, 200, "Synthetic fixture");
    var now = DateTimeOffset.UtcNow;
    _ = router.Run(task, now, result => result == "valid");
    _ = router.Run(task with { TaskPreference = new ModelPreference("fake/advanced") }, now, result => result == "valid");
    Check(basic.Requests is ["fake/basic"] && advanced.Requests is ["fake/advanced"], "recorded model switch");

    var ads = new AdSession(new UnusedAds(), TimeProvider.System, false);
    Check(ads.EffectiveMode == AdMode.Off &&
        !(await ads.ShowAsync(AdPlacement.Rewarded, naturalBreak: true)).Granted, "cold launch ads OFF");
    Console.WriteLine("FINAL_LOCAL_PASS generate stop rate fork backup restore routing_fake_switch cold_ads_off");
}
finally
{
    directory.Delete(recursive: true);
}

static void Check(bool success, string detail)
{
    if (!success) throw new Exception($"Final smoke failed: {detail}");
}

sealed class RecordingModel(string id) : IMockTransport
{
    public string Provider => id;
    public List<string> Requests { get; } = [];

    public MockReply Send(MockRequest request)
    {
        Requests.Add(request.ModelId);
        return new MockReply(MockReplyKind.Output, "valid", request.ModelId);
    }
}

sealed class UnusedAds : IAdSimulator
{
    public Task<AdReport> ShowAsync(Guid impressionId, AdPlacement placement, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The OFF path must not use a simulator.");
}
