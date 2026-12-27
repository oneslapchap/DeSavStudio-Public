namespace GameFactory.Routing;

[Flags]
public enum Capability { Text = 1, Code = 2 }

public enum RouteMode { Local, MockAllowed, LiveOnly }
public enum RouteStatus { Local, Accepted, Paused, Rejected }
public enum MockReplyKind { Output, RateLimited }

public sealed record MockModel(
    string Provider,
    string Id,
    Capability Capabilities,
    int ContextLimit,
    int Tier,
    int SimulatedCostRank,
    bool Enabled = true);

public sealed record ModelPreference(string ModelId, bool AllowFallback = false);

public sealed record RouteTask(
    string JobId,
    Capability Capability,
    int ContextRequired,
    string ApprovedInput,
    string ApprovedCheckpoint = "",
    RouteMode Mode = RouteMode.MockAllowed,
    ModelPreference? TaskPreference = null,
    ModelPreference? GamePreference = null,
    ModelPreference? GlobalPreference = null,
    IReadOnlySet<string>? AllowedProviders = null,
    int MinimumTier = 1,
    bool PreferHigherTier = false);

public sealed record RouteExclusion(string ModelId, string Reason);
public sealed record RoutePlan(MockModel? Model, string Reason, IReadOnlyList<RouteExclusion> Exclusions);

// Only explicitly approved fields cross the mock transport boundary.
public sealed record MockRequest(
    string JobId,
    string ModelId,
    string Input,
    string Checkpoint,
    int Attempt);

public sealed record MockReply(
    MockReplyKind Kind,
    string? Output = null,
    string? ReportedModelId = null,
    DateTimeOffset? RetryAt = null);

public interface IMockTransport
{
    string Provider { get; }
    MockReply Send(MockRequest request);
}

public sealed record RouteAttempt(
    RoutePlan Plan,
    MockReplyKind ReplyKind,
    string? ReportedModelId,
    bool Accepted);

public sealed record RouteResult(
    RouteStatus Status,
    string Reason,
    string? Output,
    IReadOnlyList<RouteAttempt> Attempts);
