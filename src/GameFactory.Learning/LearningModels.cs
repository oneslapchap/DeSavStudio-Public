namespace GameFactory.Learning;

public enum LearningAction
{
    Archive,
    Experiment,
    Expand,
    PrioritizeFullDevelopment
}

public record RatingThresholds(int ArchiveThrough = 4, int ExperimentThrough = 6, int ExpandThrough = 8);
public record RatingRecommendation(LearningAction Action, string Reason, bool IsOwnerOverride);

public record GameDna(string VersionId, string GameId, string? ParentVersionId, string Genre,
    IReadOnlyList<string> Mechanics, string Loop, string Objective, IReadOnlyList<string> Controls,
    string Difficulty, int SessionSeconds, string VisualStyle, string AudioStyle, string Progression,
    string WorldRules, string Economy, string Monetization, string Narrative, IReadOnlyList<string> Components)
{
    public int? OriginalityScore { get; init; }
    public int? PersonalRating { get; init; }
    public decimal? DevelopmentCostEuros { get; init; }
    public decimal? PlayerRetentionPercent { get; init; }
    public decimal? RevenueEuros { get; init; }
    public string? TechnicalStability { get; init; }
}

public record OriginalityWeights(int Mechanics = 30, int Objective = 20, int Controls = 15,
    int Progression = 10, int WorldRules = 10, int VisualStyle = 10, int Narrative = 5);

public enum OriginalityRecommendation
{
    Redesign,
    Revise,
    Accept,
    Prioritize
}

public record OriginalityAssessment(string PriorVersionId, int Score, bool RejectAsReskin,
    OriginalityRecommendation Recommendation, IReadOnlyList<string> Reasons);

public record RatedConcept(GameDna Profile, int Rating);
public record PreferenceSignal(string Category, string Value, int Samples, decimal AverageRating);
public record BatchSlot(long Index, bool Experimental);
public record FailedIdea(string Id, string Concept, string Reason, DateTimeOffset RecordedAt, string? RelatedVersionId = null);
public record OwnerDecision(string VersionId, LearningAction Action, string Reason, DateTimeOffset RecordedAt);
public record LearningSnapshot(IReadOnlyList<GameDna> Profiles, IReadOnlyList<FailedIdea> Failures,
    IReadOnlyList<OwnerDecision> Overrides);
