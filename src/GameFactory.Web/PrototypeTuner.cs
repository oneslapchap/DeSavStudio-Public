using GameFactory.Core;
using static GameFactory.Web.TouchTrial;

namespace GameFactory.Web;

internal sealed record QualityUpdate(int Percent, string Message);
internal sealed record QualityReport(int Trials, int Frames, int Settings, string Summary, string? VersionId = null,
    bool Complete = false, TimeSpan Elapsed = default);
internal sealed record Refinement(PrototypeGame Game, QualityReport Report);

// The pilot is always playable before this search starts. Compare settings
// with identical input errors, then recheck the best on unseen input sequences.
// All observations use the selected game, course, physics and original seed.
internal sealed class PrototypeTuner(IPrototypeLab lab, Action<QualityUpdate> report, int candidateLimit = 6273)
{
    private int trials, frames, tested;
    private bool complete;
    private readonly HashSet<int> usedSeeds = [];
    private sealed record Observation(PrototypeTuning Tuning, TouchResult[] Runs)
    {
        internal double Value => Runs.Average(Score) - Distance(Tuning) * 0.001;
        internal int Wins => Runs.Count(r => r.Won);
    }

    private static double Distance(PrototypeTuning tuning) =>
        Math.Abs(tuning.Rate - 100) / 8d + Math.Abs(tuning.Response - 100) / 20d + tuning.Center / 8d +
        Math.Abs(tuning.View) / 4d + tuning.Glare / 12d;

    // Reward dependable interactions and readable progress. Avoid equating
    // raw speed with quality or shrinking the goal to improve the pass rate.
    private static double Score(TouchResult r)
    {
        var completed = r.Won ? 0.57 : 0;
        var progress = 0.3 * r.Score / r.Target;
        var opening = r.FirstGoal < 0 ? 0 : 0.05 / (1 + r.FirstGoal / 8);
        var rhythm = 0.08 / (1 + r.LongestGap / 12);
        var hits = Math.Min(0.12, r.Damage * 0.023 + r.Hits * 0.006);
        return completed + progress + opening + rhythm - hits - (r.Stalled ? 0.25 : 0);
    }

    internal static PrototypeGame Apply(PrototypeGame game, PrototypeTuning tuning) =>
        game with { Design = game.Design with { Tuning = tuning == PrototypeTuning.Neutral ? null : tuning } };

    private static PrototypeTuning[] Candidates(PrototypeGame game, int limit, Random random)
    {
        var start = game.Design.Tuning ?? PrototypeTuning.Neutral;
        var grid = new List<PrototypeTuning>();
        foreach (var rate in Enumerable.Range(92, 17))
        foreach (var response in game.UsesAnalogSteering ? Enumerable.Range(80, 41) : new[] { 100 })
        foreach (var center in game.UsesAnalogSteering ? Enumerable.Range(0, 9) : new[] { 0 })
        {
            var next = start with { Rate = rate, Response = response, Center = center };
            if (next != start) grid.Add(next);
        }
        // Start with single-parameter neighbours, then cover combinations
        // across the range even if a shorter approval cuts the search short.
        var shuffled = grid.ToArray();
        random.Shuffle(shuffled);
        return [start, .. shuffled.OrderBy(p =>
                (p.Rate == start.Rate ? 0 : 1) + (p.Response == start.Response ? 0 : 1) +
                (p.Center == start.Center ? 0 : 1) == 1 ? 0 : 1).Take(Math.Max(1, limit - 1))];
    }

    private int[] Seeds(Random random, int count)
    {
        var seeds = new int[count];
        for (int i = 0; i < seeds.Length; i++)
            do { seeds[i] = random.Next(); } while (!usedSeeds.Add(seeds[i]));
        return seeds;
    }

