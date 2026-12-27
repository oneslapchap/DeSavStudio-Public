using GameFactory.Attempts;
using GameFactory.Dispatch;

var workspace = Directory.CreateTempSubdirectory("desav-attempts-");
try
{
    string digest = new('a', 64);
    var clock = new TestClock(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
    var competingFile = Path.Combine(workspace.FullName, "competing.sqlite3");
    var competing = new SqliteAttemptLedger(competingFile, clock);
    using var gate = new Barrier(2);
    Task<bool> Allocate(string id) => Task.Run(async () =>
    {
        gate.SignalAndWait();
        return await new SqliteAttemptLedger(competingFile, clock).TryReserveAsync(Attempt(id, id, "fake-a", 30), 50, default);
    });
    var allocated = await Task.WhenAll(Allocate("first"), Allocate("second"));
    Check(allocated.Count(value => value) == 1 && (await competing.ReadAsync(default)).Count == 1,
        "R07 competing reserves cannot overdraw budget");

    var recoveryFile = Path.Combine(workspace.FullName, "recovery.sqlite3");
    var recovery = new SqliteAttemptLedger(recoveryFile, clock);
    Check(await recovery.TryReserveAsync(Attempt("before-stop", "job", "fake-a", 30), 50, default), "first reservation");
    var restarted = new SqliteAttemptLedger(recoveryFile, clock);
    Check((await restarted.ReadAsync(default)).Single().State == AttemptState.Reserved, "R09 restart retains unresolved attempt");
    Check(!await restarted.TryReserveAsync(Attempt("duplicate-charge", "job", "fake-b", 10), 50, default),
        "R09 switch is blocked while prior attempt unresolved");
    await restarted.FinishAsync("before-stop", new ProviderResult(ProviderOutcome.Unknown), null, default);
    Check((await restarted.ReadAsync(default)).Single().State == AttemptState.PendingReconciliation, "unknown state is durable");
    Check(!await recovery.TryReserveAsync(Attempt("held-cash", "another-job", "fake-a", 21), 50, default),
        "unresolved attempt still holds maximum cost");
    var reconciliation = new ProviderResult(ProviderOutcome.Completed, "untrusted output payload", "fake/a", "req_2", InputTokens: 125, OutputTokens: 31);
    await recovery.FinishAsync("before-stop", reconciliation, 25, default);
    await restarted.FinishAsync("before-stop", reconciliation, 25, default);
    await MustThrow<InvalidOperationException>(() => recovery.FinishAsync("before-stop", reconciliation, 12, default));
    var audited = (await restarted.ReadAsync(default)).Single();
    Check(audited.State == AttemptState.Settled && audited.SettledCents == 25 && audited.ReportedModel == "fake/a"
        && audited.ProviderRequestId == "req_2" && audited.InputTokens == 125 && audited.OutputTokens == 31,
        "one immutable settlement with usage");
    Check(!File.ReadAllText(recoveryFile).Contains("untrusted output payload", StringComparison.Ordinal), "payload omitted from SQLite");
    Check(!await restarted.TryReserveAsync(Attempt("before-stop", "another-job", "fake-b", 10), 50, default), "attempt IDs are single use");
    Check(!await restarted.TryReserveAsync(Attempt("after-completion", "job", "fake-b", 10), 50, default), "completed job is terminal");

    var cooldownFile = Path.Combine(workspace.FullName, "cooldown.sqlite3");
    var cooldown = new SqliteAttemptLedger(cooldownFile, clock);
    foreach (string provider in new[] { "fake-a", "fake-b" })
    {
        Check(await cooldown.TryReserveAsync(Attempt(provider, "rate-job", provider, 0), 0, default), "fake starts under zero cap");
        await cooldown.FinishAsync(provider, new ProviderResult(ProviderOutcome.RateLimited, RetryAt: clock.GetUtcNow().AddMinutes(5)), 0, default);
    }
    var resumed = new SqliteAttemptLedger(cooldownFile, clock);
    Check((await resumed.ReadAsync(default)).All(entry => entry.RetryAt == clock.GetUtcNow().AddMinutes(5)),
        "R08 provider retry time is visible after restart");
    foreach (string provider in new[] { "fake-a", "fake-b" })
    {
        Check(!await resumed.TryReserveAsync(Attempt($"retry-{provider}", "rate-job", provider, 0), 0, default),
            "R08 restart retains each unavailable provider cooldown");
    }
    clock.Now = clock.Now.AddMinutes(5);
    Check(await resumed.TryReserveAsync(Attempt("after-cooldown", "rate-job", "fake-b", 0), 0, default), "retry after cooldown");
    Check(await restarted.TryReserveAsync(Attempt("last", "failed-job", "fake-b", 25), 50, default), "R12 can use remaining cost allowance");
    await restarted.FinishAsync("last", new ProviderResult(ProviderOutcome.InvalidOutput), 25, default);
    Check(!await restarted.TryReserveAsync(Attempt("over-limit", "failed-job", "fake-c", 1), 50, default), "R12 provider switch cannot reset spend cap");

    var cutoff = new SqliteAttemptLedger(Path.Combine(workspace.FullName, "cutoff.sqlite3"), clock);
    for (int attempt = 0; attempt < 4; attempt++)
    {
        string id = $"repair-{attempt}";
        Check(await cutoff.TryReserveAsync(Attempt(id, "repair-job", $"fake-{attempt % 2}", 0), 0, default),
            "initial attempt and three repairs permitted");
        await cutoff.FinishAsync(id, new ProviderResult(ProviderOutcome.InvalidOutput), 0, default);
    }
    Check(!await cutoff.TryReserveAsync(Attempt("repair-overflow", "repair-job", "fake-third", 0), 0, default),
        "R12 switching providers cannot reset attempts");
    Check(await cutoff.TryReserveAsync(Attempt("deadline-first", "deadline-job", "fake-a", 0), 0, default),
        "R12 first attempt starts the job clock");
    await cutoff.FinishAsync("deadline-first", new ProviderResult(ProviderOutcome.InvalidOutput), 0, default);
    clock.Now = clock.Now.AddMinutes(10);
    Check(!await cutoff.TryReserveAsync(Attempt("deadline-next", "deadline-job", "fake-b", 0), 0, default),
        "R12 provider switch cannot reset the persisted wall-clock ceiling");
    Console.WriteLine("ATTEMPTS_TEST_PASS concurrent_cap pending_recovery cooldown_restart duplicate_and_terminal aggregate_spend_cap retry_cutoff");

    AttemptReservation Attempt(string id, string job, string provider, int cost) =>
        new(id, job, provider, $"{provider}/model", cost, clock.GetUtcNow(), digest);
}
finally
{
    workspace.Delete(recursive: true);
}

static void Check(bool success, string detail)
{
    if (!success)
    {
        throw new Exception($"Ledger assertion failed: {detail}");
    }
}

static async Task MustThrow<TException>(Func<Task> operation) where TException : Exception
{
    try
    {
        await operation();
    }
    catch (TException)
    {
        return;
    }
    throw new Exception($"Expected {typeof(TException).Name}");
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
