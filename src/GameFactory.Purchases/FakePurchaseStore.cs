namespace GameFactory.Purchases;

public enum StorePurchaseState { Pending, Cancelled, Completed }

public enum PurchaseStatus { ConsentRequired, Pending, Cancelled, Purchased, Restored, NoPurchase }

public sealed record PurchaseResult(PurchaseStatus Status, bool HasNoAds);

/// <summary>Local fixture for a single test product. Completed transactions carry no monetary value.</summary>
public sealed class FakePurchaseStore
{
    private readonly object gate = new();
    private readonly Dictionary<(string Account, string Request), StorePurchaseState> outcomes = [];
    private readonly HashSet<string> entitlements = new(StringComparer.Ordinal);
    private int purchaseCalls;
    private int restoreCalls;

    public int PurchaseCalls { get { lock (gate) return purchaseCalls; } }
    public int RestoreCalls { get { lock (gate) return restoreCalls; } }
    public int EntitlementCount { get { lock (gate) return entitlements.Count; } }

    public void SetOutcome(string accountId, string requestId, StorePurchaseState outcome)
    {
        FixtureIdentifiers.Validate(accountId, nameof(accountId));
        FixtureIdentifiers.Validate(requestId, nameof(requestId));
        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        lock (gate)
        {
            var key = (accountId, requestId);
            if (outcomes.TryGetValue(key, out var previous) && previous != StorePurchaseState.Pending && previous != outcome)
            {
                throw new InvalidOperationException("A terminal simulated purchase outcome is immutable.");
            }

            outcomes[key] = outcome;
        }
    }

    internal StorePurchaseState Execute(string accountId, string requestId)
    {
        lock (gate)
        {
            purchaseCalls++;
            var outcome = outcomes.GetValueOrDefault((accountId, requestId), StorePurchaseState.Pending);
            if (outcome == StorePurchaseState.Completed)
            {
                entitlements.Add(accountId);
            }

            return outcome;
        }
    }

    internal bool Restore(string accountId)
    {
        lock (gate)
        {
            restoreCalls++;
            return entitlements.Contains(accountId);
        }
    }
}

internal static class FixtureIdentifiers
{
    internal static void Validate(string value, string parameter)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 80 ||
            value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            throw new ArgumentException("Use a synthetic identifier of up to 80 ASCII letters, digits or hyphens.", parameter);
        }
    }
}
