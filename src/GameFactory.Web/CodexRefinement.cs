using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Production;

namespace GameFactory.Web;

internal sealed partial class CodexProduction
{
    internal static int ResearchDuration(int complexity) => complexity switch { 4 => 30, 5 => 60, _ => 0 };
    internal const int MaximumDevelopmentMinutes = 180;
    internal static int DevelopmentTime(int? selected, bool automatic, int complexity, int? graphics,
        int prototypes, int deadline)
    {
        if (selected is < 0 or > MaximumDevelopmentMinutes)
            throw new ArgumentException($"Choose a development time from 0 to {MaximumDevelopmentMinutes} minutes.");
        if (prototypes == 0)
        {
            if (selected is > 0) throw new ArgumentException("Timed development applies to action prototypes.");
            return 0;
        }
        var duration = selected ?? (graphics == PrototypeGame.MaxVisualDetail ? 60 : automatic ? ResearchDuration(complexity) : 0);
        if (duration > 0 && duration * prototypes + 2 > deadline)
        {
            if (selected is null && graphics != PrototypeGame.MaxVisualDetail) return 0;
            throw new ArgumentException($"Set the deadline to at least {duration * prototypes + 2} minutes to fit the selected development time.");
        }
        return duration;
    }

    internal GenerationEstimate? EstimateRefinement(CodexBatchPlan plan)
    {
        if (!plan.Refine || plan.ResearchMinutes != 0) return null;
        var estimates = new List<GenerationEstimate>();
        foreach (var job in plan.Jobs.Where(j => j.Format == "prototype"))
        {
            if (job.Mechanics is not [var mechanic]) return null; // No prediction for an undecided concept.
            var time = timings.EstimateTuning(job.Dimension, plan.Platform, mechanic);
            if (!time.Calibrated) return null;
            estimates.Add(time);
        }
        if (estimates.Count == 0) return null;
        return new(TimeSpan.FromTicks(estimates.Sum(t => t.Low.Ticks)), TimeSpan.FromTicks(estimates.Sum(t => t.High.Ticks)),
            estimates.Min(t => t.Samples), 0);
    }

