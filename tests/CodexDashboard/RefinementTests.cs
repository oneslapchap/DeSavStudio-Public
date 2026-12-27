using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Web;

internal static class RefinementTests
{
    internal sealed class Lab : IPrototypeLab
    {
        internal bool Pause, Break, Flat, BadCamera, OnlyEarly, Overfit;
        internal int Trials, Frames;
        internal readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly HashSet<int> Seen = [];
        internal readonly HashSet<int> FirstSeeds = [];
        internal readonly List<RenderScenario> Views = [];
        internal readonly HashSet<int> Layouts = [];
        internal Action? BatchFinished;

        public async Task<TouchResult[]> TestAsync(IReadOnlyList<TouchTrial> trials, CancellationToken ct)
        {
            if (Pause)
            {
                Paused.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            if (Break) throw new IOException("Deliberately unavailable");
            Require(trials.Count is >= 1 and <= 64, "bounded simulator inputs");
            var results = new List<TouchResult>();
            foreach (var t in trials)
            {
                ct.ThrowIfCancellationRequested();
                Require(t.Game.Complexity >= 4 && t.Game.Design.Tuning?.Supports(t.Game) != false, "valid adjustment");
                bool neutral = t.Game.Design.Tuning is null;
                if (Trials < 16) FirstSeeds.Add(t.Seed);
                Seen.Add(t.Seed);
                Layouts.Add(t.Game.Seed);
                bool win = Flat || !neutral && (!Overfit || FirstSeeds.Contains(t.Seed));
                int goals = t.Game.Design.Target;
                results.Add(new(win, win ? goals : 1, goals, 18, 0, false, 4, 1, 25, 50, 0, 0));
                Trials++;
            }
            BatchFinished?.Invoke();
            return [.. results];
        }

        public Task<VisibilityResult> InspectAsync(PrototypeGame game, CancellationToken ct, RenderScenario scenario = default)
        {
            ct.ThrowIfCancellationRequested();
            Views.Add(scenario);
            bool changed = game.Design.Tuning?.Glare > 0;
            bool warning = BadCamera && !changed && scenario.Start == 0 || changed && OnlyEarly && scenario.Start > 0;
            Frames += 40;
            return Task.FromResult(new VisibilityResult(40, 4, 8, warning ? .25 : .1, warning ? 4 : 0, 22, 4, "", ""));
        }
        public void Dispose() => Disposed.TrySetResult();
    }

    private static void Require(bool good, string note)
    {
        if (!good) throw new Exception($"Local refinement failed · {note}");
    }

    private sealed class ResearchClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PrototypeGame Pilot()
    {
        var scene = DemoGames.Find("voyage").Game;
        return scene with { Platform = GamePlatform.Desktop, Design = scene.Design with { Complexity = 5, Tuning = null } };
    }

