using System.Security.Cryptography;
using System.Text;

namespace GameFactory.Purchases;

public sealed class PurchaseClient
{
    private const string Marker = "desav-local-no-ads-v1";
    private readonly string entitlementsDirectory;
    private readonly FakePurchaseStore store;

    public PurchaseClient(string installDirectory, FakePurchaseStore store)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        ArgumentNullException.ThrowIfNull(store);
        entitlementsDirectory = Path.Combine(Path.GetFullPath(installDirectory), "purchase-fixtures");
        this.store = store;
    }

    public PurchaseResult Purchase(string accountId, bool consent, string requestId)
    {
        FixtureIdentifiers.Validate(accountId, nameof(accountId));
        FixtureIdentifiers.Validate(requestId, nameof(requestId));
        if (!consent)
        {
            return new(PurchaseStatus.ConsentRequired, HasNoAds(accountId));
        }

        switch (store.Execute(accountId, requestId))
        {
            case StorePurchaseState.Completed:
                SaveEntitlement(accountId);
                return new(PurchaseStatus.Purchased, true);
            case StorePurchaseState.Cancelled:
                return new(PurchaseStatus.Cancelled, HasNoAds(accountId));
            default:
                return new(PurchaseStatus.Pending, HasNoAds(accountId));
        }
    }

    public PurchaseResult Restore(string accountId, bool consent)
    {
        FixtureIdentifiers.Validate(accountId, nameof(accountId));
        if (!consent)
        {
            return new(PurchaseStatus.ConsentRequired, HasNoAds(accountId));
        }
        if (!store.Restore(accountId))
        {
            return new(PurchaseStatus.NoPurchase, HasNoAds(accountId));
        }

        SaveEntitlement(accountId);
        return new(PurchaseStatus.Restored, true);
    }

    public bool HasNoAds(string accountId)
    {
        FixtureIdentifiers.Validate(accountId, nameof(accountId));
        try
        {
            using var reader = File.OpenText(EntitlementPath(accountId));
            Span<char> contents = stackalloc char[Marker.Length + 1];
            int length = reader.ReadBlock(contents);
            return length == Marker.Length && contents[..length].SequenceEqual(Marker);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private string EntitlementPath(string accountId)
    {
        // A digest keeps case-sensitive synthetic identities distinct on case-insensitive file systems.
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId)));
        return Path.Combine(entitlementsDirectory, name + ".no-ads");
    }

    private void SaveEntitlement(string accountId)
    {
        if (HasNoAds(accountId))
        {
            return;
        }

        Directory.CreateDirectory(entitlementsDirectory);
        string temporary = Path.Combine(entitlementsDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, Marker);
            File.Move(temporary, EntitlementPath(accountId), overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
