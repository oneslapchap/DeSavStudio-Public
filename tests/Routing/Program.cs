using GameFactory.Routing;

const string Basic = "fake/basic";
const string Advanced = "fake/advanced";
var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

var (router, basic, advanced) = Fixture();
var translation = new RouteTask("translation-1", Capability.Text, 100, "Translate the approved sentence.");
Check(router.Run(translation with { Mode = RouteMode.Local }, now, Valid).Status == RouteStatus.Local,
    "R01 local slider handled directly");
Check(basic.Calls.Count + advanced.Calls.Count == 0, "R01 slider dispatches zero requests");
RoutePlan dryRun = router.Plan(translation, now);
Check(dryRun.Model?.Id == Basic && basic.Calls.Count + advanced.Calls.Count == 0, "R01 dry run is inert");
RouteResult result = router.Run(translation, now, Valid);
Check(result.Status == RouteStatus.Accepted && basic.Calls.Single().ModelId == Basic &&
    advanced.Calls.Count == 0, "R01 translation uses cheapest suitable model");
Console.WriteLine("R01 passed");

(router, basic, advanced) = Fixture();
var coding = new RouteTask("movement-1", Capability.Code, 8_000, "Use provided movement interface.");
RoutePlan plan = router.Plan(coding, now);
Check(plan.Exclusions.Any(item => item.ModelId == Basic && item.Reason == "Missing required capability"),
    "R02 cheaper text-only model excluded with reason");
Check(router.Plan(coding with { ContextRequired = 100_000 }, now).Exclusions
    .Any(item => item.ModelId == Advanced && item.Reason == "Insufficient context"), "R02 oversized context excluded");
result = router.Run(coding, now, Valid);
Check(result.Status == RouteStatus.Accepted && advanced.Calls.Single().ModelId == Advanced &&
    basic.Calls.Count == 0, "R02 suitable coding model reached transport");
Console.WriteLine("R02 passed");

(router, basic, advanced) = Fixture(
    basicReplies: [Output("invalid: malformed schema"), Output("invalid: unknown component")]);
var withCheckpoint = translation with { ApprovedCheckpoint = "completed approved draft" };
result = router.Run(withCheckpoint, now, Valid);
Check(result.Status == RouteStatus.Accepted && basic.Calls.Count == 2 &&
    basic.Calls.All(call => call.ModelId == Basic), "R03 two failures on initial tier");
MockRequest escalated = advanced.Calls.Single();
Check(escalated.ModelId == Advanced && escalated.Attempt == 3 && escalated.Checkpoint == withCheckpoint.ApprovedCheckpoint,
    "R03 higher tier receives completed parts");
Check(result.Attempts.Count == 3 && result.Attempts.Take(2).All(attempt => !attempt.Accepted),
    "R03 attempt outcomes are preserved");
Console.WriteLine("R03 passed");

var until = now.AddMinutes(2);
(router, basic, advanced) = Fixture(basicReplies: [new(MockReplyKind.RateLimited, RetryAt: until)]);
var handoff = withCheckpoint with { AllowedProviders = new HashSet<string> { "a", "b" } };
result = router.Run(handoff, now, Valid);
Check(result.Status == RouteStatus.Accepted, "R04 permitted handoff succeeds");
MockRequest original = basic.Calls.Single();
MockRequest to = advanced.Calls.Single();
Check(to == (original with { ModelId = Advanced, Attempt = 2 }), "R04 same job and approved fields");
Check(router.Plan(handoff, until.AddSeconds(-1)).Exclusions
    .Any(item => item.ModelId == Basic && item.Reason == "Provider cooling down"), "R04 reported cooldown active");
Check(router.Plan(handoff, until).Model?.Id == Basic, "R04 eligible when reported cooldown ends");

(router, basic, advanced) = Fixture(basicReplies: [new(MockReplyKind.RateLimited, RetryAt: until)]);
result = router.Run(handoff with { AllowedProviders = new HashSet<string> { "a" } }, now, Valid);
Check(result.Status == RouteStatus.Paused && advanced.Calls.Count == 0, "R04 forbidden provider receives no data");
(router, basic, advanced) = Fixture(basicReplies: [new(MockReplyKind.RateLimited)]);
result = router.Run(handoff, now, Valid);
Check(result.Status == RouteStatus.Accepted && basic.Calls.Count == 1 && advanced.Calls.Count == 1 &&
    router.Plan(handoff, now.AddDays(1)).Model?.Id == Advanced, "R04 does not invent an unknown retry time");
