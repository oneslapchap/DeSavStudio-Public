namespace GameFactory.Analytics;

public enum DataSource
{
    Production,
    SyntheticPlayerFixture,
    BotFixture
}

public sealed record SessionRecord(string FixturePlayerId, DateOnly Day, DataSource Source);
public sealed record RetentionWindow(int Days, int EligiblePlayers, int ReturningPlayers)
{
    public decimal? Rate => EligiblePlayers == 0 ? null : (decimal)ReturningPlayers / EligiblePlayers;
}

public sealed class LocalSessionBuffer
{
    private readonly DataSource source;
    private readonly bool enabled;
    private readonly List<SessionRecord> records = [];

    public LocalSessionBuffer(DataSource source = DataSource.Production, bool enabled = false)
    {
        if (!Enum.IsDefined(source))
            throw new ArgumentOutOfRangeException(nameof(source));
        if (enabled && source == DataSource.Production)
            throw new InvalidOperationException("Production analytics ingestion is unavailable in this candidate.");
        this.source = source;
        this.enabled = enabled;
    }

    public bool TryRecord(SessionRecord record)
    {
        if (!enabled)
            return false;
        if (record.Source != source)
            throw new ArgumentException("Session origin does not match the buffer's origin.", nameof(record));
        if (string.IsNullOrWhiteSpace(record.FixturePlayerId))
            throw new ArgumentException("A synthetic participant ID is required.", nameof(record));
        records.Add(record);
        return true;
    }

    public IReadOnlyList<SessionRecord> Snapshot() => records.ToArray();
}

public enum LedgerKind
{
    Revenue,
    Cost
}

public sealed record LedgerEntry(string Id, DateOnly Day, LedgerKind Kind, decimal AmountEur, DataSource Source);
public sealed record FinancialSummary(int EntryCount, decimal? RevenueEur, decimal? CostEur)
{
    public decimal? NetEur => RevenueEur - CostEur;
}

public static class AnalyticsSummary
{
    public static RetentionWindow Retention(
        IEnumerable<SessionRecord> sessions, DataSource source, DateOnly through, int days)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        var selected = sessions.ToArray();
        if (selected.Any(session => session.Source != source))
            throw new ArgumentException("Retention inputs must all come from the requested origin.", nameof(sessions));

        int eligible = 0;
        int returning = 0;
        foreach (var group in selected.Where(session => session.Day <= through)
                     .GroupBy(session => session.FixturePlayerId, StringComparer.Ordinal))
        {
            var cohort = group.Min(session => session.Day);
            if (through.DayNumber - cohort.DayNumber < days)
                continue;
            eligible++;
            if (group.Any(session => session.Day.DayNumber - cohort.DayNumber == days))
                returning++;
        }
        return new RetentionWindow(days, eligible, returning);
    }

    public static FinancialSummary Finance(
        IEnumerable<LedgerEntry> entries, DataSource source, DateOnly from, DateOnly through)
    {
        if (through < from)
            throw new ArgumentException("The reporting interval is reversed.", nameof(through));
        var selected = entries.ToArray();
        if (selected.Any(entry => entry.Source != source || !Enum.IsDefined(entry.Kind) ||
                                  entry.AmountEur < 0 || string.IsNullOrWhiteSpace(entry.Id)))
            throw new ArgumentException("Ledger entries must have one origin, an ID, a supported kind and a nonnegative EUR amount.", nameof(entries));

        var distinct = new Dictionary<string, LedgerEntry>(StringComparer.Ordinal);
        foreach (var entry in selected)
        {
            if (!distinct.TryAdd(entry.Id, entry) && distinct[entry.Id] != entry)
                throw new ArgumentException("Conflicting ledger entries share an ID.", nameof(entries));
        }
        var window = distinct.Values.Where(entry => entry.Day >= from && entry.Day <= through).ToArray();
        return window.Length == 0
            ? new FinancialSummary(0, null, null)
            : new FinancialSummary(window.Length,
                window.Where(entry => entry.Kind == LedgerKind.Revenue).Sum(entry => entry.AmountEur),
                window.Where(entry => entry.Kind == LedgerKind.Cost).Sum(entry => entry.AmountEur));
    }
}
