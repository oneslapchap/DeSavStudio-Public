namespace GameFactory.Repositories;

public sealed class RepositoryException(string message) : Exception(message);

public sealed record RemoteRepository(long Id, string Owner, string Name, string Url, bool Private,
    string? Description, long? SizeKiB, bool Archived, DateTimeOffset? PushedAt = null);

// No rename, visibility changes, deletion or credential-management surface.
public interface IGitHub
{
    Task<string> AccountAsync(CancellationToken ct);
    Task<IReadOnlyList<RemoteRepository>> ListGamesAsync(string owner, CancellationToken ct, bool includeInactive = false);
    Task<RemoteRepository?> FindAsync(string owner, string name, CancellationToken ct);
    Task<RemoteRepository> CreatePrivateAsync(string owner, string name, string marker, CancellationToken ct);
}

public sealed record RepositoryStatus(string GameId, string State, string? Url, long? RepositoryId, string Branch,
    string? LatestCommit, long? SizeKiB, DateTimeOffset? LastPush, string? Error)
{
    internal const string Diverged = "Diverged";
    public bool NeedsReview => State == Diverged;
}

public sealed record AvailableGame(string GameId, string Name, string Url, long RepositoryId);
public sealed record GameMediaPush(string Url, string Commit);

public interface IGameRepositories
{
    bool Enabled { get; }
    Task<IReadOnlyList<AvailableGame>> DiscoverAsync(CancellationToken ct);
    Task<bool> OpenAsync(string gameId, CancellationToken ct);
    Task<RepositoryStatus?> StatusAsync(string gameId);
    Task SyncAsync(string gameId, CancellationToken ct);
    Task SyncReviewedAsync(string gameId, string reviewedCommit, CancellationToken ct) =>
        throw new RepositoryException("Review this game's versions in Studio before syncing.");
    Task<string> RestoreAsync(string url, CancellationToken ct);
    Task<GameMediaPush> PushMediaAsync(string gameId, string versionId, string directory, CancellationToken ct) =>
        throw new RepositoryException("This connection does not support game media uploads.");
}
