using System.Text.Json;
using System.Text.Json.Serialization;
using GameFactory.Analytics;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
var path = Path.Combine(AppContext.BaseDirectory, "analytics-fixture.json");
var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), options)
    ?? throw new Exception("Fixture missing.");
Check(fixture.Label.StartsWith("Synthetic", StringComparison.Ordinal), "fixture label");

var defaultBuffer = new LocalSessionBuffer();
Check(!defaultBuffer.TryRecord(fixture.Sessions[0]) && defaultBuffer.Snapshot().Count == 0, "analytics off produces zero records");
Reject<InvalidOperationException>(() => new LocalSessionBuffer(DataSource.Production, enabled: true), "production enable");
var fixtureBuffer = new LocalSessionBuffer(DataSource.SyntheticPlayerFixture, enabled: true);
foreach (var entry in fixture.Sessions)
    Check(fixtureBuffer.TryRecord(entry), "explicit fixture enable");
var botRecord = fixture.Sessions[0] with { Source = DataSource.BotFixture };
Reject<ArgumentException>(() => fixtureBuffer.TryRecord(botRecord), "bot blocked before ingestion");

var from = new DateOnly(2026, 12, 10);
var through = new DateOnly(2026, 12, 17);
var d1 = AnalyticsSummary.Retention(fixtureBuffer.Snapshot(), DataSource.SyntheticPlayerFixture, through, 1);
var d7 = AnalyticsSummary.Retention(fixtureBuffer.Snapshot(), DataSource.SyntheticPlayerFixture, through, 7);
Check(d1.EligiblePlayers == 2 && d1.ReturningPlayers == 1 && d1.Rate == 0.5m, "D1 dedup and mature denominator");
Check(d7.EligiblePlayers == 1 && d7.ReturningPlayers == 1 && d7.Rate == 1m, "D7 mature denominator");
Check(AnalyticsSummary.Retention(defaultBuffer.Snapshot(), DataSource.Production, through, 1).Rate is null, "production retention unavailable");
Reject<ArgumentException>(() => AnalyticsSummary.Retention(
    [.. fixture.Sessions, botRecord], DataSource.SyntheticPlayerFixture, through, 1), "bot blocked in report");
Reject<ArgumentException>(() => AnalyticsSummary.Retention(
    fixture.Sessions, DataSource.Production, through, 1), "fixture cannot populate production");

var finance = AnalyticsSummary.Finance(fixture.Entries, DataSource.SyntheticPlayerFixture, from, through);
Check(finance.EntryCount == 2 && finance.RevenueEur == 18m && finance.CostEur == 4.5m && finance.NetEur == 13.5m,
    "synthetic EUR totals exclude future rows and deduplicate entries");
Check(AnalyticsSummary.Finance([], DataSource.Production, from, through).NetEur is null, "production net unavailable");
Reject<ArgumentException>(() => AnalyticsSummary.Finance(
    fixture.Entries, DataSource.Production, from, through), "fixture cannot populate production accounting");
Reject<ArgumentException>(() => AnalyticsSummary.Finance(
    [.. fixture.Entries, fixture.Entries[0] with { AmountEur = 200m }], DataSource.SyntheticPlayerFixture, from, through),
    "conflicting ledger duplicate rejected");
Console.WriteLine("ANALYTICS_TEST_PASS default_off origin_isolation mature_retention fixture_accounting empty_production");

static void Check(bool success, string check)
{
    if (!success) throw new Exception(check);
}

static void Reject<T>(Action action, string check) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception(check);
}

sealed record Fixture(string Label, SessionRecord[] Sessions, LedgerEntry[] Entries);
