using GameFactory.Repositories;

public static class GitHubCliTests
{
    public static async Task RunAsync()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The recording gh fixture needs a POSIX shell.");
        var temp = Directory.CreateTempSubdirectory("desav gh fixture ");
        try
        {
            string PathFor(string file) => Path.Combine(temp.FullName, file);
            var executable = PathFor("fake gh");
            File.WriteAllText(executable, """
                #!/bin/sh
                set -eu
                cd "${0%/*}"
                [ "$GH_PROMPT_DISABLED" = 1 ] && [ -z "${GH_TOKEN-}${GITHUB_TOKEN-}${GH_DEBUG-}${GH_HOST-}" ] || exit 3
                printf '<%s>' "$@" >>calls
                printf '\n' >>calls
                printf 'do-not-disclose debug output (HTTP 404)\n' >&2
                if [ "$7" = user ]; then cat user; exit 0; fi
                case "$7" in
                    user/repos\?*)
                        [ "$6" = GET ] && [ "$8" = --jq ] && [ "$#" = 9 ] || exit 3
                        page="${7##*=}"
                        cat "page-$page"
                        exit "$(cat "exit-$page")"
                        ;;
                esac
                cat response
                exit "$(cat exitcode)"
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var cli = new GitHubCli(executable);
            const string owner = "example-dev";
            const string name = "DeSavGame-Fox";
            const string marker = "DeSav game 123 $(test) @fixture";
            const string repository = """
                {"id":4096000000,"owner":{"login":"example-dev"},"name":"DeSavGame-Fox","html_url":"https://github.com/example-dev/DeSavGame-Fox","description":"DeSav game 123 $(test) @fixture","private":true,"archived":false,"size":123}
                """;
            const string missing = """{"message":"Not Found","status":"404"}""";
            const string user = "HTTP/1.1 200 OK\r\nX-Test: test\r\n\r\n{\"login\":\"example-dev\"}";
            File.WriteAllText(PathFor("user"), user);
            void Respond(int status, string body, int exit = 0)
            {
                File.WriteAllText(PathFor("response"), $"HTTP/2.0 {status} test\nX-Test: test\n\n{body}");
                File.WriteAllText(PathFor("exitcode"), exit.ToString());
            }
            static void Check(bool success, string message)
            {
                if (!success) throw new Exception($"Recording gh test failed. {message}");
            }
            static async Task Rejected(Func<Task> run)
            {
                try { await run(); }
                catch (RepositoryException error)
                {
                    Check(!error.ToString().Contains("do-not-disclose"), "CLI output leaked into an error");
                    return;
                }
                throw new Exception("GitHub request unexpectedly succeeded.");
            }

            Task<RemoteRepository?> Find() => cli.FindAsync(owner, name, default);
            Task<RemoteRepository> Create() => cli.CreatePrivateAsync(owner, name, marker, default);
            Check(await cli.AccountAsync(default) == owner, "account");
            Respond(404, missing, 1);
            Check(await Find() is null, "absent repository");
            Respond(201, repository);
            var created = await Create();
            Check(created == new RemoteRepository(4096000000, owner, name, $"https://github.com/{owner}/{name}",
                true, marker, 123, false), "create metadata");
            Respond(200, repository);
            Check(await Find() == created, "existing repository metadata");

            const string prefix = "<api><--hostname><github.com><--include><--method>";
            const string accountRequest = prefix + "<GET><user>";
            const string lookupRequest = prefix + "<GET><repos/example-dev/DeSavGame-Fox>";
            const string createRequest = prefix + "<POST><user/repos><--raw-field><name=DeSavGame-Fox>" +
                "<--raw-field><description=DeSav game 123 $(test) @fixture><--field><private=true><--field><auto_init=false>";
            var calls = PathFor("calls");
            Check(File.ReadAllLines(calls).SequenceEqual([accountRequest, lookupRequest, accountRequest, createRequest, lookupRequest]),
                "only expected requests, atomic private creation and literal arguments");
            await Rejected(() => cli.FindAsync(owner, "../wrong", default));
            await Rejected(() => cli.FindAsync("attacker/name", name, default));
            await Rejected(() => cli.CreatePrivateAsync(owner, name, "bad\nmarker", default));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try { await cli.AccountAsync(cancel.Token); throw new Exception("Cancellation failed."); }
            catch (OperationCanceledException) { }
            Check(File.ReadAllLines(calls).Length == 5, "invalid and cancelled requests must not launch gh");
            File.WriteAllText(PathFor("user"), user.Replace(owner, "another-account"));
            await Rejected(Create);
            Check(File.ReadAllLines(calls) is [_, _, _, _, _, accountRequest],
                "account changed before creation");
            File.WriteAllText(PathFor("user"), user);

            await Rejected(() => new GitHubCli(executable, "someone-else").AccountAsync(default));
            foreach (var (code, body, exit) in new[]
            {
                (401, missing, 1), (403, missing, 1), (500, missing, 1), (404, missing, 0), (404, "do-not-disclose", 1),
                (404, missing.Replace("404", "401"), 1), (200, repository, 1), (200, "do-not-disclose", 0),
                (200, repository.Replace(owner, "wrong-owner"), 0), (200, repository.Replace(name, "unrelated"), 0),
                (200, repository.Replace("github.com", "github.com.invalid"), 0),
                (200, repository.Replace(marker, "\\ud800"), 0), (200, repository + new string(' ', 256 * 1024), 0),
                (200, repository.Replace("4096000000", "0"), 0), (200, repository.Replace("123}", "-1}"), 0),
                (200, repository.Replace("\"private\":", "\"private\":false,\"private\":"), 0),
                (200, repository.Replace("\"private\":", "\"visibility\":\"public\",\"private\":"), 0)
            })
            {
                Respond(code, body, exit);
                await Rejected(Find);
            }
            File.WriteAllText(PathFor("response"), "do-not-disclose HTTP 404");
            File.WriteAllText(PathFor("exitcode"), "1");
            await Rejected(Find);
            Respond(200, repository.Replace("true", "false").Replace("123}", "null}"));
            Check(await Find() is { Private: false, SizeKiB: null }, "unrelated public repository is a collision");
            Respond(200, repository.Replace("{\"id\"", "{\"pushed_at\":\"2026-12-24T11:25:39Z\",\"id\""));
            Check((await Find())?.PushedAt == new DateTimeOffset(2026, 12, 24, 11, 25, 39, TimeSpan.Zero),
                "GitHub push time is read in UTC");
            Respond(200, repository.Replace("{\"id\"", "{\"pushed_at\":null,\"id\""));
            Check((await Find())?.PushedAt is null, "empty project has no known push time");
            Respond(200, repository.Replace("{\"id\"", "{\"pushed_at\":13,\"id\""));
            await Rejected(Find);
            Respond(200, repository.Replace("{\"id\"", "{\"pushed_at\":\"not-a-timestamp\",\"id\""));
            await Rejected(Find);
            foreach (var body in new[] { repository.Replace("true", "false"), repository.Replace("false", "true"),
                repository.Replace(marker, "unrelated") })
            {
                Respond(201, body);
                await Rejected(Create);
            }
            Respond(404, missing, 1);
            await Rejected(Create);
            Respond(422, "do-not-disclose", 1);
            await Rejected(Create);
            Check(File.ReadAllLines(calls).All(line => line is accountRequest or lookupRequest or createRequest),
                "unexpected GitHub CLI operation");

            var before = File.ReadAllLines(calls).Length;
            void Page(int page, string body, int status = 200)
            {
                File.WriteAllText(PathFor($"page-{page}"), $"HTTP/2.0 {status} test\nX-Test: test\r\n\r\n{body}\n");
                File.WriteAllText(PathFor($"exit-{page}"), status == 200 ? "0" : "1");
            }
            Task<IReadOnlyList<RemoteRepository>> Games() => cli.ListGamesAsync(owner, default);
            var validMarker = GameArchive.Prefix("lantern-orchard") + Guid.NewGuid().ToString("N");
            string Entry(int id) => repository.Replace("4096000000", id.ToString()).Replace(name, $"Demo-{id}")
                .Replace(marker, validMarker);
            // Count unrelated repositories toward pagination, without returning them.
            var rows = Enumerable.Range(1, 94).Select(id => $"{{\"id\":{id},\"description\":null}}").ToList();
            rows.AddRange([Entry(95), Entry(96).Replace("true", "false"), Entry(97).Replace("false", "true"),
                Entry(98).Replace(owner, "another-account"), Entry(99).Replace(validMarker, "unrelated"),
                Entry(100).Replace(validMarker, "DeSav Studio game lantern-orchard / invalid")]);
            Page(1, "[" + string.Join(',', rows) + "]");
            Page(2, $"[{Entry(101)},{Entry(102).Replace("lantern-orchard", "tidal-post")}]");
            var games = await Games();
            Check(games.Select(g => g.Id).SequenceEqual([95L, 101L, 102L]) &&
                games.All(g => g.Owner == owner && g.Private && !g.Archived),
                "private owner catalog spans pages and preserves conflicting same-game identities");
            const string list = prefix + "<GET><user/repos?visibility=private&affiliation=owner&sort=full_name&direction=asc&per_page=100&page=";
            var discovery = File.ReadAllLines(calls).Skip(before).ToArray();
            Check(discovery is [accountRequest, var page1, accountRequest, var page2] &&
                page1.StartsWith(list + "1><--jq><if type") && page2.StartsWith(list + "2><--jq><if type"),
                "bounded metadata projection, explicit pagination and account guard");
            var inventory = await cli.ListGamesAsync(owner, default, includeInactive: true);
            Check(inventory.Select(g => g.Id).SequenceEqual([95L, 96L, 97L, 101L, 102L]) &&
                !inventory[1].Private && inventory[2].Archived, "creation guard includes public and archived identities");
            var all = list.Replace("visibility=private", "visibility=all");
            var guard = File.ReadAllLines(calls).Skip(before + discovery.Length).ToArray();
            Check(guard is [accountRequest, var allPage1, accountRequest, var allPage2] &&
                allPage1.StartsWith(all + "1><--jq><if type") && allPage2.StartsWith(all + "2><--jq><if type"),
                "creation guard reads owner metadata without changing visibility");
            Page(2, $"[{Entry(95)}]");
            await Rejected(Games);
            Page(2, missing, 404);
            await Rejected(Games);
            Page(2, "do-not-disclose", 500);
            await Rejected(Games);
            Page(1, $"[{Entry(95).Replace("github.com", "github.com.invalid")}]");
            await Rejected(Games);
            Page(1, "{}");
            await Rejected(Games);
            Page(1, "[]");
            Check((await Games()).Count == 0, "empty account catalog");
            await Rejected(() => cli.ListGamesAsync("another-account", default));
            await Rejected(() => new GitHubCli(executable, "someone-else").ListGamesAsync(owner, default));
            Check(File.ReadAllLines(calls).Skip(before).All(line => line == accountRequest || line.StartsWith(list) || line.StartsWith(all)),
                "catalog has no mutating requests");

            // The restore command must not seed fresh starter games using the
            // current time. They would shadow the original Git timestamps.
            File.Copy(executable, PathFor("gh"));
            Respond(404, missing, 1);
            before = File.ReadAllLines(calls).Length;
            var data = PathFor("empty library");
            var restore = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardError = true, WorkingDirectory = temp.FullName,
                ArgumentList = { typeof(GameFactory.Web.Studio).Assembly.Location, "--restore-game",
                    $"https://github.com/{owner}/{name}" }
            };
            restore.Environment["PATH"] = temp.FullName + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            restore.Environment["DESAV_DATA_DIRECTORY"] = data;
            restore.Environment["DESAV_GAME_REPOS"] = "0";
            restore.Environment["DESAV_GITHUB_OWNER"] = owner;
            restore.Environment["GH_CONFIG_DIR"] = temp.FullName;
            using var child = System.Diagnostics.Process.Start(restore)!;
            var errorText = await child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            Check(child.ExitCode == 1 && errorText.Contains("DeSav game identity") &&
                File.ReadAllLines(calls).Skip(before).ToArray() is [accountRequest, lookupRequest],
                "standalone restore reads only the requested repository");
            var empty = new GameFactory.Storage.SqliteGameLibrary(Path.Combine(data, "library.sqlite3"));
            Check((await empty.ReadAsync()).Versions.Count == 0, "a failed restore must leave a fresh Library empty");
        }
        finally { temp.Delete(true); }
    }
}
