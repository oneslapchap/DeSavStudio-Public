using GameFactory.Repositories;

// Real local Git transport, synthetic private repository metadata. There is
// deliberately no GitHub account or network fallback in this fixture.
internal sealed class FixtureGitHub(string root) : IGitHub
{
    internal readonly Dictionary<string, RemoteRepository> Remotes = new(StringComparer.OrdinalIgnoreCase);
    internal int Creates;
    internal int Calls;
    internal int Endpoints;
    internal int DisconnectAt;
    internal Action? BeforeInventory;
    internal bool LostCreate;
    internal bool RejectCreate;
    internal string Account = "local-owner";
    internal TaskCompletionSource? Hold;
    internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal string PathFor(RemoteRepository remote) => Path.Combine(root, $"{remote.Id}.git");
    internal GitCommand Git => new(remote =>
    {
        if (++Endpoints == DisconnectAt) throw new RepositoryException("Simulated Git connection loss.");
        return PathFor(remote);
    });

    public async Task<string> AccountAsync(CancellationToken ct)
    {
        Calls++;
        Started.TrySetResult();
        if (Hold is not null) await Hold.Task.WaitAsync(ct);
        return Account;
    }

    public Task<IReadOnlyList<RemoteRepository>> ListGamesAsync(string owner, CancellationToken ct, bool includeInactive = false)
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        if (includeInactive) BeforeInventory?.Invoke();
        return Task.FromResult<IReadOnlyList<RemoteRepository>>(Remotes.Values.Where(r =>
            r.Owner == owner && (includeInactive || r.Private && !r.Archived) && r.Description?.StartsWith("DeSav Studio game ") == true).ToArray());
    }

    public Task<RemoteRepository?> FindAsync(string owner, string name, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Remotes.GetValueOrDefault(name));
    }

    public async Task<RemoteRepository> CreatePrivateAsync(string owner, string name, string marker, CancellationToken ct)
    {
        Calls++;
        Creates++;
        if (RejectCreate) throw new RepositoryException("Simulated failure before remote creation.");
        var remote = new RemoteRepository(Remotes.Count + 9000000000L, owner, name, $"https://github.com/{owner}/{name}",
            true, marker, 23, false);
        Remotes.Add(name, remote);
        await Git.RunAsync(root, ct, "init", "--bare", "--initial-branch=main", PathFor(remote));
        if (LostCreate) throw new RepositoryException("Simulated interruption after creation.");
        return remote;
    }
}
