using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace GameFactory.Repositories;

// The only mutating API request is a private create. The marker is part of that
// same transaction, so a lost response can be reconciled with a subsequent GET.
public sealed class GitHubCli(string executable = "gh", string? expectedAccount = null) : IGitHub
{
    private static RepositoryException InvalidResponse() =>
        new("GitHub returned unexpected repository information. Check the account and repository before retrying.");

    public async Task<string> AccountAsync(CancellationToken ct)
    {
        var user = await RequestAsync("user", ct) ?? throw InvalidResponse();
        var login = Text(user, "login");
        if (!ValidOwner(login)) throw InvalidResponse();
        if (expectedAccount is not null && !string.Equals(expectedAccount, login, StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("The active GitHub CLI account is not the configured game owner. Check gh auth status.");
        return login;
    }

    public async Task<RemoteRepository?> FindAsync(string owner, string name, CancellationToken ct)
    {
        Validate(owner, name);
        var response = await RequestAsync($"repos/{owner}/{name}", ct);
        return response is { } repo ? ReadRepository(repo, owner, name) : null;
    }

    public async Task<IReadOnlyList<RemoteRepository>> ListGamesAsync(string owner, CancellationToken ct, bool includeInactive = false)
    {
        // Discovery only reads private games. A creation check must also catch
        // an existing game that was archived or made public outside Studio.
        var visibility = includeInactive ? "all" : "private";
        // Keep one element per repository so pagination counts are accurate.
        // Leave unrelated descriptions and the bulk of private metadata in gh.
        const string projection = "if type == \"array\" then map(if ((.description // \"\") | startswith(\"DeSav Studio game \")) " +
            "then {id,owner:{login:.owner.login},name,html_url,description,private,archived,size,pushed_at,visibility} " +
            "else {id,description:null} end) else null end";
        const int pageSize = 100;
        var matches = new List<RemoteRepository>();
        var ids = new HashSet<long>();
        for (var page = 1; ; page++)
        {
            if (!string.Equals(await AccountAsync(ct), owner, StringComparison.OrdinalIgnoreCase))
                throw new RepositoryException("The selected GitHub CLI account differs from the game owner.");
            var endpoint = $"user/repos?visibility={visibility}&affiliation=owner&sort=full_name&direction=asc" +
                $"&per_page={pageSize}&page={page}";
            var rows = await RequestAsync(endpoint, ct, "--jq", projection) ?? throw InvalidResponse();
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > pageSize) throw InvalidResponse();
            foreach (var row in rows.EnumerateArray())
            {
                if (!ids.Add(RepositoryId(row)) || !row.TryGetProperty("description", out var description))
                    throw InvalidResponse();
                if (description.ValueKind == JsonValueKind.Null) continue;
                var marker = Text(row, "description");
                try { GameArchive.GameFrom(marker); }
                catch (RepositoryException) { continue; }
                if (!row.TryGetProperty("owner", out var account)) throw InvalidResponse();
                if (!string.Equals(Text(account, "login"), owner, StringComparison.OrdinalIgnoreCase)) continue;
                var repo = ReadRepository(row, owner, Text(row, "name"));
                if (includeInactive || repo.Private && !repo.Archived) matches.Add(repo);
            }
            if (rows.GetArrayLength() < pageSize) return matches;
        }
    }

    public async Task<RemoteRepository> CreatePrivateAsync(string owner, string name, string marker, CancellationToken ct)
    {
        Validate(owner, name);
        if (string.IsNullOrWhiteSpace(marker) || marker.Length > 350 || marker.Any(char.IsControl))
            throw new RepositoryException("The private repository description is invalid.");
        if (!string.Equals(await AccountAsync(ct), owner, StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("The active GitHub CLI account changed. Select the expected account and retry.");

        var response = await RequestAsync("user/repos", ct, "--raw-field", $"name={name}",
            "--raw-field", $"description={marker}", "--field", "private=true", "--field", "auto_init=false");
        var repo = ReadRepository(response ?? throw InvalidResponse(), owner, name);
        if (!repo.Private || repo.Archived || repo.Description != marker) throw InvalidResponse();
        return repo;
    }

    private static bool ValidOwner(string login) => login.Length is >= 1 and <= 39 &&
        login.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && login[0] != '-' && login[^1] != '-';

    private static void Validate(string owner, string name)
    {
        if (!ValidOwner(owner) || name.Length is < 1 or > 100 || name is "." or ".." ||
            name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            throw new RepositoryException("Invalid GitHub account or repository name.");
    }

    private static string Text(JsonElement json, string field)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(field, out var value) ||
            value.ValueKind != JsonValueKind.String) throw InvalidResponse();
        try { return value.GetString()!; }
        catch (InvalidOperationException) { throw InvalidResponse(); }
    }

    private static long RepositoryId(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty("id", out var id) &&
        id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var number) && number > 0
            ? number : throw InvalidResponse();

    private static RemoteRepository ReadRepository(JsonElement json, string owner, string name)
    {
        var number = RepositoryId(json);
        if (!json.TryGetProperty("owner", out var account) ||
            !json.TryGetProperty("private", out var privacy) || privacy.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !json.TryGetProperty("archived", out var archived) || archived.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !json.TryGetProperty("description", out var description) || description.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw InvalidResponse();

        var login = Text(account, "login");
        var actualName = Text(json, "name");
        Validate(login, actualName);
        var url = Text(json, "html_url");
        if (!string.Equals(owner, login, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(name, actualName, StringComparison.OrdinalIgnoreCase) ||
            url != $"https://github.com/{login}/{actualName}" ||
            (json.TryGetProperty("visibility", out _) && Text(json, "visibility") != (privacy.GetBoolean() ? "private" : "public")))
            throw InvalidResponse();

        long? size = null;
        if (json.TryGetProperty("size", out var value) && value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var count) || count < 0)
                throw InvalidResponse();
            size = count;
        }
        var marker = description.ValueKind == JsonValueKind.Null ? null : Text(json, "description");
        DateTimeOffset? pushedAt = null;
        if (json.TryGetProperty("pushed_at", out var stamp) && stamp.ValueKind != JsonValueKind.Null)
        {
            if (stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var parsed))
                throw InvalidResponse();
            pushedAt = parsed.ToUniversalTime();
        }
        return new(number, login, actualName, url, privacy.GetBoolean(), marker, size, archived.GetBoolean(), pushedAt);
    }

    private async Task<JsonElement?> RequestAsync(string endpoint, CancellationToken ct, params string[] fields)
    {
        ct.ThrowIfCancellationRequested();
        var create = endpoint == "user/repos";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, WorkingDirectory = Path.GetTempPath()
        };
        // Use the signed-in CLI account. Don't let an inherited CI token, host,
        // debug flag or working repository redirect a game to a different owner.
        start.Environment.Clear();
        foreach (var key in new[] { "HOME", "PATH", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL",
            "XDG_CONFIG_HOME", "GH_CONFIG_DIR", "USERPROFILE", "APPDATA", "SystemRoot" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment["NO_COLOR"] = "1";
        foreach (var arg in new[] { "api", "--hostname", "github.com", "--include", "--method", create ? "POST" : "GET", endpoint }.Concat(fields))
            start.ArgumentList.Add(arg);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            using var child = Process.Start(start) ?? throw new RepositoryException("Unable to start the GitHub CLI.");
            try
            {
                child.StandardInput.Close();
                // Diagnostic output can contain credentials. Never forward it to logs or the dashboard.
                var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
                var buffer = new char[256 * 1024];
                int length = await child.StandardOutput.ReadBlockAsync(buffer.AsMemory(), limit.Token);
                if (length == buffer.Length) throw InvalidResponse();
                await child.WaitForExitAsync(limit.Token);
                await drain;
                return ParseResponse(new string(buffer, 0, length), child.ExitCode, endpoint, create);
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
            throw new RepositoryException("The GitHub CLI timed out. Check connectivity and retry synchronization.");
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new RepositoryException("Unable to run the GitHub CLI. Check the gh installation and sign-in.");
        }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static JsonElement? ParseResponse(string output, int exitCode, string endpoint, bool create)
    {
        using var reader = new StringReader(output);
        var status = reader.ReadLine()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (status is not ["HTTP/1.1" or "HTTP/2.0" or "HTTP/2", var code, ..])
            throw new RepositoryException("GitHub CLI could not reach GitHub. Check network access and gh auth status.");
        while (reader.ReadLine() is { Length: > 0 }) { }
        if (code is "401" or "403")
            throw new RepositoryException("GitHub denied access. Check gh auth status, repository access and API limits.");
        if (code == "422" && create)
            throw new RepositoryException("GitHub rejected the repository name or settings. Retry to check for a collision.");
        if (code is not ("200" or "201" or "404"))
            throw new RepositoryException("GitHub could not complete the request. Check connectivity and retry.");
        var json = JsonElement.Parse(reader.ReadToEnd(), new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 });
        // Never interpret diagnostic text containing '404', transport errors or
        // missing access to an account as evidence a repository name is free.
        if (code == "404" && exitCode == 1 && endpoint.StartsWith("repos/", StringComparison.Ordinal) &&
            Text(json, "message") == "Not Found" && (!json.TryGetProperty("status", out _) || Text(json, "status") == "404"))
            return null;
        if (exitCode != 0 || code != (create ? "201" : "200")) throw InvalidResponse();
        return json;
    }
}
