using GameFactory.Analytics;

namespace GameFactory.Portfolio;

public enum PortfolioEntryKind
{
    GrossRevenue,
    StoreFee,
    OperatingExpense,
    Payout
}

public sealed record PortfolioEntry(string Game, string Source, string Reference, DateOnly BookedOn,
    PortfolioEntryKind Kind, decimal Amount, string Currency);

public sealed record CurrencyReconciliation(string Game, string Currency, DateOnly From, DateOnly Through,
    int Entries, DateOnly LatestSourceDate, decimal GrossRevenue, decimal StoreFees, decimal OperatingExpenses,
    decimal Payouts, decimal OpeningStoreReceivable, IReadOnlyList<string> Sources)
{
    public decimal Margin => GrossRevenue - StoreFees - OperatingExpenses;
    public decimal ClosingStoreReceivable => OpeningStoreReceivable + GrossRevenue - StoreFees - Payouts;
    public bool IncompleteSettlementHistory => OpeningStoreReceivable < 0 || ClosingStoreReceivable < 0;
}

public sealed record CohortReport(DateOnly FirstSeenFrom, DateOnly FirstSeenThrough, DateOnly ObservedThrough,
    int Day, int CohortPlayers, int EligiblePlayers, int ReturningPlayers)
{
    public decimal? Retention => EligiblePlayers == 0 ? null : (decimal)ReturningPlayers / EligiblePlayers;
}

public sealed record PortfolioRecommendation(string Action, string Evidence, string Uncertainty);

public static class PortfolioReport
{
    public static IReadOnlyList<CurrencyReconciliation> Reconcile(IEnumerable<PortfolioEntry> entries,
        DateOnly from, DateOnly through)
    {
        if (from > through)
        {
            throw new ArgumentException("The reporting interval is reversed.", nameof(from));
        }

        var rows = new Dictionary<(string Source, string Reference), PortfolioEntry>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Game) || string.IsNullOrWhiteSpace(entry.Source) ||
                string.IsNullOrWhiteSpace(entry.Reference) || !Enum.IsDefined(entry.Kind) || entry.Amount <= 0 ||
                entry.Currency is not { Length: 3 } || entry.Currency.Any(letter => letter is < 'A' or > 'Z'))
            {
                throw new ArgumentException("Ledger entries require game, source, reference, kind, amount and uppercase currency.", nameof(entries));
            }

            var key = (entry.Source, entry.Reference);
            if (!rows.TryAdd(key, entry) && rows[key] != entry)
            {
                throw new ArgumentException("A source reference identifies conflicting ledger rows.", nameof(entries));
            }
        }

        return rows.Values.Where(row => row.BookedOn <= through)
            .GroupBy(row => (row.Game, row.Currency))
            .OrderBy(group => group.Key.Game, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Currency, StringComparer.Ordinal)
            .Select(group => ReconcileGroup(group, from, through))
            .Where(report => report is not null)
            .Select(report => report!)
            .ToArray();
    }

    private static CurrencyReconciliation? ReconcileGroup(
        IGrouping<(string Game, string Currency), PortfolioEntry> rows, DateOnly from, DateOnly through)
    {
        var current = rows.Where(row => row.BookedOn >= from).ToArray();
        if (current.Length == 0)
        {
            return null;
        }

        var opening = rows.Where(row => row.BookedOn < from).Sum(row => row.Kind switch
        {
            PortfolioEntryKind.GrossRevenue => row.Amount,
            PortfolioEntryKind.StoreFee or PortfolioEntryKind.Payout => -row.Amount,
            _ => 0
        });

        return new CurrencyReconciliation(rows.Key.Game, rows.Key.Currency, from, through, current.Length,
            current.Max(row => row.BookedOn),
            Sum(PortfolioEntryKind.GrossRevenue), Sum(PortfolioEntryKind.StoreFee),
            Sum(PortfolioEntryKind.OperatingExpense), Sum(PortfolioEntryKind.Payout), opening,
            rows.Select(row => row.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

        decimal Sum(PortfolioEntryKind kind) => current.Where(row => row.Kind == kind).Sum(row => row.Amount);
    }

    public static CohortReport Cohort(IEnumerable<SessionRecord> sessions, DateOnly firstSeenFrom, DateOnly firstSeenThrough,
        DateOnly observedThrough, int day)
    {
        if (firstSeenFrom > firstSeenThrough || firstSeenThrough > observedThrough || day is < 1 or > 365)
        {
            throw new ArgumentException("The cohort dates or retention day are outside the observed interval.");
        }

        var rows = sessions.ToArray();
        if (rows.Any(row => row.Source != DataSource.SyntheticPlayerFixture || string.IsNullOrWhiteSpace(row.FixturePlayerId)))
        {
            throw new ArgumentException("Only labeled synthetic-player records may be used for this local cohort.", nameof(sessions));
        }

        var members = rows.Where(row => row.Day <= observedThrough)
            .GroupBy(row => row.FixturePlayerId, StringComparer.Ordinal)
            .Where(group =>
            {
                var firstSeen = group.Min(row => row.Day);
                return firstSeen >= firstSeenFrom && firstSeen <= firstSeenThrough;
            }).ToArray();
        var retention = AnalyticsSummary.Retention(members.SelectMany(group => group),
            DataSource.SyntheticPlayerFixture, observedThrough, day);
        return new(firstSeenFrom, firstSeenThrough, observedThrough, day, members.Length,
            retention.EligiblePlayers, retention.ReturningPlayers);
    }

    public static PortfolioRecommendation Recommend(CurrencyReconciliation? finances, CohortReport cohort)
    {
        const string uncertainty = "Synthetic fixtures only. No live revenue, retention or forecast is established.";
        if (finances is null || finances.IncompleteSettlementHistory || cohort.EligiblePlayers < 10)
        {
            var reason = finances is null ? "No financial rows were observed." :
                finances.IncompleteSettlementHistory ? "Store settlements exceed the gross revenue and fees supplied." :
                $"Only {cohort.EligiblePlayers} matured participants have a day-{cohort.Day} denominator.";
            return new("Maintain and collect evidence", reason, uncertainty);
        }

        var evidence = FormattableString.Invariant(
            $"Observed fixture margin {finances.Margin:0.00} {finances.Currency}; day-{cohort.Day} retention {cohort.ReturningPlayers}/{cohort.EligiblePlayers}.");
        return new(finances.Margin > 0 && cohort.Retention >= 0.4m ? "Review a local expansion candidate" :
            "Review maintenance before expansion", evidence, uncertainty);
    }
}
