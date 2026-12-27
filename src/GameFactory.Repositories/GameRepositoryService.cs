using System.Text.RegularExpressions;
using GameFactory.Library;
using GameFactory.Storage;

namespace GameFactory.Repositories;

public sealed class GameRepositoryService : IGameRepositories
{
    public const string DefaultPattern = "DeSavGame-{GameName}";
    private const string RemovedGame = "Restore this game locally from Trash before using GitHub.";
    private readonly string pattern;
    private readonly IGitHub github;
    private readonly GitCommand git;
    private readonly SqliteGameLibrary library;
    private readonly RepositoryStore store;
    private readonly GameArchive archive;
    private readonly Lazy<Task> ready;

    public bool Enabled { get; }

    public GameRepositoryService(string projectRoot, string database, bool enabled, string pattern = DefaultPattern,
        string? expectedAccount = null)
        : this(projectRoot, database, enabled, pattern, new GitHubCli(expectedAccount: expectedAccount), new GitCommand()) { }

    internal GameRepositoryService(string projectRoot, string database, bool enabled, string pattern,
        IGitHub github, GitCommand git)
    {
        Enabled = enabled;
        this.pattern = pattern;
        this.github = github;
        this.git = git;
        library = new SqliteGameLibrary(database);
        store = new RepositoryStore(database);
        archive = new GameArchive(new StandalonePackage(projectRoot));
        ready = new(async () =>
        {
            await library.ReadAsync(); // Initialize and validate the Library schema before extending it.
            store.Initialize();
        });
    }

    // Discovery lists metadata only. A preview never creates a binding, clones a game or queues a push.
    private volatile IReadOnlyList<RemoteRepository>? catalog;