    private async Task<Observation[]> Measure(PrototypeGame game, PrototypeTuning[] settings, int[] seeds,
        DateTimeOffset stop, Action<int> notify, CancellationToken ct)
    {
        var rounds = new List<Observation>();
        var stride = seeds.Length * Profiles.Length;
        var chunk = Math.Max(1, 64 / stride);
        foreach (var settingsBatch in settings.Chunk(chunk))
        {
            ct.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= stop) break;
            var runs = new List<TouchResult>();
            var cases = from tuning in settingsBatch
                        let candidate = Apply(game, tuning)
                        from seed in seeds
                        from profile in Profiles
                        select new TouchTrial(candidate, seed, profile);
            foreach (var batch in cases.Chunk(64))
            {
                if (DateTimeOffset.UtcNow >= stop) return [.. rounds];
                var values = await lab.TestAsync(batch, ct);
                if (values.Length != batch.Length) throw new IOException("Incomplete controls test.");
                trials += values.Length;
                runs.AddRange(values);
                notify(rounds.Count + runs.Count / stride);
            }
            for (int i = 0; i < settingsBatch.Length; i++)
                rounds.Add(new(settingsBatch[i], runs.GetRange(i * stride, stride).ToArray()));
        }
        return [.. rounds];
    }

    private static bool Improvement(Observation baseline, Observation alternative)
    {
        if (alternative.Wins < baseline.Wins ||
            alternative.Runs.Count(r => r.Stalled) > baseline.Runs.Count(r => r.Stalled)) return false;
        // A seed, not each individual player on it, is an independent observation.
        // Confirm on held-out seeds. Don't trade away a precise player's route.
        var pairs = alternative.Runs.Zip(baseline.Runs).ToArray();
        for (int i = 0; i < Profiles.Length; i++)
        {
            var profile = pairs.Where((_, n) => n % Profiles.Length == i).ToArray();
            if (profile.Count(p => p.First.Won) < profile.Count(p => p.Second.Won) - (i == 0 ? 0 : profile.Length / 20) ||
                profile.Average(p => Score(p.First) - Score(p.Second)) < -0.02) return false;
        }
        var gains = pairs.Chunk(Profiles.Length).Select(group => group.Average(p => Score(p.First) - Score(p.Second))).ToArray();
        double gain = gains.Average();
        var error = Math.Sqrt(gains.Sum(g => Math.Pow(g - gain, 2)) / (gains.Length * (gains.Length - 1.0)));
        return gain > Math.Max(0.01, 1.96 * error);
    }

    private int percent;
    private void Progress(int value, string message)
    {
        percent = Math.Clamp(value, percent, 99);
        report(new(percent, $"{message} · {trials:N0} simulated runs · {frames:N0} rendered frames"));
    }

    private async Task<(PrototypeTuning Choice, string Summary)> ControlsAsync(
        PrototypeGame game, Random random, DateTimeOffset stop, CancellationToken ct)
    {
        var baseline = game.Design.Tuning ?? PrototypeTuning.Neutral;
        var grid = Candidates(game, candidateLimit, random);
        var start = DateTimeOffset.UtcNow;
        var budget = stop - start;
        if (budget < TimeSpan.FromSeconds(5)) return (baseline, "No time remained for control comparisons.");
        DateTimeOffset At(double part) => start + budget * part;
        Progress(2, "Measuring response with four simulated playing styles");
        var firstSeeds = Seeds(random, 4);
        var probe = await Measure(game, grid.Take(4).ToArray(), firstSeeds, At(.35), _ => { }, ct);
        tested = probe.Length;
        if (tested < 2) return (baseline, "Insufficient time to compare controls.");
        // Size the first screen from the measured cost of this actual game.
        // Reserve time for independent rechecks and the final game verifier.
        double cost = Math.Max(0.001, (DateTimeOffset.UtcNow - start).TotalSeconds / tested);
        int limit = Math.Clamp((int)(budget.TotalSeconds * .33 / cost), tested, grid.Length);
        var first = await Measure(game, grid.Skip(tested).Take(limit - tested).ToArray(), firstSeeds, At(.37), n =>
        {
            var countSoFar = tested + n;
            var spent = DateTimeOffset.UtcNow - start;
            var estimate = spent * ((double)(limit - countSoFar) / countSoFar);
            var remaining = At(.37) - DateTimeOffset.UtcNow;
            if (remaining < estimate) estimate = remaining;
            string time = estimate.TotalMinutes >= 1 ? $" · ~{Math.Ceiling(estimate.TotalMinutes):N0} min left in this step" : "";
            Progress(3 + 30 * countSoFar / limit, $"Comparing {countSoFar:N0} of {limit:N0} control settings{time}");
        }, ct);
        tested += first.Length;
        complete = tested == grid.Length;
        Observation[] observations = [.. probe, .. first];
        var best = baseline;
        var rounds = new (int Seeds, double Until, int Progress)[] { (12, .59, 34), (32, .76, 49), (80, .89, 61) };
        foreach (var round in rounds)
        {
            var reference = observations[0];
            var ranked = observations.Skip(1).OrderByDescending(o => o.Value)
                .Where(o => o.Value > reference.Value + .002)
                .Take(Math.Max(1, observations.Length / 5)).Select(o => o.Tuning).ToArray();
            if (ranked.Length == 0) return (baseline, "The original controls held up best in the comparison.");
            best = ranked[0];
            if (ranked.Length == 1) break;
            if (DateTimeOffset.UtcNow >= At(round.Until)) { complete = false; break; }
            var next = await Measure(game, [baseline, .. ranked], Seeds(random, round.Seeds), At(round.Until),
                n => Progress(round.Progress + 11 * n / (ranked.Length + 1), $"Retesting the leading {ranked.Length:N0} settings"), ct);
            if (next.Length != ranked.Length + 1) complete = false;
            if (next.Length < 2) break;
            observations = next;
            best = observations.Skip(1).OrderByDescending(o => o.Value).First().Tuning;
        }
        Progress(73, "Checking the strongest settings on fresh inputs");
        int count = Math.Clamp((int)((stop - DateTimeOffset.UtcNow).TotalSeconds / cost * 1.8), 16, 192);
        var pair = await Measure(game, [baseline, best], Seeds(random, count), stop,
            n => Progress(74 + n * 3, "Testing for regressions with previously unseen inputs"), ct);
        if (pair.Length != 2)
        {
            complete = false;
            return (baseline, "The deadline arrived before independent verification.");
        }
        if (!Improvement(pair[0], pair[1])) return (baseline, "The extra trials showed no reliable control improvement.");
        return (best, $"Confirmed better control results on {count} fresh input sequences per style. " +
            $"Simulated wins went from {pair[0].Wins} to {pair[1].Wins} out of {count * Profiles.Length}.");
    }

    private static double Risk(VisibilityResult result) =>
        (double)result.RiskySamples / result.Samples +
        Math.Max(0, .3 * (3 - result.MinContrast)) +
        (result.TargetSamples == 0 ? 0 : Math.Max(0, .3 * (3 - result.MinTargetContrast))) +
        2 * Math.Max(0, result.MaxBrightnessJump - .16);

    private async Task<VisibilityResult> ReadAsync(PrototypeGame game, PrototypeTuning settings,
        RenderScenario scene, CancellationToken ct)
    {
        var result = await lab.InspectAsync(Apply(game, settings), ct, scene);
        frames += result.Samples;
        return result;
    }

    private static bool NoWorse(VisibilityResult before, VisibilityResult after) =>
        Risk(after) <= Risk(before) + .002 && after.Samples >= before.Samples &&
        (before.TargetSamples == 0 || after.TargetSamples >= Math.Max(1, before.TargetSamples * 9 / 10)) &&
        after.MinContrast >= Math.Min(3, before.MinContrast) - .02 &&
        (before.TargetSamples == 0 || after.MinTargetContrast >= Math.Min(3, before.MinTargetContrast) - .02) &&
        after.MaxBrightnessJump <= Math.Max(.16, before.MaxBrightnessJump) + .01;

    // Measure the first two views on this computer. Leave enough time
    // to recheck the best adjustment on three independent captures.
    internal static int VisualLimit(int options, TimeSpan available, TimeSpan firstPair)
    {
        double seconds = Math.Max(.001, firstPair.TotalSeconds / 2);
        double budget = Math.Min(available.TotalSeconds * .75, available.TotalSeconds - 3 * seconds);
        return (int)Math.Clamp(Math.Floor(budget / seconds), 0, options);
    }

    private async Task<(PrototypeTuning Choice, string Summary)> VisualsAsync(
        PrototypeGame game, PrototypeTuning baseline, DateTimeOffset stop, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow >= stop) return (baseline, "No time remained to inspect graphics.");
        var normal = RenderScenario.Opening;
        var wide = new RenderScenario(0, game.HasMovableLens ? 1 : 0, true, true);
        Progress(80, "Measuring rendered contrast and changes in brightness");
        var probeStart = DateTimeOffset.UtcNow;
        var opening = await ReadAsync(game, baseline, normal, ct);
        if (DateTimeOffset.UtcNow >= stop) return (baseline, "Kept the original camera at the deadline.");
        var panorama = await ReadAsync(game, baseline, wide, ct);
        bool testWide = Risk(panorama) > Risk(opening);
        var original = testWide ? panorama : opening;
        if (Risk(original) == 0) return (baseline, "No visibility warnings in either sampled viewport.");
        var start = DateTimeOffset.UtcNow;
        var cutoff = start + (stop - start) * .75;
        var best = baseline;
        double lowest = Risk(original);
        var options = (from angle in (game.HasMovableLens ? Enumerable.Range(-4, 9) : new[] { 0 })
                       from glare in Enumerable.Range(0, 13)
                       let option = baseline with { View = angle, Glare = glare }
                       where option != baseline
                       orderby Distance(option)
                       select option).Take(candidateLimit).ToArray();
        var limit = VisualLimit(options.Length, stop - start, start - probeStart);
        int inspected = 0;
        while (inspected < limit && DateTimeOffset.UtcNow < cutoff)
        {
            var next = options[inspected];
            var cost = inspected == 0 ? (start - probeStart) / 2 : (DateTimeOffset.UtcNow - start) / inspected;
            var estimate = cost * (limit - inspected);
            string time = estimate.TotalMinutes >= 1 ? $" · ~{Math.Ceiling(estimate.TotalMinutes):N0} min left in this step" : "";
            Progress(82 + 10 * inspected / limit, $"Checking visibility at setting {inspected + 1} of up to {limit}{time}");
            var reading = await ReadAsync(game, next, testWide ? wide : normal, ct);
            inspected++;
            if (NoWorse(original, reading) && Risk(reading) + .005 < lowest)
            {
                best = next;
                lowest = Risk(reading);
                if (lowest == 0) break;
            }
        }

        if (inspected < options.Length && lowest > 0) complete = false;
        if (best != baseline && DateTimeOffset.UtcNow < stop)
        {
            Progress(93, "Rechecking readability on another viewport and a later section");
            var second = await ReadAsync(game, best, testWide ? normal : wide, ct);
            if (NoWorse(testWide ? opening : panorama, second) && DateTimeOffset.UtcNow < stop)
            {
                var later = new RenderScenario(3, game.HasMovableLens ? 2 : 0, true, false);
                var control = await ReadAsync(game, baseline, later, ct);
                if (DateTimeOffset.UtcNow < stop && NoWorse(control, await ReadAsync(game, best, later, ct)))
                    return (best, "Reduced measured visibility risks and checked two other views.");
            }
        }
        return (baseline, "Kept the original camera and lighting. " + original.Suggestion);
    }

    internal async Task<Refinement> RunAsync(PrototypeGame pilot, DateTimeOffset deadline, bool render, CancellationToken ct)
    {
        if (candidateLimit < 2)
            throw new ArgumentException("Compare at least two settings.");
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        bool graphics = render && pilot.HasPerspective;
        var stop = graphics ? now + (deadline - now) * .78 : deadline;
        var (choice, summary) = pilot.Complexity == 5
            ? await ControlsAsync(pilot, new Random(pilot.Seed), stop, ct)
            : (pilot.Design.Tuning ?? PrototypeTuning.Neutral, "Checked the authored controls.");
        if (graphics)
        {
            try
            {
                var visuals = await VisualsAsync(pilot, choice, deadline, ct);
                choice = visuals.Choice;
                summary += " " + visuals.Summary;
            }
            catch (Exception e) when (e is IOException or TimeoutException or System.Text.Json.JsonException or
                System.ComponentModel.Win32Exception or InvalidDataException)
            {
                complete = false;
                summary += " The graphics check was incomplete. Kept the original camera and lighting.";
            }
        }
        ct.ThrowIfCancellationRequested();
        if (!choice.Supports(pilot)) throw new InvalidDataException("This adjustment does not fit the selected controls.");
        Progress(96, "Reviewing the comparison");
        return new(Apply(pilot, choice), new(trials, frames, tested, summary, Complete: complete && DateTimeOffset.UtcNow < deadline));
    }

    internal async Task<Refinement> DevelopAsync(PrototypeGame game, DateTimeOffset until, bool keepFeel,
        Action<QualityUpdate> update, CancellationToken ct)
    {
        var start = DateTimeOffset.UtcNow;
        var render = game.HasPerspective && (game.VisualDetail >= 3 || game.Complexity == 5);
        var initial = !keepFeel && (game.Complexity == 5 || render)
            ? await RunAsync(game, start + (until - start) * .38, render, ct)
            : new Refinement(game, new QualityReport(0, 0, 0, "Testing the authored build."));
        return await StressAsync(game, initial, until, update, ct, render: render);
    }

    // Keep measuring new input errors after the search has found its best candidate.
    // Alternate the actual opening with independent layouts to catch overfitting.
    internal async Task<Refinement> StressAsync(PrototypeGame pilot, Refinement comparison, DateTimeOffset deadline,
        Action<QualityUpdate> update, CancellationToken ct, TimeProvider? clock = null, bool render = false)
    {
        clock ??= TimeProvider.System;
        var start = clock.GetUtcNow();
        var budget = deadline - start;
        if (budget <= TimeSpan.Zero) return comparison;

        var random = new Random(pilot.Seed ^ 0x379225);
        bool comparing = pilot.Design.Tuning != comparison.Game.Design.Tuning;
        bool renderUnavailable = false;
        int[] originalWins = new int[Profiles.Length], candidateWins = new int[Profiles.Length];
        int originalStalls = 0, candidateStalls = 0, waves = 0, stressTrials = 0, selectedTrials = 0, rendered = 0, visualRegressions = 0;
        var nextWave = TimeSpan.Zero;
        update(new(41, $"Starting development checks · ~{Math.Ceiling(budget.TotalMinutes):N0} min of comparisons"));
        while (clock.GetUtcNow() < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var waveStart = clock.GetUtcNow();
            var remaining = deadline - waveStart;
            if (remaining <= TimeSpan.Zero) break;
            using var wave = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (clock == TimeProvider.System) wave.CancelAfter(remaining);
            var layout = waves % 2 == 0 ? pilot.Seed : random.Next();
            var inputs = Seeds(random, remaining > nextWave ? 16 : 1);
            async Task<TouchResult[]> TryAsync(PrototypeGame game)
            {
                var batch = inputs.SelectMany(seed => Profiles.Select(profile => new TouchTrial(game with { Seed = layout }, seed, profile))).ToArray();
                var results = await lab.TestAsync(batch, wave.Token);
                if (results.Length != batch.Length) throw new IOException("Incomplete stress playtest.");
                stressTrials += results.Length;
                return results;
            }
            TouchResult[] original, candidate;
            try
            {
                if (render && waves % 3 == 0 && remaining > TimeSpan.FromSeconds(15))
                {
                    var view = new RenderScenario(waves == 0 ? 0 : random.Next(1, 21), pilot.HasMovableLens ? random.Next(0, 3) : 0,
                        waves % 2 == 0, waves % 4 == 0);
                    try
                    {
                        var before = await lab.InspectAsync(pilot, wave.Token, view);
                        rendered += before.Samples;
                        if (comparing)
                        {
                            var after = await lab.InspectAsync(comparison.Game, wave.Token, view);
                            rendered += after.Samples;
                            if (!NoWorse(before, after)) visualRegressions++;
                        }
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or
                        System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
                    {
                        render = false;
                        renderUnavailable = true;
                    }
                }
                original = await TryAsync(pilot);
                candidate = comparing ? await TryAsync(comparison.Game) : original;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && wave.IsCancellationRequested) { break; }
            selectedTrials += original.Length;
            for (int i = 0; i < original.Length; i++)
            {
                if (original[i].Won) originalWins[i % Profiles.Length]++;
                if (candidate[i].Won) candidateWins[i % Profiles.Length]++;
                if (original[i].Stalled) originalStalls++;
                if (candidate[i].Stalled) candidateStalls++;
            }
            waves++;
            var now = clock.GetUtcNow();
            nextWave = TimeSpan.FromSeconds(Math.Max(1, (now - waveStart).TotalSeconds * 1.25));
            int percent = 41 + (int)(Math.Clamp((now - start).TotalSeconds / budget.TotalSeconds, 0, 1) * 55);
            update(new(percent, $"Development checks · {stressTrials:N0} additional runs · {rendered:N0} additional frames · " +
                $"~{Math.Max(0, Math.Ceiling((deadline - now).TotalMinutes)):N0} min left in this phase"));
        }

        bool regressed = comparing && waves > 0 &&
            (originalWins.Zip(candidateWins).Any(pair => pair.First > pair.Second + Math.Max(1, waves * 16 / 100)) ||
                originalStalls < candidateStalls || visualRegressions > 0);
        var summary = $"{comparison.Report.Summary} Stress-tested {stressTrials:N0} runs across {waves:N0} batches. " +
            $"The selected settings cleared {(regressed ? originalWins : candidateWins).Sum():N0} of {selectedTrials:N0} simulated runs.";
        if (rendered > 0) summary += $" Inspected {rendered:N0} additional rendered frames.";
        if (renderUnavailable) summary += " Rendered checks were unavailable during part of this session.";
        if (regressed) summary += " Kept the authored settings after detecting a regression.";
        return new(regressed ? pilot : comparison.Game, comparison.Report with
        {
            Trials = comparison.Report.Trials + stressTrials,
            Frames = comparison.Report.Frames + rendered,
            Summary = summary,
            Complete = waves > 0
        });
    }
}
