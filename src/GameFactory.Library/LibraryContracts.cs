using System.Collections.Frozen;

namespace GameFactory.Library;

public record GameVersion(string Id, string GameId, string Name, string Manifest, string? ParentId, DateTimeOffset Created);
public record GameReview(string VersionId, int Rating, string Feedback);
public sealed record BugReport(string Id, string SourceVersionId, string Actual, string Expected, string Steps,
    DateTimeOffset Created, string? CandidateVersionId = null, string Status = "Open", string? ReplayId = null);
public record StudioDraft(string Id, string Idea, string Status, DateTimeOffset Created);
public record StudioSettings(string StudioName = "DeSav Studio", string Publisher = "DeSav Games",
    string Autonomy = "Manual", bool AdsDisabled = true, string ModelPreference = "Balanced");
public record LibrarySnapshot(IReadOnlyList<GameVersion> Versions, IReadOnlyList<GameReview> Reviews,
    IReadOnlyList<StudioDraft> Drafts, StudioSettings Settings, IReadOnlyDictionary<string, bool> PerGameAdsDisabled)
{
    // Keep Versions complete for history, backups and idempotent production recovery.
    public IReadOnlySet<string> DeletedGameIds { get; init; } = FrozenSet<string>.Empty;
    public IReadOnlyList<BugReport> BugReports { get; init; } = [];
    public IReadOnlyDictionary<string, string> PreferredVersionIds { get; init; } = FrozenDictionary<string, string>.Empty;
    public IReadOnlyList<GameVersion> VisibleVersions => DeletedGameIds.Count == 0 ? Versions :
        Versions.Where(version => !DeletedGameIds.Contains(version.GameId)).ToArray();
}
public record StoragePreview(long DatabaseBytes, int VersionCount, int ReviewCount);
public sealed class RepositoryBusyException() : InvalidOperationException(
    "Another repository operation is in progress. Try again shortly.");

public interface IGameLibrary
{
    Task<LibrarySnapshot> ReadAsync();
    Task SaveVersionAsync(GameVersion version);
    Task<bool> TryAppendVersionAsync(GameVersion version, CancellationToken ct);
    Task SaveReviewAsync(GameReview review);
    Task<BugReport> ReportBugAsync(string sourceVersionId, string actual, string expected, string steps, string? replayId = null);
    Task SaveBugFixAsync(string reportId, GameVersion candidate, string? expectedCandidateId = null);
    Task RetestBugAsync(string reportId, string candidateVersionId, bool fixedIt);
    Task SaveDraftAsync(StudioDraft draft);
    Task SaveSettingsAsync(StudioSettings settings);
    Task SetGameAdsDisabledAsync(string gameId, bool disabled);
    Task SetGameDeletedAsync(string gameId, bool deleted);
    Task SetPreferredVersionAsync(string gameId, string? versionId);
    Task BackupAsync(string destination);
    Task<StoragePreview> PreviewStorageAsync();
}

public enum PlaytestPlatform { MacOS, Android, IPhone, AndroidBundle, Web, Windows, Linux }

public sealed record PlaytestRound(string Mode, string Status, int Score = 0, int Target = 0, double Seconds = 0);
public sealed record PlaytestReport(DateTimeOffset Tested, PlaytestRound[] Rounds);

public sealed record UpgradeProgress(int Percent, string Message);
public readonly record struct PrototypeLocks(bool Feel, bool Look);

public interface IStudio
{
    Task<LibrarySnapshot> ReadAsync();
    Task LaunchAsync(string versionId, bool testingMode = false);
    Task<string> RecordReplayAsync(string versionId);
    Task<PlaytestReport?> LastPlaytestAsync(string versionId, CancellationToken ct);
    Task<PlaytestReport> RunPlaytestAsync(string versionId, CancellationToken ct);
    Task<string> ExportPlaytestAsync(string versionId, CancellationToken ct, PlaytestPlatform platform = PlaytestPlatform.MacOS);
    Task PlayReplayAsync(string reportId, string versionId);
    Task RateAsync(string versionId, int rating, string feedback);
    Task<BugReport> ReportBugAsync(string sourceVersionId, string actual, string expected, string steps, string? replayId = null);
    Task RetestBugAsync(string reportId, string candidateVersionId, bool fixedIt);
    Task CreateDraftAsync(string idea);
    Task SaveSettingsAsync(StudioSettings settings);
    Task SetGameAdsDisabledAsync(string gameId, bool disabled);
    Task SetGameDeletedAsync(string gameId, bool deleted);
    Task SetPreferredVersionAsync(string gameId, string? versionId);
    Task<GameVersion> ForkAsync(string parentId, int levelValue);
    Task<GameVersion> RepairMovementAsync(string parentId, Action<string> progress, CancellationToken cancellationToken);
    Task<GameVersion> PolishAsync(string parentId, Action<UpgradeProgress>? progress = null, CancellationToken cancellationToken = default, bool allowMature = false,
        bool? monetization = null, string offerBrief = "", int complexity = 2, bool addCourse = false, PrototypeLocks locks = default,
        string? pricing = null, string idea = "", int? graphicsBoost = null, int developmentMinutes = 0);
    Task<GameVersion> RestoreAsync(string currentId, string originalId);
    Task<string> BackupAsync();
    Task<StoragePreview> PreviewStorageAsync();
    IReadOnlyDictionary<string, string> Components(string gameId);
}