    internal static async Task SimulateAsync(CancellationToken ct)
    {
        static PlaytestReport Runs(string main, string bonus) =>
            new(DateTimeOffset.UtcNow, [new("main", main), new("starlight", bonus)]);
        var baseline = Runs("win", "win");
        Require(!CodexProduction.KeepsClearedRounds(baseline, Runs("win", "loss")) &&
            !CodexProduction.KeepsClearedRounds(Runs("loss", "win"), Runs("timeout", "win")) &&
            CodexProduction.KeepsClearedRounds(Runs("loss", "stalled"), Runs("win", "stalled")) &&
            CodexProduction.KeepsClearedRounds(baseline, baseline), "a control adjustment must preserve demonstrated wins");
        var pilot = Pilot();
        static int Views(int seconds) => PrototypeTuner.VisualLimit(116, TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(4));
        Require(Views(-1) == 0 && Views(7) == 0 && Views(8) == 1 && Views(100) == 37 && Views(900) == 116,
            "visual work uses the measured cost and reserves the final verification views");
        var updates = new List<QualityUpdate>();
        using var lab = new Lab { BadCamera = true };
        var cut = DateTimeOffset.UtcNow.AddMinutes(2);
        var best = await new PrototypeTuner(lab, updates.Add, 90).RunAsync(pilot, cut, true, ct);
        var settings = best.Game.Design.Tuning;
        Require(settings is { Glare: > 0 } && settings.Supports(pilot), "applicable settings");
        Require(PrototypeTuner.Apply(best.Game, PrototypeTuning.Neutral).ToJson() == pilot.ToJson(), "only tuning changed");
        Require(best.Report.Trials == lab.Trials && best.Report.Frames == lab.Frames && best.Report.Settings == 90 &&
            lab.Views.Any(v => v.Start > 0) && lab.Views.Any(v => v.LowDetail && v.Wide) && lab.Seen.Count > 10, "independent checks");
        Require(updates.Select(u => u.Percent).SequenceEqual(updates.Select(u => u.Percent).Order()) &&
            updates[^1].Percent is >= 95 and < 100, "monotonic progress before save");

        using var mimic = new Lab { Overfit = true };
        var inconclusive = await new PrototypeTuner(mimic, _ => { }, 6).RunAsync(pilot, cut, false, ct);
        Require(mimic.Seen.Count > 4 && mimic.Views.Count == 0 && inconclusive.Game == pilot, "reject a lucky first result");
        using var regression = new Lab { Flat = true, BadCamera = true, OnlyEarly = true };
        var retained = await new PrototypeTuner(regression, _ => { }, 7).RunAsync(pilot, cut, true, ct);
        Require(retained.Game == pilot && regression.Views.Any(v => v.Start > 0), "reject a worse late view");
        using var noBudget = new Lab();
        retained = await new PrototypeTuner(noBudget, _ => { }).RunAsync(pilot, DateTimeOffset.UtcNow, true, ct);
        Require(noBudget.Trials == 0 && noBudget.Frames == 0 && retained.Game == pilot, "no work after cutoff");
        try
        {
            await new PrototypeTuner(noBudget, _ => { }).RunAsync(pilot, cut, true, new CancellationToken(true));
            throw new Exception("ignored cancellation");
        }
        catch (OperationCanceledException) { }
        var clock = new ResearchClock();
        using var sustained = new Lab { Flat = true, BatchFinished = () => clock.Now = clock.Now.AddMinutes(1) };
        var researchUpdates = new List<QualityUpdate>();
        var duration = TimeSpan.FromMinutes(CodexProduction.ResearchDuration(pilot.Complexity));
        var report = await new PrototypeTuner(sustained, _ => { }).StressAsync(pilot,
            new(pilot, new QualityReport(0, 0, 0, "Opening checked")), clock.Now + duration, researchUpdates.Add, ct, clock);
        Require(duration == TimeSpan.FromHours(1) && clock.Now - DateTimeOffset.UnixEpoch == duration &&
            report.Report.Trials >= 3_500 && sustained.Layouts.Count >= 25 && sustained.Seen.Count >= 850,
            "an early or flat comparison still benchmarks fresh inputs and layouts across the approved hour");
        Require(researchUpdates[0].Percent == 41 && researchUpdates[^1].Percent >= 94 &&
            researchUpdates.Select(u => u.Percent).SequenceEqual(researchUpdates.Select(u => u.Percent).Order()) &&
            researchUpdates[^1].Message.Contains("additional runs"), "long-running work reports actual trial counts and forward progress");
        Console.WriteLine("REFINEMENT_SIM_PASS bounded search, paired comparison, overfit and late visibility rejection, deadline");
    }

    internal static async Task StorageAsync(IGameLibrary library, CancellationToken ct)
    {
        var game = Pilot();
        GameVersion Make(string id, PrototypeGame design) =>
            new(id, game.GameId, "Fixture", design.ToJson(), "pilot", DateTimeOffset.UtcNow);
        await library.SaveVersionAsync(Make("pilot", game) with { ParentId = null });
        var next = Make("comparison", PrototypeTuner.Apply(game, new(Rate: 101)));
        await library.SetGameDeletedAsync(game.GameId, true);
        Require(!await library.TryAppendVersionAsync(next, ct), "no changes in Trash");
        await library.SetGameDeletedAsync(game.GameId, false);
        Require(!await library.TryAppendVersionAsync(Make("unchanged", game), ct), "no empty revision");
        var races = await Task.WhenAll(library.TryAppendVersionAsync(next, ct),
            library.TryAppendVersionAsync(next with { Id = "alternative" }, ct));
        Require(races.Count(r => r) == 1 && !await library.TryAppendVersionAsync(next, ct), "one current child");
        Require((await library.ReadAsync()).Versions.Count(v => v.GameId == game.GameId) == 2, "pilot retained");
        Console.WriteLine("REFINEMENT_SQL_PASS Trash, unchanged, stale and competing revisions");
    }
}
