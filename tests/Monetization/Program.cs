using System.Security.Cryptography;
using System.Text.Json;
using GameFactory.Policy;
using GameFactory.Purchases;
using GameFactory.Monetization;

var provider = new Fixture();
var clock = new TestClock(DateTimeOffset.UnixEpoch);
var active = new AdSession(provider, clock, true);
var testAllowed = new AdSettings(AdMode.Test, true, true, true, true, false);
Check(active.EffectiveMode == AdMode.Off && !(await active.ShowAsync(AdPlacement.Rewarded, true)).Granted &&
    provider.Calls == 0, "cold launch OFF never contacts provider");
foreach (var blocked in new[]
{
    testAllowed with { Mode = AdMode.Live }, testAllowed with { GlobalAllowed = false },
    testAllowed with { GameAllowed = false }, testAllowed with { Consent = false },
    testAllowed with { FirstSession = true }, testAllowed with { HasNoAds = true },
    testAllowed with { RemoteDisabled = true }, testAllowed with { Mode = (AdMode)99 }
})
{
    active.Update(blocked);
    Check(active.EffectiveMode == AdMode.Off && !(await active.ShowAsync(AdPlacement.Rewarded, true)).Granted &&
        provider.Calls == 0, "blocked settings do not dispatch");
}
var release = new AdSession(provider, clock, false);
release.Update(testAllowed);
Check(!(await release.ShowAsync(AdPlacement.Rewarded, true)).Granted && provider.Calls == 0, "test unavailable in release");
active.Update(testAllowed);
Check(!(await active.ShowAsync(AdPlacement.Interstitial, false)).Granted && provider.Calls == 0, "no interruption during play");
Check((await active.ShowAsync(AdPlacement.Rewarded, true)).Amount == 1, "reward completed");
Check(!(await active.ShowAsync(AdPlacement.Rewarded, true)).Granted && provider.Calls == 1, "cooldown");
provider.ReusePriorId = true;
clock.Now += TimeSpan.FromSeconds(181);
Check(!(await active.ShowAsync(AdPlacement.Rewarded, true)).Granted && provider.Calls == 2, "duplicate provider completion rejected");
clock.Now += TimeSpan.FromSeconds(181);
Check(!(await active.ShowAsync(AdPlacement.Rewarded, true)).Granted && provider.Calls == 2, "session cap");

var interrupted = new AdSession(provider, clock, true, new AdPolicy(Cooldown: TimeSpan.Zero));
interrupted.Update(testAllowed);
provider.ReusePriorId = false;
provider.Delayed = new TaskCompletionSource<AdReport>(TaskCreationOptions.RunContinuationsAsynchronously);
var pending = interrupted.ShowAsync(AdPlacement.Rewarded, true);
interrupted.Update(testAllowed with { RemoteDisabled = true });
Check(!(await pending).Granted && interrupted.EffectiveMode == AdMode.Off, "emergency stop cancels pending mock");
provider.Delayed.SetResult(new AdReport(AdOutcome.Completed, provider.Current));
Check(!(await interrupted.ShowAsync(AdPlacement.Rewarded, true)).Granted && provider.Calls == 3, "no loads after disable");

provider.Delayed = null;
provider.Outcome = AdOutcome.NoFill;
var noFill = new AdSession(provider, clock, true);
noFill.Update(testAllowed);
Check(!(await noFill.ShowAsync(AdPlacement.Rewarded, true)).Granted, "no fill yields no reward");
var workspace = Directory.CreateTempSubdirectory("desav-test-rights-");
try
{
    using var policyKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var rollbackKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var remote = new SignedAdPolicyStore(Path.Combine(workspace.FullName, "signed"),
        policyKey.ExportSubjectPublicKeyInfo(), rollbackKey.ExportSubjectPublicKeyInfo(), clock);
    var now = clock.GetUtcNow();
    SignedPolicy Envelope(long revision, bool allow)
    {
        var policy = new AdPolicyPayload(1, revision, revision, now, now.AddMinutes(5), allow, "policy", null, null);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(policy, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var signature = policyKey.SignData(bytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new SignedPolicy(Convert.ToBase64String(bytes), Convert.ToBase64String(signature));
    }

    var combined = new AdSession(provider, clock, true);
    remote.Apply(Envelope(1, true));
    combined.Update(testAllowed with { RemoteDisabled = !remote.ReadEffective().AdsAllowed });
    Check(combined.EffectiveMode == AdMode.Test, "signed grant makes development simulation eligible");
    remote.Apply(Envelope(2, false));
    combined.Update(testAllowed with { RemoteDisabled = !remote.ReadEffective().AdsAllowed });
    Check(combined.EffectiveMode == AdMode.Off, "signed emergency disable takes effect");
    remote.Apply(Envelope(3, true));

    var store = new FakePurchaseStore();
    store.SetOutcome("fixture-account", "fixture-purchase", StorePurchaseState.Completed);
    var client = new PurchaseClient(Path.Combine(workspace.FullName, "install-one"), store);
    client.Purchase("fixture-account", true, "fixture-purchase");
    var fresh = new PurchaseClient(Path.Combine(workspace.FullName, "install-two"), store);
    fresh.Restore("fixture-account", true);
    combined.Update(testAllowed with { RemoteDisabled = !remote.ReadEffective().AdsAllowed,
        HasNoAds = fresh.HasNoAds("fixture-account") });
    Check(combined.EffectiveMode == AdMode.Off, "restored no-ads entitlement wins over signed allowance");
}
finally
{
    workspace.Delete(recursive: true);
}
Console.WriteLine("MONETIZATION_TEST_PASS cold_off release_denial consent first_session cooldown cap duplicate no_fill emergency_disable");

static void Check(bool success, string check)
{
    if (!success) throw new Exception(check);
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Fixture : IAdSimulator
{
    public int Calls { get; private set; }
    public bool ReusePriorId { get; set; }
    public Guid Current { get; private set; }
    public AdOutcome Outcome { get; set; }
    public TaskCompletionSource<AdReport>? Delayed { get; set; }
    public Task<AdReport> ShowAsync(Guid impressionId, AdPlacement placement, CancellationToken cancellationToken)
    {
        Calls++;
        if (!ReusePriorId) Current = impressionId;
        return Delayed?.Task ?? Task.FromResult(new AdReport(Outcome, Current));
    }
}
