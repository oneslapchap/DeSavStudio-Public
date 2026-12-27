using System.ComponentModel;
using System.Diagnostics;

namespace GameFactory.Repositories;

// Only Studio-created temporary workspaces ever become Git working directories.
internal sealed class GitCommand(Func<RemoteRepository, string>? localFixture = null)
{
    internal string Endpoint(RemoteRepository repository) =>
        localFixture is null ? repository.Url + ".git" : localFixture(repository);

    internal Task<string> RunAsync(string directory, CancellationToken ct, params string[] args) =>
        ExecuteAsync(directory, null, ct, args);

    // Rebuilding an interrupted transaction with identical inputs produces the
    // same Git object, including both author and committer timestamps.
    internal Task CommitAsync(string directory, string versionId, DateTimeOffset created, CancellationToken ct) =>
        ExecuteAsync(directory, created, ct, "commit", "-m", $"Save verified game version {versionId}");

    private async Task<string> ExecuteAsync(string directory, DateTimeOffset? created, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true
        };
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL",
            "XDG_CONFIG_HOME", "GH_CONFIG_DIR", "USERPROFILE", "APPDATA", "SystemRoot" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        if (created is { } time)
        {
            var date = time.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["GIT_AUTHOR_DATE"] = date;
            start.Environment["GIT_COMMITTER_DATE"] = date;
        }
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = localFixture is null ? "https" : "file";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        foreach (var option in new[] { "credential.helper=!gh auth git-credential", "http.followRedirects=false",
            "core.hooksPath=" + (OperatingSystem.IsWindows() ? "NUL" : "/dev/null"), "core.autocrlf=false",
            "user.name=DeSav Studio", "user.email=desav-studio@users.noreply.github.com" })
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(option);
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            using var child = Process.Start(start) ?? throw new RepositoryException("Git could not start.");
            try
            {
                child.StandardInput.Close();
                var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
                var buffer = new char[512 * 1024];
                var count = await child.StandardOutput.ReadBlockAsync(buffer.AsMemory(), limit.Token);
                if (count == buffer.Length) throw new RepositoryException("Git returned more data than expected.");
                await child.WaitForExitAsync(limit.Token);
                await drain;
                if (child.ExitCode != 0)
                    throw new RepositoryException($"Git {args[0]} failed. Check connectivity, GitHub access and the remote history.");
                return new string(buffer, 0, count);
            }
            finally
            {
                if (!child.HasExited)
                {
                    try { child.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (child.HasExited) { }
                    await child.WaitForExitAsync();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException("Git timed out. Retry to check the remote before continuing.");
        }
        catch (Win32Exception) { throw new RepositoryException("Git is unavailable. Check your Git installation."); }
    }
}
