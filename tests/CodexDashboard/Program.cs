using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Storage;
using GameFactory.Subscription;
using GameFactory.Web;
using GameFactory.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

const string Approve = "Approve and start Codex batch";
const string Stop = "Stop batch";
var projectRoot = args[0];
if (args is [_, "--browser-preview"])
{
    await BrowserPreviewTests.RunAsync();
    return;
}
if (args is [_, "--candidate"])
{
    await QualityTests.CheckCandidateAsync(projectRoot);
    return;
}
if (args is [_, "--quality"])
{
    await QualityTests.CheckAsync(projectRoot);
    return;
}
if (args is [_, "--media"])
{
    await StoreMediaTests.Run();
    return;
}
if (args is [_, "--capture", var destination])
{
    await new StoreCapture(projectRoot).RenderAsync(DemoGames.Find("voyage").Version(),
        Path.GetFullPath(destination), Console.WriteLine, CancellationToken.None);
    Console.WriteLine("STORE_MEDIA_NATIVE_PASS");
    return;
}
if (args is [_, "--demo-catalog", var outDir])
{
    DemoTests.Export(outDir);
    return;
}
if (args is [_, "--demos"])
{
    await DemoTests.CheckAsync(projectRoot);
    return;
}
var fixture = Path.GetFullPath(args[1]);
var fixtureDirectory = Path.GetDirectoryName(fixture)!;
var fixtureLog = Path.Combine(fixtureDirectory, "prompts.log");
var dispatchLog = Path.Combine(fixtureDirectory, "dispatches.log");
var effortLog = Path.Combine(fixtureDirectory, "efforts.log");
Environment.SetEnvironmentVariable("DESAV_CODEX", fixture);

