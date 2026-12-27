using GameFactory.Attempts;
using GameFactory.Dispatch;
using GameFactory.Generation;

const string Input = "A moonlit orchard with a longer warning window.";
const string GoodLevel = """{"flowers":[32,51,60],"windInterval":7,"dangerLimit":6}""";
var root = Directory.CreateTempSubdirectory("desav-generation-");
try
{
    var provider = new RecordingProvider();
    var database = Path.Combine(root.FullName, "attempts.sqlite3");
    var ledger = new SqliteAttemptLedger(database);
    var controller = new GenerationController(ledger, provider, TimeProvider.System);
    var grant = new LiveGrant("fixture", "fake/level", 50, 5, 4000, 256,
        GenerationController.InputDigest(Input), new ProviderPrice(1m, 2m, DateTimeOffset.UtcNow.AddDays(1)));

    var missingPrice = await controller.GenerateAsync("missing-price", Input, 42, grant with { Price = null }, default);
    var expiredPrice = await controller.GenerateAsync("expired-price", Input, 42,
        grant with { Price = grant.Price! with { VerifiedUntil = DateTimeOffset.UtcNow.AddMinutes(-1) } }, default);
    var noBudget = await controller.GenerateAsync("zero-budget", Input, 42, grant with { TotalCents = 0 }, default);
    var scopeChanged = await controller.GenerateAsync("scope", "Unapproved replacement", 42, grant, default);
    Check(!missingPrice.Decision.Eligible && !expiredPrice.Decision.Eligible && !noBudget.Decision.Eligible &&
        !scopeChanged.Decision.Eligible && provider.Calls.Count == 0, "R06 prices, cost or scope deny dispatch");

    provider.Outcome = new ProviderResult(ProviderOutcome.Completed, GoodLevel, "fake/level", "fixture-1", 85, 44);
    var accepted = await controller.GenerateAsync("accepted", Input, 42, grant, default);
    Check(accepted is { Outcome: ProviderOutcome.Completed, Manifest: not null } &&
        provider.Calls.Single().ModelId == "fake/level" && provider.Calls.Single().OutputSchema.ValueKind == System.Text.Json.JsonValueKind.Object,
        "valid fake output becomes a bounded playable manifest");
    var duplicate = await controller.GenerateAsync("accepted", Input, 42, grant, default);
    Check(!duplicate.Decision.Eligible && provider.Calls.Count == 1, "completed job is immutable");

    provider.Outcome = new ProviderResult(ProviderOutcome.Completed,
        """{"flowers":[32,51,60],"windInterval":7,"dangerLimit":9}""", "fake/level", "fixture-2", 85, 44);
    var invalid = await controller.GenerateAsync("invalid", Input, 42, grant, default);
    Check(invalid.Outcome == ProviderOutcome.InvalidOutput && invalid.Manifest is null, "unsafe level cannot be promoted");

    provider.Outcome = new ProviderResult(ProviderOutcome.Unknown);
    var ambiguous = await controller.GenerateAsync("uncertain", Input, 42, grant, default);
    var restarted = new SqliteAttemptLedger(database);
    var paused = await new GenerationController(restarted, provider, TimeProvider.System)
        .GenerateAsync("uncertain", Input, 42, grant, default);
    Check(ambiguous.Outcome == ProviderOutcome.Unknown && !paused.Decision.Eligible && provider.Calls.Count == 3,
        "pending reconciliation survives restart and prevents resend");
    var history = await restarted.ReadAsync(default);
    Check(history.Count == 3 && history.Any(attempt => attempt.State == AttemptState.PendingReconciliation) &&
        history.Any(attempt => attempt.State == AttemptState.Settled && attempt.SettledCents == 1),
        "persisted attempt history and confirmed charges");
    if (args is [var path])
    {
        await File.WriteAllTextAsync(path, accepted.Manifest!);
    }
    Console.WriteLine("GENERATION_TEST_PASS R06 scope dry_run wire_selection validated_candidate duplicate pending_reconciliation");
}
finally
{
    root.Delete(recursive: true);
}

static void Check(bool success, string description)
{
    if (!success)
    {
        throw new Exception("Generation assertion failed: " + description);
    }
}

sealed class RecordingProvider : IGenerationProvider
{
    public string Id => "fixture";
    public ProviderResult Outcome { get; set; } = new(ProviderOutcome.Unknown);
    public List<ProviderRequest> Calls { get; } = [];

    public Task<ProviderResult> SendAsync(ProviderRequest request, CancellationToken cancellationToken)
    {
        Calls.Add(request);
        return Task.FromResult(Outcome);
    }
}
