using GameFactory.Purchases;

const string buyer = "fixture-buyer";
const string stranger = "fixture-stranger";
const string activeRequest = "simulated-no-ads-1";
const string cancelledRequest = "simulated-cancelled";
var workspace = Directory.CreateTempSubdirectory("desav-purchases-");
try
{
    var store = new FakePurchaseStore();
    string installPath = Path.Combine(workspace.FullName, "first-install");
    var firstInstall = new PurchaseClient(installPath, store);

    Expect(firstInstall.Purchase(buyer, false, activeRequest), PurchaseStatus.ConsentRequired, false);
    Expect(firstInstall.Restore(buyer, false), PurchaseStatus.ConsentRequired, false);
    Require(store.PurchaseCalls == 0 && store.RestoreCalls == 0, "denied consent causes no fake store call");

    Expect(firstInstall.Purchase(buyer, true, activeRequest), PurchaseStatus.Pending, false);
    store.SetOutcome(buyer, cancelledRequest, StorePurchaseState.Cancelled);
    Expect(firstInstall.Purchase(buyer, true, cancelledRequest), PurchaseStatus.Cancelled, false);
    Expect(firstInstall.Restore(buyer, true), PurchaseStatus.NoPurchase, false);
    Require(store.EntitlementCount == 0, "pending and cancelled transactions never grant");

    store.SetOutcome(buyer, activeRequest, StorePurchaseState.Completed);
    Expect(firstInstall.Purchase(buyer, false, activeRequest), PurchaseStatus.ConsentRequired, false);
    Require(store.PurchaseCalls == 2, "consent is checked again after a simulated pending transaction finishes");
    Parallel.For(0, 8, _ => Expect(firstInstall.Purchase(buyer, true, activeRequest), PurchaseStatus.Purchased, true));
    Require(store.EntitlementCount == 1, "duplicate and concurrent completion delivers one no-ads entitlement");
    Require(Directory.GetFiles(Path.Combine(installPath, "purchase-fixtures")).Length == 1, "one durable entitlement file");
    Require(new PurchaseClient(installPath, new FakePurchaseStore()).HasNoAds(buyer), "same-install entitlement survives restart");
    Expect(firstInstall.Restore(buyer, false), PurchaseStatus.ConsentRequired, true);

    var freshInstall = new PurchaseClient(Path.Combine(workspace.FullName, "fresh-install"), store);
    Require(!freshInstall.HasNoAds(buyer), "fresh install begins without a cached entitlement");
    Expect(freshInstall.Restore(buyer, false), PurchaseStatus.ConsentRequired, false);
    Require(store.RestoreCalls == 1, "non-consenting reinstall never calls the store");
    Expect(freshInstall.Restore(stranger, true), PurchaseStatus.NoPurchase, false);
    Expect(freshInstall.Restore(buyer, true), PurchaseStatus.Restored, true);
    Expect(freshInstall.Restore(buyer, true), PurchaseStatus.Restored, true);
    Require(!freshInstall.HasNoAds(stranger) && store.EntitlementCount == 1, "restore is account-bound and idempotent");
    Expect(freshInstall.Restore(buyer.ToUpperInvariant(), true), PurchaseStatus.NoPurchase, false);

    try
    {
        store.SetOutcome(buyer, activeRequest, StorePurchaseState.Cancelled);
        throw new Exception("Test store accepted an invalid terminal transition.");
    }
    catch (InvalidOperationException)
    {
        Require(freshInstall.HasNoAds(buyer), "completed entitlement survives refused terminal change");
    }

    Console.WriteLine("PURCHASES_TEST_PASS consent pending cancel concurrent_completion same_install_restart fresh_install_restore account_isolation");
}
finally
{
    workspace.Delete(recursive: true);
}

static void Expect(PurchaseResult result, PurchaseStatus status, bool noAds) =>
    Require(result == new PurchaseResult(status, noAds), $"expected {status} noAds={noAds}, received {result}");

static void Require(bool condition, string detail)
{
    if (!condition)
    {
        throw new Exception($"Purchase fixture assertion failed: {detail}.");
    }
}
