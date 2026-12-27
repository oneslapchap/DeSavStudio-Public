namespace GameFactory.Release;

public enum ReleaseAction { Upload, Submit, Publish, Update, PublicPost }
public sealed record ReleaseTarget(string CandidateVersion, string Sha256, ReleaseAction Action, string Destination);
public sealed record ProductionQualityEvidence(string CandidateVersion, string Sha256, bool GameplayPassed,
    bool RenderedPlayPassed, bool AudioPassed, bool ArtDirectionReviewed, int OpenBlockers);
public sealed record ReleaseEvidence(bool ConfirmedRights, bool DeviceVerified, bool SignedArtifact, bool PrivacyReviewComplete,
    ProductionQualityEvidence? Quality = null);
public sealed record OwnerReleaseApproval(ReleaseTarget Target, DateTimeOffset ExpiresAt);
public sealed record ReleaseDecision(bool Eligible, string Reason);

public static class ReleaseGate
{
    public static ReleaseDecision Evaluate(ReleaseTarget request, ReleaseEvidence evidence,
        OwnerReleaseApproval? approval, DateTimeOffset now, bool externalReleasesEnabled = false)
    {
        if (!externalReleasesEnabled)
        {
            return Deny("External releases are disabled.");
        }
        if (!Enum.IsDefined(request.Action) || string.IsNullOrWhiteSpace(request.CandidateVersion) ||
            string.IsNullOrWhiteSpace(request.Destination) || request.Sha256.Length != 64 || !request.Sha256.All(Uri.IsHexDigit))
        {
            return Deny("Specify the exact build digest, version, action and destination.");
        }
        if (approval is null || approval.ExpiresAt <= now || approval.Target != request)
        {
            return Deny("Current owner approval is required for this exact build, action and destination.");
        }
        if (!evidence.ConfirmedRights || !evidence.DeviceVerified || !evidence.SignedArtifact || !evidence.PrivacyReviewComplete)
        {
            return Deny("The required rights, device, signing or privacy evidence is incomplete.");
        }
        if (evidence.Quality is not { GameplayPassed:true, RenderedPlayPassed:true, AudioPassed:true,
                ArtDirectionReviewed:true, OpenBlockers:0 } quality ||
            quality.CandidateVersion != request.CandidateVersion || quality.Sha256 != request.Sha256)
            return Deny("Complete the gameplay, rendered art and audio checks on this exact build.");
        return new ReleaseDecision(true, "Exact release request meets the local approval checks.");
    }

    private static ReleaseDecision Deny(string reason) => new(false, reason);
}
