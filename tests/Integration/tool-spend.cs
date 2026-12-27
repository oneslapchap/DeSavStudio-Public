#:project ../../src/GameFactory.Web/GameFactory.Web.csproj
#:property PublishAot=false

using GameFactory.Web;
using Microsoft.Data.Sqlite;

var work = Directory.CreateTempSubdirectory("desav tool spend ");
try
{
    var time = new FixtureClock(new DateTimeOffset(2026, 1, 30, 23, 58, 0, TimeSpan.Zero));
    var home = Path.Combine(work.FullName, "studio-data");
    ToolSpendLedger Open() => new(home, time);
    var ledger = Open();
    var span = TimeSpan.FromTicks(123456);
    var request = new ToolSpendRequest("job-1", "game-1", "v1", "fixture", new string('a', 64), 8);
    bool Approve(ToolSpendRequest r) => ledger.Approve(r, time.Now.AddMinutes(1));

    Check(ledger.List().Count == 0 && ledger.Summary("game-1") == new ToolSpendSummary(new(), 0, 0, 0, 0) &&
        !Directory.Exists(home), "diagnostics start empty without creating a database");
    Check(!Approve(request) && !ledger.TryReserve(request), "no paid dispatch at default limits");
    Check(ledger.RecordLocal("mesh:1", "game-1", "v1", "blender", span, "mesh triangles", 345) &&
        !Open().RecordLocal("mesh:1", "game-1", "v1", "blender", span, "mesh triangles", 999), "free usage is idempotent");
    var local = Open().List("game-1").Single();
    Check(local is { Tool: "blender", Units: 345, CostCents: 0, Pending: false, OutputLabel: "mesh triangles" } &&
        local.Duration == span && local.CreatedUtc == time.Now && ledger.List("game-2").Count == 0 &&
        File.Exists(Path.Combine(home, "local", "tool-spend.sqlite3")), "durable free usage with exact units and UTC");
    Reject(() => ledger.RecordLocal("x", "g", "v", "tool", span, "/home/user/private", 1));
    Reject(() => ledger.RecordLocal("x", "g", "v", "tool", span, "images", -1));
    Reject(() => ledger.SetLimits(new(10, -1, 10, 10)));
    Reject(() => Approve(request with { InputDigest = "raw input" }));
    Reject(() => Approve(request with { MaximumCents = 0 }));

    var limits = new ToolSpendLimits(10, 12, 17, 20);
    ledger.SetLimits(limits);
    Check(!ledger.TryReserve(request) && !ledger.Approve(request, time.Now), "caps do not grant permission");
    var expired = request with { Id = "expire" };
    Check(Approve(expired), "prior decision stored");
    time.Now = time.Now.AddMinutes(1);
    Check(!Open().TryReserve(expired), "approval expires at boundary");
    Check(Approve(request) && !Approve(request) && ledger.List().Count == 1, "unused approvals are not usage");
    Check(!ledger.TryReserve(request with { Tool = "other" }) && !ledger.TryReserve(request with { GameId = "other" }) &&
        !ledger.TryReserve(request with { VersionId = "v2" }) && !ledger.TryReserve(request with { MaximumCents = 7 }) &&
        !ledger.TryReserve(request with { InputDigest = new string('b', 64) }), "changes invalidate the prior decision");
    Check(Open().TryReserve(request) && !Open().TryReserve(request), "single-use approval survives restart");
    Check(Open().List(limit: 1).Single() is { Pending: true, ReservedCents: 8, CostCents: null } &&
        Open().Summary("game-1") == new ToolSpendSummary(limits, 8, 8, 8, 8), "unknown outcome retains its full maximum");
    var retry = request with { Id = "job-2", VersionId = "v2", Tool = "other", MaximumCents = 3 };
    Check(!Approve(retry), "game cap spans revisions, retries and different tools");
    Check(ledger.Settle(request.Id, 5, span, "tiles", 2) && !ledger.Settle(request.Id, 0, span, "tiles", 1) &&
        !ledger.Settle("mesh:1", 1, span, "tiles", 1), "only held costs can settle once");
    Check(Approve(retry) && ledger.TryReserve(retry), "reported cost frees remaining budget");
    var other = request with { GameId = "game-2", Id = "job-3", MaximumCents = 5 };
    Check(!Approve(other), "daily cap spans games");
    time.Now = time.Now.AddMinutes(1);
    Check(ledger.Summary("game-1") == new ToolSpendSummary(limits, 8, 0, 8, 8), "UTC midnight");
    Check(Approve(other) && Open().TryReserve(other), "new date allows another game");
    Check(Open().List("game-1", limit: 1, versionId: "v1").Single().Id == request.Id &&
        Open().List(versionId: "v2").Single().Id == retry.Id && Open().List("game-2", versionId: "v2").Count == 0,
        "version and game filters combine before limiting results");
    var last = request with { GameId = "game-3", Id = "job-4", MaximumCents = 5 };
    Check(!Approve(last), "monthly cap across dates");
    time.Now = time.Now.AddDays(1);
    Check(ledger.Summary("game-1") == new ToolSpendSummary(limits, 8, 0, 0, 13), "UTC month boundary");
    Check(Approve(last) && ledger.TryReserve(last) && !Approve(last with { Id = "job-5" }), "lifetime cap spans months");
    Check(ledger.Settle(retry.Id, 1, span, "frames", 10) && ledger.Summary("game-1") ==
        new ToolSpendSummary(limits, 6, 5, 5, 16), "late reconciliation uses original dispatch date");

    var race = new ToolSpendLedger(Path.Combine(work.FullName, "race"), time);
    race.SetLimits(new(8, 8, 8, 8));
    var contenders = Enumerable.Range(1, 6).Select(i => request with { Id = $"race-{i}" }).ToArray();
    foreach (var contender in contenders) Check(race.Approve(contender, time.Now.AddMinutes(1)), "approval precedes dispatch");
    var results = await Task.WhenAll(contenders.Select(r => Task.Run(() =>
        new ToolSpendLedger(Path.Combine(work.FullName, "race"), time).TryReserve(r))));
    Check(results.Count(ok => ok) == 1 && race.Summary(request.GameId).LifetimeCents == 8,
        "concurrent connections cannot oversubscribe exact budget");
    Check(race.Settle(race.List().Single().Id, 9, span, "images", 1) &&
        race.Summary(request.GameId) is { LifetimeCents: 9, Limits.LifetimeCents: 0 }, "broken quote freezes paid work");
    race.SetLimits(new(50, 50, 50, 50));
    Check(!contenders.Any(race.TryReserve), "re-enabling limits cannot revive prior approvals");

    var broken = Path.Combine(work.FullName, "damaged");
    Directory.CreateDirectory(broken);
    var file = Path.Combine(broken, "tool-spend.sqlite3");
    File.WriteAllText(file, "unrelated file");
    try
    {
        new ToolSpendLedger(broken).TryReserve(request);
        throw new Exception("Damaged ledger must stop dispatch");
    }
    catch (SqliteException) { }
    Check(File.ReadAllText(file) == "unrelated file", "unreadable data is never reset");
    Console.WriteLine("TOOL_SPEND_PASS free_usage approvals exact_input durable_holds settlement budgets UTC concurrency fail_closed");
}
finally { work.Delete(recursive: true); }

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception($"Tool spending check failed. {message}");
}

static void Reject(Action action)
{
    try { action(); }
    catch (ArgumentException) { return; }
    throw new Exception("Invalid usage or permissions were accepted.");
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
