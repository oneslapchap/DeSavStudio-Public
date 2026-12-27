using GameFactory.Analytics;
using GameFactory.Portfolio;

var start = new DateOnly(2026, 12, 1);
var end = start.AddDays(10);
const string Store = "synthetic store report";
const string Expenses = "synthetic operating ledger";
const string Game = "lantern-orchard";
var duplicatedPayout = Entry("payout-1", PortfolioEntryKind.Payout, 25m, start.AddDays(5));
var rows = new[]
{
    Entry("prior-sale", PortfolioEntryKind.GrossRevenue, 10m, start.AddDays(-1)),
    Entry("prior-fee", PortfolioEntryKind.StoreFee, 2m, start.AddDays(-1)),
    Entry("sale-1", PortfolioEntryKind.GrossRevenue, 30m, start),
    Entry("fee-1", PortfolioEntryKind.StoreFee, 6m, start),
    Entry("cost-1", PortfolioEntryKind.OperatingExpense, 4.5m, start.AddDays(1), source: Expenses),
    duplicatedPayout,
    duplicatedPayout,
    Entry("sale-2", PortfolioEntryKind.GrossRevenue, 10m, start.AddDays(2), currency: "USD"),
    Entry("later", PortfolioEntryKind.GrossRevenue, 99m, end.AddDays(1))
};
var reports = PortfolioReport.Reconcile(rows, start, end);
var eur = reports.Single(report => report.Currency == "EUR");
var usd = reports.Single(report => report.Currency == "USD");
Check(reports.Count == 2 && usd.GrossRevenue == 10m, "Currency separation");
Check(eur.Entries == 4 && eur.GrossRevenue == 30m && eur.Payouts == 25m && eur.Margin == 19.5m, "Deduplicate payout and exclude it from margin");
Check(eur.OpeningStoreReceivable == 8m && eur.ClosingStoreReceivable == 7m && eur.LatestSourceDate == start.AddDays(5), "Opening and closing store receivable with dated receipts");
Check(eur.Sources.SequenceEqual(new[] { Expenses, Store }), "Source identifiers");
Check(PortfolioReport.Reconcile([], start, end).Count == 0, "Empty finance has no invented zero rows");
MustReject(() => PortfolioReport.Reconcile([duplicatedPayout, duplicatedPayout with { Amount = 24m }], start, end));

var sessions = new[]
{
    Session("first", start), Session("first", start.AddDays(1)),
    Session("second", start.AddDays(1)),
    Session("immature", end),
    Session("prior", start.AddDays(-1)), Session("prior", start),
};
var cohort = PortfolioReport.Cohort(sessions, start, end, end, 1);
Check(cohort is { CohortPlayers: 3, EligiblePlayers: 2, ReturningPlayers: 1, Retention: 0.5m },
    "Each participant belongs to their first observed cohort and only matured members count");
var unavailable = PortfolioReport.Cohort([Session("immature", end)], end, end, end, 1);
Check(unavailable.EligiblePlayers == 0 && unavailable.Retention is null, "Zero denominator is unavailable");
MustReject(() => PortfolioReport.Cohort([new SessionRecord("bot", start, DataSource.BotFixture)], start, end, end, 1));

var recommendation = PortfolioReport.Recommend(eur, cohort);
Check(recommendation.Action == "Maintain and collect evidence" && recommendation.Uncertainty.Contains("Synthetic"),
    "Small synthetic cohort cannot justify expansion");
Check(PortfolioReport.Recommend(eur, cohort with { EligiblePlayers = 10, ReturningPlayers = 5 }).Action ==
    "Review a local expansion candidate", "Positive mature example yields review, never an action");
Console.WriteLine(FormattableString.Invariant($"SYNTHETIC {Game} {eur.Currency} {start:yyyy-MM-dd} to {end:yyyy-MM-dd}; latest source {eur.LatestSourceDate:yyyy-MM-dd}; gross {eur.GrossRevenue:0.00}, fees {eur.StoreFees:0.00}, expense {eur.OperatingExpenses:0.00}, payout {eur.Payouts:0.00}, margin {eur.Margin:0.00}, closing store receivable {eur.ClosingStoreReceivable:0.00}."));
Console.WriteLine(FormattableString.Invariant($"SYNTHETIC day-{cohort.Day} cohort {cohort.FirstSeenFrom:yyyy-MM-dd} to {cohort.FirstSeenThrough:yyyy-MM-dd}, observed through {cohort.ObservedThrough:yyyy-MM-dd}: {cohort.ReturningPlayers}/{cohort.EligiblePlayers} matured players; zero denominator unavailable."));
Console.WriteLine($"{recommendation.Action}. {recommendation.Evidence} {recommendation.Uncertainty}");
Console.WriteLine("PORTFOLIO_TEST_PASS payout_reconciliation currency maturity denominator_unavailable synthetic_recommendation");

static PortfolioEntry Entry(string id, PortfolioEntryKind kind, decimal amount, DateOnly date, string currency = "EUR",
    string source = Store) => new(Game, source, id, date, kind, amount, currency);
static SessionRecord Session(string id, DateOnly date) => new(id, date, DataSource.SyntheticPlayerFixture);
static void Check(bool success, string detail)
{
    if (!success) throw new InvalidOperationException(detail);
}
static void MustReject(Action operation)
{
    try { operation(); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException("Expected inconsistent input to be rejected.");
}
