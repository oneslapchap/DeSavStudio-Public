using GameFactory.Core;
using GameFactory.Web;
using GameFactory.Library;
using GameFactory.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class QualityTests
{
    internal static async Task CheckCandidateAsync(string root)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var manifest = await File.ReadAllTextAsync(Path.Combine(root, "snapshots", "m1", "lantern-orchard.json"));
        await CodexCandidateTest.VerifyAsync(root, manifest, "lantern-orchard", limit.Token);
        Console.WriteLine("CODEX_PLAYTEST_PASS real_headless_orchard");
        Environment.SetEnvironmentVariable("DESAV_GODOT", Environment.GetEnvironmentVariable("DESAV_FIXTURE_GODOT"));

        try
        {
            await CodexCandidateTest.VerifyAsync(root, manifest, "lantern-orchard", limit.Token);
            throw new Exception("A gameplay failure was accepted.");
        }
        catch (InvalidDataException)
        {
            Console.WriteLine("CODEX_PLAYTEST_CLASSIFICATION_PASS gameplay_rejection");
        }

        Environment.SetEnvironmentVariable("DESAV_GODOT", Environment.GetEnvironmentVariable("DESAV_FIXTURE_GODOT_NO_MARKER"));
        try
        {
            await CodexCandidateTest.VerifyAsync(root, manifest, "lantern-orchard", limit.Token);
            throw new Exception("An exit without a pass marker was accepted.");
        }
        catch (IOException)
        {
            Console.WriteLine("CODEX_PLAYTEST_CLASSIFICATION_PASS missing_marker_infrastructure");
        }
    }

    internal static async Task CheckAsync(string root)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var session = new GodotLab(root);
        var game = DemoGames.Find("voyage").Game;
        var trials = Enumerable.Range(0, 4).SelectMany(seed => new[] { "precise", "careful", "casual", "delayed" }
            .Select(profile => new TouchTrial(game, 113 + seed, profile))).ToArray();
        var report = await session.TestAsync(trials, limit.Token);
        if (!report.Any(x => x.Decisions > 0) || !report.Any(x => x.Won))
            throw new Exception("No completed trial with touch controls.");
        Console.WriteLine($"TOUCH_LAB_PASS {report.Length} trials, {report.Count(x => x.Won)} finished");
        var visibility = await session.InspectAsync(game, limit.Token);
        if (visibility.Samples < 20 || visibility.TargetSamples < 5 || visibility.MinContrast <= 0 ||
            visibility.TargetSamples > visibility.Samples || visibility.MinTargetContrast <= 0) throw new Exception("No gameplay readings.");
        Console.WriteLine($"VISIBILITY_PASS {visibility.Samples} frames, lowest HUD {visibility.MinContrast}, " +
            $"target {visibility.MinTargetContrast}, {visibility.RiskySamples} flagged");
        var pilot = game with { Design = game.Design with { Complexity = 5 }, Platform = "desktop" };
        var settings = new PrototypeTuning(97, 112, 3, 2, 5);
        var candidate = PrototypeTuner.Apply(pilot, settings);
        var test = await session.TestAsync([new(candidate, 47, "careful"), new(candidate, 12, "precise")], limit.Token);
        var frame = await session.InspectAsync(candidate, limit.Token, new RenderScenario(3, 2, true, true));
        if (test.Any(x => x.Decisions == 0) || frame.Samples < 20) throw new Exception("Extended checks did not run.");
        await CodexCandidateTest.VerifyAsync(root, candidate.ToJson(), candidate.GameId, limit.Token);
        var compared = await new PrototypeTuner(session, _ => { }, candidateLimit: 5)
            .RunAsync(pilot, DateTimeOffset.UtcNow.AddSeconds(50), false, limit.Token);
        if (compared.Report.Trials < 64 || compared.Report.Settings < 4 ||
            PrototypeTuner.Apply(compared.Game, PrototypeTuning.Neutral).ToJson() != pilot.ToJson())
            throw new Exception("An isolated live comparison changed gameplay content.");
        Console.WriteLine($"NATIVE_REFINEMENT_PASS {compared.Report.Trials} simulated runs, {frame.Samples} wide frames and playable checkpoint");
        var stressUpdates = new List<QualityUpdate>();
        var stress = await new PrototypeTuner(session, _ => { }).StressAsync(pilot, compared,
            DateTimeOffset.UtcNow.AddSeconds(12), stressUpdates.Add, limit.Token);
        if (stress.Report.Trials <= compared.Report.Trials || !stressUpdates.Any(u => u.Message.Contains("additional runs")))
            throw new Exception("Native stress testing did not report completed trials.");
        Console.WriteLine($"NATIVE_STRESS_PASS {stress.Report.Trials - compared.Report.Trials} additional simulated runs with live progress");
        var upgradePhases = new List<string>();
        var graphics = await GamePolish.BuildAsync(root, DemoGames.Find("voyage").Version(), 42017, null,
            progress => upgradePhases.Add(progress.Message), limit.Token,
            directions: NewGamePlanner.Directions("Substantially improve the graphics", "sail"));
        if (PrototypeGame.Read(graphics).VisualDetail != 3 ||
            upgradePhases.Count(phase => phase.Contains("Comparing objective visibility")) != 2)
            throw new Exception("A deep graphics upgrade skipped the rendered comparisons.");
        Console.WriteLine("DEEP_GRAPHICS_PASS two paired native render checks and verified gameplay");
        var scratch = Directory.CreateTempSubdirectory("desav-test-visibility-");
        try
        {
            var library = new SqliteGameLibrary(Path.Combine(scratch.FullName, "library.sqlite"));
            var demo = DemoGames.Find("voyage").Version();
            await library.SaveVersionAsync(demo);
            var studio = new Studio(library, root, scratch.FullName, NullLogger<Studio>.Instance);
            var time = System.Diagnostics.Stopwatch.StartNew();
            var localUpdates = new List<UpgradeProgress>();
            var timed = await studio.PolishAsync(demo.Id, localUpdates.Add, limit.Token,
                graphicsBoost: 3, developmentMinutes: 1);
            if (time.Elapsed < TimeSpan.FromMinutes(1) ||
                PrototypeGame.Read(timed.Manifest).VisualDetail != 3 ||
                !localUpdates.Any(step => step.Message.Contains("additional frames")))
                throw new Exception("Timed local graphics upgrade ended early or skipped rendered development work.");
            Console.WriteLine($"NATIVE_TIMED_UPGRADE_PASS developed and saved after {time.Elapsed.TotalSeconds:F0} seconds with live render progress");
            var calls = 0;
            using var provider = new ServiceCollection()
                .AddSingleton<IStudio>(studio)
                .AddSingleton<Func<IPrototypeLab>>(() => { calls++; return new GodotLab(root); })
                .BuildServiceProvider();
            await using var draft = new Dashboard(provider);
            await draft.Dispatcher.InvokeAsync(async () =>
            {
                await draft.MountTests(demo);
                if (draft.Disabled("Check visibility") || draft.Disabled("Check controls") || !draft.Contains("touch timing") || calls != 0)
                    throw new Exception("Checks must be on demand.");
                await draft.Click("Check visibility");
                if (!draft.Contains("Waypoint contrast") || !draft.Contains("HUD contrast") || calls != 1)
                    throw new Exception("Missing rendered check. " + draft.Text());
                Console.WriteLine("VISIBILITY_PANEL_PASS optional and scoped to the stored version");
                await draft.Click("Check controls");
                if (!draft.Contains("Simulated controls") || !draft.Contains("16 runs won") || draft.Contains("· keys") ||
                    !draft.Contains("Precise") || !draft.Contains("Delayed") || calls != 2 || !draft.Contains("HUD contrast"))
                    throw new Exception("Missing mobile checks. " + draft.Text());
                foreach (var (key, target) in new[] { ("lanterns", GamePlatform.Web), ("lagoon", GamePlatform.Desktop) })
                {
                    var original = DemoGames.Find(key);
                    var version = original.Version() with { Manifest = (original.Game with { Platform = target }).ToJson() };
                    await library.SaveVersionAsync(version);
                    await draft.MountTests(version);
                    if (!draft.Contains("keyboard and pointer") || draft.Contains("Simulated controls") || draft.Contains("Waypoint contrast"))
                        throw new Exception("Another version's checks carried over.");
                    await draft.Click("Check controls");
                    if (!draft.Contains("Precise · keys") || !draft.Contains("Delayed · keys") ||
                        !draft.Contains("Casual · pointer") || !draft.Contains("16 runs won"))
                        throw new Exception("Missing target checks. " + draft.Text());
                }
                if (calls != 4) throw new Exception("An unrequested test ran.");
                Console.WriteLine("CONTROL_PANEL_PASS mobile, web and desktop, 16 trials each, on demand, separate results");
            });
        }
        finally { scratch.Delete(true); }
    }
}
