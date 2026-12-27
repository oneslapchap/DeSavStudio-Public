using System.Text;
using GameFactory.Library;

namespace GameFactory.Repositories;

// Each action starts from an empty directory or a fresh, checkout-free clone.
// Neither an operator's checkout nor its index/configuration is ever reused.
internal sealed class GitHistory(GitCommand git, GameArchive archive, string marker, string path)
{
    internal string? Head { get; private set; }

    internal async Task<bool> OpenAsync(RemoteRepository remote, bool allowEmpty, CancellationToken ct, string? cachedHead = null)
    {
        Directory.CreateDirectory(path);
        string url = git.Endpoint(remote);
        var refs = (await git.RunAsync(path, ct, "ls-remote", "--refs", url)).Trim();
        if (refs.Length == 0)
        {
            if (!allowEmpty) throw new RepositoryException("The saved remote history is missing. No push was made.");
            await git.RunAsync(path, ct, "init", "--initial-branch=main");
            return true;
        }
        if (cachedHead is not null && refs.Split('\n').Contains($"{cachedHead}\trefs/heads/main"))
        {
            Head = cachedHead;
            return false;
        }
        if (!refs.Split('\n').Any(line => line.EndsWith("\trefs/heads/main", StringComparison.Ordinal)))
            throw new RepositoryException("This repository has other history but no main branch. Review it before syncing.");
        await git.RunAsync(path, ct, "clone", "--no-checkout", "--no-tags", "--single-branch", "--branch", "main", url, ".");
        Head = (await git.RunAsync(path, ct, "rev-parse", "HEAD")).Trim();
        return true;
    }

    private async Task<string> StageAsync(IReadOnlyDictionary<string, byte[]> files, CancellationToken ct)
    {
        GameArchive.Write(path, files);
        // This temporary index must contain exactly the allowlist. It must not
        // inherit additional paths, attributes or executable bits from a clone.
        await git.RunAsync(path, ct, "read-tree", "--empty");
        await git.RunAsync(path, ct, ["add", "--", .. files.Keys]);
        return (await git.RunAsync(path, ct, "write-tree")).Trim();
    }

    internal async Task<Revision> AppendAsync(GameVersion v, CancellationToken ct)
    {
        await StageAsync(archive.Files(v, marker), ct);
        await archive.VerifyAsync(path, v, ct);
        await git.CommitAsync(path, v.Id, v.Created, ct);
        Head = (await git.RunAsync(path, ct, "rev-parse", "HEAD")).Trim();
        return new Revision(Head, v);
    }

    internal async Task PushAsync(RemoteRepository remote, CancellationToken ct)
    {
        if (Head is null) throw new InvalidOperationException();
        await git.RunAsync(path, ct, "push", "--no-follow-tags", "--recurse-submodules=no",
            git.Endpoint(remote), "refs/heads/main:refs/heads/main");
    }

    internal async Task<List<Revision>> ReadAsync(string? previous, bool restore, CancellationToken ct)
    {
        var history = new List<Revision>();
        if (Head is null) return history;
        var commits = (await git.RunAsync(path, ct, "rev-list", "--parents", "--reverse", "HEAD"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var known = previous is null ? -1 : Array.FindIndex(commits, line => line.Split(' ')[0] == previous);
        if (previous is not null && known < 0)
            throw new RepositoryException("The last verified commit is missing from this history. Sync stopped.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string? parent = null;
        HistoricalRuntime? prior = null;
        for (int i = 0; i < commits.Length; i++)
        {
            var fields = commits[i].Split(' ');
            if (fields.Length != (i == 0 ? 1 : 2) || fields.ElementAtOrDefault(1) != parent)
                throw new RepositoryException("This repository contains an unexpected merge or disconnected history.");
            var sha = fields[0];
            var descriptor = await git.RunAsync(path, ct, "show", $"{sha}:{GameArchive.Descriptor}");
            var json = await git.RunAsync(path, ct, "show", $"{sha}:game.json");
            var v = archive.Read(descriptor, json, marker);
            if (v.ParentId is { } source && !ids.Contains(source) || !ids.Add(v.Id))
                throw new RepositoryException("The game history is incomplete or contains duplicate versions.");

            if (restore || i > known)
            {
                // Recreate a trusted tree independently of the remote, including
                // modes and names. Never run scripts just because they hash to a
                // value declared by the very repository being restored.
                HistoricalRuntime? historical = null;
                bool legacyStage = false;
                Task<string> ReadBlob(string name) => git.RunAsync(path, ct, "show", $"{sha}:{name}");
                // Only bounded text crosses the Git output channel. The binary
                // bank is reconstructed locally and covered by the tree check.
                var lockText = await ReadBlob("components.lock.json");
                var windows = await LegacyWindowsPackage.DetectAsync(lockText, ReadBlob);
                var templateNewLine = windows?.TemplateNewLine ?? "\n";
                var files = archive.Files(v, marker, templateNewLine: templateNewLine);
                if (windows is not null) lockText = windows.CanonicalLock(lockText);
                if (lockText != Encoding.UTF8.GetString(files["components.lock.json"]))
                {
                    var silent = !lockText.Contains(SoundBank.Script, StringComparison.Ordinal) && StandalonePackage.SupportsLegacyStage(v)
                        ? archive.Files(v, marker, legacyStage: true, templateNewLine: templateNewLine) : null;
                    if (silent is not null && lockText == Encoding.UTF8.GetString(silent["components.lock.json"]))
                    {
                        legacyStage = true;
                        files = silent;
                    }
                    else
                    {
                        Task<string> ReadSource(string name) =>
                            name == SoundBank.Manifest && windows?.CanonicalBank is { } bank ? Task.FromResult(bank) : ReadBlob(name);
                        historical = await HistoricalRuntime.ReadAsync(v, lockText, files, ReadSource, prior);
                        files = archive.Files(v, marker, historical, templateNewLine: templateNewLine);
                        if (lockText != Encoding.UTF8.GetString(files["components.lock.json"]))
                            throw new RepositoryException("The game tree differs from the trusted package. Check the Studio revision and remote changes.");
                    }
                }
                if (windows is not null) files = windows.Encode(files);
                var expected = await StageAsync(files, ct);
                var actual = (await git.RunAsync(path, ct, "rev-parse", $"{sha}^{{tree}}")).Trim();
                if (expected != actual)
                    throw new RepositoryException("The game tree differs from the trusted package. Check the Studio revision and remote changes.");
                var checkout = Directory.CreateTempSubdirectory("desav-verified-clone-");
                try
                {
                    await git.RunAsync(path, ct, "checkout-index", "--all", $"--prefix={checkout.FullName}/");
                    await archive.VerifyAsync(checkout.FullName, v, ct, historical, legacyStage, files.GetValueOrDefault(SoundBank.Manifest));
                    prior = historical;
                }
                finally { checkout.Delete(true); }
            }
            history.Add(new(sha, v));
            parent = sha;
        }
        return history;
    }
}
