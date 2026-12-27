using GameFactory.Release;

var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
var request = new ReleaseTarget("0.1.0-rc.1", new string('A', 64), ReleaseAction.Upload, "local-test-store/app-one");
var quality = new ProductionQualityEvidence(request.CandidateVersion,request.Sha256,true,true,true,true,0);
var complete = new ReleaseEvidence(true,true,true,true,quality);
var approval = new OwnerReleaseApproval(request, now.AddMinutes(2));
foreach (var action in Enum.GetValues<ReleaseAction>())
{
    Check(!ReleaseGate.Evaluate(request with { Action = action }, complete, null, now).Eligible, "default deny every release action");
}
Check(!ReleaseGate.Evaluate(request, complete, approval, now).Eligible, "explicit match cannot override disabled releases");
Check(ReleaseGate.Evaluate(request, complete, approval, now, true).Eligible, "synthetic exact match");
foreach (var bad in new ProductionQualityEvidence?[] { null, quality with { OpenBlockers = 1 },
    quality with { Sha256 = new string('B',64) }, quality with { AudioPassed = false },
    quality with { ArtDirectionReviewed = false }, quality with { RenderedPlayPassed = false },
    quality with { GameplayPassed = false } })
    Check(!ReleaseGate.Evaluate(request,complete with { Quality = bad },approval,now,true).Eligible,"quality evidence");
foreach (var changed in new[]
{
    request with { CandidateVersion = "0.1.0-rc.2" }, request with { Sha256 = new string('B', 64) },
    request with { Action = ReleaseAction.Submit }, request with { Destination = "local-test-store/app-two" },
})
{
    Check(!ReleaseGate.Evaluate(changed, complete, approval, now, true).Eligible, "match every approved field");
}
Check(!ReleaseGate.Evaluate(request, complete, approval, now.AddMinutes(3), true).Eligible, "expiry");
Check(!ReleaseGate.Evaluate(request, complete with { ConfirmedRights = false }, approval, now, true).Eligible, "unconfirmed media rights");
Check(!ReleaseGate.Evaluate(request, complete with { DeviceVerified = false, SignedArtifact = false }, approval, now, true).Eligible, "desktop candidate cannot pass device/signing gate");
Console.WriteLine("RELEASE_GATE_PASS default_off five_actions exact_version_digest_destination expiry evidence");
static void Check(bool success, string description)
{
    if (!success) throw new Exception(description);
}
