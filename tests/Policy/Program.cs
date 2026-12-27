using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Policy;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var workspace = Directory.CreateTempSubdirectory("desav-policy-");
try
{
    var happened = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    var clock = new FixedClock(happened);
    using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var rollback = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var publicKey = publisher.ExportSubjectPublicKeyInfo();
    var rollbackKey = rollback.ExportSubjectPublicKeyInfo();
    var store = NewStore();
    Require(store.ReadEffective() is { AdsAllowed: false, Status: PolicyStatus.Missing }, "missing policy");
    Reject<ArgumentException>(() => _ = new SignedAdPolicyStore(workspace.FullName, publicKey, publicKey, clock),
        "rollback key must differ");

    var first = Payload(1, 1, false);
    var second = Payload(2, 2, true);
    Require(!store.Apply(Sign(first, publisher)).AdsAllowed, "first policy disables ads");
    Require(store.Apply(Sign(second, publisher)).AdsAllowed, "fresh signed policy permits eligibility");
    Require(store.ReadEffective(connected: false) is { AdsAllowed: false, Status: PolicyStatus.Disconnected }, "disconnected deny");
    Require(store.ReadEffective().AdsAllowed, "connection recovery while current");
    Require(NewStore().ReadEffective() == new PolicyDecision(true, PolicyStatus.Effective, 2, 2), "restart preserves current policy");

    Reject<InvalidDataException>(() => store.Apply(Sign(first, publisher)), "exact old policy denied");
    Reject<InvalidDataException>(() => store.Apply(Sign(Payload(3, 1, false), publisher)), "signed downgrade denied");
    Reject<InvalidDataException>(() => store.Apply(Sign(Payload(3, 3, true) with { SchemaVersion = 2 }, publisher)),
        "unsupported schema");
    var canonical = JsonSerializer.Serialize(Payload(3, 3, true), options);
    Reject<InvalidDataException>(() => store.Apply(SignText(canonical.Replace("\"adsAllowed\":true",
        "\"adsAllowed\":true,\"adsAllowed\":false"), publisher)), "duplicate property");
    Reject<InvalidDataException>(() => store.Apply(SignText(canonical.Replace("\"reason\":null",
        "\"reason\":null,\"script\":\"arbitrary\""), publisher)), "executable field refused");
    Reject<InvalidDataException>(() => store.Apply(Sign(Payload(3, 3, true), rollback)),
        "rollback signer not a normal issuer");
    Reject<InvalidDataException>(() => store.Apply(Sign(Payload(3, 3, true) with { IssuedAt = happened.AddMinutes(1) }, publisher)),
        "future authorization denied");

    var revert = Payload(3, 1, false) with { Kind = "rollback", RollbackFrom = 2, Reason = "Emergency disable" };
    Reject<InvalidDataException>(() => store.Apply(Sign(revert, publisher)), "release signer cannot roll back");
    Reject<InvalidDataException>(() => store.Apply(Sign(revert with { AdsAllowed = true }, rollback)), "rollback must preserve target's setting");
    Require(store.Apply(Sign(revert, rollback)) == new PolicyDecision(false, PolicyStatus.Effective, 3, 1),
        "separately signed emergency rollback disables eligibility");
    var audit = NewStore().ReadAudit();
    Require(audit.Count == 3 && audit[^1] is { Kind: "rollback", RollbackFrom: 2, Reason: "Emergency disable" },
        "durable audit excludes denied transitions");
    Reject<InvalidDataException>(() => NewStore().Apply(Sign(Payload(4, 2, true), publisher)),
        "revision high-water survives rollback");

    var next = Payload(4, 3, true);
    Require(store.Apply(Sign(next, publisher)).AdsAllowed, "new policy exceeds prior revision");
    clock.Now = happened.AddHours(1);
    Require(store.ReadEffective() is { AdsAllowed: false, Status: PolicyStatus.Expired }, "expiry boundary disables");
    clock.Now = happened;
    Require(NewStore().ReadEffective() is { AdsAllowed: false, Status: PolicyStatus.Expired },
        "observed expiry cannot reactivate after clock moves backward");
    File.WriteAllText(Path.Combine(workspace.FullName, "ad-policy.json"), "{");
    Require(NewStore().ReadEffective() is { AdsAllowed: false, Status: PolicyStatus.InvalidState },
        "malformed stored state fails closed");
    Console.WriteLine("POLICY_TEST_PASS signature schema disconnected sequence downgrade rollback audit restart expiry invalid_state");

    SignedAdPolicyStore NewStore() => new(workspace.FullName, publicKey, rollbackKey, clock);
    AdPolicyPayload Payload(long sequence, long revision, bool adsAllowed) =>
        new(1, sequence, revision, happened, happened.AddHours(1), adsAllowed, "policy", null, null);
}
finally
{
    workspace.Delete(recursive: true);
}

SignedPolicy Sign(AdPolicyPayload payload, ECDsa signer) => SignText(JsonSerializer.Serialize(payload, options), signer);

static SignedPolicy SignText(string json, ECDsa signer)
{
    var data = Encoding.UTF8.GetBytes(json);
    return new SignedPolicy(Convert.ToBase64String(data), Convert.ToBase64String(signer.SignData(data,
        HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
}

static void Require(bool expected, string assertion)
{
    if (!expected)
    {
        throw new InvalidOperationException(assertion);
    }
}

static void Reject<TException>(Action action, string assertion) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException(assertion);
}

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
