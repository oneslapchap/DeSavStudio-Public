using GameFactory.Analytics;
using GameFactory.Experiments;

var definition = new ExperimentDefinition(
    "tutorial-v1", "A shorter prompt improves tutorial completion", "tutorial_complete", MinimumPerVariant: 2);
var first = LocalExperiment.Assign(definition, "player-1", ExperimentState.Running, optedIn: true);
var expected = LocalExperiment.Assign(definition with { }, "player-1", ExperimentState.Running, optedIn: true);
Check(first == new ExperimentAssignment(ExperimentVariant.Treatment, true) && first == expected &&
      LocalExperiment.Assign(definition, "player-5", ExperimentState.Running, optedIn: true)
      == new ExperimentAssignment(ExperimentVariant.Control, true),
    "known assignment vectors across independent definitions");
Check(LocalExperiment.Assign(definition, "player-1", ExperimentState.Running, optedIn: false)
    == new ExperimentAssignment(ExperimentVariant.Control, false), "opt-out restores control and stops enrollment");
foreach (var state in new[] { ExperimentState.Stopped, ExperimentState.RolledBack })
{
    Check(LocalExperiment.Assign(definition, "player-1", state, optedIn: true)
        == new ExperimentAssignment(ExperimentVariant.Control, false), "stop and rollback restore control");
}
Check(LocalExperiment.Assign(definition, "player-1", ExperimentState.Running, optedIn: true) == first,
    "resuming retains stable assignments");

var observations = Enumerable.Range(1, 100).Select(i =>
    new ExperimentObservation($"player-{i}", i % 2 == 0, DataSource.SyntheticPlayerFixture)).ToArray();
var control = observations.Where(row =>
    LocalExperiment.Assign(definition, row.ParticipantId, ExperimentState.Running, optedIn: true).Variant
    == ExperimentVariant.Control).Take(2).ToArray();
var treatment = observations.Where(row =>
    LocalExperiment.Assign(definition, row.ParticipantId, ExperimentState.Running, optedIn: true).Variant
    == ExperimentVariant.Treatment).Take(2).ToArray();

var insufficient = LocalExperiment.Summarize(definition, control);
Check(insufficient.Status == ExperimentReportStatus.InsufficientSamples && insufficient.Treatment.Rate is null,
    "minimum applies per variant and zero denominator is unavailable");
var enough = LocalExperiment.Summarize(definition, [.. control, .. treatment, control[0]]);
Check(enough.Status == ExperimentReportStatus.ReadyForReview && enough.Control.Participants == 2 &&
      enough.Treatment.Participants == 2 && enough.Control.ReachedMetric == control.Count(i => i.PrimaryMetricReached),
    "duplicate record is counted once and reports readiness for review only");
Throws(() => LocalExperiment.Summarize(definition,
    [control[0], control[0] with { PrimaryMetricReached = !control[0].PrimaryMetricReached }]), "conflicting participant record");
foreach (var excluded in new[] { DataSource.BotFixture, DataSource.Production })
{
    Throws(() => LocalExperiment.Summarize(definition, [control[0], treatment[0] with { Source = excluded }]),
        "bot and production data are isolated from fixture player reports");
}

const string orchard = "lantern-orchard";
const string tidal = "tidal-post";
var enabled = new PromotionSettings(GloballyEnabled: true, TitleEnabled: true);
Check(CrossPromotion.Decide(enabled, true, PromotionPlacement.MainMenu, 0, orchard, tidal)
    == new PromotionCard(tidal, "More DeSav games"), "labeled local card with consent");
Check(CrossPromotion.Decide(new PromotionSettings(), true, PromotionPlacement.MainMenu, 0, orchard, tidal) is null,
    "promotion is off by default");
Check(CrossPromotion.Decide(enabled with { GloballyEnabled = false }, true, PromotionPlacement.MainMenu, 0, orchard, tidal) is null,
    "global disable");
Check(CrossPromotion.Decide(enabled with { TitleEnabled = false }, true, PromotionPlacement.MainMenu, 0, orchard, tidal) is null,
    "per-title disable");
Check(CrossPromotion.Decide(enabled, false, PromotionPlacement.MainMenu, 0, orchard, tidal) is null, "consent revocation");
Check(CrossPromotion.Decide(enabled, true, PromotionPlacement.ActiveRound, 0, orchard, tidal) is null, "no interruption");
Check(CrossPromotion.Decide(enabled, true, PromotionPlacement.RoundSummary, 1, orchard, tidal) is null, "session cap");
Check(CrossPromotion.Decide(enabled, true, PromotionPlacement.RoundSummary, 0, orchard, orchard) is null, "no self-promotion");

Console.WriteLine("EXPERIMENTS_TEST_PASS stable_assignment insufficiency rollback opt_out origin_isolation promotion_consent");
static void Check(bool success, string description)
{
    if (!success) throw new Exception(description);
}

static void Throws(Action action, string description)
{
    try { action(); }
    catch (ArgumentException) { return; }
    throw new Exception(description);
}
