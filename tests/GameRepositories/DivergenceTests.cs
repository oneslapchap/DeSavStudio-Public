using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;
using GameFactory.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class DivergenceTests
{
    internal static async Task RunAsync(string root, CancellationToken ct)
    {
        var temp = Directory.CreateTempSubdirectory("desav divergent ");
        try
        {
            var github = new FixtureGitHub(temp.FullName);
            string PathFor(string name) => Path.Combine(temp.FullName, name + ".sqlite3");
            GameRepositoryService Service(string name) => new(root, PathFor(name), true,
                GameRepositoryService.DefaultPattern, github, github.Git);
            var first = new SqliteGameLibrary(PathFor("first"));
            var second = new SqliteGameLibrary(PathFor("second"));
            var left = Service("first");
            var right = Service("second");
            const string game = "lantern-orchard";
            GameVersion Make(string id, int seed, string? parent = null) =>
                new(id, game, "Lantern Orchard", ArcadeSpecs.Generate(game, seed), parent, DateTimeOffset.UtcNow);
            var initial = Make("initial-" + game, 42);
            await first.SaveVersionAsync(initial);
            await left.SyncAsync(game, ct);
            var remote = github.Remotes.Values.Single();
            async Task<string> Inspect(params string[] args) =>
                (await github.Git.RunAsync(github.PathFor(remote), ct, args)).Trim();
            await second.SaveVersionAsync(initial with { Created = initial.Created.AddDays(1) });
            Check(await right.OpenAsync(game, ct) && (await right.StatusAsync(game))?.State == "Synced",
                "a fresh computer's identical starter is not unpublished work");

            var l1 = Make("left-1", 43, initial.Id);
            var r1 = Make("right-1", 44, initial.Id);
            await first.SaveVersionAsync(l1);
            await left.SyncAsync(game, ct);
            var leftHead = await Inspect("rev-parse", "main");

            // A local edit completes during the on-demand read, before the import transaction.
            github.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            github.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var opening = right.OpenAsync(game, ct);
            await github.Started.Task.WaitAsync(ct);
            await second.SaveVersionAsync(r1);
            Check((await right.PendingAsync()).Single() == game, "worker captured an earlier pending list");
            github.Hold.SetResult();
            github.Hold = null;
            Check(await opening, "downloaded remote work");
            var versions = (await second.ReadAsync()).Versions;
            Check(versions.Contains(l1) && versions.Contains(r1) && versions.Count == 3, "both branches available");
            Check((await right.StatusAsync(game)) is { NeedsReview: true, LastPush: null } &&
                !(await right.PendingAsync()).Any() && (await right.PendingAsync(false)).Single() == game,
                "divergence pauses automatic dispatch");
            await CheckPanelAsync(right, game);
            var calls = github.Calls;
            await Refused(() => right.SyncAsync(game, ct));
            Check(github.Calls == calls, "stale worker request stopped before GitHub");
            right = Service("second");
            Check(!await right.OpenAsync(game, ct), "cached open");
            await right.RestoreAsync(remote.Url, ct);
            Check((await right.StatusAsync(game))?.NeedsReview == true &&
                await Inspect("rev-parse", "main") == leftHead, "restart, cached open and restore preserve warning");

            var l2 = Make("left-2", 45, l1.Id);
            await first.SaveVersionAsync(l2);
            await left.SyncAsync(game, ct);
            var nextHead = await Inspect("rev-parse", "main");
            await right.SyncReviewedAsync(game, leftHead, ct);
            var changed = await right.StatusAsync(game);
            Check(changed?.NeedsReview == true && changed.LatestCommit == nextHead &&
                await Inspect("rev-parse", "main") == nextHead, "new remote commit invalidates previous review");
            await Refused(() => right.SyncReviewedAsync(game, leftHead, ct));
            github.DisconnectAt = github.Endpoints + 1;
            await Refused(() => right.SyncReviewedAsync(game, nextHead, ct));
            Check((await Service("second").StatusAsync(game))?.NeedsReview == true &&
                !(await right.PendingAsync()).Any(), "failed reviewed sync never rearms automatic pushes");

            await right.SyncReviewedAsync(game, nextHead, ct);
            Check((await right.StatusAsync(game))?.State == "Synced" &&
                await Inspect("rev-parse", "main^") == nextHead && await Inspect("rev-list", "--count", "main") == "4",
                "reviewed sync fast-forwards and keeps every prior commit");
            Check(await left.OpenAsync(game, ct) && (await left.StatusAsync(game))?.State == "Synced" &&
                (await first.ReadAsync()).Versions.Contains(r1), "already synced siblings do not cause another warning");

            var l3 = Make("left-3", 46, r1.Id);
            var r2 = Make("right-2", 47, r1.Id);
            await first.SaveVersionAsync(l3);
            // A copy from just before push has l3 locally but lacks its receipt.
            await first.BackupAsync(PathFor("overlap"));
            await second.SaveVersionAsync(r2);
            await left.SyncAsync(game, ct);
            var racedHead = await Inspect("rev-parse", "main");
            await right.SyncAsync(game, ct);
            Check((await right.StatusAsync(game))?.NeedsReview == true &&
                await Inspect("rev-parse", "main") == racedHead, "worker detects concurrent unpublished work without pushing");
            await right.SyncReviewedAsync(game, racedHead, ct);
            var overlap = Service("overlap");
            Check(await overlap.OpenAsync(game, ct) && (await overlap.StatusAsync(game))?.NeedsReview == true,
                "remote acknowledgement and a competing child in one download still warn");
            var final = await Inspect("rev-parse", "main");
            await overlap.SyncReviewedAsync(game, final, ct);
            Check((await overlap.StatusAsync(game))?.State == "Synced" &&
                await Inspect("rev-parse", "main") == final && github.Creates == 1, "identical published work is never duplicated");

            // Advance the actual bare branch between the worker's clone and
            // ordinary push. The rejected push must lead only to a verified read.
            await left.OpenAsync(game, ct);
            var l4 = Make("left-4", 48, r2.Id);
            var r3 = Make("right-3", 49, r2.Id);
            await first.SaveVersionAsync(l4);
            await second.SaveVersionAsync(r3);
            var pushing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var endpoints = 0;
            var delayed = new GitCommand(repo =>
            {
                if (++endpoints == 2)
                {
                    pushing.SetResult();
                    resume.Task.Wait(ct);
                }
                return github.PathFor(repo);
            });
            var worker = new GameRepositoryService(root, PathFor("second"), true,
                GameRepositoryService.DefaultPattern, github, delayed);
            var dispatch = Task.Run(() => worker.SyncAsync(game, ct), ct);
            if (await Task.WhenAny(pushing.Task, dispatch) == dispatch)
            {
                await dispatch;
                throw new Exception("Worker skipped the pending version.");
            }
            try { await left.SyncAsync(game, ct); }
            finally { resume.TrySetResult(); }
            await dispatch;
            var result = await second.ReadAsync();
            var raced = await right.StatusAsync(game);
            Check(raced?.NeedsReview == true && result.Versions.Contains(l4) && result.Versions.Contains(r3) &&
                raced.LatestCommit == await Inspect("rev-parse", "main") &&
                await Inspect("rev-parse", "main^") == final && !(await right.PendingAsync()).Any(),
                "rejected push imports the other computer's work and pauses publication");
            Console.WriteLine("DIVERGENCE_PASS background cached_restore offline_failure concurrent_edit stale_review append_only push_race");
        }
        finally { temp.Delete(true); }
    }

    private static async Task CheckPanelAsync(GameRepositoryService repositories, string game)
    {
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IGameRepositories>(repositories).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<RepositoryPanel>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["GameId"] = game }));
            var html = panel.ToHtmlString();
            Check(html.Contains("Diverged") && html.Contains("paused automatic pushes") &&
                html.Contains("Saved versions") && html.Contains("Sync now"), "review guidance is visible");
        });
    }

    private static async Task Refused(Func<Task> action)
    {
        try { await action(); }
        catch (RepositoryException) { return; }
        throw new Exception("Expected synchronization to be refused.");
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception("Divergence test failed. " + scenario);
    }
}
