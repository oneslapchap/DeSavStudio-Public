using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;
using GameFactory.Web;
using GameFactory.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

var root = Path.GetFullPath(args[0]);
var scratch = Directory.CreateTempSubdirectory("desav repo test ");
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var ct = timeout.Token;
var database = Path.Combine(scratch.FullName, "library.sqlite3");
var library = new SqliteGameLibrary(database);
var github = new FixtureGitHub(scratch.FullName);

GameRepositoryService Service(string? db = null, bool enabled = true, string pattern = GameRepositoryService.DefaultPattern) =>
    new(root, db ?? database, enabled, pattern, github, github.Git);
var version = Puzzle("Moonlight Run");
var game = version.GameId;
try
{
    if (args is [_, "--media"])
    {
        await MediaTests.RunAsync(root, version, ct);
        return;
    }
    if (args is [_, "--media-fixture", var capture])
    {
        await MediaTests.RunAsync(root, version, ct, Path.GetFullPath(capture));
        return;
    }
    if (args is [_, "--reservation"])
    {
        await ReservationTests.RunAsync(root, version, ct);
        return;
    }
    if (args is [_, "--sound-packages"])
    {
        await SoundBankTests.RunAsync(root, scratch, ct);
        return;
    }
    if (args is [_, "--offer-packages"] or [_, "--offer-packages", "--play"])
    {
        await OfferPackageTests.RunAsync(root, scratch, args.Length == 3, ct);
        return;
    }
    if (args is [_, "--prototype-lock"])
    {
        HistoricalPrototypeTests.PrintCurrentPin(root);
        return;
    }
    if (args is [_, "--stage-locks"])
    {
        HistoricalPrototypeTests.PrintStagePins(root);
        return;
    }
    if (args is [_, "--release-pins", var release])
    {
        HistoricalPrototypeTests.PrintReleasePins(root, release);
        return;
    }
    if (args is [_, "--historical-prototypes", var studioHistory])
    {
        await HistoricalPrototypeTests.RunAsync(root, Path.GetFullPath(studioHistory), scratch, ct);
        return;
    }
    if (args is [_, "--targets"])
    {
        var web = version with { Manifest = (OriginalGame.Read(version.Manifest) with { Platform = GamePlatform.Web }).ToJson() };
        var fixture = PrototypeGame.Read(await File.ReadAllTextAsync(Path.Combine(root, "tests", "Integration", "fixtures", "tempest-reach.json"), ct));
        var demo = fixture with { Platform = GamePlatform.Desktop, Design = fixture.Design with { Complexity = 5 } };
        var pilot = new GameVersion("codex-" + demo.GameId[10..], demo.GameId, demo.Design.Title, demo.ToJson(), null, DateTimeOffset.UtcNow);
        var tuned = demo with { Design = demo.Design with { Tuning = new PrototypeTuning(97, 112, 3, 2, 5) } };
        var child = new GameVersion("refined-" + demo.GameId[10..], demo.GameId, demo.Design.Title + " · Refined demo",
            tuned.ToJson(), pilot.Id, DateTimeOffset.UtcNow.AddSeconds(1));
        await library.SaveVersionAsync(web);
        await library.SaveVersionAsync(pilot);
        var studioTargets = Service();
        await studioTargets.SyncAsync(web.GameId, ct);
        await studioTargets.SyncAsync(demo.GameId, ct);
        var before = (await studioTargets.StatusAsync(demo.GameId))!;
        Check(await library.TryAppendVersionAsync(child, ct), "publish a verified adjustment");
        await studioTargets.SyncAsync(demo.GameId, ct);
        var after = (await studioTargets.StatusAsync(demo.GameId))!;
        Check(before.RepositoryId == after.RepositoryId && before.LatestCommit != after.LatestCommit,
            "a revised desktop prototype uses the existing history");
        var freshPath = Path.Combine(scratch.FullName, "fresh-targets.sqlite3");
        var freshTargets = Service(freshPath);
        var freshLibrary = new SqliteGameLibrary(freshPath);
        Check((await freshTargets.DiscoverAsync(ct)).Count == 2, "independent Web and desktop repositories");
        Check(await freshTargets.OpenAsync(web.GameId, ct) && (await freshLibrary.ReadAsync()).Versions.Single() == web,
            "on-demand browser restore leaves unrelated games alone");
        Check(await freshTargets.OpenAsync(demo.GameId, ct) && (await freshLibrary.ReadAsync()).Versions.ToHashSet()
            .SetEquals([web, pilot, child]), "fresh clone kept platform, seed, history and tuning");
        await freshLibrary.SetGameDeletedAsync(demo.GameId, true);
        Check(github.Remotes.Count == 2 && github.Remotes.Values.All(r => r.Private && Directory.Exists(github.PathFor(r))),
            "Trash preserves both private repositories");
        Console.WriteLine("TARGET_REPOSITORIES_PASS Web puzzle and desktop demo, append, on-demand clone, build, play, Trash");
        return;
    }
    if (args is [_, "--prototype"])
    {
        var id = $"prototype-{Guid.NewGuid():N}-0";
        var design = new PrototypeDesign("Kite Thread", "Aerial balance", "Thread a kite between wind gusts.",
            "glide", "garden", "bird", "gusts", 2, 4, "#ffe178", "surge", ["battery", "combo", "resonance", "pressure"],
            "snow", "ice", "lunar", [], [], [new("Snow row", "birds", "guide", 18, 4, 6, 8),
                new("Winter", "motes", "follow", 14, 8, 4, 3)]);
        var firstPrototype = new PrototypeGame(1, id, 42, "3d", 0, design with { Monetization = "rewarded" });
        var packager = new StandalonePackage(root);
        var staged = version with { Manifest = GameOffers.Apply(version.Manifest, "interstitial") };
        var withAd = packager.Build(staged);
        Check(withAd.ContainsKey("shared/stage_offers.gd") && !withAd.ContainsKey("studio_replay.gd") &&
            StandalonePackage.ValidAutoload(System.Text.Encoding.UTF8.GetString(withAd["project.godot"]), withAd) &&
            !StandalonePackage.ValidAutoload("[autoload]\nBogus=1\n" + StandalonePackage.OfferAutoload, withAd) &&
            !packager.Build(version).ContainsKey("shared/stage_offers.gd"), "sound and the optional free stage offer share one autoload");
        var stagePath = scratch.CreateSubdirectory("offer-game").FullName;
        GameArchive.Write(stagePath, withAd);
        await packager.VerifyAsync(stagePath, staged, ct);
        foreach (var legacy in ArcadeSpecs.Titles)
        {
            var json = ArcadeSpecs.Generate(legacy, 42);
            var paid = GameOffers.Apply(json, "skip");
            Check(GameOffers.Read(paid) == "skip" && GameOffers.Apply(paid, "off") == json,
                "every built-in accepts reversible test settings");
        }
        Console.WriteLine("STANDALONE_OFFERS_PASS free_preview opt_in legacy round_trip");
        var originalVersion = new GameVersion("prototype-root", id, design.Title, firstPrototype.ToJson(), null, DateTimeOffset.UtcNow);
        await library.SaveVersionAsync(originalVersion);
        var prototypeService = Service();
        await prototypeService.SyncAsync(id, ct);
        var initial = await prototypeService.StatusAsync(id);
        Check(initial is { State: "Synced", LatestCommit: not null } &&
            initial.Url!.EndsWith("/DeSavGame-Kite-Thread", StringComparison.Ordinal), "new standalone has its own identity");
        var secondPath = Path.Combine(scratch.FullName, "second-computer.sqlite3");
        // Model the receiving computer's CRLF Studio checkout independently
        // of the host running the test. The game remote keeps its exact bytes.
        var receivingRoot = scratch.CreateSubdirectory("receiving-studio").FullName;
        var packageFiles = packager.Build(originalVersion);
        foreach (var (relative, bytes) in packageFiles)
        {
            if (!SoundBank.IsClip(relative))
                Check(!bytes.Contains((byte)'\r'), $"portable package line endings in {relative}");
            var sourcePath = Path.Combine(root, "game", relative);
            if (!File.Exists(sourcePath)) continue;
            var target = Path.Combine(receivingRoot, "game", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (SoundBank.IsClip(relative)) File.Copy(sourcePath, target);
            else File.WriteAllText(target, File.ReadAllText(sourcePath).ReplaceLineEndings("\r\n"));
        }
        var second = new GameRepositoryService(receivingRoot, secondPath, true, "Custom-{GameName}", github, github.Git);
        var secondLibrary = new SqliteGameLibrary(secondPath);
        var endpoints = github.Endpoints;
        var cloud = await second.DiscoverAsync(ct);
        Check(cloud.Single() is { } entry && entry.Url == initial!.Url && entry.GameId == id &&
            entry.RepositoryId == initial.RepositoryId && github.Endpoints == endpoints &&
            (await secondLibrary.ReadAsync()).Versions.Count == 0, "discovery only lists metadata");
        var firstRemote = github.Remotes.Values.Single();
        var duplicate = firstRemote with { Id = 15, Name = "Alternate", Url = $"https://github.com/{github.Account}/Alternate" };
        github.Remotes.Add(duplicate.Name, duplicate);
        Check((await second.DiscoverAsync(ct)).Count == 0, "ambiguous identity never selected");
        await Reject(() => second.OpenAsync(id, ct), "multiple");
        github.Remotes.Remove(duplicate.Name);
        await second.DiscoverAsync(ct);
        github.Remotes[firstRemote.Name] = firstRemote with { Id = 16 };
        await Reject(() => second.OpenAsync(id, ct), "identity");
        var uploaded = new DateTimeOffset(2026, 12, 24, 21, 18, 45, TimeSpan.Zero);
        github.Remotes[firstRemote.Name] = firstRemote with { PushedAt = uploaded, SizeKiB = 0 };
        Check(await second.OpenAsync(id, ct) && (await secondLibrary.ReadAsync()).Versions.Single() == originalVersion,
            "opening imports and verifies only the selected remote game");
        var fromCloud = await second.StatusAsync(id);
        Check(fromCloud?.LastPush == uploaded && fromCloud.SizeKiB is null, "restore uses GitHub push time while size is pending");
        await secondLibrary.SaveReviewAsync(new(originalVersion.Id, 9, "Local notes"));
        github.Remotes[firstRemote.Name] = firstRemote with { PushedAt = uploaded.AddDays(-1), SizeKiB = 3100 };
        Check(!await Service(secondPath).OpenAsync(id, ct), "reopening the verified head does not download the game again");
        var cached = await second.StatusAsync(id);
        Check(cached?.LastPush == uploaded && cached.SizeKiB == 3100 && cached.LatestCommit == fromCloud?.LatestCommit,
            "a metadata refresh records size without regressing push time");
        github.Remotes[firstRemote.Name] = firstRemote with { PushedAt = uploaded.AddDays(1), SizeKiB = null };
        var engine = new Studio(library, root, scratch.FullName, NullLogger<Studio>.Instance);
        var polished = await engine.PolishAsync(originalVersion.Id, cancellationToken: ct, monetization: false, addCourse: true);
        Check(PrototypeGame.Read(polished.Manifest).Courses.SequenceEqual([PrototypeCourse.Capture(firstPrototype)]) &&
            System.Text.Encoding.UTF8.GetString(packager.Build(polished)["README.md"]).Contains("Flight 2 opens first"),
            "extra flight retains its first course and documents the selector");
        Check(GameOffers.Read(polished.Manifest) == GameOffers.Off, "local polish removes simulated ads and upgrades");
        if (Environment.GetEnvironmentVariable("DESAV_TEST_BLENDER") == "1")
            Check(PrototypeGame.Read(polished.Manifest).Mesh is { Indices.Length: > 0 }, "local polish embeds real Blender mesh");
        await prototypeService.SyncAsync(id, ct);
        var statusAfter = await prototypeService.StatusAsync(id);
        Check(statusAfter?.LatestCommit != initial!.LatestCommit && statusAfter?.Url == initial.Url && github.Creates == 1,
            "polish appends to the same repository");
        var oldHistory = await secondLibrary.ReadAsync();
        github.DisconnectAt = github.Endpoints + 1;
        await Reject(() => second.OpenAsync(id, ct), "connection loss");
        Check((await secondLibrary.ReadAsync()).Versions.SequenceEqual(oldHistory.Versions), "offline open retains the playable copy");
        var newComputer = Service(secondPath);
        Check(await newComputer.OpenAsync(id, ct), "linked game updates after application restart");
        var downloaded = await secondLibrary.ReadAsync();
        Check(downloaded.VisibleVersions.Count == 2 && downloaded.VisibleVersions.Contains(polished) &&
            downloaded.Reviews.Single().Rating == 9 && (await newComputer.StatusAsync(id))?.LatestCommit == statusAfter!.LatestCommit &&
            (await newComputer.StatusAsync(id)) is { SizeKiB: 3100 } updatedReceipt && updatedReceipt.LastPush == uploaded.AddDays(1) &&
            github.Creates == 1, "on-demand update preserves reviews and history");
        var otherPath = Path.Combine(scratch.FullName, "legacy.sqlite3");
        var otherCopy = Service(otherPath, pattern: "Unexpected-{GameName}");
        await new SqliteGameLibrary(otherPath).SaveVersionAsync(originalVersion);
        await Reject(() => otherCopy.SyncAsync(id, ct), "already has");
        Check(await otherCopy.OpenAsync(id, ct) && github.Creates == 1, "legacy data with a different naming pattern reuses existing repository");
        Console.WriteLine("ON_DEMAND_PASS catalog conflicts first_open cached_restart offline newer_commit review no_duplicate");
        var calls = github.Calls;
        await engine.SetGameDeletedAsync(id, true);
        await Reject(() => prototypeService.SyncAsync(id, ct), "locally");
        await Reject(() => prototypeService.OpenAsync(id, ct), "locally");
        Check(!await Service(enabled: false).OpenAsync(id, ct) && (await Service(enabled: false).DiscoverAsync(ct)).Count == 0,
            "GitHub disabled prevents automatic lookups");
        Check(github.Calls == calls && (await prototypeService.PendingAsync()).Length == 0, "Trash sends no remote operations");
        var freshPath = Path.Combine(scratch.FullName, "fresh.sqlite3");
        await Service(freshPath).RestoreAsync(initial.Url!, ct);
        var recoveredVersions = (await new SqliteGameLibrary(freshPath).ReadAsync()).VisibleVersions;
        Check(recoveredVersions.Count == 2 && recoveredVersions.Contains(originalVersion) && recoveredVersions.Contains(polished), "recover prototype and polish");
        Console.WriteLine("PROTOTYPE_REPO_PASS 3d_clone_build_play parent_history polish courses trash recovery");
        return;
    }
    if (args is [_, "--rehearse", var source])
    {
        await SqliteGameLibrary.RestoreAsync(source, database);
        var original = (await library.ReadAsync()).Versions;
        var added = await LegacyGames.ImportAsync(library, root, Path.GetDirectoryName(source)!, ct);
        Check(await LegacyGames.ImportAsync(library, root, Path.GetDirectoryName(source)!, ct) == 0, "legacy import idempotent");
        var afterImport = await library.ReadAsync();
        Check(original.All(afterImport.Versions.Contains) && original.Count + added == afterImport.Versions.Count,
            "legacy data preserved");
        var saved = afterImport.VisibleVersions;
        Console.WriteLine($"LEGACY_IMPORT_PASS saved={original.Count} added={added}");
        var rehearsal = Service();
        var copyPath = Path.Combine(scratch.FullName, "second-computer.sqlite3");
        var copy = Service(copyPath);
        foreach (var group in saved.GroupBy(v => v.GameId))
        {
            await rehearsal.SyncAsync(group.Key, ct);
            var outcome = await rehearsal.StatusAsync(group.Key);
            Check(outcome is { State: "Synced", LatestCommit: not null, Url: not null }, "verified migration");
            await copy.RestoreAsync(outcome!.Url!, ct);
            Console.WriteLine($"CLONE_BUILD_PLAY_PASS {group.Key} versions={group.Count()}");
        }
        var copyData = (await new SqliteGameLibrary(copyPath).ReadAsync()).Versions;
        Check(copyData.SequenceEqual(saved) && github.Creates == saved.Select(v => v.GameId).Distinct().Count(),
            "cross-computer data preserved, one repo per game");
        Console.WriteLine($"REHEARSAL_PASS games={github.Creates} versions={copyData.Count}");
        return;
    }
    await GitHubCliTests.RunAsync();
    Console.WriteLine("GITHUB_CLI_FIXTURE_PASS");
    await ReservationTests.RunAsync(root, version, ct);
    await DivergenceTests.RunAsync(root, ct);
    await MediaTests.RunAsync(root, version, ct);
    await OfferPackageTests.RunAsync(root, scratch, false, ct);
    await library.SaveVersionAsync(version);
    await library.SaveReviewAsync(new(version.Id, 9, "Feedback must stay local."));
    await library.SaveDraftAsync(new("draft", "Never publish this draft", "pending", DateTimeOffset.UtcNow));
    var disabled = Service(enabled: false);
    await Reject(() => disabled.SyncAsync(game, ct));
    Check(github.Calls == 0, "approval gate");
    github.Remotes["DeSavGame-Moonlight-Run"] = new(7, github.Account, "DeSavGame-Moonlight-Run",
        "https://github.com/local-owner/DeSavGame-Moonlight-Run", true, "Unrelated project", 1, false);
    var svc = Service();
    Check((await svc.PendingAsync()).SequenceEqual([game]), "durable automatic queue");
    await library.SetGameDeletedAsync(game, true);
    Check((await Service().PendingAsync()).Length == 0 && (await Service().PendingAsync(false)).Length == 0,
        "removal before first sync prevents both automatic publication and migration");
    await Reject(() => svc.SyncAsync(game, ct), "locally");
    var omitted = Path.Combine(scratch.FullName, "No hidden games");
    await disabled.PrepareAsync(omitted, ct);
    Check(!Directory.EnumerateFileSystemEntries(omitted).Any(), "offline preparation excludes removed games");
    Check(github.Calls == 0 && await svc.StatusAsync(game) is null, "removed game cannot reserve a repository");
    await library.SetGameDeletedAsync(game, false);
    Check((await Service().PendingAsync()).SequenceEqual([game]), "restoration resumes pending creation");
    var local = Path.Combine(scratch.FullName, "Offline Games");
    await disabled.PrepareAsync(local, ct);
    await Reject(() => disabled.PrepareAsync(local, ct), "new directory");
    var localSha = (await github.Git.RunAsync(Path.Combine(local, "DeSavGame-Moonlight-Run"), ct, "rev-parse", "HEAD")).Trim();
    Check(github.Calls == 0, "offline preparation without github");
    github.RejectCreate = true;
    await Reject(() => svc.SyncAsync(game, ct), "before remote creation");
    Check(github.Remotes.Count == 1 && (await svc.StatusAsync(game))?.State == "Error", "failed create persisted");
    github.RejectCreate = false;
    github.LostCreate = true;
    await Reject(() => Service().SyncAsync(game, ct), "after creation");
    Check(github.Remotes.Count == 2, "one create despite name collision");
    github.LostCreate = false;
    github.DisconnectAt = github.Endpoints + 2;
    await Reject(() => Service().SyncAsync(game, ct), "connection loss");
    Check((await svc.StatusAsync(game)) is { State: "Error", RepositoryId: > 0, LatestCommit: null },
        "remote identified before push failure");
    github.DisconnectAt = github.Endpoints + 3;
    await Reject(() => Service().SyncAsync(game, ct), "connection loss");
    var remote = github.Remotes["DeSavGame-Moonlight-Run-2"];
    var bare = github.PathFor(remote);
    async Task<string> Inspect(params string[] args) => (await github.Git.RunAsync(bare, ct, args)).Trim();
    var first = await Inspect("rev-parse", "main");
    Check(first == localSha, "offline snapshot and published commit are identical");
    var originalPush = new DateTimeOffset(2026, 12, 22, 18, 19, 20, TimeSpan.Zero);
    github.Remotes[remote.Name] = remote with { PushedAt = originalPush };
    await Service(pattern: "New-{GameName}").SyncAsync(game, ct);
    var status = await svc.StatusAsync(game);
    Check(status is { State: "Synced", Error: null, LastPush: not null, SizeKiB: 23 } &&
        status.Url == remote.Url && status.RepositoryId == remote.Id && status.LatestCommit == first &&
        status.Branch == "main" && status.LastPush == originalPush && github.Creates == 2,
        "recover pushed commit and its actual push time without new repo");
    Check((await svc.PendingAsync()).Length == 0, "idle after reconciliation");
    var files = (await Inspect("ls-tree", "-r", "--name-only", "main")).Split('\n');
    Check(files.Contains("game.json") && files.Contains("components.lock.json") && files.Contains("test.sh") &&
        files.Contains("README.md") && files.Contains("project.godot") && files.Contains(SoundBank.Script) &&
        files.Contains(SoundBank.Manifest) && files.Any(SoundBank.IsClip) &&
        files.All(f => !f.StartsWith("studio-data") && !f.Contains(".godot/") && !f.EndsWith(".sqlite3") && !f.EndsWith(".ogg.import")),
        "standalone allowlist");
    Check(!(await Inspect("show", "main:.desav.json")).Contains("Feedback"), "private data excluded");
    var puzzle = OriginalGame.Read(version.Manifest);
    var next = puzzle with { Seed = 44, Design = puzzle.Design with { Board = ["@....", "....E", ".....", "....."] } };
    var upgrade = version with { Id = "upgrade-one", ParentId = version.Id, Name = "Two levels",
        Created = DateTimeOffset.UtcNow,
        Manifest = GameCampaign.Append(version.Manifest, next.ToJson()) };
    await library.SaveVersionAsync(upgrade);
    Check((await svc.StatusAsync(game))?.State == "Pending", "automatic improvement detected");
    await Service().SyncAsync(game, ct);
    await svc.SyncAsync(game, ct);
    var latest = await Inspect("rev-parse", "main");
    Check(await Inspect("rev-list", "--count", "main") == "2" && await Inspect("rev-parse", "main^") == first &&
        (await svc.StatusAsync(game))?.LatestCommit == latest, "one commit per saved version, append only");
    Console.WriteLine("SYNC_PASS collision create_failure lost_response push_failure post_push_recovery idempotency upgrade");

    var components = new ServiceCollection().AddLogging().AddSingleton<IGameRepositories>(svc);
    await using (var provider = components.BuildServiceProvider())
    await using (var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance))
    {
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<RepositoryPanel>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["GameId"] = game }));
            var html = panel.ToHtmlString();
            foreach (var label in new[] { "Sync now", "Restore from GitHub", "Latest commit", "Last successful push",
                "Synced", "23 KiB", remote.Url + "/commit/" + latest })
                Check(html.Contains(label), "dashboard " + label);
            var import = await renderer.RenderComponentAsync<RepositoryPanel>();
            Check(import.ToHtmlString().Contains("Import from GitHub"), "fresh computer import");
        });
    }
    Console.WriteLine("REPOSITORY_PANEL_PASS links status actions import");
    var backup = Path.Combine(scratch.FullName, "backup.sqlite3");
    await library.BackupAsync(backup);
    Check((await Service(backup).StatusAsync(game))?.LatestCommit == latest &&
        (await Service(backup).PendingAsync()).Length == 0, "Library backup retains remote identity and synced versions");

    var fresh = Path.Combine(scratch.FullName, "fresh.sqlite3");
    var other = Service(fresh, enabled: false);
    await Reject(() => other.RestoreAsync("https://evil.invalid/local-owner/game", ct));
    await Reject(() => other.RestoreAsync("https://user:pass@github.com/local-owner/game", ct));
    await Reject(() => other.RestoreAsync("https://github.com/different/name", ct));
    Check(await other.RestoreAsync(remote.Url, ct) == game, "restore on a new computer");
    var restored = new SqliteGameLibrary(fresh);
    var imported = await restored.ReadAsync();
    Check(imported.Versions.SequenceEqual([upgrade, version]) && imported.Reviews.Count == 0 &&
        imported.Drafts.Count == 0 && (await other.StatusAsync(game))?.LatestCommit == latest, "all game history restored");
    await restored.SaveReviewAsync(new(upgrade.Id, 7, "Existing work"));
    await other.RestoreAsync(remote.Url + ".git", ct);
    Check((await restored.ReadAsync()).Reviews.Single().Rating == 7, "restore preserves reviews");
    github.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    github.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var running = svc.SyncAsync(game, ct);
    await github.Started.Task.WaitAsync(ct);
    await Reject(() => Service().SyncAsync(game, ct), "in progress");
    try { await library.SetGameDeletedAsync(game, true); throw new Exception("Removal raced a live sync"); }
    catch (RepositoryBusyException error) when (error.Message.Contains("Try again")) { }
    Check(!(await library.ReadAsync()).DeletedGameIds.Contains(game), "busy removal cannot leave a partial change");
    github.Hold.SetResult();
    await running;
    using (var interrupted = new CancellationTokenSource())
    {
        github.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        github.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var interruptedSync = svc.SyncAsync(game, interrupted.Token);
        await github.Started.Task.WaitAsync(ct);
        interrupted.Cancel();
        try { await interruptedSync; throw new Exception("Expected interrupted sync"); }
        catch (OperationCanceledException) { }
        Check((await Service().PendingAsync()).Contains(game), "interruption survives restart");
    }
    github.Hold = null;
    Check(github.Creates == 2, "concurrent worker excluded");
    Console.WriteLine("RESTORE_PASS complete_history cross_machine reviews concurrent_writer url_checks");

    foreach (var changed in new[] { remote with { Id = 13 }, remote with { Private = false },
        remote with { Archived = true }, remote with { Description = "other" } })
    {
        github.Remotes[remote.Name] = changed;
        await Reject(() => svc.SyncAsync(game, ct), "identity");
    }
    github.Remotes.Remove(remote.Name);
    await Reject(() => svc.SyncAsync(game, ct), "identity");
    github.Remotes.Add(remote.Name, remote);
    Check(github.Creates == 2 && await Inspect("rev-parse", "main") == latest, "no replacement after remote changes");
    github.Account = "second-account";
    await Reject(() => svc.SyncAsync(game, ct), "saved owner");
    github.Account = remote.Owner;
    await svc.SyncAsync(game, ct);
    var secret = Puzzle("ghp_" + new string('x', 25));
    await library.SaveVersionAsync(secret);
    await Reject(() => svc.SyncAsync(secret.GameId, ct), "credential");
    Check(github.Creates == 2, "credential-like titles rejected before remote creation");
    Console.WriteLine("SAFETY_PASS owner repository_id visibility archived marker missing_remote credential");

    // Exercise the real Studio action with saved reviews and a GitHub binding.
    // Even a stale manual request from an open tab must stop before contacting GitHub.
    var callsBeforeRemoval = github.Calls;
    var endpointsBeforeRemoval = github.Endpoints;
    var studioCopy = new Studio(restored, root, scratch.FullName, NullLogger<Studio>.Instance);
    await studioCopy.SetGameDeletedAsync(game, true);
    var empty = Service(fresh);
    var hidden = await new SqliteGameLibrary(fresh).ReadAsync();
    Check(hidden.DeletedGameIds.SetEquals([game]) && hidden.VisibleVersions.Count == 0 &&
        hidden.Versions.SequenceEqual(imported.Versions) && hidden.Reviews.Single().Rating == 7,
        "restart preserves removed versions and reviews");
    Check((await empty.PendingAsync()).Length == 0 && (await empty.PendingAsync(false)).Length == 0,
        "removed game is never queued");
    await Reject(() => empty.SyncAsync(game, ct), "locally");
    await Reject(() => empty.RestoreAsync(remote.Url + ".git", ct), "locally");
    await studioCopy.SetGameDeletedAsync(game, false);
    var returned = await restored.ReadAsync();
    Check(returned.VisibleVersions.SequenceEqual(imported.Versions) && returned.Reviews.Single().Rating == 7 &&
        (await empty.PendingAsync()).Length == 0, "local restoration preserves verified history");
    Check(github.Calls == callsBeforeRemoval && github.Endpoints == endpointsBeforeRemoval &&
        (await empty.StatusAsync(game))?.RepositoryId == remote.Id &&
        await Inspect("rev-parse", "main") == latest && github.Remotes[remote.Name] == remote, "removal has no remote effect");

    var clone = Path.Combine(scratch.FullName, "unexpected edits");
    await github.Git.RunAsync(scratch.FullName, ct, "clone", bare, clone);
    var identity = Path.Combine(clone, ".desav.json");
    File.WriteAllText(identity, File.ReadAllText(identity).Replace("upgrade-one", "foreign-copy"));
    File.WriteAllText(Path.Combine(clone, "injected.gd"), "extends Node");
    await github.Git.RunAsync(clone, ct, "add", "injected.gd", ".desav.json");
    await github.Git.RunAsync(clone, ct, "commit", "-m", "Unrecognized external change");
    await github.Git.RunAsync(clone, ct, "push", "origin", "main");
    var external = await Inspect("rev-parse", "main");
    await Reject(() => svc.SyncAsync(game, ct), "trusted package");
    await Reject(() => other.RestoreAsync(remote.Url, ct), "trusted package");
    await Reject(() => Service(fresh).OpenAsync(game, ct), "trusted package");
    Check(await Inspect("rev-parse", "main") == external && (await restored.ReadAsync()).Versions.Count == 2,
        "untrusted changes are never executed or overwritten");
    Console.WriteLine("REMOVAL_PASS retained_repo no_remote_calls tamper_rejected");

    var workDb = Path.Combine(scratch.FullName, "worker.sqlite3");
    var workLibrary = new SqliteGameLibrary(workDb);
    var studio = new Studio(workLibrary, root, scratch.FullName, NullLogger<Studio>.Instance);
    await studio.InitializeAsync();
    var workerService = Service(workDb, pattern: "Demo-{GameName}");
    Check((await workerService.PendingAsync()).Length == 0, "starter templates do not dispatch");
    var auto = Puzzle("Auto Save");
    await workLibrary.SaveVersionAsync(auto);
    async Task RunWorker()
    {
        using var worker = new RepositoryWorker(workerService, NullLogger<RepositoryWorker>.Instance);
        await worker.StartAsync(ct);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while ((await workerService.StatusAsync(auto.GameId))?.State != "Synced")
        {
            if ((await workerService.StatusAsync(auto.GameId)) is { State: "Error" } failed)
                throw new Exception(failed.Error);
            await Task.Delay(100, deadline.Token);
        }
        await worker.StopAsync(ct);
    }
    await RunWorker();
    var autoHead = (await workerService.StatusAsync(auto.GameId))!.LatestCommit;
    await workLibrary.SaveVersionAsync(auto with { Id = "repeat", ParentId = auto.Id, Created = DateTimeOffset.UtcNow });
    await studio.SetGameDeletedAsync(auto.GameId, true);
    Check((await Service(workDb).PendingAsync()).Length == 0, "removed game with an unpublished improvement stays paused");
    await studio.SetGameDeletedAsync(auto.GameId, false);
    Check((await Service(workDb).PendingAsync()).SequenceEqual([auto.GameId]), "restored game reuses pending work");
    await RunWorker();
    Check((await workerService.StatusAsync(auto.GameId))!.LatestCommit != autoHead &&
        github.Remotes.ContainsKey("Demo-Auto-Save"), "automatic publication, pattern and improvement");
    Console.WriteLine("WORKER_PASS new_game restart verified_improvement custom_name");
}
finally { GameRepositoryService.DeleteGitWorkspace(scratch); }

static GameVersion Puzzle(string title)
{
    var id = $"original-{Guid.NewGuid():N}-0";
    var manifest = new OriginalGame(1, id, 42,
        new GameDesign(title, "grove", "fox", "walk", "escape", 12, ["@...E", ".#...", "...X.", "....."]));
    return new("codex-" + id[9..], id, title, manifest.ToJson(), null, DateTimeOffset.UtcNow);
}

static void Check(bool test, string label)
{
    if (!test) throw new Exception($"FAILED {label}");
}

static async Task Reject(Func<Task> op, string? reason = null)
{
    try { await op(); }
    catch (RepositoryException error) when (reason is null || error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new Exception("Expected a safe refusal " + reason);
}
