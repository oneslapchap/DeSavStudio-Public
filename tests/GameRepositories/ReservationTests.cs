using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;
using GameFactory.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ReservationTests
{
    // One Mac saves a name but loses connectivity before the POST. A second
    // Mac publishes the same game with its own naming pattern in the meantime.
    internal static async Task RunAsync(string root, GameVersion version, CancellationToken ct)
    {
        var temp = Directory.CreateTempSubdirectory("desav reservation ");
        try
        {
            var github = new FixtureGitHub(temp.FullName);
            string Database(string host) => Path.Combine(temp.FullName, host + ".sqlite3");
            GameRepositoryService Service(string host) =>
                new(root, Database(host), true, host + "-{GameName}", github, github.Git);
            var game = version.GameId;
            var first = new SqliteGameLibrary(Database("first"));
            await first.SaveVersionAsync(version);
            await first.SaveReviewAsync(new(version.Id, 9, "Local only"));
            github.RejectCreate = true;
            await Reject(() => Service("first").SyncAsync(game, ct));
            var store = new RepositoryStore(Database("first"));
            var pending = store.Read(game)!;
            Check(pending is { Name: not null, RepositoryId: null, LatestCommit: null } && github.Creates == 1,
                "failed creation keeps its reservation");
            var requests = github.Calls;
            await CheckRestoreButtonAsync(Service("first"), game, available: true);
            await CheckRestoreButtonAsync(new GameRepositoryService(root, Database("first"), false,
                GameRepositoryService.DefaultPattern, github, github.Git), game, available: false);
            Check(github.Calls == requests, "rendering the restore button does not contact GitHub");
            github.RejectCreate = false;
            await new SqliteGameLibrary(Database("second")).SaveVersionAsync(version);
            await Service("second").SyncAsync(game, ct);
            var remote = github.Remotes.Values.Single();
            var head = (await Service("second").StatusAsync(game))!.LatestCommit;
            Check(remote.Name != pending.Name && head is not null, "another computer published a different name");

            var writes = github.Creates;
            foreach (var existing in new[] { remote, remote with { Archived = true }, remote with { Private = false } })
            {
                github.Remotes[remote.Name] = existing;
                await Reject(() => Service("first").SyncAsync(game, ct));
                Check(github.Creates == writes && github.Remotes.Count == 1 && store.Read(game)!.Name == pending.Name,
                    "no second create for a reserved name after a restart");
                if (existing != remote)
                    Check((await Service("first").DiscoverAsync(ct)).Count == 0, "inactive games stay hidden");
            }
            // A remote can also appear after preflight but before the POST.
            github.Remotes.Remove(remote.Name);
            var inventories = 0;
            github.BeforeInventory = () =>
            {
                if (++inventories == 2) github.Remotes.Add(remote.Name, remote);
            };
            await Reject(() => Service("first").SyncAsync(game, ct));
            github.BeforeInventory = null;
            Check(inventories == 2 && github.Creates == writes, "recheck identity after game validation");
            var restarted = Service("first");
            Check((await restarted.DiscoverAsync(ct)).Single().RepositoryId == remote.Id, "discover the published identity");

            github.DisconnectAt = github.Endpoints + 1;
            await Reject(() => restarted.OpenAsync(game, ct));
            Check(store.Read(game) is { RepositoryId: null } unchanged && unchanged.Marker == pending.Marker &&
                unchanged.Name == pending.Name, "interrupted recovery cannot replace a reservation");
            Check(await Service("first").OpenAsync(game, ct), "on-demand recovery of an interrupted reservation");
            await Service("first").SyncAsync(game, ct);
            var restored = store.Read(game)!;
            Check(restored.RepositoryId == remote.Id && restored.Marker == remote.Description &&
                restored.Name == remote.Name && restored.LatestCommit == head && restored.State == "Synced" &&
                (await first.ReadAsync()).Reviews.Single().Rating == 9, "recovery keeps reviews and one exact history");

            // Explicit restore is also safe. Only an unbound reservation can
            // change. An established identity must survive a look-alike.
            var manual = Service("manual");
            await new SqliteGameLibrary(Database("manual")).SaveVersionAsync(version);
            await manual.PendingAsync();
            var otherStore = new RepositoryStore(Database("manual"));
            otherStore.Save(pending);
            await manual.RestoreAsync(remote.Url, ct);
            Check(otherStore.Read(game)!.RepositoryId == remote.Id, "explicit recovery binds the verified remote");
            var imposter = remote with { Id = remote.Id + 1 };
            github.Remotes[remote.Name] = imposter;
            await Reject(() => manual.RestoreAsync(remote.Url, ct));
            Check(otherStore.Read(game)!.RepositoryId == remote.Id && github.Creates == writes,
                "existing repository ID is immutable");
            Console.WriteLine("RESERVATION_PASS restart alternate_name archived public late_arrival interrupted same_history immutable_id");
        }
        finally { temp.Delete(true); }
    }

    private static async Task CheckRestoreButtonAsync(GameRepositoryService service, string game, bool available)
    {
        await using var container = new ServiceCollection().AddLogging()
            .AddSingleton<IGameRepositories>(service).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(container, NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<RepositoryPanel>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["GameId"] = game }));
            var button = panel.ToHtmlString().Split("<button").Single(item => item.Contains("Restore from GitHub"));
            Check(button.Split('>')[0].Contains("disabled") != available &&
                button.Contains("looks for a private copy") == available, "restore a game before its first confirmed sync");
        });
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception($"Reservation test failed. {message}");
    }

    private static async Task Reject(Func<Task> run)
    {
        try { await run(); }
        catch (RepositoryException) { return; }
        throw new Exception("Expected a safe refusal during reservation recovery.");
    }
}