Console.WriteLine("R04 passed");

(router, basic, advanced) = Fixture();
var pinned = translation with
{
    TaskPreference = new(Advanced),
    GamePreference = new(Basic),
    GlobalPreference = new(Basic)
};
result = router.Run(pinned, now, Valid);
Check(result.Status == RouteStatus.Accepted && basic.Calls.Count == 0 &&
    advanced.Calls.Single().ModelId == Advanced, "R05 per-task preference wins");
result = router.Run(pinned with { TaskPreference = new("fake/unavailable") }, now, Valid);
Check(result.Status == RouteStatus.Paused && result.Reason.Contains("Strict", StringComparison.Ordinal) &&
    basic.Calls.Count == 0 && advanced.Calls.Count == 1, "R05 unavailable strict preference does not fall back");
result = router.Run(pinned with { TaskPreference = new("fake/unavailable", AllowFallback: true) }, now, Valid);
Check(result.Status == RouteStatus.Accepted && basic.Calls.Single().ModelId == Basic, "R05 fallback requires opt-in");
Console.WriteLine("R05 passed");

(router, basic, advanced) = Fixture();
result = router.Run(pinned, now, Valid);
Check(OutboundMatchesDisplayed(result.Attempts.Single().Plan, advanced.Calls.Single()), "R11 outbound ID matches selection");
(router, basic, advanced) = Fixture(advancedWireId: Basic);
result = router.Run(pinned, now, Valid);
Check(!OutboundMatchesDisplayed(result.Attempts.Single().Plan, advanced.Calls.Single()), "R11 detects injected wire mismatch");
Console.WriteLine("R11 passed");

(router, basic, advanced) = Fixture();
result = router.Run(translation with { Mode = RouteMode.LiveOnly }, now, Valid);
Check(result.Status == RouteStatus.Paused && basic.Calls.Count + advanced.Calls.Count == 0, "R13 live-only sends nothing");
result = router.Run(translation, now, Valid);
Check(result.Status == RouteStatus.Accepted && result.Reason.Contains("Mock", StringComparison.Ordinal) &&
    basic.Calls.Single().ModelId == Basic, "R13 labeled mock with no live credentials");
Console.WriteLine("R13 passed");

(router, basic, advanced) = Fixture(
    basicReplies: [Output("bad"), Output("bad")], advancedReplies: [Output("bad"), Output("bad"), Output("valid")]);
result = router.Run(translation, now, Valid);
Check(result.Status == RouteStatus.Rejected && basic.Calls.Count + advanced.Calls.Count == 4,
    "Offline attempts remain bounded after an escalation");
Console.WriteLine("ROUTING_TEST_PASS");

static bool Valid(string output) => output == "valid";
static MockReply Output(string output) => new(MockReplyKind.Output, output);

static bool OutboundMatchesDisplayed(RoutePlan plan, MockRequest captured) =>
    plan.Model?.Id == captured.ModelId;

static void Check(bool success, string label)
{
    if (!success)
    {
        throw new InvalidOperationException(label);
    }
}

(OfflineRouter Router, RecordingFake Basic, RecordingFake Advanced) Fixture(
    MockReply[]? basicReplies = null, MockReply[]? advancedReplies = null, string? advancedWireId = null)
{
    var providerA = new RecordingFake("a", basicReplies ?? [Output("valid")]);
    var providerB = new RecordingFake("b", advancedReplies ?? [Output("valid")], advancedWireId);
    var models = new[]
    {
        new MockModel("a", Basic, Capability.Text, 2_000, Tier: 1, SimulatedCostRank: 1),
        new MockModel("b", Advanced, Capability.Text | Capability.Code, 16_000, Tier: 2, SimulatedCostRank: 2)
    };
    return (new OfflineRouter(models, [providerA, providerB]), providerA, providerB);
}

sealed class RecordingFake(string provider, IEnumerable<MockReply> replies, string? wireId = null) : IMockTransport
{
    private readonly Queue<MockReply> replies = new(replies);
    public string Provider { get; } = provider;
    public List<MockRequest> Calls { get; } = [];

    public MockReply Send(MockRequest request)
    {
        // Tests inspect the recording at the transport, where the model field could be changed.
        MockRequest outbound = wireId is null ? request : request with { ModelId = wireId };
        Calls.Add(outbound);
        return replies.Count > 0
            ? replies.Dequeue() with { ReportedModelId = outbound.ModelId }
            : new(MockReplyKind.Output, "valid", outbound.ModelId);
    }
}