    public async Task<IReadOnlyList<AvailableGame>> DiscoverAsync(CancellationToken ct)
    {
        if (!Enabled) return [];
        await ready.Value;
        var owner = await github.AccountAsync(ct);
        var remotes = await github.ListGamesAsync(owner, ct);
        var hidden = (await library.ReadAsync()).DeletedGameIds;
        var games = new List<AvailableGame>();
        foreach (var group in remotes.GroupBy(repo => GameArchive.GameFrom(repo.Description)))
        {
            if (hidden.Contains(group.Key)) continue;
            var saved = store.Read(group.Key);
            var matches = group.Where(r => saved?.RepositoryId is null || saved.RepositoryId == r.Id).ToArray();
            if (matches.Length != 1) continue; // An ambiguous game must be restored by its explicit URL.
            var remote = matches[0];
            var row = saved is { Unbound: false } ? saved :
                new Binding(group.Key, remote.Description!, saved?.Owner ?? owner, remote.Name, remote.Id);
            Require(remote, row);
            games.Add(new(group.Key, remote.Name, remote.Url, remote.Id));
        }
        catalog = remotes;
        return games.OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Opening a game can only read GitHub. Keep the last playable copy until the new history passes checks.
    public async Task<bool> OpenAsync(string gameId, CancellationToken ct)
    {
        if (!Enabled) return false;
        await ready.Value;
        ct.ThrowIfCancellationRequested();
        using var lease = store.Acquire();
        if (store.IsDeleted(gameId)) throw new RepositoryException(RemovedGame);
        var row = store.Read(gameId);
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lookup.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (row is null || row.Unbound)
            {
                // A failed create can leave a reserved name and no GitHub ID.
                // Recheck the account in case another Mac has since published it.
                if (catalog is null || row is not null) await DiscoverAsync(lookup.Token);
                var choices = catalog!.Where(r => GameArchive.GameFrom(r.Description) == gameId).ToArray();
                if (choices.Length == 0) return false;
                if (choices.Length > 1)
                    throw new RepositoryException("Multiple repositories claim this game. Import the correct URL in Settings.");
                var match = choices.Single();
                row = new Binding(gameId, match.Description!, row?.Owner ?? match.Owner, match.Name, match.Id, match.Url);
            }

            var confirmed = await ConfirmAsync(row, lookup.Token);
            return await DownloadAsync(row, confirmed, true, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && lookup.IsCancellationRequested)
        {
            throw new RepositoryException("GitHub took too long to respond. Check your connection and try again.");
        }
    }

    public async Task<RepositoryStatus?> StatusAsync(string gameId)
    {
        await ready.Value;
        var status = store.Read(gameId)?.Status;
        if (status is { State: "Synced" } && store.Pending(false).Contains(gameId))
            return status with { State = "Pending" };
        return status;
    }

    public async Task<string[]> PendingAsync(bool automatic = true)
    {
        await ready.Value;
        return store.Pending(automatic);
    }

    private static IReadOnlyList<GameVersion> Ordered(LibrarySnapshot snapshot, string gameId)
    {
        if (snapshot.DeletedGameIds.Contains(gameId)) throw new RepositoryException(RemovedGame);
        var todo = snapshot.Versions.Where(v => v.GameId == gameId).OrderBy(v => v.Created)
            .ThenBy(v => v.Id, StringComparer.Ordinal).ToList();
        if (todo.Count == 0) throw new RepositoryException("No saved versions for this game.");
        var ids = new HashSet<string>();
        var ordered = new List<GameVersion>();
        while (todo.Count > 0)
        {
            var next = todo.FirstOrDefault(v => v.ParentId is null || ids.Contains(v.ParentId))
                ?? throw new RepositoryException("This game's version history is incomplete.");
            ordered.Add(next);
            ids.Add(next.Id);
            todo.Remove(next);
        }
        return ordered;
    }

    private static RemoteRepository Require(RemoteRepository? repo, Binding row)
    {
        if (repo is not { Id: > 0, Private: true, Archived: false } ||
            repo.Description != row.Marker || GameArchive.GameFrom(repo.Description) != row.GameId ||
            !string.Equals(repo.Owner, row.Owner, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(repo.Name, row.Name, StringComparison.OrdinalIgnoreCase) ||
            repo.Url != $"https://github.com/{repo.Owner}/{repo.Name}" ||
            row.RepositoryId is long expected && repo.Id != expected)
            throw new RepositoryException("Private repository identity, ownership or visibility changed. Review it before syncing.");
        return repo;
    }

    private async Task<RemoteRepository> ConfirmAsync(Binding row, CancellationToken ct)
    {
        var owner = await github.AccountAsync(ct);
        if (!string.Equals(owner, row.Owner, StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("The selected GitHub CLI account differs from the saved game owner.");
        return Require(await github.FindAsync(owner, row.Name!, ct), row);
    }

    private async Task CheckForExistingGameAsync(string owner, string gameId, CancellationToken ct)
    {
        var inventory = await github.ListGamesAsync(owner, ct, includeInactive: true);
        var matches = inventory.Where(r => GameArchive.GameFrom(r.Description) == gameId).ToArray();
        if (matches.Length == 0) return;
        catalog = null;
        if (matches.Length > 1)
            throw new RepositoryException("Multiple repositories claim this game. Import the correct URL in Settings.");
        throw new RepositoryException(matches[0] is { Private: true, Archived: false }
            ? "This game already has a GitHub repository. Open it in the Library to download its versions."
            : "This game's repository is archived or no longer private. Studio will not create a replacement.");
    }

    private async Task<RemoteRepository> ResolveAsync(Binding row, IReadOnlyList<GameVersion> versions,
        string scratch, CancellationToken ct)
    {
        var owner = await github.AccountAsync(ct);
        if (row.Owner is not null && !string.Equals(row.Owner, owner, StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("Switch gh back to the saved owner before syncing this game.");
        var retrying = row.Name is not null;
        if (row.Name is null)
        {
            await CheckForExistingGameAsync(owner, row.GameId, ct);
            // Reserve a free name durably BEFORE sending the only mutating API request.
            // A timeout or interruption must never advance to another name.
            for (int i = 0; i < 100; i++)
            {
                var name = GameArchive.Name(versions[0], pattern, i);
                if (store.Reserved(owner, name, row.GameId)) continue;
                var existing = await github.FindAsync(owner, name, ct);
                if (existing is not null)
                {
                    if (existing.Description?.StartsWith(GameArchive.Prefix(row.GameId), StringComparison.Ordinal) == true)
                        throw new RepositoryException("This game already has a GitHub repository. Import it from Settings first.");
                    continue;
                }
                row = row with { Owner = owner, Name = name };
                store.Save(row);
                break;
            }
        }
        if (row.Name is null) throw new RepositoryException("No free repository name. Change the naming pattern.");
        var remote = await github.FindAsync(owner, row.Name, ct);
        if (remote is null && row.RepositoryId is null)
        {
            if (retrying) await CheckForExistingGameAsync(owner, row.GameId, ct);
            // Avoid leaving an empty repository behind for a game that cannot run.
            foreach (var version in versions)
            {
                var preview = Path.Combine(scratch, "preview");
                GameArchive.Write(preview, archive.Files(version, null));
                await archive.VerifyAsync(preview, version, ct);
            }
            // Check immediately before every POST, including retries of a
            // previously reserved name. Another Mac may have used a different
            // naming pattern while this one was offline or validating the game.
            await CheckForExistingGameAsync(owner, row.GameId, ct);
            ct.ThrowIfCancellationRequested();
            remote = await github.CreatePrivateAsync(owner, row.Name, row.Marker, ct);
        }
        return Require(remote, row);
    }

    // A restore on a fresh machine has no local push receipt. GitHub reports
    // the repository's most recent push separately from a commit's author date.
    // The size can still be zero while a nonempty repository is being indexed.
    private static Binding WithMetadata(Binding row, RemoteRepository remote)
    {
        var time = row.LastPush;
        if (remote.PushedAt is { } reported && (time is null || reported > time)) time = reported;
        return row with
        {
            LastPush = time,
            SizeKiB = remote.SizeKiB is > 0 ? remote.SizeKiB : row.SizeKiB
        };
    }

    private Binding Bind(Binding row, RemoteRepository remote)
    {
        var bound = row with { Url = remote.Url, RepositoryId = remote.Id };
        store.Save(bound);
        return bound;
    }

    // Offline migration is additive. Build in a unique sibling, then publish
    // only after every version has passed. Never open an existing destination for writes.
    public async Task PrepareAsync(string destination, CancellationToken ct)
    {
        await ready.Value;
        using var lease = store.Acquire();
        var snapshot = await library.ReadAsync();
        destination = Path.GetFullPath(destination);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new RepositoryException("Choose a new directory for the standalone repositories.");
        var temp = Directory.CreateDirectory(destination + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            foreach (var id in snapshot.VisibleVersions.Select(v => v.GameId).Distinct().Order())
            {
                var versions = Ordered(snapshot, id);
                var binding = store.Read(id) ?? new Binding(id, GameArchive.Prefix(id) + Guid.NewGuid().ToString("N"));
                if (binding.LatestCommit is not null)
                    throw new RepositoryException("This game has remote history. Clone its GitHub repository instead.");
                store.Save(binding);
                var suffix = 0;
                string path;
                do { path = Path.Combine(temp.FullName, GameArchive.Name(versions[0], pattern, suffix++)); }
                while (Directory.Exists(path));
                Directory.CreateDirectory(path);
                await git.RunAsync(path, ct, "init", "--initial-branch=main");
                var repo = new GitHistory(git, archive, binding.Marker, path);
                foreach (var version in versions) await repo.AppendAsync(version, ct);
            }
            Directory.Move(temp.FullName, destination);
        }
        finally { if (Directory.Exists(temp.FullName)) temp.Delete(true); }
    }

    public Task SyncAsync(string gameId, CancellationToken ct) => PublishAsync(gameId, null, ct);

    // Only the explicit capture action enters here. Do not schedule publication,
    // resolve a new repository, change main or update the game's sync receipts.
    public async Task<GameMediaPush> PushMediaAsync(string gameId, string versionId, string directory, CancellationToken ct)
    {
        if (!Enabled) throw new RepositoryException("GitHub pushes are disabled.");
        ct.ThrowIfCancellationRequested();
        await ready.Value;
        using var lease = store.Acquire();
        if (store.IsDeleted(gameId)) throw new RepositoryException(RemovedGame);
        var row = store.Read(gameId);
        var receipts = store.CommittedVersions(gameId);
        if (row is not { RepositoryId: > 0, Name: not null, Owner: not null, Url: not null, LatestCommit: not null } ||
            row.Status.NeedsReview || !store.HasLocalHistory(gameId, row.LatestCommit) || !receipts.ContainsKey(versionId))
            throw new RepositoryException("Sync this version to its private game repository before saving media.");
        var scratch = Directory.CreateTempSubdirectory("desav-media-");
        try
        {
            var media = new GameMedia(git, scratch.FullName, row, receipts);
            return await media.PushAsync(versionId, directory, () => ConfirmAsync(row, ct), ct);
        }
        catch (Exception error) when (error is not (RepositoryException or OperationCanceledException))
        {
            throw new RepositoryException("Could not verify the media or repository. Check the capture and try again.");
        }
        finally { DeleteGitWorkspace(scratch); }
    }

    public Task SyncReviewedAsync(string gameId, string reviewedCommit, CancellationToken ct) =>
        PublishAsync(gameId, reviewedCommit ?? throw new RepositoryException("Review the remote commit first."), ct);

    private async Task PublishAsync(string gameId, string? reviewedCommit, CancellationToken ct)
    {
        if (!Enabled) throw new RepositoryException("GitHub pushes are disabled.");
        await ready.Value;
        using var lease = store.Acquire();
        ct.ThrowIfCancellationRequested();
        var versions = Ordered(await library.ReadAsync(), gameId);
        var row = store.Read(gameId) ?? new Binding(gameId, GameArchive.Prefix(gameId) + Guid.NewGuid().ToString("N"));
        // Check under the same lease as publication. A worker may have captured
        // a now-stale pending list before another tab downloaded different work.
        if (row.Status.NeedsReview && reviewedCommit is null)
            throw new RepositoryException("Versions diverged. Review Saved versions in Studio, then choose Sync now.");
        if (reviewedCommit is not null && (!row.Status.NeedsReview || reviewedCommit != row.LatestCommit))
            throw new RepositoryException("The repository changed. Review the current versions before syncing.");
        var scratch = Directory.CreateTempSubdirectory("desav-sync-");
        try
        {
            // Until a reviewed push is verified, a crash must keep automatic pushes paused.
            row = row with { State = row.Status.NeedsReview ? RepositoryStatus.Diverged : "Syncing", Error = null, RetryAt = null };
            store.Save(row);
            var remote = await ResolveAsync(row, versions, scratch.FullName, ct);
            row = Bind(store.Read(gameId)!, remote);
            var work = new GitHistory(git, archive, row.Marker, Path.Combine(scratch.FullName, "work"));
            await work.OpenAsync(remote, row.LatestCommit is null, ct);
            var history = await work.ReadAsync(row.LatestCommit,
                row.LatestCommit is { } known && !store.HasLocalHistory(gameId, known), ct);
            var local = versions.ToDictionary(v => v.Id);
            if (history.Any(item => !local.ContainsKey(item.Version.Id)) ||
                (reviewedCommit is not null && reviewedCommit != work.Head))
            {
                // Import first. No remote write in the same operation as a
                // newly discovered version, even if the user reviewed an older head.
                await SaveDownloadAsync(row, work.Head!, history, ct);
                return;
            }
            foreach (var item in history)
            {
                var v = item.Version;
                if (!local.TryGetValue(v.Id, out var saved) || !GameArchive.SameManifest(v.Manifest, saved.Manifest) || v.ParentId != saved.ParentId)
                    throw new RepositoryException("Remote versions differ from the Library. Restore from GitHub before syncing.");
            }
            var committed = history.Select(r => r.Version.Id).ToHashSet();
            var missing = versions.Where(v => !committed.Contains(v.Id)).ToList();
            if (missing.Count > 0)
            {
                foreach (var version in missing) history.Add(await work.AppendAsync(version, ct));
                await ConfirmAsync(row, ct);
                try { await work.PushAsync(remote, ct); }
                catch (RepositoryException) when (row.LatestCommit is not null && !ct.IsCancellationRequested)
                {
                    // Someone may have advanced main during gameplay validation.
                    // Reconcile by reading only. Never retry a rejected push here.
                    if (await DownloadAsync(row, await ConfirmAsync(row, ct), true, ct) &&
                        store.Read(gameId)?.Status.NeedsReview == true) return;
                    throw;
                }
                // A successful client exit is insufficient. Verify the actual remote commit
                // and independently build and play every new version from a fresh clone.
                var clone = new GitHistory(git, archive, row.Marker, Path.Combine(scratch.FullName, "proof"));
                await clone.OpenAsync(remote, false, ct);
                history = await clone.ReadAsync(row.LatestCommit, false, ct);
                if (clone.Head != work.Head)
                {
                    if (!history.Any(revision => revision.Sha == work.Head))
                        throw new RepositoryException("GitHub did not confirm the pushed commit. Retry to reconcile the history.");
                    await SaveDownloadAsync(row with { LastPush = DateTimeOffset.UtcNow }, clone.Head!, history, ct);
                    return;
                }
            }
            var confirmed = await ConfirmAsync(row, ct);
            store.Save(WithMetadata(row with
            {
                State = "Synced", LatestCommit = work.Head,
                // After a lost push response the verified commit can already
                // exist. Prefer the actual GitHub time over the time of this retry.
                LastPush = missing.Count > 0 ? DateTimeOffset.UtcNow : row.LastPush,
                Failures = 0, RetryAt = null, Error = null
            }, confirmed), history);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var saved = store.Read(gameId)!;
            if (!saved.Status.NeedsReview) store.Save(saved with { State = "Pending" });
            throw;
        }
        catch (Exception error)
        {
            var failure = error as RepositoryException ?? new RepositoryException(
                "Game synchronization failed. Check the saved data, local storage, Git and Godot installations.");
            var saved = store.Read(gameId)!;
            var delay = TimeSpan.FromSeconds(30 * (1 << Math.Min(saved.Failures, 6)));
            store.Save(saved with { State = saved.Status.NeedsReview ? RepositoryStatus.Diverged : "Error",
                Error = failure.Message, Failures = saved.Failures + 1,
                RetryAt = DateTimeOffset.UtcNow.Add(delay) });
            throw failure;
        }
        finally { DeleteGitWorkspace(scratch); }
    }

    public async Task<string> RestoreAsync(string url, CancellationToken ct)
    {
        var match = Regex.Match(url, @"\Ahttps://github\.com/([a-zA-Z0-9-]{1,39})/([a-zA-Z0-9_.-]{1,100})\z");
        if (!match.Success) throw new RepositoryException("Enter a GitHub repository HTTPS URL without credentials.");
        await ready.Value;
        using var lease = store.Acquire();
        var name = match.Groups[2].Value;
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (store.IsDeleted(url: $"https://github.com/{match.Groups[1].Value}/{name}"))
            throw new RepositoryException(RemovedGame);
        var owner = await github.AccountAsync(ct);
        if (!string.Equals(owner, match.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("Only a game owned by your active GitHub account can be restored.");
        var remote = await github.FindAsync(owner, name, ct);
        var gameId = GameArchive.GameFrom(remote?.Description);
        if (store.IsDeleted(gameId)) throw new RepositoryException(RemovedGame);
        var row = store.Read(gameId);
        if (row is null || row.Unbound)
            row = new Binding(gameId, remote!.Description!, row?.Owner ?? owner, remote.Name, remote.Id);
        await DownloadAsync(row, Require(remote, row), false, ct);
        return gameId;
    }

    internal static void DeleteGitWorkspace(DirectoryInfo scratch)
    {
        if (OperatingSystem.IsWindows())
        {
            // Git marks object packs read-only. Windows requires the flag to be
            // cleared before recursive deletion, even after a successful fetch.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            };
            foreach (var file in scratch.EnumerateFiles("*", options))
                if (file.IsReadOnly) file.IsReadOnly = false;
        }
        scratch.Delete(true);
    }

    private async Task<bool> DownloadAsync(Binding row, RemoteRepository confirmed, bool onDemand, CancellationToken ct)
    {
        var cached = onDemand && row.LatestCommit is { } head && store.HasLocalHistory(row.GameId, head) ? head : null;
        var scratch = Directory.CreateTempSubdirectory("desav-restore-");
        try
        {
            var clone = new GitHistory(git, archive, row.Marker, scratch.FullName);
            if (!await clone.OpenAsync(confirmed, false, ct, cached))
            {
                var refreshed = WithMetadata(row, confirmed);
                if (refreshed != row) store.Save(refreshed);
                return false;
            }
            var history = await clone.ReadAsync(row.LatestCommit, cached is null, ct);
            var binding = row with { RepositoryId = confirmed.Id, Url = confirmed.Url };
            await SaveDownloadAsync(binding, clone.Head!, history, ct);
            return true;
        }
        catch (Exception error) when (error is not (RepositoryException or OperationCanceledException))
        {
            throw new RepositoryException("Cannot restore this game safely. Check the repository and local Library.");
        }
        finally { DeleteGitWorkspace(scratch); }
    }

    private async Task SaveDownloadAsync(Binding row, string head, IReadOnlyList<Revision> history, CancellationToken ct)
    {
        var latest = await ConfirmAsync(row, ct);
        ct.ThrowIfCancellationRequested();
        store.Save(WithMetadata(row, latest) with { LatestCommit = head,
            State = row.Status.NeedsReview ? RepositoryStatus.Diverged : "Synced",
            Error = null, Failures = 0, RetryAt = null }, history, restore: true);
    }
}