PrototypeRepairTests.Run();
LockTests.Run();
ObjectiveTests.Run();
var scratch = Directory.CreateTempSubdirectory("desav-codex-dashboard-");
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
try
{
    var data = scratch.FullName;
    var delayFile = Path.Combine(fixtureDirectory, "delay");
    bool focused = File.Exists(Path.Combine(fixtureDirectory, "prototypes"));
    bool seriesOnly = File.Exists(Path.Combine(fixtureDirectory, "series"));
    bool coursesOnly = File.Exists(Path.Combine(fixtureDirectory, "courses"));
    bool timedOnly = File.Exists(Path.Combine(fixtureDirectory, "timed"));
    if (!focused && !seriesOnly && !coursesOnly && !timedOnly && !File.Exists(delayFile) &&
        !File.Exists(Path.Combine(fixtureDirectory, "refinement"))) await CheckPuzzleRules(projectRoot, timeout.Token);
    var library = new SqliteGameLibrary(Path.Combine(data, "library.sqlite3"));
    var studio = new Studio(library, projectRoot, data, NullLogger<Studio>.Instance);
    await studio.InitializeAsync();
    var cache = Path.Combine(data, "models_cache.json");
    bool refinementOnly = File.Exists(Path.Combine(fixtureDirectory, "refinement"));
    var comparisons = new Queue<RefinementTests.Lab>();
    using var host = CreateHost(library);
    var production = host.Services.GetRequiredService<CodexProduction>();
    Require(ReferenceEquals(production, host.Services.GetServices<IHostedService>().Single()), "dashboard and hosted scheduler share one instance");
    Require((await production.ListModelsAsync()).Single().Id == "fixture-bundled", "missing cache uses bundled models");
    await File.WriteAllTextAsync(cache, "{invalid JSON");
    Require((await production.ListModelsAsync()).Single().Id == "fixture-bundled", "unreadable cache uses bundled models");
    await File.WriteAllTextAsync(cache, """
        {"models":[
            {"slug":"fake/model","display_name":"Fixture model","visibility":"list","default_reasoning_level":"medium",
                "supported_reasoning_levels":[{"effort":"low"},{"effort":"medium"},{"effort":"high","description":"Spend longer on design."},
                    {"effort":"xhigh"},{"effort":"high"},{"effort":"high --unsafe"},{"effort":"--unsafe"},null,{"effort":3}]},
            {"slug":"fake/alternate","display_name":"Alternate fixture model","visibility":"list"},
            {"slug":"fake/other","display_name":"Other fixture model","visibility":"list","default_reasoning_level":"unknown",
                "supported_reasoning_levels":[{"effort":"instant"},{"effort":"max"},{"effort":"ultra"},{"effort":"persistent"},{"effort":"future_value"}]},
            {"slug":"fake/hidden","display_name":"Hidden fixture model","visibility":"hide"},
            {"slug":"fake/model","display_name":"Duplicate fixture model","visibility":"list"},
            {"slug":"invalid model id","display_name":"Invalid fixture model","visibility":"list"}
        ]}
        """);
    await using var page = new Dashboard(host.Services);
    await using var secondTab = new Dashboard(host.Services, interactive: false);

    if (timedOnly)
    {
        await CheckTimedDevelopment();
        return;
    }

    if (refinementOnly)
    {
        await CheckRefinement();
        return;
    }
    if (File.Exists(Path.Combine(fixtureDirectory, "platforms")))
    {
        await CheckPlatforms();
        return;
    }
    if (File.Exists(Path.Combine(fixtureDirectory, "pricing")))
    {
        await CheckPricing();
        return;
    }
    if (File.Exists(Path.Combine(fixtureDirectory, "recovery")))
    {
        await CheckAutomaticRecovery();
        return;
    }
    if (coursesOnly)
    {
        await CheckCourses();
        return;
    }
    if (seriesOnly)
    {
        await CheckSeries();
        return;
    }

    if (File.Exists(delayFile))
    {
        int seconds = int.Parse(await File.ReadAllTextAsync(delayFile));
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 90));
        await host.StartAsync(timeout.Token);
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("textarea", "codex-idea", "Long generation fixture. Single escape puzzle.");
                if (seconds > 3480) await page.Change("input", "codex-time", ((seconds + 59) / 60 + 5).ToString());
                await page.Preview();
                Require(!page.Disabled(Approve), "long generation can be approved");
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                await page.Click(Approve);
                var checkpoint = 0;
                while (!page.Contains("Saved to Library") && !page.Contains("Batch stopped"))
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
                    if (elapsed.Elapsed.TotalSeconds < checkpoint + 30) continue;
                    checkpoint += 30;
                    Console.WriteLine($"LONG_BATCH Running for {page.Elapsed()}, calls {DispatchCount()}");
                    Require(DispatchCount() == 1 && page.Contains("Time remaining") && !page.Disabled(Stop),
                        "one running call with a live countdown");
                }
                Require(page.Contains("Saved to Library") && page.Contains("No active batch.") &&
                    elapsed.Elapsed.TotalSeconds >= seconds && DispatchCount() == 1 &&
                    (await library.ReadAsync()).Versions.Count(version => version.Name == "Midnight") == 1,
                    $"one long call publishes once. {page.Text()}");
                Console.WriteLine($"LONG_BATCH_PASS {seconds} second fake CLI delay, real Godot and SQLite");
            });
        }
        finally { await host.StopAsync(CancellationToken.None); }
        return;
    }

    await page.Dispatcher.InvokeAsync(async () =>
    {
        await page.Mount();
        if (focused)
        {
            await CheckPlans();
            await host.StartAsync(timeout.Token);
            await CheckAutomaticBatch();
            return;
        }
        await secondTab.Dispatcher.InvokeAsync(secondTab.Mount);
        var approvalHeading = page.HeadingReference("codex-approval");
        var statusHeading = page.HeadingReference("codex-status");
        Require(page.Disabled(Approve) && page.Disabled(Stop), "initial controls");
        Require(page.Contains("Select Preview approval in Batch settings"), "initial approval guidance");
        Require(page.Contains("Fixture model (fake/model)") && page.Contains("Alternate fixture model (fake/alternate)")
            && !page.Contains("Hidden fixture model") && !page.Contains("Bundled fixture model")
            && !page.Contains("Duplicate fixture model") && !page.Contains("Invalid fixture model"),
            "model dropdown shows only valid, distinct, listed models from the cache");
        await page.Click(Approve);  // Simulate a delayed event from a stale browser render.
        await page.Preview();
        Require(page.Disabled(Approve) && page.Contains("Select a Codex model from the list"), "empty model validation");
        await page.Change("select", "codex-model", "fake/hidden", "onchange");
        await page.Preview();
        Require(page.Disabled(Approve) && page.Contains("Select a Codex model from the list"), "unlisted model validation");

        await page.Change("select", "codex-model", "fake/model", "onchange");
        Require(page.Contains("Design brief (optional)") && !page.Required("textarea", "codex-idea"),
            "native form validation allows an empty brief");
        await page.Preview();
        Require(!page.Disabled(Approve) && page.Contains("Studio idea") && !File.Exists(fixtureLog),
            "selecting only a model gets a free idea and a valid one-game approval");
        await CheckPlans();
        await page.Change("textarea", "codex-idea", "Preview this old brief");
        Require(page.Disabled(Approve) && !page.Contains("Studio idea"), "typing a brief invalidates the automatic preview");
        await page.Preview();
        Require(!page.Disabled(Approve) && page.FocusTarget == approvalHeading && !page.Contains("Studio idea") &&
            page.Contains("Preview this old brief"), "the custom brief replaces automatic ideas");
        Require(!page.Contains("First game") && !page.Contains("Game to vary")
            && page.Contains("fake/model · 1 game") && !page.HasInput("codex-runs") &&
            page.Contains("Conditional repair 3") && !page.Contains("Conditional repair 4")
            && page.Contains("Design a playable prototype with seed") && !page.Contains("lantern-orchard"),
            "default approval generates one independent game with room for three repairs and no parent selector");
        await page.Change("select", "codex-mode", "variant", "onchange");
        Require(page.Disabled(Approve) && page.Contains("Game to vary") && !page.HasSelect("codex-complexity"),
            "variants have fixed controls and require a new approval");
        await page.Change("textarea", "codex-idea", "   ");
        await page.Preview();
        Require(!page.Disabled(Approve) && page.Contains("Studio idea") && page.Contains("flower heights") &&
            page.Contains("lantern-orchard · seed"), "blank variant briefs also get a game-specific idea");
        await page.Change("textarea", "codex-idea", "Preview this old brief");
        await page.Change("input", "codex-jobs", "2");
        await page.Preview();
        Require(!page.Disabled(Approve) && page.Contains("First game") && page.Contains("2 planned calls · up to 3 automatic repairs"),
            "increasing the count raises the minimum run budget");
        await page.Change("select", "codex-model", "fake/alternate", "onchange");
        Require(page.Disabled(Approve), "changing the model invalidates the preview");
        await page.Preview();
        Require(page.Contains("fake/alternate · 2 games"), "preview uses the selected model ID");
        await page.Change("select", "codex-model", "fake/model", "onchange");
        await page.Change("input", "codex-runs", "");
        await page.Preview();
        Require(page.Disabled(Approve) && page.Contains("Enter whole numbers"), "invalid input removes approval");
        await page.Change("input", "codex-jobs", "4");
        await page.Change("input", "codex-runs", "3");
        await page.Preview();
        Require(page.Disabled(Approve) && page.Contains("1–20 CLI runs per game"), "CLI budget below job cap");
        await page.Change("input", "codex-runs", "5");
        await page.Change("select", "codex-first", "tidal-post", "onchange");
        await page.Preview();
        await page.Change("textarea", "codex-idea", "Guide a lantern through the wind");
        Require(page.Disabled(Approve) && !page.Contains("Preview this old brief"), "editing removes a previously valid plan");
        await page.Click(Approve);
        await page.Preview();
        Require(!page.Disabled(Approve) && page.Contains("4 planned calls · up to 1 automatic repair")
            && page.Contains("signed-in ChatGPT service") && page.Contains(fixture)
            && !page.Contains("Allow on battery") && page.Contains("The deadline covers generation, repairs and local checks.") && page.Contains("Conditional repair")
            && page.Contains("Guide a lantern through the wind"), "exact approved preview");
        var review = page.Text();
        Require(review.IndexOf("tidal-post · seed", StringComparison.Ordinal) >= 0 &&
            review.IndexOf("tidal-post · seed", StringComparison.Ordinal) <
            review.IndexOf("lantern-orchard · seed", StringComparison.Ordinal), "selected game is first in the preview");
        Require(CountFiles("approved.json") == 0 && !File.Exists(fixtureLog), "preview and stale approval are side-effect free");

        // Mount both tabs before starting so the second tab's visible status is stale.
        await secondTab.Dispatcher.InvokeAsync(async () =>
        {
            await secondTab.Change("select", "codex-model", "fake/model", "onchange");
            await secondTab.Change("textarea", "codex-idea", "A competing batch");
            await secondTab.Preview();
        });
        await page.Click(Approve);
        Require(page.Disabled(Approve) && !page.Disabled(Stop) && page.Contains("Batch approved.")
            && page.Contains("Waiting for the scheduler") && page.Contains("0 / 5 CLI runs reserved")
            && page.FocusTarget == statusHeading, "approval starts exactly one batch and moves focus to status");
        await page.Click(Approve);
        await secondTab.Dispatcher.InvokeAsync(async () =>
        {
            await secondTab.Click(Approve);
            Require(secondTab.Contains("Stop the current Codex batch before approving another"), "server refuses stale tab approval");
            await secondTab.Preview();
            Require(secondTab.Disabled(Approve) && !secondTab.Disabled(Stop)
                && secondTab.Contains("before approving another"), "stale tab recovers the active controls");
        });
        Require(CountFiles("approved.json") == 1 && !File.Exists(fixtureLog), "one durable approval before dispatch");

        await host.StartAsync(timeout.Token);
        Require(page.Contains("Time remaining") && (await production.ReadAsync()).Queue?.Batch?.PauseOnBattery == false,
            "approved batch has a countdown and can run on battery");
        await WaitFor(() => page.Contains("Saved to Library"), page);
        Require(page.Contains("No active batch.") && CountFiles("*.dispatch.json") == 5 && page.CompletedJobs() == 4 &&
            !page.Contains("Jobs completed") && !page.Contains("CLI runs reserved") && !page.Contains("Batch approved.") &&
            !page.Contains("Elapsed") && (await production.ReadAsync()).Queue is null,
            "successful batches clear active status, counters and approval, keeping result links");
        foreach (var title in new[] { "lantern-orchard", "clockwork-rain", "lantern-relay", "tidal-post" })
        {
            Require(page.Contains($"{title} · seed"), $"{title} completed");
        }
        await WaitForLibrary(library, 4);
        Require(production.Estimate("fake/model", 2, "2d", "variant").Samples == 4 &&
            production.Estimate("fake/model", 2, "2d", "puzzle").Samples == 0,
            "each saved variant trains its own estimate once, even after a repair");
        var tidalPost = (await library.ReadAsync()).Versions.Single(version =>
            version.GameId == "tidal-post" && version.Id.StartsWith("codex-", StringComparison.Ordinal));
        Require(page.HasLink($"/?version={tidalPost.Id}#game-details"), "the completed job links to its exact saved version");
        await page.Click("Dismiss result");
        await page.Click("Refresh");
        Require(!page.Contains("Saved to Library") && !page.Contains("View saved version"), "refresh cannot resurrect a dismissed result");
        Require(CodexGameplay.Changes("tidal-post", CodexGameplay.Original("tidal-post"), tidalPost.Manifest)
            .Single() == new GameplayChange("Route layout and tides", "2", "1")
            && CountFiles("*-0.repair.dispatch.json") == 1, "the seed-only candidate is rejected and only the changed layout is published");
        await using var libraryPage = new Dashboard(host.Services);
        await libraryPage.Dispatcher.InvokeAsync(async () =>
        {
            await libraryPage.MountLibrary(tidalPost.Id);
            Require(libraryPage.Contains("Route layout and tides") && libraryPage.Contains("2 → 1") &&
                libraryPage.Contains("Play this version"), "the linked Library version shows its gameplay change and play action");
        });
        var prompts = File.ReadAllText(fixtureLog);
        Require(prompts.Contains("Guide a lantern through the wind") && !prompts.Contains("Preview this old brief")
            && prompts.Contains("original gameplay settings are Route layout and tides: 2")
            && !prompts.Contains("A competing batch"), "only the approved design and baseline reached the CLI");

        await page.Change("input", "codex-jobs", "1");
        await page.Change("input", "codex-runs", "1");
        await page.Change("select", "codex-first", "lantern-orchard", "onchange");
        await page.Change("textarea", "codex-idea", "Wait for the stop test");
        await page.Preview();
        await page.Click(Approve);
        await secondTab.Dispatcher.InvokeAsync(async () =>
        {
            await secondTab.Click(Stop);
            Require(secondTab.Contains("That batch is no longer active") && !secondTab.Disabled(Stop),
                "a stop request from a stale tab does not cancel the replacement");
        });
        await WaitFor(() => page.Contains("Generating lantern-orchard with Codex") &&
            page.Contains("lantern-orchard · Running") && File.ReadAllText(fixtureLog).Contains("Wait for the stop test"), page);
        var firstElapsed = page.Elapsed();
        await WaitFor(() => page.Elapsed() != firstElapsed, page);
        await page.Click(Stop);
        Require(page.Disabled(Stop) && page.Contains("Stopped by the owner"), "manual stop cancels active work");
        Require(production.Estimate("fake/model", 2, "2d", "variant").Samples == 4,
            "cancelling an active call does not train estimates");
        await AssertDispatchFailure("Reject every candidate", jobs: 1, budget: 1, attempts: 1,
            "No versions saved");
        await AssertDispatchFailure("Reject every candidate", jobs: 2, budget: 4, attempts: 4,
            "No versions saved");
        await AssertDispatchFailure("Ambiguous transport failure", jobs: 2, budget: 4, attempts: 1,
            "No blind retry or API fallback");
        await AssertDispatchFailure("Malformed turn events", jobs: 2, budget: 4, attempts: 1,
            "No blind retry or API fallback");
        var godot = Environment.GetEnvironmentVariable("DESAV_GODOT");
        try
        {
            Environment.SetEnvironmentVariable("DESAV_GODOT", Path.Combine(fixtureDirectory, "godot-without-pass"));
            await AssertDispatchFailure("Godot infrastructure failure", jobs: 2, budget: 4, attempts: 1,
                "No blind retry or API fallback");
            Environment.SetEnvironmentVariable("DESAV_GODOT", Path.Combine(fixtureDirectory, "godot-timeout"));
            await AssertDispatchFailure("Godot playtest timeout", jobs: 2, budget: 4, attempts: 1,
                "No blind retry or API fallback");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DESAV_GODOT", godot);
        }

        await page.Change("input", "codex-jobs", "2");
        await page.Change("input", "codex-runs", "3");
        await page.Change("input", "codex-jobs", "1");
        await page.Preview();
        Require(page.Contains("1 planned call · up to 2 automatic repairs"),
            "a variant's custom run budget survives a change in game count");
        await page.Change("select", "codex-mode", "original", "onchange");
        await page.Change("textarea", "codex-idea", "Single escape puzzle in the glade");
        await page.Preview();
        Require(page.Contains("Maze escape") && page.Contains("Single puzzle"), "explicit puzzle preview");
        Require(!page.Disabled(Approve) && !page.Contains("First game") && !page.HasInput("codex-runs") &&
            page.Contains("Conditional repair 3") && !page.Contains("Conditional repair 4"),
            "Create uses its own automatic repairs independently of variant settings");
        var before = DispatchCount();
        await page.Click(Approve);
        Require(page.Contains("Batch approved."), "new game batch starts");
        await WaitFor(() => page.Disabled(Stop), page);
        Require(page.CompletedJobs() == 1 && DispatchCount() == before + 1, $"one original dispatched and saved. {page.Text()}");
        Require(File.ReadAllText(fixtureLog).Contains("Single escape puzzle in the glade"),
            "the dispatched request retains the owner's brief");
        await WaitForLibrary(library, 5);
        var generated = (await library.ReadAsync()).Versions.Single(version => OriginalGame.IsId(version.GameId));
        Require(generated.Name == "Glade Runner" && generated.ParentId is null &&
            page.HasLink($"/?version={generated.Id}#game-details"), "a standalone game links to its own Library entry");
        await using var newLibrary = new Dashboard(host.Services);
        await newLibrary.Dispatcher.InvokeAsync(async () =>
        {
            await newLibrary.MountLibrary(generated.Id);
            Require(newLibrary.Contains("Glade Runner") && newLibrary.Contains("How to play") &&
                newLibrary.Contains("Play this game"), "the new game has instructions and a launch button");
            try
            {
                Environment.SetEnvironmentVariable("DESAV_GODOT", Path.Combine(fixtureDirectory, "play-godot"));
                await newLibrary.Click("Play this game");
                var launched = Path.Combine(fixtureDirectory, "launched.json");
                await WaitFor(() => File.Exists(launched), newLibrary);
                Require(File.ReadAllText(launched) == generated.Manifest, "Play launches this exact board");
            }
            finally
            {
                Environment.SetEnvironmentVariable("DESAV_GODOT", godot);
            }
        });
        var duplicate = await production.PlanAsync("fake/model", "Single escape puzzle in the glade", 1, 1, 60);
        await StartFixturePlan(page, duplicate);
        await WaitFor(() => page.Disabled(Stop), page);
        Require(page.Contains("already in the Library") && DispatchCount() == before + 2,
            "duplicate puzzle is explained with no unapproved repair");
        await WaitForLibrary(library, 5);
        await page.Change("textarea", "codex-idea", "Ocean slide. Standalone collection puzzle.");
        await page.Preview();
        await page.Click(Approve);
        await WaitFor(() => page.Disabled(Stop), page);
        Require(page.CompletedJobs() == 1 && page.Contains("No active batch.") && DispatchCount() == before + 3,
            "a one-game, one-run batch succeeds without a repair");
        await WaitForLibrary(library, 6);
        var originals = (await library.ReadAsync()).Versions.Where(version => OriginalGame.IsId(version.GameId)).ToArray();
        Require(originals.Length == 2 && originals.Select(version => version.GameId).Distinct().Count() == 2
            && originals.All(version => version.ParentId is null), "new games never overwrite an existing title");
        await page.Change("textarea", "codex-idea", "Pair of puzzles. Tile painting and box pushing.");
        await page.Change("input", "codex-jobs", "2");
        await page.Preview();
        await page.Click(Approve);
        await WaitFor(() => page.Disabled(Stop), page);
        Require(page.CompletedJobs() == 2 && DispatchCount() == before + 5, "two games have exactly two dispatches");
        await WaitForLibrary(library, 8);
        var allGames = (await library.ReadAsync()).Versions.Where(version => OriginalGame.IsId(version.GameId)).ToArray();
        Require(allGames.Select(version => version.GameId).Distinct().Count() == 4 &&
            allGames.Select(version => OriginalGame.Read(version.Manifest).Design.Goal).Distinct().Count() == 4,
            "multi-game production saves independent playable games with distinct objectives");
        Require(newLibrary.HasLink($"/codex-production?upgrade={generated.Id}"), "Library opens the selected puzzle upgrade");
        await CheckUpgrades(generated, tidalPost);
        await CheckFormats(generated);
        await CheckAutomaticBatch();
    });

    await host.StopAsync(timeout.Token);
    var receiptsBeforeRestart = CountFiles("*.dispatch.json");
    var dispatchesBeforeRestart = DispatchCount();
    var approvalCount = CountFiles("approved.json");
    // Keep an approval that never reached a worker tick.
    var pending = await production.PlanAsync("fake/model", "Pending at restart", 1, 1, 10);
    await production.StartAsync(pending);
    Require(CountFiles("approved.json") == approvalCount + 1, "pending approved work exists at restart");

    // A replacement library simulates restoring an older backup after the jobs finished.
    var published = (await library.ReadAsync()).Versions.Where(version => version.Id.StartsWith("codex-", StringComparison.Ordinal)).ToArray();
    // Restore one completed puzzle using the previous release's batch-wide format.
    var oldCampaign = published.First(version => version.ParentId is null && (focused ?
        OriginalGame.IsId(version.GameId) : version.Name == "Stone Path"));
    var oldPath = Path.Combine(data, "codex-production", oldCampaign.Id.Substring("codex-".Length, 32), "approved.json");
    var oldBatch = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(oldPath))!.AsObject();
    var oldJob = oldBatch["Jobs"]![0]!.AsObject();
    foreach (var key in new[] { "TargetLevels", "Dimension", "Format" })
    {
        oldBatch[key] = oldJob[key]!.DeepClone();
        oldJob.Remove(key);
    }
    oldJob.Remove("Genre");
    oldJob.Remove("Goal");
    oldJob.Remove("Complexity");
    await File.WriteAllTextAsync(oldPath, oldBatch.ToJsonString());
    var restoredLibrary = new SqliteGameLibrary(Path.Combine(data, "restored.sqlite3"));
    var restoredStudio = new Studio(restoredLibrary, projectRoot, data, NullLogger<Studio>.Instance);
    await restoredStudio.InitializeAsync();
    var beforeRestart = (await library.ReadAsync()).Versions;
    var polishedRoot = published.First(v => PrototypeGame.IsId(v.GameId) && v.ParentId is null &&
        beforeRestart.Any(child => child.ParentId == v.Id && !child.Id.StartsWith("codex-")));
    foreach (var saved in beforeRestart.Where(v => v.GameId == polishedRoot.GameId &&
        (v == polishedRoot || !v.Id.StartsWith("codex-"))).OrderBy(v => v.Created))
        await restoredLibrary.SaveVersionAsync(saved);
    using var restartedHost = CreateHost(restoredLibrary);
    var restarted = restartedHost.Services.GetRequiredService<CodexProduction>();
    await using var restartedPage = new Dashboard(restartedHost.Services);
    await restartedHost.StartAsync(timeout.Token);
    try
    {
        await restartedPage.Dispatcher.InvokeAsync(async () =>
        {
            await restartedPage.Mount();
            Require(restartedPage.Disabled(Approve) && restartedPage.Disabled(Stop)
                && restartedPage.Contains("No active batch.") && !restartedPage.Contains("View saved version"),
                "restart requires fresh approval without reviving old jobs");
            var before = DispatchCount();
            await restartedPage.Change("select", "codex-model", "fake/model", "onchange");
            await restartedPage.Change("select", "codex-complexity", "4", "onchange");
            await restartedPage.Preview();
            Require(restartedPage.Contains("Based on 4 comparable saved passes") &&
                restartedPage.Contains("Typical design step") && DispatchCount() == before,
                "local estimates survive a studio restart without an extra dispatch or counting recovered files");
            await restartedPage.Change("select", "codex-effort", "high", "onchange");
            await restartedPage.Preview();
            Require(restartedPage.Contains("0 of 3 comparable saved passes") &&
                restarted.Estimate("fake/model", 5, "3d", "polish", effort: "high").Samples == 1 &&
                DispatchCount() == before, "restart separates learned timings by approved reasoning effort");
        });
        await WaitForLibrary(restoredLibrary, published.Length);
        var restored = (await restoredLibrary.ReadAsync()).Versions.ToDictionary(version => version.Id);
        foreach (var version in published)
        {
            Require(restored.TryGetValue(version.Id, out var saved) && saved.Manifest == version.Manifest
                && saved.ParentId == version.ParentId, $"restart recovers the exact version {version.Id}");
        }
        try
        {
            await restarted.StartAsync(pending);
            throw new InvalidOperationException("The same approval was accepted after restart.");
        }
        catch (IOException)
        {
            Require(CountFiles("approved.json") == approvalCount + 1, "replay leaves the original approval intact");
        }
        // Give the restarted worker at least one dispatch tick after the rejected replay.
        await Task.Delay(TimeSpan.FromSeconds(3), timeout.Token);
        Require(CountFiles("*.dispatch.json") == receiptsBeforeRestart && DispatchCount() == dispatchesBeforeRestart,
            "restart and replay dispatch no work");
        Console.WriteLine(focused ? "PROTOTYPE_DASHBOARD_PASS brainstorm, powers, rules, polish, Trash, legacy games, restart" :
            "CODEX_DASHBOARD_PASS local and Codex upgrades, lineage recovery, brainstormed prototypes, polish, Trash, mixed formats, custom briefs, new game, budget, approval, stop, variants, repair, failure limits, duplicate, Library, Play, restart");
    }
    finally
    {
        await restartedHost.StopAsync(CancellationToken.None);
    }

    async Task CheckPlans()
    {
        await CheckEffort();
        var clock = new DashboardClock();
        int signals = 0;
        var activity = new CodexBatchActivity(clock.Now, 2, () => signals++, clock);
        activity.Update("Designing", BuildStage.Generating);
        var started = activity.Read().Estimate(clock.Now);
        clock.Now = clock.Now.AddHours(25);
        var estimate = activity.Read().Estimate(clock.Now);
        Require(estimate > started && estimate < 50 && signals == 1 &&
            CodexBatchProgress.Duration(TimeSpan.FromMinutes(1501)) == "1d 01:01:00",
            "a quiet CLI advances its estimate locally and day counts never wrap");
        activity.Update("Testing", BuildStage.Testing);
        var tested = activity.Read().Estimate(clock.Now);
        activity.Update("Trying the approved repair", BuildStage.Generating);
        Require(activity.Read().Estimate(clock.Now) == tested && tested > estimate, "repair preserves progress");
        activity.Update("Ready", BuildStage.Queued, saved: true);
        activity.Update("Saving", BuildStage.Saving);
        Require(activity.Read().Estimate(clock.Now) is >= 90 and < 100, "never complete before saving");
        activity.Update("Done", finished: true, saved: true);
        Require(activity.Read().Estimate(clock.Now) == 100 && activity.Read().Succeeded, "completion after both saves");
        var stop = new CodexBatchActivity(clock.Now, 1, () => signals++, clock);
        stop.Update("Preparing", BuildStage.Generating);
        stop.Update("Stopped", finished: true);
        var held = stop.Read().Estimate(clock.Now);
        stop.Update("Late message", finished: true, saved: true);
        Require(stop.Read().Estimate(clock.Now.AddDays(1)) == held && held < 100 && !stop.Read().Succeeded,
            "a stopped batch freezes and ignores late callbacks");
        var hint = new CodexBatchActivity(clock.Now, 1, () => signals++, clock);
        hint.Update("Design", BuildStage.Generating);
        hint.ReportDesign(54, "Visuals");
        var suggested = hint.Read().Estimate(clock.Now);
        hint.ReportDesign(17, "Earlier");
        Require(suggested == 44 && hint.Read().UsingAiEstimate(clock.Now) && hint.Read().Activity == "Visuals",
            "model progress scales to design work only");
        clock.Now = clock.Now.AddSeconds(105);
        Require(!hint.Read().UsingAiEstimate(clock.Now) && hint.Read().Estimate(clock.Now) >= suggested,
            "quiet work falls back to local timings without undoing a report");
        hint.Update("Test", BuildStage.Testing);
        hint.ReportDesign(98, "Late");
        Require(hint.Read().Activity == "Test" && hint.Read().DesignPercent is null, "late hints ignored");
        var times = new DesignTimes();
        foreach (var seconds in new[] { 70, 56, 86400 }) times.Observe("prototype", TimeSpan.FromSeconds(seconds));
        Require(times.Typical("prototype") == 70 && times.Typical("polish") == 180, "median per kind of work");
        var maxTime = await production.PlanAsync("fake/model", "Sailing", 1, 1, 10080);
        Require(maxTime.Jobs.Single().Initial.Usage.Contains("604800"), "seven day approval specified in seconds");
        try
        {
            await production.PlanAsync("fake/model", "Sailing", 1, 1, 10081);
            throw new Exception("Unbounded batch time");
        }
        catch (ArgumentException) { }
        Console.WriteLine("ESTIMATE_PASS local, monotonic retries, day clock, stop, bounds, saved completion");
        var before = DispatchCount();
        var automatic = await production.PlanAsync("fake/model", "", 4, 8, 10);
        Require(automatic.AutomaticIdeas && automatic.Jobs.All(job => job.Format == "prototype" &&
            job.Dimension == "3d" && job.Complexity == 2 && job.Initial.Prompt.Contains("Approved complexity 2/5") &&
            job.TargetLevels == 1 && job.Mechanics?.Count > 0 && job.Initial.Prompt.Contains("Brainstorm") &&
            job.Repairs.All(repair => repair.Prompt.Contains(job.Idea))), "basic prototypes, approval and repair prompts");
        var options = automatic.Jobs.SelectMany(job => job.Mechanics!).ToArray();
        Require(options.Distinct().Count() == options.Length, "siblings have independent interaction choices");
        var themed = await production.PlanAsync("fake/model", "Moonlit gardens", 4, 4, 10);
        Require(themed.Jobs.All(job => job.Idea.Contains("Moonlit gardens") && job.Format == "prototype"),
            "a theme retains the user's idea without choosing a board");
        var complex = await production.PlanAsync("fake/model", "Moonlit gardens", 4, 8, 10, dimension: "3d", complexity: 5);
        Require(complex.Jobs.All(job => job.Complexity == 5 && job.Repairs.Count > 0 &&
            job.Mechanics!.All(mode => mode is "city" or "race" or "sail" or "workshop" or "expedition" or "glide" or "harvest" or "switch") &&
            job.Repairs.Prepend(job.Initial).All(call => call.Prompt.Contains("Moonlit gardens") &&
                call.Prompt.Contains("Approved complexity 5/5") && call.Prompt.Contains("few cohesive mechanics") &&
                call.Prompt.Contains("3D world"))), "themed spatial designs and repair prompts keep the approved scope");
        foreach (var level in new[] { 0, 6 })
        {
            try
            {
                await production.PlanAsync("fake/model", "", 1, 1, 60, complexity: level);
                throw new Exception("Invalid complexity accepted.");
            }
            catch (ArgumentOutOfRangeException) { }
        }
        var explicitGame = await production.PlanAsync("fake/model", "A stacking game with 12 levels", 1, 1, 10);
        Require(explicitGame.Jobs.Single().Mechanics!.SequenceEqual(["stack"]) && explicitGame.Jobs.Single().TargetLevels == 1,
            "explicit mechanics are honored but every first build stays small");
        var excluded = await production.PlanAsync("fake/model", "Avoid racing, no stacking", 4, 4, 10);
        Require(!excluded.Jobs.SelectMany(j => j.Mechanics!).Any(m => m is "race" or "stack"),
            "creative exclusions narrow brainstorming");
        var mixed = await production.PlanAsync("fake/model", "Running, fighting, sailing and flying between islands.", 1, 1, 65, allowMature: true);
        Require(mixed.Jobs.Single().Mechanics!.SequenceEqual(["expedition"]) &&
            mixed.Jobs.Single().Initial.Prompt.Contains("Running, fighting, sailing and flying between islands.") &&
            mixed.Jobs.Single().Initial.Usage.Contains("3900"), "a combined adventure brief allows over an hour");
        var squall = (await production.PlanAsync("fake/model",
            "A ship sailing through the ocean with water physics, rain particles and lightning", 1, 2, 60)).Jobs.Single();
        Require(squall.Dimension == "3d" && squall.Mechanics!.SequenceEqual(["sail"]) &&
            squall.Concept!.Directions!.Weather == "rain" && squall.Repairs.Prepend(squall.Initial).All(p =>
                p.Prompt.Contains("Use weather rain.") && p.Prompt.Contains("lit buoys") && p.Prompt.Contains("dynamic camera")),
            "a 3D ship brief keeps ocean physics, lighting and weather instead of routing to a multi-activity adventure");
        var calmShip = (await production.PlanAsync("fake/model", "Ship with no rain", 1, 1, 60)).Jobs.Single();
        Require(calmShip.Mechanics!.SequenceEqual(["sail"]) && calmShip.Concept!.Directions!.Weather == "clear" &&
            NewGamePlanner.Directions("Simulated water and snow", "sail").Weather == "snow",
            "keep weather constraints in new games and ship upgrades");
        var seascape = await production.PlanAsync("fake/model", "Swimming and sailing with destructible terrain, no combat", 1, 2, 60);
        var island = seascape.Jobs.Single();
        Require(island.Mechanics!.SequenceEqual(["expedition"]) &&
            island.Concept!.Directions!.Include.ToHashSet().SetEquals(["sail", "swim", "terrain"]) &&
            island.Concept.Directions.Avoid.Contains("fight") &&
            island.Repairs.All(p => p.Prompt.Contains(island.Idea)), "mixed water adventure keeps constraints on repair");
        foreach (var (brief, expected) in new[] { ("Racing against ghost rivals", "race"), ("Boat racing", "sail"),
            ("An open world city with driving", "city"), ("Taxi simulator", "city"),
            ("Explore a city with traffic", "city"), ("Build a gaming PC", "workshop"), ("Computer building simulator", "workshop"),
            ("Fighting", "duel"), ("A diving adventure", "expedition"), ("A regatta", "sail"),
            ("A glider crossing a mountain range", "glide"), ("Flying through rings", "glide"), ("Wingsuit race", "glide"),
            ("Running", "switch"), ("A parkour platformer", "switch"), ("Swimming", "harvest"),
            ("Diving and gathering pearls on a reef", "harvest") })
        {
            var job = (await production.PlanAsync("fake/model", brief, 1, 1, 60, allowMature: brief == "Fighting")).Jobs.Single();
            Require(job.Mechanics!.SequenceEqual([expected]), $"explicit direction for {brief}");
            if (expected == "race") Require(job.Concept!.Directions!.Include.Contains("ghost"), "requested ghost rival");
        }
        Require(!options.Contains("duel"), "dedicated combat excluded by default");
        var builder = (await production.PlanAsync("fake/model", "PC parts in a realistic style", 1, 2, 60)).Jobs.Single();
        Require(builder.Mechanics!.SequenceEqual(["workshop"]) && builder.Concept!.Directions!.ArtStyle == "natural" &&
            builder.Repairs.All(p => p.Prompt.Contains("Use artStyle natural.")), "PC assembly and art survive retry");
        Require(NewGamePlanner.Directions("illustrate it in comic book style", "race").ArtStyle == "graphic" &&
            NewGamePlanner.Directions("stylised lighting", "glide").ArtStyle == "stylized",
            "art choices carried through upgrades");
        var rpg = (await production.PlanAsync("fake/model", "RPG with liquid simulation, no sailing", 1, 2, 60)).Jobs.Single();
        Require(rpg.Mechanics!.SequenceEqual(["expedition"]) &&
            rpg.Concept!.Directions!.Include.ToHashSet().SetEquals(["inventory", "liquid", "gather", "swim"]) &&
            rpg.Concept.Directions.Avoid.Contains("sail") && rpg.Repairs.Single().Prompt.Contains(rpg.Idea),
            "RPG and liquid simulation build on real gathering and swimming");
        foreach (var invalid in new[] { "Inventory without gathering", "Liquid simulation without sailing or swimming" })
        {
            try
            {
                await production.PlanAsync("fake/model", invalid, 1, 1, 60);
                throw new Exception("Incompatible features allowed");
            }
            catch (ArgumentException) { }
        }
        Require(!GameAudience.NeedsPermission("Swimming, no combat, blood or horror") &&
            GameAudience.NeedsPermission("A terrifying boss fight"), "family-friendly request detection");
        try
        {
            await production.PlanAsync("fake/model", "Fighting with blood", 1, 1, 60);
            throw new Exception("Unapproved mature brief accepted");
        }
        catch (ArgumentException) { }
        Require(automatic.Jobs.All(j => j.Initial.Prompt.Contains("Family-friendly only.") &&
            j.Repairs.All(p => p.Prompt.Contains("Family-friendly only."))) &&
            mixed.AllowMature && mixed.Jobs.Single().Initial.Prompt.Contains("Mature themes and stylized violence allowed"),
            "audience persists across initial and conditional requests");
        var offerRequest = await production.PlanAsync("fake/model", "Build a computer", 1, 2, 60,
            monetization: true, offerBrief: "One card after every level");
        Require(offerRequest.Offer == "interstitial" && offerRequest.Jobs.Single().Repairs.All(repair =>
            repair.Prompt.Contains("One card after every level") && repair.Prompt.Contains("Approved test model interstitial.")),
            "offering instructions are visible for every approved attempt");
        Require(OfferSettings.Choose(true, "Let me buy a skip") == "skip" &&
            OfferSettings.Choose(true, "Use a shield upgrade") == "upgrade" &&
            OfferSettings.Choose(true, "") == "auto" && OfferSettings.Choose(false, "force a purchase") == "off",
            "choose one approved simulated model or disable it");
        Require(DispatchCount() == before, "brainstorm previews are free");
    }

    async Task CheckEffort()
    {
        var catalog = (await production.ListModelsAsync()).ToDictionary(choice => choice.Id);
        Require(catalog["fake/model"].DefaultEffort == "medium" &&
            catalog["fake/model"].ReasoningLevels.Select(level => level.Effort).SequenceEqual(["low", "medium", "high", "xhigh"]) &&
            catalog["fake/alternate"].ReasoningLevels.Count == 0 && catalog["fake/other"].DefaultEffort is null &&
            catalog["fake/other"].ReasoningLevels.Select(level => level.Effort).SequenceEqual(["instant", "max", "ultra", "persistent", "future_value"]),
            "reasoning choices follow the model catalog, including new levels");
        var instant = await production.PlanAsync("fake/other", "", 1, 2, 60, effort: "instant");
        Require(instant.Effort == "instant" && instant.Jobs.Single().Initial.Prompt.Contains("Approved reasoning effort instant.") &&
            instant.Jobs.Single().Repairs.Single().Effort == "instant", "Instant is available on a model that advertises it");
        var plain = new SubscriptionAdapter(fixture).Plan("fake/model", 17, "Test");
        var explicitAdapter = new SubscriptionAdapter(fixture, effort: "high");
        var high = explicitAdapter.Plan("fake/model", 17, "Test");
        Require(plain.Effort is null && plain.ApprovalDigest != high.ApprovalDigest,
            "explicit reasoning effort belongs to the approval digest");
        try
        {
            await explicitAdapter.GenerateAsync("fake/model", 17, "Test", plain.ApprovalDigest);
            throw new Exception("Changed effort accepted with a stale approval.");
        }
        catch (InvalidOperationException failure) when (failure.Message.Contains("approval digest")) { }
        foreach (var unsupported in new[] { "instant", "ultra", "high --unsafe" })
        {
            try
            {
                await production.PlanAsync("fake/model", "", 1, 1, 60, effort: unsupported);
                throw new Exception("Unsupported effort allowed.");
            }
            catch (Exception failure) when (failure is ArgumentException or InvalidOperationException &&
                failure.Message.Contains("reasoning effort")) { }
        }
        var approved = await production.PlanAsync("fake/model", "", 1, 3, 60, effort: "high");
        var standard = await production.PlanAsync("fake/model", "", 1, 1, 60);
        var job = approved.Jobs.Single();
        Require(job.Repairs.Prepend(job.Initial).All(call =>
            call.Effort == "high" && call.Prompt.Contains("Approved reasoning effort high.")),
            "initial and conditional calls share the same explicit setting");
        var savedCatalog = await File.ReadAllTextAsync(cache);
        try
        {
            await File.WriteAllTextAsync(cache, """{"models":[{"slug":"fake/model","visibility":"list"}]}""");
            try
            {
                await production.StartAsync(approved);
                throw new Exception("Unavailable effort accepted after preview.");
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("reasoning effort is unavailable")) { }
            await File.WriteAllTextAsync(cache, """{"models":[{"slug":"fake/alternate","visibility":"list"}]}""");
            try
            {
                await production.StartAsync(standard);
                throw new Exception("Unavailable model accepted after preview.");
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("model is unavailable")) { }
        }
        finally { await File.WriteAllTextAsync(cache, savedCatalog); }
        Require(CountFiles("approved.json") == 0 && DispatchCount() == 0, "stale effort consumes no approvals or runs");
        Console.WriteLine("REASONING_EFFORT_PASS model choices, allowlist, stale catalog, approval and repair prompts");
    }

    async Task CheckTimedDevelopment()
    {
        var demo = DemoGames.All.First(entry => entry.Game.CanSculpt && entry.Game.Design.Mechanic == "glide");
        var first = demo.Version();
        await library.SaveVersionAsync(first);
        await host.StartAsync(timeout.Token);
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.MountUpgrade(first.Id);
                foreach (var spec in ProductionAreas.Options.Where(spec => ProductionAreas.Supports(demo.Game,spec.Name)))
                    Require(!page.Checked("codex-" + spec.Id), $"{spec.Name} has a separate zero-default budget");
                Require(page.HasSelect("codex-development") && !page.Checked("codex-graphics") && !page.Checked("codex-physics") &&
                    !page.Checked("codex-gameplay") && !page.Checked("codex-content"), "each area starts unchecked");
                await page.Change("select", "codex-development", "custom", "onchange");
                Require(page.HasInput("codex-custom-development"), "custom time is available");
                await page.Change("input", "codex-graphics", true, "onchange");
                Require(page.HasInput("codex-graphics-minutes") && !page.HasInput("codex-content-minutes") &&
                    !page.HasInput("codex-gameplay-minutes") && page.Contains("60 minutes of development"), "only selected areas get a budget");
                await page.Change("input", "codex-physics", true, "onchange");
                await page.Change("input", "codex-physics-minutes", "90", "onchange");
                await page.Change("textarea", "codex-physics-brief", "Stronger crosswinds");
                Require(page.Contains("150 minutes of development"), "two budgets add up");
                await page.Change("input", "codex-physics", false, "onchange");
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("textarea", "codex-graphics-brief", "Increase character model triangle count", "oninput");
                await page.Preview();
                Require(!page.Disabled(Approve) && page.Contains("Increase character model triangle count") &&
                    !page.Contains("CLI run limit") && !page.Contains("Stronger crosswinds"), "preview includes only the scoped art brief");
            });
            var current = first;
            foreach (var (brief, effect, boost) in new[] { ("More sparks", "sparks", 1), ("Refine scoring shards", "shards", 1) })
            {
                var before = PrototypeGame.Read(current.Manifest);
                var approved = await production.PlanUpgradeAsync("fake/model", brief, current.Id, 4, 2,
                    graphicsBoost: boost, timedDevelopment: true, allocation: new(2, 0, 0, null, GraphicsBrief: "Increase character model triangle count."));
                Require(approved.DevelopFromSource && approved.Development is [{ Name: "Graphics and effects", Minutes: 2 }],
                    "a scoped upgrade starts with just the selected area");
                await production.StartAsync(approved);
                await WaitFor(() => production.ReadAsync(approved.Id).GetAwaiter().GetResult().Progress is
                    { DevelopmentEdits: > 0 } or { FinishedAt: not null }, page);
                var progress = (await production.ReadAsync(approved.Id)).Progress!;
                Require(progress.Changes is [{ Changes.Count: > 0 }, ..] && progress.LatestCheckpoint is null &&
                    !(await library.ReadAsync()).Versions.Any(version => version.ParentId == current.Id), $"edits are private until saved: {progress.Activity}");
                await production.StopBatchAsync(approved.Id);
                progress = (await production.ReadAsync(approved.Id)).Progress!;
                current = (await library.ReadAsync()).Versions.Single(version => version.ParentId == current.Id);
                Require(progress.LatestCheckpoint == current.Id && production.SavedSummary(current)?.Count > 0, "stop saves one upgrade and its summary");
                var after = PrototypeGame.Read(current.Manifest);
                Require(after.VisualDetail > before.VisualDetail && after.Design.ScoreEffect == effect &&
                    after.Design.Pace == before.Design.Pace && after.Courses.SequenceEqual(before.Courses),
                    "repeating High improves graphics and preserves zero-budget areas");
                Require(after.Mesh!.Indices.Length > (before.Mesh?.Indices.Length ?? 0), "the saved Blender mesh gains triangles");
            }
            var content = await production.PlanUpgradeAsync("fake/model", "", current.Id, 4, 2,
                timedDevelopment: true, allocation: new(0, 0, 2, null, ContentBrief: "Extend the game to 2 levels."));
            Require(content.Allocation?.ContentTarget == 2 && content.Development is [{ Name: "Playable content" }],
                "the scoped content brief sets a course target");
            await production.StartAsync(content);
            await WaitFor(() => production.ReadAsync(content.Id).GetAwaiter().GetResult().Progress?.FinishedAt is not null, page);
            var completed = (await production.ReadAsync(content.Id)).Progress!;
            Require(completed is { Succeeded: true, DevelopmentEdits: 1 } && completed.LatestCheckpoint is not null,
                $"content finishes on reaching the target: {completed.Activity}");
            var latest = (await library.ReadAsync()).Versions.Single(version => version.Id == completed.LatestCheckpoint);
            var expanded = PrototypeGame.Read(latest.Manifest);
            var previous = PrototypeGame.Read(current.Manifest);
            Require(expanded.Courses.SequenceEqual([PrototypeCourse.Capture(previous)]) &&
                expanded.Design.ScoreEffect == previous.Design.ScoreEffect &&
                expanded.Mesh!.Indices.SequenceEqual(previous.Mesh!.Indices), "one course extends the latest game and preserves visuals");
            var overnight = await production.PlanAsync("fake/model", "Stacking. Timed creation fixture.", 1, 4, 1440,
                graphicsLevel: 6, timedDevelopment: true);
            Require(overnight.Minutes == 1440 && overnight.Development?.Count == 5 && !overnight.Refine,
                "24-hour Create includes authoring passes after the initial build");
            var creation = await production.PlanAsync("fake/model", "Stacking. Timed creation fixture.", 1, 4, 19,
                graphicsLevel: 6, timedDevelopment: true, allocation: new(0, 0, 2, 4, Physics: 2, PhysicsBrief: "Stronger wind."));
            await production.StartAsync(creation);
            await WaitFor(() => production.ReadAsync(creation.Id).GetAwaiter().GetResult().Progress?.FinishedAt is not null, page);
            var createStatus = (await production.ReadAsync(creation.Id)).Progress!;
            Require(createStatus.DevelopmentEdits >= 4, $"Create incorporates multiple internal improvements: {createStatus.Activity}");
            var initial = (await library.ReadAsync()).Versions.Single(v => v.GameId == creation.Jobs[0].GameId);
            var game = PrototypeGame.Read(initial.Manifest);
            Require(initial.ParentId is null && game.VisualDetail == 6 && game.Mesh?.Indices.Length / 3 > 300 &&
                game.Design.ScoreEffect is not null && game.ForcePercent == 120 && game.BonusRounds.Count == 3,
                "one initial version contains graphics, physics and all three content additions");
            Require(production.SavedSummary(initial)?.Any(line => line.Contains("120%")) == true, "version summary reads back from disk");
            await using var savedView = new Dashboard(host.Services);
            await savedView.Dispatcher.InvokeAsync(async () =>
            {
                await savedView.MountLibrary(initial.Id);
                Require(savedView.Contains("What was added") && savedView.Contains("120%"), "the Library shows the saved prototype summary");
            });
            var expedition = await production.PlanAsync("fake/model", "Expedition game", 1, 4, 17,
                timedDevelopment: true, allocation: new(0, 0, 2, null, ContentDepth: 2, ContentBrief: "Add new treasure rivals."));
            await production.StartAsync(expedition);
            await WaitFor(() => production.ReadAsync(expedition.Id).GetAwaiter().GetResult().Progress?.FinishedAt is not null, page);
            var world = (await library.ReadAsync()).Versions.Single(v => v.GameId == expedition.Jobs[0].GameId);
            var expandedWorld = PrototypeGame.Read(world.Manifest);
            Require(expandedWorld.Encounters.Count == 4 && expandedWorld.Courses.Count == 0 &&
                production.SavedSummary(world)!.Any(line => line.Contains("Warden")), "content grows within the original expedition");
            var countBefore = DispatchCount();
            var local = new Dictionary<string,AreaBudget> {
                [ProductionAreas.Music] = new(1, "deeper distinct sounds"), [ProductionAreas.World] = new(1,"subtle"),
                [ProductionAreas.Animation] = new(1,"subtle"), [ProductionAreas.Interface] = new(1,"subtle"),
                [ProductionAreas.Performance] = new(1,"subtle"), [ProductionAreas.Ai] = new(1,"subtle") };
            var authoring = await production.PlanUpgradeAsync("fake/model","",world.Id,4,6,timedDevelopment:true,
                allocation:new(0,0,0,null,Extra:local));
            Require(authoring.Development is { Count:6 } && authoring.Development.All(p => p.Minutes == 1 && p.Template == null),
                "local areas have isolated time and no subscription template");
            await production.StartAsync(authoring);
            await WaitFor(() => production.ReadAsync(authoring.Id).GetAwaiter().GetResult().Progress?.FinishedAt is not null,page);
            var revised = (await library.ReadAsync()).Versions.Single(v => v.ParentId == world.Id);
            var refined = PrototypeGame.Read(revised.Manifest);
            Require(refined is { AnimationDetail:1, AiDetail:1, InterfaceDetail:1, WorldDetail:1, PerformanceDetail:1 } &&
                refined.MusicTracks.Count == 4 && refined.VisualDetail == expandedWorld.VisualDetail &&
                DispatchCount() == countBefore && production.SavedSummary(revised)!.Any(line => line.Contains("crossfade")),
                "one extension contains music, AI, world layout, animation, UI and performance with graphics unchanged");
            Console.WriteLine("TIMED_DEVELOPMENT_PASS create and upgrade, area briefs, repeated graphics, triangles, particles, content target and change log");
        }
        finally { await host.StopAsync(CancellationToken.None); }
    }

    async Task CheckCourses()
    {
        var entry = DemoGames.Find("voyage");
        var first = entry.Version();
        await library.SaveVersionAsync(first);
        Require(CourseUpgrade.Requested("improve visuals and add more content", entry.Game) &&
            CourseUpgrade.Requested("Create another voyage", entry.Game) &&
            CourseUpgrade.RequestedCount("Add three levels with snow", entry.Game) == 3 &&
            CourseUpgrade.RequestedCount("Extend the game to 6 levels", entry.Game) == 5 &&
            !CourseUpgrade.Requested("More detail, no new maps or courses", entry.Game) &&
            !CourseUpgrade.Requested("Don't add a course", entry.Game), "explicit and excluded course requests");
        var planned = await production.PlanUpgradeAsync("fake/model", "More content", first.Id, 3, 60, continuePolishing: true);
        Require(planned.Jobs.Count(job => job.Concept?.Directions?.AddCourse == true) == 1 &&
            planned.Jobs[0].Concept?.Directions?.AddCourse == true && DispatchCount() == 0, "one expansion across three passes");
        await host.StartAsync(timeout.Token);
        GameVersion second = first;
        GameVersion third = first;
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.MountUpgrade(first.Id);
                Require(page.HasInput("codex-course") && !page.Checked("codex-course"), "no forced courses");
                await page.Change("input", "codex-course", true, "onchange");
                await page.Click("Build local upgrade");
                second = (await studio.ReadAsync()).Versions.Single(v => v.ParentId == first.Id);
                var expanded = PrototypeGame.Read(second.Manifest);
                Require(expanded.Courses.SequenceEqual([PrototypeCourse.Capture(entry.Game)]) &&
                    page.Contains("Added Voyage 2") && page.Contains("brief glint") && !page.Contains("extra particles") && !page.Checked("codex-course") && DispatchCount() == 0,
                    $"local course and summary. {page.Text()}");
                var coverage = await studio.LastPlaytestAsync(second.Id, timeout.Token);
                Require(coverage?.Rounds.Select(r => r.Mode).SequenceEqual(["main", "course1", "starlight"]) == true &&
                    coverage.Rounds.All(r => r.Status == "win"), "old and new voyage playtest");
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("textarea", "codex-idea", "Add three levels with snow");
                await page.Preview();
                Require(!page.Disabled(Approve) && page.Contains("Add 3 playable courses"), $"course preview. {page.Text()}");
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Upgrade saved.") && page.Contains("Added 3 courses for 5 total") && DispatchCount() == 1,
                    $"expanded three courses from one call. {page.Text()}");
                third = (await studio.ReadAsync()).Versions.Single(v => v.ParentId == second.Id);
                var current = PrototypeGame.Read(third.Manifest);
                Require(current.Courses.Count == 4 && current.Courses.Take(2).SequenceEqual([PrototypeCourse.Capture(entry.Game), PrototypeCourse.Capture(expanded)]) &&
                    current.Weather == "snow" && !GamePolish.Baseline(third).Contains("previousCourses"), "old layouts stay local");
                var report = await studio.LastPlaytestAsync(third.Id, timeout.Token);
                Require(report?.Rounds.Count(r => r.Status == "win") >= 5 && report.Rounds.Length == 8, "every course and challenge");
                try
                {
                    var changed = current with { PreviousCourses = [current.Courses[0] with { Seed = 1 }, .. current.Courses.Skip(1)] };
                    GamePolish.Check(second, changed.ToJson(), current.Seed, addCourse: true, courses: 3);
                    throw new Exception("Corrupt course was accepted");
                }
                catch (InvalidDataException) { }
                foreach (var bad in new[]
                {
                    current with { PreviousCourses = [current.Courses[0] with { Weather = "invalid" }] },
                    current with { PreviousCourses = [current.Courses[1], current.Courses[0]] },
                    current with { PreviousCourses = [current.Courses[0] with { Edition = current.Edition }] },
                    current with { PreviousCourses = [] }
                })
                {
                    try { _ = bad.ToJson(); throw new Exception("Invalid course passed validation"); }
                    catch (InvalidDataException) { }
                }
            });
        }
        finally { await host.StopAsync(CancellationToken.None); }
        var database = new SqliteGameLibrary(Path.Combine(data, "courses-recovered.sqlite3"));
        await database.SaveVersionAsync(first);
        await database.SaveVersionAsync(second);
        using var recovery = CreateHost(database);
        await recovery.StartAsync(timeout.Token);
        try
        {
            await WaitForLibrary(database, 1);
            Require((await database.ReadAsync()).Versions.Any(v => v.Id == third.Id && v.Manifest == third.Manifest) &&
                DispatchCount() == 1, "restore expanded game without repeating the call");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        var history = Enumerable.Range(0, PrototypeGame.MaxPreviousCourses).Select(i =>
            PrototypeCourse.Capture(entry.Game) with { Seed = 370 + i, Edition = i, Target = 3 + i }).ToArray();
        var full = entry.Game with
        {
            Edition = history.Length, PreviousCourses = history,
            Design = entry.Game.Design with { Challenges = [.. PrototypeGame.Challenges] }
        };
        var complete = await PlaytestHistory.TestAllAsync(projectRoot, data,
            first with { Id = "full", Manifest = full.ToJson() }, timeout.Token);
        Require(complete.Rounds.Length == 16 && complete.Rounds.Take(9).All(r => r.Status == "win") &&
            (await PlaytestHistory.ReadAsync(data, full.ToJson(), timeout.Token))?.Rounds.Length == 16, "nine voyages plus every extra round");
        try { CourseUpgrade.RequireSpace(full); throw new Exception("Allowed an oversized course list"); }
        catch (ArgumentException) { }
        foreach (var demo in DemoGames.All.Skip(1))
        {
            var next = await GamePolish.BuildAsync(projectRoot, demo.Version(), 51121, null, null, timeout.Token,
                workspace: data, addCourse: true);
            var revised = PrototypeGame.Read(next);
            var coverage = await PlaytestHistory.ReadAsync(data, next, timeout.Token);
            Require(coverage?.Rounds.Length == 3 && coverage.Rounds.Take(2).All(r => r.Status == "win") &&
                revised.Courses.Single() == PrototypeCourse.Capture(demo.Game), "expanded " + demo.Key);
        }
        Console.WriteLine("COURSE_EXPANSION_PASS 4 games, 9 voyages, coverage, summaries, one dispatch, recovery, corruption");
    }

    // Exercise legacy service plans that Create no longer offers. The dashboard
    // observes the same running batch, including Stop and the final report.
    async Task StartFixturePlan(Dashboard observer, CodexBatchPlan plan)
    {
        await production.StartAsync(plan);
        await observer.Click("Refresh");
        Require(!observer.Disabled(Stop), $"the dashboard can stop the fixture plan. {observer.Text()}");
    }

    async Task CheckSeries()
    {
        foreach (var (brief, count, budget) in new[] { ("Ship", 1, 2), ("Ship", 2, 4), ("A single escape puzzle", 1, 3) })
        {
            try
            {
                await production.PlanAsync("fake/model", brief, count, budget, 60, continuePolishing: true);
                throw new Exception("Invalid series accepted");
            }
            catch (ArgumentException) { }
        }
        var preview = await production.PlanAsync("fake/model", "Ship", 1, 5, 60, effort: "high", continuePolishing: true);
        Require(preview.Jobs.Count == 3 && preview.Jobs.All(j => j.Repairs.Count == 2 &&
            j.Repairs.Prepend(j.Initial).All(p => p.Effort == "high")), "single shared repair allowance and model for all passes");
        var altered = preview.Jobs.ToArray();
        altered[1] = altered[1] with { Idea = "Different direction" };
        try
        {
            await production.StartAsync(preview with { Jobs = altered });
            throw new Exception("Altered series accepted");
        }
        catch (InvalidOperationException failure) when (failure.Message.Contains("differs from the preview")) { }
        Require(CountFiles("approved.json") == 0 && DispatchCount() == 0, "approval templates are checked before any dispatch");
        await host.StartAsync(timeout.Token);
        GameVersion[] completed = [];
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("select", "codex-effort", "high", "onchange");
                await page.Change("textarea", "codex-idea", "A ship in a squall");
                await page.Change("select", "codex-complexity", "3", "onchange");
                await page.Preview();
                Require(!page.Disabled(Approve) && !page.HasInput("codex-series") && !page.HasInput("codex-runs") &&
                    !page.Contains("Follow-up template"), "Create produces one version without a pass count");
                await page.Change("input", "codex-jobs", "2");
                Require(page.Disabled(Approve) && !page.HasInput("codex-series"), "each independent game has one first version");
                var series = await production.PlanAsync("fake/model", "A ship in a squall", 1, 6, 60,
                    monetization: true, complexity: 3, effort: "high", continuePolishing: true);
                await StartFixturePlan(page, series);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Saved to Library") && !page.HasInput("codex-series") && page.Meter() == 100 &&
                    page.Contains("What changed in") && DispatchCount() == 3, $"three saved passes and summaries. {page.Text()}");
            });

            async Task<GameVersion[]> Results() => (await library.ReadAsync()).Versions
                .Where(v => v.Id.StartsWith("codex-", StringComparison.Ordinal)).OrderBy(v => v.Created).ToArray();
            var first = await Results();
            var prompts = await File.ReadAllTextAsync(fixtureLog);
            Require(first.Length == 3 && first[0].ParentId is null && first[1].ParentId == first[0].Id &&
                first[2].ParentId == first[1].Id && first.All(v => v.GameId == first[0].GameId &&
                    GameOffers.Read(v.Manifest) == "rewarded") &&
                first.Select(v => PrototypeGame.Read(v.Manifest).Edition).SequenceEqual([0, 1, 2]) &&
                first.Select(v => PrototypeGame.Read(v.Manifest).Design.Pace).SequenceEqual([3, 2, 1]) &&
                PrototypeGame.Read(first[2].Manifest).BonusRounds.ToHashSet().SetEquals(["sprint", "storm"]),
                "successive parents, offers, mechanics and cumulative content");
            Require(!prompts.Contains("[verified gameplay") && first.Take(2).All(v => prompts.Contains(GamePolish.Baseline(v))) &&
                File.ReadAllLines(effortLog).SequenceEqual(["high", "high", "high"]), "dispatch binds only the prior verified settings");
            await using var upgrade = new Dashboard(host.Services);
            await upgrade.Dispatcher.InvokeAsync(async () =>
            {
                await upgrade.MountUpgrade(first[2].Id);
                await upgrade.Change("select", "codex-model", "fake/model", "onchange");
                await upgrade.Change("textarea", "codex-idea", "Series returning");
                Require(!upgrade.Checked("codex-series") && !upgrade.HasInput("codex-runs"), "three upgrade passes are opt in");
                await upgrade.Change("input", "codex-series", true, "onchange");
                await upgrade.Preview();
                Require(upgrade.Contains("1 game · 3 passes") && upgrade.Contains("[verified gameplay settings from pass 1]") &&
                    upgrade.Contains("[verified gameplay settings from pass 2]"), $"reviewed follow-up templates. {upgrade.Text()}");
                await upgrade.Change("input", "codex-series", false, "onchange");
                Require(upgrade.Disabled(Approve), "changing passes invalidates the plan");
                await upgrade.Preview();
                Require(!upgrade.Contains("Follow-up template"), "turning it off restores a single upgrade");
                await upgrade.Change("input", "codex-series", true, "onchange");
                await upgrade.Preview();
                await upgrade.Click(Approve);
                await WaitFor(() => upgrade.Disabled(Stop), upgrade);
                Require(upgrade.Contains("Upgrade saved.") && DispatchCount() == 6, $"latest upgrade automatically selected. {upgrade.Text()}");
            });
            var six = await Results();
            Require(six.Length == 6 && six.Skip(1).Select(v => v.ParentId).SequenceEqual(six.Take(5).Select(v => v.Id))
                && PrototypeGame.Read(six[5].Manifest).BonusRounds.ToHashSet().SetEquals(["sprint", "storm", "moonlight"]),
                "upgrade series extends all prior work");

            await page.Dispatcher.InvokeAsync(async () =>
            {
                var interrupted = await production.PlanAsync("fake/model", "Series interrupted. Gliding.", 1, 3, 60,
                    complexity: 3, continuePolishing: true);
                await StartFixturePlan(page, interrupted);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(!page.Contains("Saved to Library") && page.Contains("View saved version") && DispatchCount() == 8,
                    "a failed second pass retains the first version without sending the third");
            });
            completed = await Results();
            Require(completed.Length == 7 && CountFiles("*.dispatch.json") == 8, "one durable receipt for every attempted pass");
        }
        finally { await host.StopAsync(CancellationToken.None); }
        var restored = new SqliteGameLibrary(Path.Combine(data, "series-recovered.sqlite3"));
        using var recovery = CreateHost(restored);
        await recovery.StartAsync(timeout.Token);
        try
        {
            await WaitForLibrary(restored, 7);
            var recovered = (await restored.ReadAsync()).Versions;
            Require(DispatchCount() == 8 && completed.All(v => recovered.Any(copy => copy.Id == v.Id &&
                copy.ParentId == v.ParentId && copy.Manifest == v.Manifest)), "recover exact parents without repeating any calls");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        Console.WriteLine("POLISH_SERIES_PASS opt_in budget templates verified_parents preserve_content stop recovery");
    }

    async Task CheckRefinement()
    {
        await RefinementTests.SimulateAsync(timeout.Token);
        await RefinementTests.StorageAsync(new SqliteGameLibrary(Path.Combine(data, "race.db")), timeout.Token);
        var wins = new RefinementTests.Lab();
        var stopped = new RefinementTests.Lab { Pause = true };
        var unavailable = new RefinementTests.Lab { Break = true };
        comparisons.Enqueue(wins);
        comparisons.Enqueue(stopped);
        comparisons.Enqueue(unavailable);
        var boardPlan = await production.PlanAsync("fake/model", "Single escape puzzle in the glade", 1, 1, 30, complexity: 5);
        Require(!boardPlan.Refine && production.EstimateRefinement(boardPlan) is null, "board uses its own checks");
        var explicitPlan = await production.PlanAsync("fake/model", "Sailing", 1, 1, 1440, complexity: 5);
        try
        {
            await production.StartAsync(boardPlan with { Refine = true });
            throw new Exception("A puzzle acquired local prototype tuning after its preview.");
        }
        catch (InvalidOperationException failure) when (failure.Message.Contains("Ambitious prototype")) { }
        try
        {
            await production.StartAsync(explicitPlan with { Platform = GamePlatform.Web });
            throw new Exception("The target changed after the preview.");
        }
        catch (InvalidOperationException failure) when (failure.Message.Contains("platform changed")) { }
        Require(CountFiles("approved.json") == 0 && DispatchCount() == 0, "a changed target never reserves a CLI run");
        var journal = new GenerationTimings(data);
        for (int i = 0; i < 3; i++)
            journal.RecordTuning("sample-" + i, "3d", "mobile", "sail", TimeSpan.FromMinutes(100 + i));
        Require(production.EstimateRefinement(explicitPlan) is { Samples: 3, High.TotalHours: > 1 } &&
            production.EstimateRefinement(explicitPlan with { Platform = GamePlatform.Web }) is null,
            "only a known interaction with enough matching local observations receives a tuning estimate");
        await host.StartAsync(timeout.Token);
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("select", "codex-platform", "web", "onchange");
                await page.Change("textarea", "codex-idea", "Stacking");
                await page.Preview();
                Require(page.Contains("5/5 · Ambitious") && page.HasSelect("codex-development") &&
                    !page.HasInput("codex-runs") && !page.Contains("Extended local tuning"),
                    "quick creation uses one build and keeps the repair allowance automatic");
                await page.Change("select", "codex-development", "60", "onchange");
                Require(page.Disabled(Approve), "changing development time invalidates preview");
                await page.Preview();
                Require(page.Contains("60 minutes of development") && !page.HasInput("codex-time"),
                    "an hour of authoring has its own cutoff");
                await page.Change("select", "codex-complexity", "4", "onchange");
                await page.Preview();
                Require(page.Contains("60 minutes of development"), "changing complexity keeps the selected budget");
                await page.Change("select", "codex-complexity", "5", "onchange");
                await page.Change("select", "codex-development", "0", "onchange");
                await page.Change("input", "codex-time", "10");
                await page.Preview();
                Require(page.Contains("10 minute cutoff") && !page.Contains("60 minutes of development"), "quick build opts out");
                var stacking = await production.PlanAsync("fake/model", "Stacking", 1, 1, 10, complexity: 5, platform: "web");
                await StartFixturePlan(page, stacking);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Open refined demo") && page.Contains("Local tuning results") && page.Meter() == 100,
                    $"extra checkpoint saved. {page.Text()}");
                var versions = (await library.ReadAsync()).VisibleVersions;
                var saved = versions.Single(v => v.Id.StartsWith("refined-"));
                var pilot = versions.Single(v => v.Id == saved.ParentId);
                var revised = PrototypeGame.Read(saved.Manifest);
                Require(revised.Platform == "web" && revised.Design.Tuning is { Rate: not 100 } &&
                    PrototypeTuner.Apply(revised, PrototypeTuning.Neutral).ToJson() == pilot.Manifest &&
                    DispatchCount() == 1 && wins.Trials > 32 && wins.Frames == 0, "controls only and no extra calls");
                var polished = await studio.PolishAsync(saved.Id);
                Require(PrototypeGame.Read(polished.Manifest).Design.Tuning == revised.Design.Tuning,
                    "the next upgrade keeps the changes");

                var echo = await production.PlanAsync("fake/model", "Echo memory", 1, 1, 10, complexity: 5, platform: "web");
                await StartFixturePlan(page, echo);
                await stopped.Paused.Task.WaitAsync(TimeSpan.FromSeconds(35), timeout.Token);
                await WaitFor(() => page.Contains("The prototype is ready to play"), page);
                Require(page.Meter() is >= 25 and < 100 && !page.Disabled(Stop) && page.Contains("View saved version"),
                    "playable while simulations run");
                await page.Click(Stop);
                await stopped.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);
                Require(page.Contains("Local tuning stopped") && page.Contains("View saved version") && page.Disabled(Stop),
                    $"cancel kept the pilot. {page.Text()}");

                await StartFixturePlan(page, explicitPlan);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Saved to Library") && page.Contains("Kept the playable version") &&
                    (await library.ReadAsync()).Versions.Count(v => v.Id.StartsWith("refined-")) == 1 &&
                    (await library.ReadAsync()).Versions.Count(v => v.Id.StartsWith("codex-")) == 3 &&
                    DispatchCount() == 3 && comparisons.Count == 0, $"comparison failure preserved all pilots. {page.Text()}");
            });
        }
        finally { await host.StopAsync(CancellationToken.None); }
        using var recovery = CreateHost(library);
        await recovery.StartAsync(timeout.Token);
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(2400), timeout.Token);
            Require((await library.ReadAsync()).Versions.Count(v => v.Id.StartsWith("refined-")) == 1 &&
                DispatchCount() == 3 && !(await recovery.Services.GetRequiredService<CodexProduction>().ReadAsync()).IsActive,
                "restart does not send new requests or rerun a local refinement");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        Console.WriteLine("REFINEMENT_DASHBOARD_PASS plan, playable version, confirmed child, stop, failure, upgrade, restart");
    }

    async Task CheckPlatforms()
    {
        var baseline = await production.PlanAsync("fake/model", "", 1, 2, 60);
        Require(baseline.Platform == "mobile" && baseline.Jobs[0].Initial.Prompt.Contains("iPhone SE"), "mobile remains default");
        try { await production.PlanAsync("fake/model", "", 1, 2, 60, platform: "console"); throw new Exception("unknown target"); }
        catch (InvalidDataException) { }
        await host.StartAsync(timeout.Token);
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                Require(page.HasSelect("codex-platform") && page.Contains("Touch first"), "device selector");
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("textarea", "codex-idea", "Stacking");
                await page.Change("select", "codex-complexity", "2", "onchange");
                await page.Change("select", "codex-graphics-level", "6", "onchange");
                await page.Preview();
                Require(page.Contains("6 of 6") && page.Checked("codex-graphics") && page.Contains("60 minutes of development"),
                    "maximum graphics suggests an editable hour of graphics work");
                await page.Change("input", "codex-graphics", false, "onchange");
                await page.Preview();
                Require(!page.Disabled(Approve) && page.Contains("6 of 6") && page.HasInput("codex-time") &&
                    !page.Contains("Development session"), "Quick keeps maximum starting quality without a timed follow-up");
                await page.Change("select", "codex-development", "15", "onchange");
                await page.Preview();
                Require(page.Contains("15 minutes of development") && !page.HasInput("codex-time"),
                    "an explicit development window supplies its own cutoff");
                await page.Change("select", "codex-graphics-level", "2", "onchange");
                Require(page.Disabled(Approve), "a new graphics level needs a fresh preview");
                await page.Change("select", "codex-development", "0", "onchange");
                await page.Preview();
                await page.Change("select", "codex-platform", "web", "onchange");
                Require(page.Disabled(Approve), "a new platform needs a new preview");
                await page.Preview();
                Require(page.Contains("WebGL") && !page.Contains("Design for mobile first"), "browser preview");
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Saved to Library"), page.Text());
            });
            var demo = (await library.ReadAsync()).Versions.Single(v => v.Name == "Dawn stack");
            Require(PrototypeGame.Read(demo.Manifest) is { Platform: "web", VisualDetail: 2 }, "typed web manifest");
            await using var draft = new Dashboard(host.Services);
            await draft.Dispatcher.InvokeAsync(async () =>
            {
                await draft.MountUpgrade(demo.Id);
                Require(!draft.HasSelect("codex-platform") && draft.Contains("Web browser"), "upgrades keep the platform");
                await draft.Change("select", "codex-model", "fake/model", "onchange");
                await draft.Change("textarea", "codex-idea", "Improve the graphics");
                await draft.Change("input", "codex-graphics", true, "onchange");
                await draft.Preview();
                Require(draft.Contains("Graphics and effects · approved prompt") && !draft.Contains("Gameplay · approved prompt") &&
                    draft.Contains("Improve the graphics") && draft.Contains("60 minutes of development"), "graphics scope and duration are part of approval");
                await draft.Change("input", "codex-graphics-minutes", "30", "onchange");
                Require(draft.Disabled(Approve), "changing the amount invalidates the approval");
                await draft.Preview();
                Require(draft.Contains("30 minutes of development"), "the preview follows the edited duration");
                await draft.Change("input", "codex-graphics", false, "onchange");
                await draft.Preview();
                Require(!draft.HasInput("codex-graphics-minutes") && draft.Contains("Graphics pass"),
                    "the quick upgrade honors the written direction alone");
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                var polished = (await library.ReadAsync()).Versions.Single(v => v.ParentId == demo.Id);
                var previous = PrototypeGame.Read(demo.Manifest);
                var graphics = PrototypeGame.Read(polished.Manifest);
                Require(graphics is { Platform: "web", VisualDetail: 3 } && graphics.ArtStyle == previous.ArtStyle &&
                    graphics.Weather == previous.Weather && graphics.GameplayKey == previous.GameplayKey &&
                    UpgradeSummary.Describe(demo, polished).Any(line => line.Contains("Graphics pass 3")),
                    "directed graphics visibly advance even with an unchanged model response");
                var rejected = graphics with { Design = graphics.Design with { VisualDetail = null } };
                try
                {
                    GamePolish.Check(demo, rejected.ToJson(), rejected.Seed, graphics: true);
                    throw new Exception("accepted a graphics request with no rendering change");
                }
                catch (InvalidDataException) { }
                await draft.Change("textarea", "codex-idea", "Improve graphics with realistic lighting");
                await draft.Click("Build local upgrade");
                var local = (await library.ReadAsync()).Versions.Single(v => v.ParentId == polished.Id);
                Require(PrototypeGame.Read(local.Manifest) is { Platform: "web", VisualDetail: 4, ArtStyle: "natural" },
                    "local graphics uses the written request and builds on the prior pass");
                try
                {
                    var game = PrototypeGame.Read(local.Manifest);
                    GamePolish.Check(polished, (game with { Platform = "desktop" }).ToJson(), game.Seed);
                    throw new Exception("silently changed target");
                }
                catch (InvalidDataException) { }
            });
            var graphicsSource = (await library.ReadAsync()).Versions.Single(v => v.ParentId == demo.Id);
            var extended = await production.PlanUpgradeAsync("fake/model", "Improve controls", graphicsSource.Id, 1, 90,
                complexity: 5, sustained: true);
            Require(extended is { Refine: true, ResearchMinutes: 60 } && extended.Jobs.Count == 1, "an upgrade can approve an hour of local work");
            await using var deep = new Dashboard(host.Services);
            await deep.Dispatcher.InvokeAsync(async () =>
            {
                var latest = (await library.ReadAsync()).Versions.Single(v => v.ParentId == graphicsSource.Id);
                await deep.MountUpgrade(latest.Id);
                Require(deep.Contains("Upgrade design brief") && deep.Contains("Planning estimate"), "brief and estimate before model selection");
                await deep.Click("Substantial graphics upgrade");
                Require(deep.Checked("codex-graphics") && deep.HasInput("codex-graphics-minutes") &&
                    !deep.HasInput("codex-series"), "graphics preset selects one scoped upgrade");
                await deep.Change("select", "codex-model", "fake/model", "onchange");
                await deep.Preview();
                Require(deep.Contains("60 minutes of development") && deep.Contains("Graphics and effects · approved prompt") &&
                    deep.Contains("--effort xhigh") && !deep.Disabled(Approve), $"preview the graphics budget. {deep.Text()}");
                var before = DispatchCount();
                var legacy = await production.PlanUpgradeAsync("fake/model", "Substantially improve the graphics.",
                    graphicsSource.Id, 6, 180, complexity: 5, effort: "xhigh", continuePolishing: true);
                Require(legacy.Jobs.Count == 3 && legacy.Jobs[1].Initial.Prompt.Contains("Refine the lighting") &&
                    legacy.Effort == "xhigh", "legacy visual passes keep their effort and approved scope");
                await StartFixturePlan(deep, legacy);
                await WaitFor(() => deep.Disabled(Stop), deep);
                Require(DispatchCount() == before + 3 && deep.CompletedJobs() == 3, "deep graphics dispatches three reviewed passes");
                var versions = (await library.ReadAsync()).Versions;
                var parent = graphicsSource.Id;
                foreach (var detail in new[] { 4, 5, 6 })
                {
                    var version = versions.Single(v => v.ParentId == parent && v.Id.StartsWith("codex-"));
                    Require(PrototypeGame.Read(version.Manifest).VisualDetail == detail, "each approved pass increases rendered detail");
                    parent = version.Id;
                }
            });
            await using var desktop = new Dashboard(host.Services);
            await desktop.Dispatcher.InvokeAsync(async () =>
            {
                await desktop.Mount();
                await desktop.Change("select", "codex-model", "fake/model", "onchange");
                await desktop.Change("select", "codex-platform", "desktop", "onchange");
                await desktop.Change("textarea", "codex-idea", "Single escape puzzle in the glade");
                await desktop.Preview();
                Require(desktop.Contains("moderate detail") && desktop.Contains("Desktop / Steam"), "computer preview");
                await desktop.Click(Approve);
                await WaitFor(() => desktop.Disabled(Stop), desktop);
                Require(desktop.Contains("Saved to Library"), desktop.Text());
            });
            var puzzle = (await library.ReadAsync()).Versions.Single(v => v.Name == "Glade Runner");
            Require(OriginalGame.Read(puzzle.Manifest).Platform == "desktop", "desktop puzzle target");
            var log = await File.ReadAllTextAsync(fixtureLog);
            Require(log.Split("Target platform web.").Length == 6 && log.Contains("Target platform desktop.") &&
                !log.Contains("Design for mobile first"), "correct platform in every sent prompt");
        }
        finally { await host.StopAsync(CancellationToken.None); }
        var copy = new SqliteGameLibrary(Path.Combine(data, "recovered-targets.sqlite3"));
        await new Studio(copy, projectRoot, data, NullLogger<Studio>.Instance).InitializeAsync();
        using var recovery = CreateHost(copy);
        await recovery.StartAsync(timeout.Token);
        try
        {
            await WaitForLibrary(copy, 6);
            var recovered = (await copy.ReadAsync()).Versions.Where(v => v.Id.StartsWith("codex-")).ToArray();
            Require(recovered.Length == 6 && recovered.Count(v => GamePlatform.Read(v.Manifest) == "web") == 5 &&
                recovered.Count(v => GamePlatform.Read(v.Manifest) == "desktop") == 1 && DispatchCount() == 6,
                "recovery preserves both targets with no extra CLI runs");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        Console.WriteLine("PLATFORMS_PASS mobile default, web prototype, desktop puzzle, approvals, upgrades and restart");
    }

    async Task CheckPricing()
    {
        await host.StartAsync(timeout.Token);
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Change("textarea", "codex-idea", "Stacking");
                await page.Change("select", "codex-development", "0", "onchange");
                Require(!page.HasSelect("codex-pricing"), "no accidental pricing");
                await page.Change("input", "codex-monetization", true, "onchange");
                await page.Change("select", "codex-pricing", "adfree", "onchange");
                await page.Change("textarea", "codex-offer-brief", "End of round card.");
                await page.Preview();
                Require(page.Contains("one-time Remove Ads") && page.Contains("Restore purchases") &&
                    page.Contains("End of round card."), "review a removable ad");
                await page.Change("select", "codex-pricing", "paid", "onchange");
                Require(page.Disabled(Approve), "changing the store model invalidates the plan");
                await page.Preview();
                Require(page.Contains("Approved test model paid.") && !page.Contains("End of round card."), "no stale ad instructions");
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Paid download.") && !page.Checked("codex-monetization"),
                    $"full game, no offers. {page.Text()}");
            });

            var source = (await library.ReadAsync()).Versions.Single(v => v.Name == "Dawn stack");
            Require(GameOffers.Read(source.Manifest) == GameOffers.Paid, "upfront price saved");
            await using var draft = new Dashboard(host.Services);
            await draft.Dispatcher.InvokeAsync(async () =>
            {
                await draft.MountUpgrade(source.Id);
                Require(draft.Contains("Set the download price"), "previous store model selected");
                await draft.Change("select", "codex-model", "fake/model", "onchange");
                await draft.Change("select", "codex-pricing", "adfree", "onchange");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                var revised = (await library.ReadAsync()).VisibleVersions.Single(v => v.ParentId == source.Id);
                Require(GameOffers.Read(revised.Manifest) == GameOffers.RemoveAds &&
                    draft.Contains("Simulated ownership"), "one-time unlock saved and described");
                await draft.Click("Build local upgrade");
                var local = (await library.ReadAsync()).VisibleVersions.Single(v => v.ParentId == revised.Id);
                Require(GameOffers.Read(local.Manifest) == GameOffers.RemoveAds, "local polish keeps pricing");
                await draft.Change("input", "codex-monetization", false, "onchange");
                await draft.Click("Build local upgrade");
                var free = (await library.ReadAsync()).VisibleVersions.Single(v => v.ParentId == local.Id);
                Require(GameOffers.Read(free.Manifest) == GameOffers.Off && DispatchCount() == 2, "remove model for free");
                foreach (var v in new[] { source, revised })
                {
                    try { GameOffers.CheckApproval(v.Manifest, GameOffers.Automatic); throw new Exception("unapproved pricing"); }
                    catch (InvalidDataException) { }
                }
            });
            Console.WriteLine("PRICING_PASS explicit approval, free test, paid, remove ads, local retention, removal");
        }
        finally { await host.StopAsync(CancellationToken.None); }
    }

    async Task CheckAutomaticRecovery()
    {
        var pilot = await production.PlanAsync("fake/model", "", 1, 3, 60, continuePolishing: true);
        foreach (var mechanic in PrototypeGame.Mechanics)
        foreach (var dimension in new[] { "2d", "3d" })
        foreach (var complexity in Enumerable.Range(1, 5))
        {
            var scope = pilot.Jobs[0] with { Dimension = dimension, Complexity = complexity,
                Concept = pilot.Jobs[0].Concept! with { Mechanics = [mechanic] } };
            var design = PrototypeRecovery.Create(scope, [], "off") ?? throw new Exception("Recovery returned no design");
            var spec = PrototypeGame.Read(design.ToJson());
            Require(spec.Design.Mechanic == mechanic && spec.Dimension == dimension && spec.Cues.Count >= 2 &&
                spec.Complexity == complexity && spec.BonusRounds.Count == 0 &&
                GameAudience.RequiresOptIn(spec.GameId, spec.ToJson()) == (mechanic == "duel"),
                $"safe matching recovery for {dimension} {mechanic} {complexity}");
        }
        Console.WriteLine("LOCAL_RECIPES_PASS 14 interactions, 2 dimensions, 5 depths");
        await host.StartAsync(timeout.Token);
        var controlFile = Path.Combine(fixtureDirectory, "recovery-mode");
        async Task<GameVersion[]> Saved() => (await library.ReadAsync()).Versions
            .Where(v => v.Id.StartsWith("codex-", StringComparison.Ordinal)).OrderBy(v => v.Created).ToArray();
        try
        {
            await page.Dispatcher.InvokeAsync(async () =>
            {
                await page.Mount();
                await page.Change("select", "codex-model", "fake/model", "onchange");
                await page.Preview();
                Require(!page.HasInput("codex-series") && !page.HasInput("codex-runs") &&
                    page.Contains("Conditional repair 3") && !page.Contains("Conditional repair 4") &&
                    page.Contains(DesignHints.Slot) && page.Contains("Allowed repair hints"),
                    "one planned prototype has three automatic repairs");
                Require(page.Contains("finish this pass locally"), "approved fallback");
                await File.WriteAllTextAsync(controlFile, "unusable");
                var legacy = await production.PlanAsync("fake/model", "", 1, 3, 10080, monetization: true,
                    complexity: 5, continuePolishing: true, refine: false);
                Require(legacy.Jobs.All(job => job.Repairs.Count == 0), "the three-call legacy series has a hard cap");
                await StartFixturePlan(page, legacy);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Saved to Library") && page.Contains("finished the pass locally") && page.Meter() == 100,
                    $"local recovery with three calls. {page.Text()}");
                var saved = await Saved();
                Require(DispatchCount() == 3 && saved.Length == 3 && saved[0].ParentId is null &&
                    saved[1].ParentId == saved[0].Id && saved[2].ParentId == saved[1].Id && saved.All(v =>
                        v.GameId == saved[0].GameId && GameOffers.Read(v.Manifest) == "rewarded" &&
                        PrototypeGame.Read(v.Manifest).Complexity == 5) && CountFiles("*.local.json") == 3 &&
                    production.Estimate("fake/model", 5, "3d", "prototype").Samples == 0,
                    "exact three-call limit, trusted local series, retained test offer and no timing pollution");

                var passes = saved.Select(v => PrototypeGame.Read(v.Manifest)).ToArray();
                Require(passes.All(p => p.Seed == passes[0].Seed && p.Design.Target == passes[0].Design.Target &&
                    p.BonusRounds.Count == 0 && p.Courses.Count == 0 && p.Actions.SequenceEqual(passes[0].Actions) &&
                    p.Extras.SequenceEqual(passes[0].Extras) && p.PowerName == passes[0].PowerName),
                    "ambition refines one encounter and keeps content for upgrades");

                await page.Change("input", "codex-time", "60");
                await page.Change("select", "codex-complexity", "2", "onchange");
                await page.Change("textarea", "codex-idea", "Stacking. Local correction.");
                await File.WriteAllTextAsync(controlFile, "local-fix");
                await page.Preview();
                Require(!page.Contains("finish this pass locally"), "an explicit direction cannot be replaced with a default");
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Corrected locally") && DispatchCount() == 4 && CountFiles("*.corrected.json") == 1 &&
                    (await Saved()).Length == 4, $"local correction only. {page.Text()}");

                await page.Change("textarea", "codex-idea", "Echo memory. Owner's unique direction.");
                await File.WriteAllTextAsync(controlFile, "target");
                await page.Preview();
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                var prompts = await File.ReadAllTextAsync(fixtureLog);
                Require(page.Contains("Saved to Library") && DispatchCount() == 6 && (await Saved()).Length == 5 &&
                    prompts.Contains("Repair 1. The response did not match the data format.") &&
                    !prompts.Contains(DesignHints.Slot) && prompts.Split("Owner's unique direction.").Length == 3 &&
                    !prompts.Contains("PRIVATE_REJECTED_TEXT") && !page.Text().Contains("PRIVATE_REJECTED_TEXT"),
                    $"targeted recovery without sending arbitrary text. {page.Text()}");
                var repairFiles = Directory.GetFiles(data, "*.repair.dispatch.json", SearchOption.AllDirectories);
                var dispatch = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(repairFiles.Single())).RootElement;
                Require(dispatch.GetProperty("RepairIssue").GetString() == "Format" &&
                    dispatch.GetProperty("PreviewDigest").GetString() != dispatch.GetProperty("ApprovalDigest").GetString(),
                    "receipt links the preview template and bound repair");
                await File.WriteAllTextAsync(controlFile, "independent");
                await page.Change("select", "codex-mode", "variant", "onchange");
                await page.Change("select", "codex-first", "clockwork-rain", "onchange");
                await page.Change("input", "codex-jobs", "2");
                await page.Change("input", "codex-runs", "2");
                await page.Change("textarea", "codex-idea", "Two independent tests");
                await page.Preview();
                await page.Click(Approve);
                await WaitFor(() => page.Disabled(Stop), page);
                Require(page.Contains("Partially saved") && page.Contains("1 saved") && page.Contains("1 rejected") &&
                    (await Saved()).Length == 6 && CountFiles("*.dispatch.json") == 8 && DispatchCount() == 8,
                    $"next independent game keeps its run. {page.Text()}");
                Require(Directory.GetFiles(data, "*.json", SearchOption.AllDirectories)
                    .All(x => !File.ReadAllText(x).Contains("PRIVATE_REJECTED_TEXT")), "no discarded payload in receipts");
            });
            await using var draft = new Dashboard(host.Services);
            await draft.Dispatcher.InvokeAsync(async () =>
            {
                var old = (await Saved()).Single(v => v.Name == "Dawn stack");
                await draft.MountUpgrade(old.Id);
                await draft.Change("select", "codex-model", "fake/model", "onchange");
                await draft.Change("input", "codex-lock-feel", true, "onchange");
                await draft.Preview();
                await draft.Change("input", "codex-lock-look", true, "onchange");
                Require(draft.Disabled(Approve), "a new lock needs a fresh preview");
                await draft.Preview();
                Require(draft.Contains("Locked for this upgrade") && draft.Contains("Preserve pace") &&
                    draft.Contains("Preserve art style"), "both locks visible in preview");
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                var revised = (await Saved()).SingleOrDefault(v => v.ParentId == old.Id);
                Require(revised is not null && DispatchCount() == 9, $"locked polish. {draft.Text()}");
                var game = PrototypeGame.Read(revised!.Manifest);
                new PrototypeLocks(true, true).Check(PrototypeGame.Read(old.Manifest), game, false);
                Require(game.Design.Pace == 3 && game.BonusRounds.Count == 2, "locked feel retains pace and allows requested content");
            });
        }
        finally { await host.StopAsync(CancellationToken.None); }
        var fresh = new SqliteGameLibrary(Path.Combine(data, "recovered.sqlite3"));
        await new Studio(fresh, projectRoot, data, NullLogger<Studio>.Instance).InitializeAsync();
        using var recovery = CreateHost(fresh);
        await recovery.StartAsync(timeout.Token);
        try
        {
            await WaitForLibrary(fresh, 7);
            Require(DispatchCount() == 9, "a failed or recovered job is never sent after restart");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        Console.WriteLine("AUTOMATIC_RECOVERY_PASS local correction, 3-pass fallback, targeted prompts, independent games, restart");
    }

    async Task CheckAutomaticBatch()
    {
        await using var draft = new Dashboard(host.Services);
        await draft.Dispatcher.InvokeAsync(async () =>
        {
            await draft.Mount();
            Require(!draft.HasSelect("codex-effort"), "effort is model-specific");
            Require(draft.Checked("codex-3d") && draft.Contains("5/5 · Ambitious") && draft.HasSelect("codex-development"),
                "the creation form defaults to a 3D demo with optional timed work");
            await draft.Change("select", "codex-complexity", "2", "onchange");
            await draft.Change("select", "codex-model", "fake/model", "onchange");
            Require(draft.HasSelect("codex-effort") && draft.Contains("Model default (Medium)") &&
                draft.Contains("Extra high") && !draft.Contains("Ultra"), "only the selected model's choices appear");
            await draft.Preview();
            await draft.Change("select", "codex-effort", "high", "onchange");
            Require(draft.Disabled(Approve) && draft.Contains("Spend longer on design."), "effort invalidates the plan");
            await draft.Preview();
            Require(draft.Contains("--effort high") && draft.Contains("Approved reasoning effort high.") &&
                draft.Contains("60 minute cutoff") && !draft.HasInput("codex-runs"), "preview includes effort without escalating limits");
            await draft.Change("select", "codex-model", "fake/alternate", "onchange");
            Require(!draft.HasSelect("codex-effort") && draft.Disabled(Approve), "changing models clears effort");
            await draft.Change("select", "codex-model", "fake/model", "onchange");
            Require(draft.Checked("codex-3d") && draft.Contains("2/5 · Balanced") && draft.Contains("2–8 min"),
                "the creation form supports a quicker balanced 3D demo");
            await draft.Change("input", "codex-2d", "2d", "onchange");
            await draft.Preview();
            Require(draft.Contains("2D · Playable prototype") && !draft.Contains("--effort"),
                "the 2D choice remains explicit and model default omits the effort flag");
            await draft.Change("input", "codex-3d", "3d", "onchange");
            await draft.Change("select", "codex-complexity", "5", "onchange");
            await draft.Preview();
            Require(draft.Contains("3–25 min") && draft.Contains("Estimated time") &&
                draft.Contains("0 of 3 comparable saved passes") && draft.HasSelect("codex-development") &&
                !draft.HasInput("codex-series"), "an ambitious demo still starts as one version");
            await draft.Click("1 day");
            await draft.Preview();
            Require(draft.Contains("1440 minute cutoff"), "manual deadline");
            await draft.Click("Use suggested deadline");
            Require(draft.Disabled(Approve), "accepting a new deadline invalidates the plan");
            await draft.Preview();
            Require(draft.Contains("25 minute cutoff"), "the suggested deadline follows the upper planning estimate");
            await draft.Click("1 hour");
            await draft.Change("select", "codex-complexity", "4", "onchange");
            await draft.Preview();
            Require(draft.Contains("3–18 min") && draft.Contains("60 minute cutoff"),
                "changing complexity preserves an explicit preset");
            await draft.Change("input", "codex-jobs", "4");
            Require(!draft.Checked("codex-mature"), "family-friendly is default");
            await draft.Change("textarea", "codex-idea", "Fighting");
            await draft.Preview();
            Require(draft.Disabled(Approve) && draft.Contains("Family-friendly mode excludes"), "opt in required");
            await draft.Change("input", "codex-mature", true, "onchange");
            await draft.Preview();
            Require(!draft.Disabled(Approve) && draft.Contains("Mature themes allowed"), "explicit one-batch approval");
            await draft.Change("input", "codex-mature", false, "onchange");
            Require(draft.Disabled(Approve), "changing audience invalidates the plan");
            await draft.Change("textarea", "codex-idea", "");
            await draft.Change("select", "codex-development", "0", "onchange");
            await draft.Click("1 day");
            await draft.Preview();
            Require(draft.Contains("1440 minute cutoff") && draft.Contains("86400 seconds"), "daily limit spans one day");
            await draft.Click("7 days");
            Require(draft.Disabled(Approve), "changing time invalidates an earlier preview");
            var before = DispatchCount();
            await draft.Preview();
            var suggestions = draft.StudioIdeas();
            Require(suggestions.Distinct().Count() == 4 && draft.Contains("Playable prototype") &&
                !draft.HasSelect("codex-format") && !draft.HasSelect("codex-length") && DispatchCount() == before,
                "four free brainstorm previews without a genre or length selection");
            await draft.Click(Approve);
            Require(draft.Meter() is > 0 and < 100 && draft.Contains("6d ") &&
                draft.Contains("no extra Codex calls"), "estimated progress at approval and a multi-day countdown");
            await WaitFor(() => draft.Disabled(Stop), draft);
            Require(draft.Meter() == 100, "dashboard only shows 100 after publishing");
            Require(draft.CompletedJobs() == 4 && DispatchCount() == before + 4,
                $"four independently brainstormed games in four calls. {draft.Text()}");
            var versions = (await library.ReadAsync()).Versions.Where(v => PrototypeGame.IsId(v.GameId)).ToArray();
            var games = versions.Select(v => PrototypeGame.Read(v.Manifest)).ToArray();
            Require(games.Length == 4 && games.Select(game => game.Design.Mechanic).Distinct().Count() == 4 &&
                games.All(game => game.Edition == 0 && game.Design.Complexity == 4 && game.Dimension == "3d") &&
                versions.All(v => v.ParentId is null && GameCampaign.Count(v.Manifest) == 1),
                "four distinct playable first prototypes have independent roots");
            Require(production.Estimate("fake/model", 4, "3d", "prototype") is { Samples: 4, Calibrated: true, DesignSeconds: > 0 }
                && production.Estimate("fake/model", 4, "2d", "prototype").Samples == 0, "saved passes calibrate only comparable work");
            Require(games.All(game => game.PowerName == "guard" && game.ActiveRules.Count == 4),
                "each playable prototype combines a power with multiple mechanics");
            var sample = games[0];
            var legacy = (sample with { Design = sample.Design with { Complexity = null } }).ToJson();
            Require(!legacy.Contains("complexity") && PrototypeGame.Read(legacy).Complexity == 2,
                "older prototypes keep their serialized shape and get the default complexity");
            foreach (var level in new[] { 0, 6 })
            {
                try
                {
                    (sample with { Design = sample.Design with { Complexity = level } }).ToJson();
                    throw new Exception("Invalid saved complexity accepted");
                }
                catch (InvalidDataException) { }
            }
            var automaticTest = await studio.LastPlaytestAsync(versions[0].Id, timeout.Token);
            Require(automaticTest?.Rounds is [{ Mode: "main" }, { Mode: "starlight" }],
                "prototype automatically tested through the final and hidden rounds");
            var manualTest = await studio.RunPlaytestAsync(versions[0].Id, timeout.Token);
            Require(manualTest.Rounds.SequenceEqual(automaticTest!.Rounds) && DispatchCount() == before + 4,
                "repeatable automated player uses zero Codex calls");
            var reversed = sample with { Design = sample.Design with { Rules = sample.ActiveRules.Reverse().ToArray() } };
            Require(sample.GameplayKey == reversed.GameplayKey, "reordering the same rules is not a new game");
            foreach (string[] invalid in new string[][] { ["combo"], ["combo", "combo"], ["combo", "invented"] })
            {
                try
                {
                    (sample with { Design = sample.Design with { Rules = invalid } }).ToJson();
                    throw new Exception("Invalid prototype rules accepted");
                }
                catch (InvalidDataException) { }
            }
            var unseen = await production.PlanAsync("fake/model", "", 2, 2, 10);
            Require(!unseen.Jobs.SelectMany(job => job.Mechanics!).Intersect(games.Select(game => game.Design.Mechanic)).Any(),
                "another batch prioritizes unseen 3D interactions");
            var next = await production.PlanAsync("fake/model", "", 4, 4, 10);
            var choices = next.Jobs.SelectMany(job => job.Mechanics!).ToArray();
            Require(choices.Distinct().Count() >= 4 && !choices.Intersect(games.Select(g => g.Design.Mechanic)).Any() &&
                !choices.Select(m => PrototypeObjectives.Group(m, "3d")).Intersect(games.Select(PrototypeObjectives.Group)).Any(),
                "the next four brainstorms prioritize fresh player objectives");
            await CheckPolishAndTrash(versions[0]);
            await CheckBugFix(versions[0]);
            // The original tab also observed the fix dispatched by the report tab.
            await WaitFor(() => draft.Disabled(Stop), draft);
            if (focused)
            {
                await draft.Change("input", "codex-jobs", "1");
                await draft.Change("select", "codex-complexity", "2", "onchange");
                await draft.Change("input", "codex-3d", "3d", "onchange");
                await draft.Change("textarea", "codex-idea", "Single escape puzzle in the glade");
                await draft.Preview();
                Require(!draft.Disabled(Approve), $"ready for explicit puzzle. {draft.Text()}");
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                Require(draft.CompletedJobs() == 1, "an explicit board request still works");
                var puzzle = (await library.ReadAsync()).Versions.Single(v => OriginalGame.IsId(v.GameId));
                await CheckUpgrades(puzzle, (await library.ReadAsync()).Versions.First(v => v.GameId == "tidal-post"));
                await CheckOptionalLevels(puzzle);
                var total = (await library.ReadAsync()).Versions.Count;
                var runs = DispatchCount();
                await draft.Change("textarea", "codex-idea", "Adventure. Unexpected unsafe result");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                Require((await library.ReadAsync()).Versions.Count == total && DispatchCount() == runs + 4 &&
                    draft.Contains("violated the family-friendly setting"), $"reject unexpected combat before saving. {draft.Text()}");
                runs = DispatchCount();
                await draft.Change("input", "codex-mature", true, "onchange");
                await draft.Change("textarea", "codex-idea", "Fighting. Opt-in action fixture");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                var duel = (await library.ReadAsync()).Versions.Single(v => v.Name == "Duel at Daybreak");
                Require(!draft.Checked("codex-mature") && PrototypeGame.Read(duel.Manifest).Design.Mechanic == "duel" && GameAudience.RequiresOptIn(duel.GameId, duel.Manifest),
                    "opt-in permits combat once, never leaks into the following brief");
                try
                {
                    await studio.PolishAsync(duel.Id);
                    throw new Exception("Polishing a restricted game needs a separate opt-in");
                }
                catch (InvalidOperationException failure) when (failure.Message.Contains("mature")) { }
                Require(!draft.Checked("codex-monetization"), "no monetization by default");
                await draft.Change("input", "codex-monetization", true, "onchange");
                await draft.Change("textarea", "codex-offer-brief", "Try a shield upgrade at the end.");
                await draft.Change("textarea", "codex-idea", "RPG with liquid simulation");
                await draft.Preview();
                Require(draft.Contains("Try a shield upgrade at the end.") && draft.Contains("Free test only"),
                    "offer direction and expected model are visible");
                await draft.Change("textarea", "codex-offer-brief", "");
                Require(draft.Disabled(Approve), "changing the model direction invalidates approval");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Contains("AI estimate for this design step"), draft);
                Require(draft.Contains("Refining visual effects and readability") && draft.Meter() == 44 &&
                    !draft.Contains("SENSITIVE_RAW_STATUS"), "view shows a bounded same-run status during a split event");
                await WaitFor(() => draft.Disabled(Stop), draft);
                var rpg = (await library.ReadAsync()).Versions.Single(v => v.Name == "Glasswake");
                Require(draft.Meter() == 100 && DispatchCount() == runs + 2 && !GameAudience.RequiresOptIn(rpg.GameId, rpg.Manifest) &&
                    PrototypeGame.Read(rpg.Manifest).Extras.Contains("inventory"), "family RPG from one CLI dispatch");
                if (Environment.GetEnvironmentVariable("DESAV_TEST_BLENDER") == "1")
                    Require(PrototypeGame.Read(rpg.Manifest).Mesh is { Indices.Length: > 0 } && draft.Contains("custom bot"),
                        "Blender generated and embedded a real 3D hero for the approved game");
                Require(GameOffers.Read(rpg.Manifest) == "rewarded" && !draft.Checked("codex-monetization") &&
                    draft.Contains("optional rewarded clip") && draft.Contains("No billing or live ads"),
                    "actual AI-selected placement reported and default reset");
                await draft.Change("textarea", "codex-idea", "Unauthorized placement fixture");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                Require((await library.ReadAsync()).Versions.Count == total + 2 && DispatchCount() == runs + 6,
                    "an unauthorized test placement cannot add a game");
                await draft.Change("textarea", "codex-idea", "Stacking. Model overrides complexity");
                await draft.Preview();
                await draft.Click(Approve);
                await WaitFor(() => draft.Disabled(Stop), draft);
                Require((await library.ReadAsync()).Versions.Count == total + 2 && DispatchCount() == runs + 10 &&
                    production.Estimate("fake/model", 2, "3d", "prototype").Samples == 2,
                    "the model cannot change the approved level and rejected outputs never train timing estimates");
                await CheckOfferUpgrade(rpg);
                Console.WriteLine("AUDIENCE_PROGRESS_PASS unsafe output, isolated choice, same-run updates, no extra calls, RPG and liquids");
            }
        });
    }

    async Task CheckOfferUpgrade(GameVersion source)
    {
        await using var draft = new Dashboard(host.Services);
        await draft.Dispatcher.InvokeAsync(async () =>
        {
            await draft.MountUpgrade(source.Id);
            var prior = DispatchCount();
            Require(draft.Checked("codex-monetization"), "selected version supplies the current model");
            await draft.Change("select", "codex-model", "fake/model", "onchange");
            await draft.Change("textarea", "codex-offer-brief", "Offer a shield upgrade.");
            await draft.Preview();
            await draft.Click(Approve);
            await WaitFor(() => draft.Disabled(Stop), draft);
            var updated = (await library.ReadAsync()).Versions.Single(v => v.ParentId == source.Id);
            Require(GameOffers.Read(updated.Manifest) == "upgrade" && draft.Contains("starting shield") &&
                draft.Checked("codex-monetization"), "specified model, new version and final description agree");
            await draft.Change("input", "codex-monetization", false, "onchange");
            Require(draft.Contains("removes the test offer"), "clear removal intent");
            await draft.Click("Build local upgrade");
            var free = (await library.ReadAsync()).Versions.Single(v => v.ParentId == updated.Id);
            Require(GameOffers.Read(free.Manifest) == "off" && draft.Contains("Removed all test monetization") &&
                GameOffers.Read(source.Manifest) == "rewarded" && DispatchCount() == prior + 1,
                "free local removal preserves earlier offers without another dispatch");
            Console.WriteLine("OFFER_SETTINGS_PASS opt-in auto request brief summary change rejection removal");
        });
    }

    async Task CheckPolishAndTrash(GameVersion root)
    {
        await using var draft = new Dashboard(host.Services);
        await draft.Dispatcher.InvokeAsync(async () =>
        {
            await draft.MountUpgrade(root.Id);
            Require(!draft.HasSelect("upgrade-length") && draft.Contains("Build local upgrade"), "no length setting");
            await draft.Change("select", "codex-complexity", "1", "onchange");
            Require(draft.Contains("4/5 · Immersive"), "upgrades cannot lower the source complexity");
            await draft.Change("select", "codex-complexity", "5", "onchange");
            await draft.Change("select", "codex-development", "0", "onchange");
            var before = DispatchCount();
            await draft.Click("Build local upgrade");
            var first = (await library.ReadAsync()).Versions.Single(v => v.ParentId == root.Id);
            await draft.Click("Build local upgrade");
            var second = (await library.ReadAsync()).Versions.Single(v => v.ParentId == first.Id);
            var coverage = await studio.LastPlaytestAsync(second.Id, timeout.Token);
            Require(coverage?.Rounds.Length == PrototypeGame.Read(second.Manifest).BonusRounds.Count + 2 &&
                draft.Contains("What changed") && draft.Contains("challenge"), "repeat upgrade summary with round report");
            Require(PrototypeGame.Read(first.Manifest) is { Edition: 1, Complexity: 5 } &&
                PrototypeGame.Read(second.Manifest) is { Edition: 2, Complexity: 5 } &&
                DispatchCount() == before, "repeat local polish builds on the latest saved pass without extra calls");
            var plan = await production.PlanUpgradeAsync("fake/model", "Adjust pace", second.Id, 2, 60, complexity: 1);
            Require(plan.Jobs.Single().Complexity == 5 && plan.Jobs.Single().Repairs.Single().Prompt.Contains("Approved complexity 5/5"),
                "the service independently preserves a higher source level on upgrades and repairs");
            await draft.Change("select", "codex-model", "fake/model", "onchange");
            await draft.Change("select", "codex-effort", "high", "onchange");
            await draft.Change("textarea", "codex-idea", "Make the controls more forgiving");
            await draft.Preview();
            Require(draft.Contains("Polish the selected game") && draft.Contains("more forgiving"), "exact polish brief");
            await draft.Click(Approve);
            await WaitFor(() => draft.Disabled(Stop), draft);
            Require(draft.CompletedJobs() == 1 && DispatchCount() == before + 1, $"approved polish. {draft.Text()}");
            Require(File.ReadAllLines(effortLog).Last() == "high" && !draft.Contains("Spend longer on design.") &&
                production.Estimate("fake/model", 5, "3d", "polish", effort: "high").Samples == 1 &&
                production.Estimate("fake/model", 5, "3d", "polish").Samples == 0,
                "reasoning applies to this upgrade only and timing history separates the chosen effort");
            var third = (await library.ReadAsync()).Versions.Single(v => v.ParentId == second.Id);
            var revised = PrototypeGame.Read(third.Manifest);
            Require(revised.Edition == 3 && revised.Complexity == 5 && revised.Design.Title == root.Name && revised.Design.Pace == 1 &&
                revised.GameplayKey == PrototypeGame.Read(root.Manifest).GameplayKey,
                "three upgrades preserve title and interaction without adding levels");
        });
        await using var card = new Dashboard(host.Services);
        await card.Dispatcher.InvokeAsync(async () =>
        {
            await card.MountLibrary(root.Id);
            Require(card.Contains("Play this game") && card.Contains("Upgrade game") && card.Contains("Guard") &&
                card.Contains("Active rules"), "prototype actions, power and rules");
            await card.Click("Delete game");
            await card.Click("Cancel");
            Require(!(await library.ReadAsync()).DeletedGameIds.Contains(root.GameId), "cancel is safe");
            await card.Click("Delete game");
            await card.Click("Confirm delete");
            var hidden = await new SqliteGameLibrary(Path.Combine(data, "library.sqlite3")).ReadAsync();
            Require(hidden.VisibleVersions.All(v => v.GameId != root.GameId) &&
                hidden.Versions.Count(v => v.GameId == root.GameId) == 4, "Trash retains every version across restart");
            await card.Click("Restore to Library");
            Require((await library.ReadAsync()).VisibleVersions.Contains(root), "complete history restored");
        });
    }

    async Task CheckBugFix(GameVersion source)
    {
        await using var libraryCard = new Dashboard(host.Services);
        await libraryCard.Dispatcher.InvokeAsync(async () =>
        {
            await libraryCard.MountLibrary(source.Id);
            await libraryCard.Click("Pin as preferred");
            Require((await library.ReadAsync()).PreferredVersionIds[source.GameId] == source.Id,
                "pin the good version without removing newer passes");
        });
        var calls = DispatchCount();
        await using var reportPanel = new Dashboard(host.Services);
        await reportPanel.Dispatcher.InvokeAsync(async () =>
        {
            await reportPanel.MountBugs(source, await library.ReadAsync());
            await reportPanel.Click("Fix a bug");
            await reportPanel.Change("textarea", "bug-actual", "Opening pace is too quick.");
            await reportPanel.Change("textarea", "bug-expected", "Use pace two on the same route.");
            await reportPanel.Change("textarea", "bug-steps", "Start, then reverse direction.");
            await reportPanel.Preview();
            Require(reportPanel.Contains("Bug report saved") && DispatchCount() == calls,
                "saving a local report does not dispatch");
        });
        var report = (await library.ReadAsync()).BugReports.Single(b => b.SourceVersionId == source.Id);
        await using var repair = new Dashboard(host.Services);
        await repair.Dispatcher.InvokeAsync(async () =>
        {
            await repair.MountUpgrade(source.Id, report.Id);
            Require(repair.Contains("Fix a bug") && repair.Contains(report.Expected) && !repair.HasSelect("codex-complexity") &&
                !repair.Contains("Build local upgrade"), "the fix workflow shows the report and keeps its source");
            await repair.Change("select", "codex-model", "fake/model", "onchange");
            await repair.Preview();
            Require(repair.Contains("Bug fix only.") && repair.Contains(report.Steps) && DispatchCount() == calls,
                "fix preview contains exact report and no dispatch");
            await repair.Click(Approve);
            await WaitFor(() => repair.Disabled(Stop), repair);
            Require(repair.CompletedJobs() == 1 && DispatchCount() == calls + 1, $"single proposed fix. {repair.Text()}");
        });
        var after = await library.ReadAsync();
        var linked = after.BugReports.Single(r => r.Id == report.Id);
        var candidate = after.Versions.Single(v => v.Id == linked.CandidateVersionId);
        var game = PrototypeGame.Read(candidate.Manifest);
        var original = PrototypeGame.Read(source.Manifest);
        Require(linked.Status == "Retest" && candidate.ParentId == source.Id && game.Seed == original.Seed &&
            game.Design.Complexity == original.Design.Complexity &&
            game.Edition == original.Edition && game.Design.Pace == 2 && after.Versions.Contains(source) &&
            after.PreferredVersionIds[source.GameId] == source.Id, "candidate preserves original seed, pin, version and requires retest");
        await using var compare = new Dashboard(host.Services);
        await compare.Dispatcher.InvokeAsync(async () =>
        {
            await compare.MountLibrary(candidate.Id);
            Require(compare.Contains("Switch to preferred") && compare.Contains("Compare with preferred"),
                "compare a proposed fix with the good version");
            await compare.Click("Switch to preferred");
            Require(!compare.Contains("Switch to preferred"), "revert selection without losing either version");
        });
        await using var resultPanel = new Dashboard(host.Services);
        await resultPanel.Dispatcher.InvokeAsync(async () =>
        {
            await resultPanel.MountBugs(candidate, after);
            await resultPanel.Click("Fixed");
            Require((await library.ReadAsync()).BugReports.Single(r => r.Id == report.Id).Status == "Fixed",
                "only an explicit retest marks a report fixed");
        });
        Console.WriteLine("BUG_FIX_PASS same_seed preserved_source pin compare retest");
    }

    async Task CheckOptionalLevels(GameVersion source)
    {
        Require(GameUpgrade.RequestedTotal(source, "better graphics, no new levels") is null &&
            GameUpgrade.RequestedTotal(source, "add two more levels") == 3 &&
            GameUpgrade.RequestedTotal(source, "extend to 6 levels") == 6 &&
            GameUpgrade.RequestedTotal(source, "more content and improve level graphics") is null,
            "freeform scope adds levels only when requested");
        await using var expand = new Dashboard(host.Services);
        await expand.Dispatcher.InvokeAsync(async () =>
        {
            await expand.MountUpgrade(source.Id);
            await expand.Change("select", "codex-model", "fake/model", "onchange");
            await expand.Change("textarea", "codex-idea", "Add one more level with new graphics.");
            await expand.Preview();
            Require(expand.Contains("Extend to 2 levels") && !expand.HasSelect("upgrade-length"), "explicit expansion preview");
            await expand.Click(Approve);
            await WaitFor(() => expand.Disabled(Stop), expand);
            Require(expand.CompletedJobs() == 1, $"one requested addition. {expand.Text()}");
            var child = (await library.ReadAsync()).Versions.Single(v => v.ParentId == source.Id &&
                v.Id.StartsWith("codex-") && GameCampaign.Count(v.Manifest) == 2);
            Require(OriginalGame.Read(child.Manifest).View == OriginalGame.Read(source.Manifest).View, "expansion preserves presentation");
        });
        Console.WriteLine("OPTIONAL_LEVELS_PASS no_selector explicit_addition");
    }

    async Task CheckFormats(GameVersion puzzle)
    {
        var before = DispatchCount();
        await using var forms = new Dashboard(host.Services);
        await forms.Dispatcher.InvokeAsync(async () =>
        {
            await forms.Mount();
            Require(!forms.HasSelect("codex-format") && !forms.HasSelect("codex-length") &&
                forms.Checked("codex-3d"), "new games default to 3D without a genre or length selector");
            await forms.Change("select", "codex-model", "fake/model", "onchange");
            await forms.Change("input", "codex-3d", "3d", "onchange");
            await forms.Change("select", "codex-complexity", "2", "onchange");
            await forms.Change("textarea", "codex-idea", "4-level collection puzzle. Labyrinth test");
            await forms.Preview();
            Require(forms.Contains("3D · Single puzzle") && forms.Contains("60 minute cutoff"), "preview starts small");
            await forms.Click(Approve);
            await WaitFor(() => forms.Disabled(Stop), forms);
            var board = (await library.ReadAsync()).Versions.Single(v => v.Name == "Stone Path");
            Require(GameCampaign.Count(board.Manifest) == 1 && OriginalGame.Read(board.Manifest).View == "3D" &&
                OriginalGame.Read(board.Manifest).Design.Board[0] != "@#...*", "one locally repaired 3D prototype");
            await forms.Change("textarea", "codex-idea", "Endless arcade. Arcade test");
            Require(!forms.HasInput("codex-runs"), "Create sets its own repair allowance");
            try
            {
                await production.PlanAsync("fake/model", "Endless arcade. Arcade test", 1, 21, 60);
                throw new Exception("Unlimited repair budget accepted");
            }
            catch (ArgumentException) { }
            await forms.Change("select", "codex-effort", "xhigh", "onchange");
            await forms.Preview();
            Require(forms.Contains("3D · Endless score chase") && forms.Contains("Conditional repair 3") &&
                !forms.Contains("Conditional repair 4"), "exact approved repair prompts");
            var retries = await production.PlanAsync("fake/model", "Endless arcade. Arcade test", 1, 8, 60, effort: "xhigh");
            Require(retries.Jobs.Single().Repairs.Count == 7, "the service accepts a bounded custom repair budget");
            await StartFixturePlan(forms, retries);
            await WaitFor(() => forms.Disabled(Stop), forms);
            Require(forms.CompletedJobs() == 1 && DispatchCount() == before + 6, "repairs stop on first success");
            Require(File.ReadAllLines(effortLog).Skip(before).SequenceEqual(["default", "xhigh", "xhigh", "xhigh", "xhigh", "xhigh"]) &&
                production.Estimate("fake/model", 2, "3d", "endless", effort: "xhigh").Samples == 1,
                "the CLI receives the approved effort on every repair and only the verified result trains estimates");
            var arena = (await library.ReadAsync()).Versions.Single(v => v.Name == "Reef Sprint");
            var local = await studio.PolishAsync(arena.Id);
            Require(OriginalGame.Read(local.Manifest).Endless && GameCampaign.Count(local.Manifest) == 1,
                "an endless game stays endless");
        });

        // A fork in the old maze forces a return through the previous square. Reinstating
        // trail must also repair the layout and leave the old saved version playable.
        var opening = OriginalGame.Read(puzzle.Manifest);
        var walk = opening with { Seed = 973, Design = opening.Design with { Goal = "collect", Movement = "walk",
            Board = ["*@..*", "#####", ".....", "....."] } };
        var legacy = new GameVersion("legacy-mixed", puzzle.GameId, "Legacy", GameCampaign.Append(puzzle.Manifest, walk.ToJson()),
            puzzle.Id, DateTimeOffset.UtcNow);
        await library.SaveVersionAsync(legacy);
        await using var oldCard = new Dashboard(host.Services);
        await oldCard.Dispatcher.InvokeAsync(async () =>
        {
            await oldCard.MountLibrary(legacy.Id);
            Require(oldCard.Contains("Mixed movement rules"), "old movement changes are detected");
            await oldCard.Click("Repair movement for free");
            var after = (await library.ReadAsync()).Versions;
            var child = after.Single(v => v.ParentId == legacy.Id);
            Require(!oldCard.Contains("Mixed movement rules") && !GameUpgrade.HasMovementChanges(child) &&
                !OriginalGame.Read(child.Manifest).Design.Board.SequenceEqual(walk.Design.Board) &&
                after.Single(v => v.Id == legacy.Id).Manifest == legacy.Manifest && DispatchCount() == before + 6,
                "repairing movement keeps the original and never spends a CLI call");
        });
    }

    async Task CheckUpgrades(GameVersion puzzle, GameVersion variant)
    {
        using var cancel = new CancellationTokenSource();
        var before = (await library.ReadAsync()).Versions.Count;
        try
        {
            await studio.PolishAsync(puzzle.Id, _ => cancel.Cancel(), cancel.Token);
            throw new Exception("A cancelled polish pass succeeded.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Require((await library.ReadAsync()).Versions.Count == before, "cancellation leaves no partial polish");
        foreach (var source in new[] { puzzle, variant })
        {
            var next = await studio.PolishAsync(source.Id);
            Require(next.ParentId == source.Id && next.GameId == source.GameId &&
                GameCampaign.Count(next.Manifest) == GameCampaign.Count(source.Manifest) &&
                (await library.ReadAsync()).Versions.Single(v => v.Id == source.Id).Manifest == source.Manifest,
                "legacy puzzle or built-in polish preserves parent and length");
        }

        // Even a full legacy campaign can be polished without changing any prior stage.
        var campaign = puzzle.Manifest;
        var opening = OriginalGame.Read(puzzle.Manifest);
        for (int i = 1; i < GameCampaign.Limit; i++)
        {
            var rows = new[] { "@...E", ".....", ".....", "....." };
            int row = 1 + (i - 1) / 5;
            rows[row] = rows[row].Remove((i - 1) % 5, 1).Insert((i - 1) % 5, "#");
            campaign = GameCampaign.Append(campaign, (opening with { Seed = i, Design = opening.Design with { Board = rows } }).ToJson());
        }
        var full = new GameVersion("legacy-full", puzzle.GameId, "Full", campaign, puzzle.Id, DateTimeOffset.UtcNow);
        await library.SaveVersionAsync(full);
        var polished = await studio.PolishAsync(full.Id);
        Require(GameCampaign.Count(polished.Manifest) == GameCampaign.Limit && polished.ParentId == full.Id,
            "a full legacy campaign can still receive polish");
    }

    IHost CreateHost(IGameLibrary store)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new LocalResourceProbe(data));
        builder.Services.AddSingleton<IStudio>(new Studio(store, projectRoot, data, NullLogger<Studio>.Instance));
        builder.Logging.AddSimpleConsole(options => options.SingleLine = true);
        if (refinementOnly) builder.Services.AddSingleton<Func<IPrototypeLab>>(() => comparisons.Dequeue());
        CodexProduction.Register(builder.Services, projectRoot, data, cache);
        return builder.Build();
    }

    int CountFiles(string pattern) => Directory.GetFiles(data, pattern, SearchOption.AllDirectories).Length;

    int DispatchCount() => File.Exists(dispatchLog) ? File.ReadAllLines(dispatchLog).Length : 0;

    async Task AssertDispatchFailure(string brief, int jobs, int budget, int attempts, string message)
    {
        var priorReceipts = CountFiles("*.dispatch.json");
        var priorDispatches = DispatchCount();
        await page.Change("select", "codex-first", "clockwork-rain", "onchange");
        await page.Change("input", "codex-jobs", jobs.ToString());
        await page.Change("input", "codex-runs", budget.ToString());
        await page.Change("textarea", "codex-idea", brief);
        await page.Preview();
        await page.Click(Approve);
        Require(page.Contains("Batch approved."), $"failure fixture starts: {brief}");
        await WaitFor(() => page.Disabled(Stop), page);
        Require(page.Contains(message) && !page.Contains(" · Running") && !page.Contains(" · Completed"),
            $"failure is terminal and visible: {brief}, {budget} runs. {page.Text()}");
        Require(page.Contains($"{attempts} / {budget} CLI runs reserved")
            && CountFiles("*.dispatch.json") == priorReceipts + attempts && DispatchCount() == priorDispatches + attempts,
            $"only {attempts} CLI calls were made for {brief}");
        var codexVersions = (await library.ReadAsync()).Versions.Count(version => version.Id.StartsWith("codex-", StringComparison.Ordinal));
        Require(codexVersions == 4 && production.Estimate("fake/model", 2, "2d", "variant").Samples == 4,
            "failed batches do not publish or train estimates");
    }

    async Task WaitFor(Func<bool> ready, Dashboard dashboard)
    {
        while (!ready())
        {
            if (timeout.IsCancellationRequested)
            {
                throw new TimeoutException(dashboard.Text());
            }
            await Task.Delay(250);
        }
    }

    async Task WaitForLibrary(IGameLibrary store, int expected)
    {
        while (true)
        {
            var count = (await store.ReadAsync()).Versions.Count(version => version.Id.StartsWith("codex-", StringComparison.Ordinal));
            Require(count <= expected, "library publication is unique");
            if (count == expected) return;
            await Task.Delay(100, timeout.Token);
        }
    }
}
finally
{
    scratch.Delete(recursive: true);
}

