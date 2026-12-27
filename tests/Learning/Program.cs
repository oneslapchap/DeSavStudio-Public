using GameFactory.Learning;

var orchard = GameProfiles.ForGame("lantern-orchard", "orchard-first");
var tidal = GameProfiles.ForGame("tidal-post", "tidal-first");
var clockwork = GameProfiles.ForGame("clockwork-rain", "clockwork-first");
var orchardVariant = GameProfiles.ForGame("lantern-orchard", "orchard-second", orchard.VersionId);
RatedConcept[] reviews = [new(orchard, 4), new(tidal, 6), new(clockwork, 8), new(orchardVariant, 9)];

Require(reviews.Select(review => LearningPolicy.EvaluateRating(review.Rating).Action).SequenceEqual(
    [LearningAction.Archive, LearningAction.Experiment, LearningAction.Expand, LearningAction.PrioritizeFullDevelopment]),
    "four rating bands on separate versions");
Require(LearningPolicy.EvaluateRating(4, LearningAction.Expand) is { Action: LearningAction.Expand, IsOwnerOverride: true },
    "owner override takes precedence");
Require(LearningPolicy.EvaluateRating(4, thresholds: new(3, 5, 7)).Action == LearningAction.Experiment,
    "configurable rating thresholds");
Expect<ArgumentException>(() => LearningPolicy.EvaluateRating(5, thresholds: new(4, 4, 8)));

var cosmetic = orchardVariant with { VisualStyle = "neon city", Narrative = "A city lights up", Mechanics = [" Switch light ", "LURE MOTH", "manage danger"] };
var rejected = LearningPolicy.Compare(cosmetic, orchard);
Require(rejected is { Score: 15, RejectAsReskin: true, Recommendation: OriginalityRecommendation.Redesign } &&
    rejected.Reasons.Any(reason => reason.Contains("original player decisions", StringComparison.Ordinal)),
    "cosmetic changes do not count as gameplay originality");
var distinct = LearningPolicy.Compare(tidal, orchard);
Require(distinct is { Score: 100, RejectAsReskin: false, Recommendation: OriginalityRecommendation.Prioritize } &&
    distinct.Reasons.Any(reason => reason.Contains("Controls", StringComparison.Ordinal)), "reasoned distinct comparison");
var visualBias = new OriginalityWeights(0, 0, 0, 0, 0, 100, 0);
Require(LearningPolicy.Compare(cosmetic, orchard, visualBias).Recommendation == OriginalityRecommendation.Redesign,
    "custom weights cannot promote the same player decisions");
Expect<ArgumentException>(() => LearningPolicy.Compare(cosmetic, orchard, new(Mechanics: 100)));

var signals = LearningPolicy.Learn(reviews);
Require(signals.Contains(new PreferenceSignal("genre", "timing puzzle", 3, 7m)) &&
    signals.Contains(new PreferenceSignal("mechanic", "plan route", 1, 6m)), "preferences retain average and sample size");
Expect<ArgumentException>(() => LearningPolicy.Learn([reviews[0], reviews[0]]));

var batch = LearningPolicy.PlanBatch(100);
Require(batch.Count(slot => slot.Experimental) == 30, "default reserve over meaningful batch");
var first = LearningPolicy.PlanBatch(11, 25);
var second = LearningPolicy.PlanBatch(39, 25, completed: 11);
Require(first.Concat(second).SequenceEqual(LearningPolicy.PlanBatch(50, 25)) &&
    first.Concat(second).Count(slot => slot.Experimental) == 12, "configurable reserve continues at restart cursor");
Require(LearningPolicy.PlanBatch(1, 100, completed: long.MaxValue - 1).Single().Index == long.MaxValue,
    "maximum persisted allocation cursor");

var directory = Directory.CreateTempSubdirectory("desav-learning-");
try
{
    var journal = new LearningJournal(directory.FullName);
    foreach (var review in reviews)
    {
        journal.SaveProfile(review.Profile with { PersonalRating = review.Rating });
    }
    var now = new DateTimeOffset(2026, 12, 23, 18, 30, 0, TimeSpan.Zero);
    var failure = new FailedIdea("daylight-recolor", "Make the orchard brightly colored", rejected.Reasons.Last(), now,
        orchard.VersionId);
    journal.RecordFailure(failure);
    journal.RecordFailure(failure);
    journal.SetOverride(new OwnerDecision(orchard.VersionId, LearningAction.Expand, "Keep developing the original.", now));
    Expect<InvalidOperationException>(() => journal.SaveProfile(orchard with { ParentVersionId = orchardVariant.VersionId }));

    var restored = new LearningJournal(directory.FullName).Read();
    Require(restored.Profiles.Count == 4 &&
        restored.Profiles.Single(item => item.VersionId == orchardVariant.VersionId).ParentVersionId == orchard.VersionId &&
        restored.Profiles.Single(item => item.VersionId == orchardVariant.VersionId).PersonalRating == 9,
        "linked game DNA and profile ratings survive restart");
    Require(restored.Failures.SequenceEqual([failure]) && restored.Overrides.Single().Action == LearningAction.Expand,
        "failed notes and owner overrides survive restart without duplicating notes");

    var firstWriter = new LearningJournal(directory.FullName);
    var secondWriter = new LearningJournal(directory.FullName);
    await Task.WhenAll(
        Task.Run(() => firstWriter.RecordFailure(failure with { Id = "variation-a" })),
        Task.Run(() => secondWriter.RecordFailure(failure with { Id = "variation-b" })));
    Require(journal.Read().Failures.Count == 3, "concurrent journal instances preserve both notes");
}
finally
{
    directory.Delete(recursive: true);
}
Console.WriteLine("LEARNING_TEST_PASS rating_bands owner_override originality preferences lineage experimental_share failed_notes restart concurrency");

static void Require(bool condition, string description)
{
    if (!condition)
    {
        throw new Exception("Learning assertion failed: " + description);
    }
}

static void Expect<T>(Action operation) where T : Exception
{
    try
    {
        operation();
    }
    catch (T)
    {
        return;
    }
    throw new Exception("Expected " + typeof(T).Name);
}
