using GameFactory.Library;

namespace GameFactory.Web;

// Only application-authored versions enter inspection. Browsing, startup samples,
// repository sync and backup restore must never launch a rendering job.
internal sealed class ReviewedLibrary(IGameLibrary database, ProductionReview review) : IGameLibrary
{
    public Task SaveVersionAsync(GameVersion version)
    {
        review.Queue(version);
        return database.SaveVersionAsync(version);
    }
    public Task<bool> TryAppendVersionAsync(GameVersion version, CancellationToken ct)
    {
        review.Queue(version);
        return database.TryAppendVersionAsync(version,ct);
    }
    public Task SaveBugFixAsync(string reportId, GameVersion candidate, string? expectedCandidateId = null)
    {
        review.Queue(candidate);
        return database.SaveBugFixAsync(reportId,candidate,expectedCandidateId);
    }
    public Task<LibrarySnapshot> ReadAsync() => database.ReadAsync();
    public Task SaveReviewAsync(GameReview row) => database.SaveReviewAsync(row);
    public Task<BugReport> ReportBugAsync(string id, string actual, string expected, string steps, string? replayId = null) =>
        database.ReportBugAsync(id,actual,expected,steps,replayId);
    public Task RetestBugAsync(string id, string candidate, bool fixedIt) => database.RetestBugAsync(id,candidate,fixedIt);
    public Task SaveDraftAsync(StudioDraft row) => database.SaveDraftAsync(row);
    public Task SaveSettingsAsync(StudioSettings row) => database.SaveSettingsAsync(row);
    public Task SetGameAdsDisabledAsync(string id, bool disabled) => database.SetGameAdsDisabledAsync(id,disabled);
    public Task SetGameDeletedAsync(string id, bool deleted) => database.SetGameDeletedAsync(id,deleted);
    public Task SetPreferredVersionAsync(string id, string? versionId) => database.SetPreferredVersionAsync(id,versionId);
    public Task BackupAsync(string path) => database.BackupAsync(path);
    public Task<StoragePreview> PreviewStorageAsync() => database.PreviewStorageAsync();
}