    // All approved designs are saved first. Local simulations never open an
    // extra CLI dispatch slot. There is one comparison per distinct game.
    private async Task FinishStepAsync(ActiveBatch batch, ProductionSnapshot queue, DateTimeOffset deadline,
        string message, bool rejected, CancellationToken ct)
    {
        var pilots = queue.Paused && batch.Plan.Refine
            ? queue.Jobs.Where(j => j.Status == ProductionJobStatus.Completed && PrototypeGame.IsId(j.GameId))
                .GroupBy(j => j.GameId).Select(g => g.Last()).ToArray()
            : [];
        if (pilots.Length == 0 || ct.IsCancellationRequested)
        {
            batch.Activity.Update(message, BuildStage.Queued, finished: queue.Paused, saved: !rejected, rejected: rejected);
            return;
        }

        batch.Activity.Update("Playable prototype saved. Preparing local comparisons.", BuildStage.Refining,
            saved: !rejected, rejected: rejected);
        for (int index = 0; index < pilots.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var job = pilots[index];
            var remaining = deadline - DateTimeOffset.UtcNow;
            var allowance = remaining / (pilots.Length - index);
            if (allowance < TimeSpan.FromSeconds(15))
            {
                message = "Deadline reached before further tuning. The verified versions remain playable.";
                break;
            }
            var source = (await library.ReadAsync()).VisibleVersions
                .SingleOrDefault(v => v.Id == $"codex-{job.Id}" && v.GameId == job.GameId);
            if (source is null) continue;
            var start = DateTimeOffset.UtcNow;
            if (batch.Plan.ResearchMinutes > 0)
                allowance = TimeSpan.FromMinutes(Math.Min(allowance.TotalMinutes, batch.Plan.ResearchMinutes + 1.5));
            var end = start + allowance < deadline ? start + allowance : deadline;
            if (end <= start) break;
            var verifyTime = TimeSpan.FromSeconds(Math.Clamp(allowance.TotalSeconds / 6, 8, 90));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(end - start);
            DateTimeOffset lastReport = DateTimeOffset.MinValue, lastCheck = DateTimeOffset.MinValue;
            int lastValue = -1;
            void Update(QualityUpdate update)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var now = DateTimeOffset.UtcNow;
                if (batch.Plan.ResearchMinutes > 0 && update.Percent < 98)
                    update = update with { Percent = Math.Clamp((int)(97 * (now - start).TotalSeconds / (end - start).TotalSeconds), 0, 97) };
                if (now - lastCheck >= TimeSpan.FromSeconds(30))
                {
                    var availability = resources.Check();
                    if (!availability.CanDispatch) throw new RefinementPaused(ResourceMessage(availability) ?? "Check system resources.");
                    lastCheck = now;
                }
                // A long session can run thousands of tiny comparisons. Send
                // only meaningful stage changes or a fifteen-second heartbeat.
                if (lastValue == update.Percent && now - lastReport < TimeSpan.FromSeconds(15)) return;
                lastReport = now;
                lastValue = update.Percent;
                batch.Activity.Refining((100 * index + update.Percent) / pilots.Length,
                    $"{source.Name} · {update.Message}");
            }
            QualityReport report;
            try
            {
                using var lab = labFactory?.Invoke() ?? new GodotLab(projectRoot);
                var game = PrototypeGame.Read(source.Manifest);
                var tuning = new PrototypeTuner(lab, Update);
                var checkUntil = end - verifyTime;
                var comparison = batch.Plan.ResearchMinutes > 0
                    ? await tuning.DevelopAsync(game, checkUntil, batch.Plan.Locks.Feel, Update, timeout.Token)
                    : await tuning.RunAsync(game, checkUntil, true, timeout.Token);
                report = comparison.Report;
                if (batch.Plan.ResearchMinutes > 0 && checkUntil - start < TimeSpan.FromMinutes(batch.Plan.ResearchMinutes) - TimeSpan.FromSeconds(1))
                    report = report with { Summary = report.Summary + " The batch cutoff shortened the development session." };
                if (comparison.Game.Design.Tuning != game.Design.Tuning)
                {
                    Update(new(98, "Verifying the adjusted game in Godot"));
                    report = await SaveAdjustmentAsync(batch, source, job, comparison, timeout.Token);
                }
                if (report.Complete)
                    timings.RecordTuning(job.Id, game.Dimension, batch.Plan.Platform, game.Design.Mechanic, DateTimeOffset.UtcNow - start);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                report = new(0, 0, 0, "The deadline arrived during testing. The playable version is unchanged.");
            }
            catch (RefinementPaused unavailable)
            {
                batch.Activity.Update(unavailable.Message + " The playable versions are saved.", finished: true);
                return;
            }
            catch (Exception error)
            {
                // A failed comparison, even a failed candidate verification, cannot undo publication.
                logger.LogWarning(error, "Kept verified prototype {VersionId} after a local comparison failed.", source.Id);
                report = new(0, 0, 0, "Local tuning could not be verified. Kept the playable version.");
            }
            report = report with { Summary = $"{source.Name} · {report.Summary}", Elapsed = DateTimeOffset.UtcNow - start };
            batch.Activity.Refining(100 * (index + 1) / pilots.Length, report.Summary, report);
        }
        batch.Activity.Update(message, finished: true);
    }

    private sealed class RefinementPaused(string message) : Exception(message);

    // A bot can lose a round without invalidating a playable prototype. An
    // optional change, however, must preserve every demonstrated win.
    internal static bool KeepsClearedRounds(PlaytestReport previous, PlaytestReport current)
    {
        var wins = current.Rounds.Where(r => r.Status == "win").Select(r => r.Mode).ToHashSet(StringComparer.Ordinal);
        return wins.Contains("main") && previous.Rounds.All(r => r.Status != "win" || wins.Contains(r.Mode));
    }

    private async Task<QualityReport> SaveAdjustmentAsync(ActiveBatch batch, GameVersion source, ProductionJob job,
        Refinement comparison, CancellationToken ct)
    {
        var before = PrototypeGame.Read(source.Manifest);
        var candidate = comparison.Game;
        var tuning = candidate.Design.Tuning ?? PrototypeTuning.Neutral;
        var result = ArcadeSpecs.Validate(candidate.ToJson());
        if (!batch.Plan.Refine || before.Seed != job.Seed || result.GameId != source.GameId ||
            !tuning.Supports(before) || result.Json != PrototypeTuner.Apply(before, tuning).ToJson() ||
            GamePlatform.Read(result.Json) != batch.Plan.Platform ||
            !batch.Plan.AllowMature && GameAudience.RequiresOptIn(source.GameId, result.Json))
            throw new InvalidDataException("A local comparison can only adjust the approved control and camera settings.");
        GameOffers.CheckApproval(result.Json, batch.Plan.Offer);
        var previous = await PlaytestHistory.ReadAsync(studioData, source.Manifest, ct)
            ?? await CodexCandidateTest.VerifyAsync(projectRoot, source.Manifest, source.GameId, ct, studioData);
        var current = await CodexCandidateTest.VerifyAsync(projectRoot, result.Json, source.GameId, ct, studioData);
        if (!KeepsClearedRounds(previous, current))
            return comparison.Report with { Summary = "Kept the original controls. The final playtest could not clear the main round or repeat an earlier win." };
        var name = batch.Plan.Jobs[0].Source is null ? "Refined demo" : "Playtested refinement";
        var version = new GameVersion($"refined-{job.Id}", source.GameId, $"{before.Design.Title} · {name}",
            result.Json, source.Id, DateTimeOffset.UtcNow);
        // Serialize the short publication boundary with Stop. Check parent,
        // visibility and existing children atomically in the library.
        await control.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (await library.TryAppendVersionAsync(version, ct))
                return comparison.Report with { VersionId = version.Id };
            return comparison.Report with { Summary = "Another version or Trash changed this game. Skipped the adjustment." };
        }
        finally { control.Release(); }
    }
}