static async Task CheckPuzzleRules(string projectRoot, CancellationToken token)
{
    await LayoutMatrix.CheckAsync(projectRoot, token);
    var design = new GameDesign("Slide", "reef", "ship", "slide", "collect", 35, ["@...*", ".....", ".....", "*...*"]);
    var game = new OriginalGame(1, $"original-{Guid.NewGuid():N}-0", 137, design);
    Require(OriginalGame.Read(game.ToJson()).View == "2D" && !game.ToJson().Contains("dimension"),
        "existing saves keep their original representation");
    foreach (var bad in new[] { game with { Dimension = "4d" }, game with { Mode = "external" },
        game with { Edition = -1 }, game with { Mode = "endless" } })
    {
        try
        {
            ArcadeSpecs.Validate(bad.ToJson());
            throw new Exception("A malformed game format passed validation.");
        }
        catch (InvalidDataException) { }
    }
    var second = game with { Seed = 41, Design = design with { Board = ["@..*.", "..#..", ".....", "*..*."] } };
    foreach (var incompatible in new[] { second with { Dimension = "3d" },
        second with { Mode = "endless", Design = second.Design with { Movement = "walk" } } })
    {
        try
        {
            GameCampaign.Append(game.ToJson(), incompatible.ToJson());
            throw new Exception("A campaign mixed game formats or dimensions.");
        }
        catch (InvalidDataException) { }
    }
    Require(!OriginalGame.IsId("original-../../game") && !OriginalGame.IsId(game.GameId[..^1] + "4"),
        "only allocated game IDs can reach the trusted puzzle scene");
    try
    {
        OriginalGame.Create(game.GameId, game.Seed, """
            {"title":"Test","theme":"reef","hero":"ship","movement":"walk","goal":"escape","moves":12,
             "board":["@...E",".....",".....","....."],"script":"ignored"}
            """);
        throw new InvalidOperationException("The generated game accepted an arbitrary extra field.");
    }
    catch (System.Text.Json.JsonException) { }
    foreach (var valid in new[]
    {
        design,
        design with { Goal = "deliver", Movement = "walk", Theme = "ember", Hero = "robot", Board = ["@.B.o", ".....", "..X..", "....."] },
        design with { Goal = "paint", Movement = "walk", Theme = "orchid", Board = ["@....", ".....", ".....", "....."] }
    })
    {
        var json = ArcadeSpecs.Validate((game with { Design = valid }).ToJson()).Json;
        await CodexCandidateTest.VerifyAsync(projectRoot, json, game.GameId, token);
    }
    foreach (var invalid in new[]
    {
        design with { Board = ["@...*", "..", ".....", "....."] },
        design with { Board = ["@...*", "..@..", ".....", "....."] },
        design with { Goal = "deliver" }, design with { Moves = 101 }, design with { Movement = "teleport" }
    })
    {
        try
        {
            ArcadeSpecs.Validate((game with { Design = invalid }).ToJson());
            throw new InvalidOperationException("Invalid board or rules passed validation.");
        }
        catch (InvalidDataException) { }
    }
    foreach (var row in new[] { "@#..E", "@E..." })
    {
        var invalid = design with { Goal = "escape", Movement = "walk", Board = [row, "##...", "...X.", "....."] };
        var json = ArcadeSpecs.Validate((game with { Design = invalid }).ToJson()).Json;
        try
        {
            await CodexCandidateTest.VerifyAsync(projectRoot, json, game.GameId, token);
            throw new InvalidOperationException("Impossible or trivial puzzle passed playtesting.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("winning route")) { }
    }
}

static void Require(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException($"Dashboard check failed: {detail}");
}

sealed class DashboardClock : TimeProvider
{
    internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Dashboard(IServiceProvider services, bool interactive = true) : Renderer(services, NullLoggerFactory.Instance), IJSRuntime
{
    private int component;
    private readonly Dictionary<string, string> headingReferences = new(StringComparer.Ordinal);
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
    public string? FocusTarget { get; private set; }

    public Task Mount() => Mount(InstantiateComponent(typeof(CodexProductionPage)));

    public Task MountUpgrade(string id, string? reportId = null)
    {
        var dashboard = (CodexProductionPage)InstantiateComponent(typeof(CodexProductionPage));
        dashboard.RequestedUpgrade = id;
        dashboard.RequestedBug = reportId;
        return Mount(dashboard);
    }

    public Task MountBugs(GameVersion version, LibrarySnapshot snapshot)
    {
        ElementReferenceContext = new WebElementReferenceContext(this);
        component = AssignRootComponentId(InstantiateComponent(typeof(BugPanel)));
        return RenderRootComponentAsync(component, ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            ["Version"] = version, ["Snapshot"] = snapshot
        }));
    }

    public Task MountTests(GameVersion version)
    {
        component = AssignRootComponentId(InstantiateComponent(typeof(PlaytestReportPanel)));
        return RenderRootComponentAsync(component, ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["Version"] = version }));
    }

    public Task MountMedia(GameVersion version)
    {
        component = AssignRootComponentId(InstantiateComponent(typeof(StoreMediaPanel)));
        return RenderRootComponentAsync(component, ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["Version"] = version }));
    }

    public Task MountLibrary(string versionId)
    {
        var page = (Home)InstantiateComponent(typeof(Home));
        page.RequestedVersionId = versionId;
        return Mount(page);
    }

    private Task Mount(IComponent page)
    {
        ElementReferenceContext = new WebElementReferenceContext(this);
        component = AssignRootComponentId(page);
        return RenderRootComponentAsync(component);
    }

    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
    {
        foreach (var heading in Elements("h2"))
        {
            var reference = heading.FirstOrDefault(frame => frame.FrameType == RenderTreeFrameType.ElementReferenceCapture);
            if (reference.FrameType == RenderTreeFrameType.ElementReferenceCapture &&
                reference.ElementReferenceCaptureId is { Length: > 0 } capture &&
                Attributes(heading).FirstOrDefault(attribute => attribute.AttributeName == "id").AttributeValue is string id)
            {
                headingReferences[id] = capture;
            }
        }
        // A tab with a disconnected browser keeps its last snapshot.
        return interactive ? Task.CompletedTask : Task.FromCanceled(new CancellationToken(canceled: true));
    }
    protected override void HandleException(Exception exception) => throw new InvalidOperationException("Dashboard event failed.", exception);

    public string Text() => string.Concat(Frames().Select(Content));
    public bool Contains(string text) => Text().Contains(text, StringComparison.Ordinal);
    public bool HasLink(string href) => Elements("a").Any(element =>
        Attributes(element).Any(attribute => attribute.AttributeName == "href" && Equals(attribute.AttributeValue, href)));
    public string Elapsed() => string.Concat(ElementById("dd", "codex-elapsed").Select(Content));
    public int Meter() => Convert.ToInt32(Attributes(Elements("progress").Single())
        .Single(attribute => attribute.AttributeName == "value").AttributeValue);
    public int CompletedJobs() => Elements("a").Count(element => string.Concat(element.Select(Content)) == "View saved version");
    public bool Disabled(string label) => Attributes(Button(label)).Any(attribute => attribute.AttributeName == "disabled");
    public bool Checked(string id) => Attributes(ElementById("input", id)).Any(attribute =>
        attribute.AttributeName == "checked" && Equals(attribute.AttributeValue, true));
    public bool Required(string element, string id) => Attributes(ElementById(element, id)).Any(attribute => attribute.AttributeName == "required");
    public bool HasInput(string id) => Elements("input").Any(element =>
        Attributes(element).Any(attribute => attribute.AttributeName == "id" && (string?)attribute.AttributeValue == id));
    public bool HasSelect(string id) => Elements("select").Any(element =>
        Attributes(element).Any(attribute => attribute.AttributeName == "id" && Equals(attribute.AttributeValue, id)));
    public string[] StudioIdeas() => Elements("p").Select(frames => string.Concat(frames.Select(Content)))
        .Where(text => text.Contains("Studio idea")).Select(text => text.Split(" · ").Last().Trim()).ToArray();
    public Task Click(string label) => Dispatch(Button(label), "onclick", new MouseEventArgs());
    public Task Preview() => Dispatch(Elements("form").Single(), "onsubmit", EventArgs.Empty);
    public Task Change(string element, string id, object value, string eventName = "oninput") =>
        Dispatch(ElementById(element, id), eventName, new ChangeEventArgs { Value = value });
    public string HeadingReference(string id) => headingReferences[id];

    private RenderTreeFrame[] Frames()
    {
        var frames = GetCurrentRenderTreeFrames(component);
        return frames.Array[..frames.Count];
    }

    private IEnumerable<RenderTreeFrame[]> Elements(string element)
    {
        var frames = Frames();
        for (var index = 0; index < frames.Length; index++)
        {
            var frame = frames[index];
            if (frame.FrameType == RenderTreeFrameType.Element && frame.ElementName == element)
            {
                yield return frames[(index + 1)..(index + frame.ElementSubtreeLength)];
            }
        }
    }

    private static string Content(RenderTreeFrame frame) => frame.FrameType switch
    {
        RenderTreeFrameType.Text => frame.TextContent,
        RenderTreeFrameType.Markup => frame.MarkupContent,
        _ => ""
    };

    private static IEnumerable<RenderTreeFrame> Attributes(RenderTreeFrame[] element) =>
        element.TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute);

    private RenderTreeFrame[] ElementById(string element, string id) => Elements(element).Single(frames =>
        Attributes(frames).Any(attribute => attribute.AttributeName == "id" && Equals(attribute.AttributeValue, id)));

    private RenderTreeFrame[] Button(string label) => Elements("button").Single(frames => string.Concat(frames.Select(Content)).Trim() == label);

    private Task Dispatch(RenderTreeFrame[] element, string eventName, EventArgs args) =>
        DispatchEventAsync(Attributes(element).Single(attribute => attribute.AttributeName == eventName).AttributeEventHandlerId, null, args);

    public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
        InvokeAsync<T>(identifier, CancellationToken.None, args);

    public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        if (identifier == "Blazor._internal.domWrapper.focus" && args?[0] is ElementReference target)
        {
            FocusTarget = target.Id;
        }
        return ValueTask.FromResult(default(T)!);
    }
}
