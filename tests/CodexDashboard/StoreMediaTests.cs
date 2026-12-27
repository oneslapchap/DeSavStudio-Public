using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;
using GameFactory.Web;
using Microsoft.Extensions.DependencyInjection;

internal sealed class StoreMediaTests : IStoreCapture, IGameRepositories
{
    internal static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory("desav-test-media-");
        try
        {
            var game = DemoGames.Find("voyage").Version();
            var another = game with { Id = "another", ParentId = game.Id, Created = game.Created.AddDays(1) };
            var library = new SqliteGameLibrary(Path.Combine(temp.FullName, "library.sqlite"));
            await library.SaveVersionAsync(game);
            await library.SaveVersionAsync(another);
            var f = new StoreMediaTests();
            StoreMedia Fresh() => new(library, f, temp.FullName, f);
            var media = Fresh();
            using var provider = new ServiceCollection().AddSingleton(media).BuildServiceProvider();
            await using var draft = new Dashboard(provider);
            await draft.Dispatcher.InvokeAsync(async () =>
            {
                await draft.MountMedia(game);
                Check(!draft.Disabled("Generate store media") && f.renders == 0 && f.pushes == 0, "no automatic capture");
                await draft.Click("Generate store media");
                Check(draft.Contains("Retry media upload") && draft.Contains("Local files are ready") &&
                    f.renders == 1 && f.pushes == 1 && Fresh().Last(game) is { GitHub: null } &&
                    media.Last(another) is null, "failed upload retained and scoped");
                await draft.Click("Retry media upload");
                Check(draft.HasLink(Link) && f.pushes == 2 && f.renders == 1 &&
                    Fresh().Last(game)?.GitHub?.Url == Link && !draft.Contains("Retry media upload"), "verified manual retry");
            });
            var prior = media.Last(game);
            f.Enabled = false;
            await media.RunAsync(another, false);
            var second = media.Last(another)!;
            Check(f.pushes == 2 && f.renders == 2 && second.GitHub is null && prior == media.Last(game),
                "offline capture separate from prior version");
            await File.AppendAllTextAsync(Path.Combine(second.Directory, "trailer.mp4"), "changed");
            f.Enabled = true;
            await Fresh().RunAsync(another, true);
            Check(f.pushes == 2 && f.renders == 2, "edited files are never sent on retry");
            f.hold = true;
            var pending = media.RunAsync(game, false);
            await f.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await media.RunAsync(another, false);
            media.Cancel(another.Id);
            Check(f.renders == 3 && !pending.IsCompleted, "serialized and exact cancel");
            media.Cancel(game.Id);
            await pending;
            Check(prior == media.Last(game) && f.pushes == 2, "stop keeps existing set");
            await library.SetGameDeletedAsync(game.GameId, true);
            await media.RunAsync(game, false);
            Check(f.renders == 3 && f.pushes == 2 && media.Status!.Problem, "no rendering or upload from Trash");
            Console.WriteLine("STORE_MEDIA_PASS click only, offline, retry, integrity, exact version, cancel, restart, Trash");
        }
        finally { temp.Delete(true); }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception("Media test failed. " + reason);
    }

    private int renders, pushes;
    private bool hold;
    private readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly string Sha = new('a', 40);
    private static readonly string Link = $"https://github.com/Test-Account/Test-Game/tree/{Sha}/{Sha}-{new string('b', 64)}";
    public bool Enabled { get; set; } = true;
    public async Task RenderAsync(GameVersion version, string destination, Action<string> progress, CancellationToken ct)
    {
        ++renders;
        if (hold)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
        progress("Test recording");
        for (int i = 1; i <= 5; i++)
            await File.WriteAllTextAsync(Path.Combine(destination, $"screenshot-0{i}.png"), version.Id, ct);
        await File.WriteAllTextAsync(Path.Combine(destination, "trailer.mp4"), version.GameId, ct);
    }

    public Task<GameMediaPush> PushMediaAsync(string gameId, string versionId, string directory, CancellationToken ct)
    {
        if (++pushes == 1) throw new RepositoryException("Sync first.");
        Check(File.ReadAllText(Path.Combine(directory, "screenshot-01.png")) == versionId &&
            File.ReadAllText(Path.Combine(directory, "trailer.mp4")) == gameId && Directory.GetFiles(directory).Length == 6,
            "six selected files");
        return Task.FromResult(new GameMediaPush(Link, Sha));
    }

    public Task<IReadOnlyList<AvailableGame>> DiscoverAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> OpenAsync(string gameId, CancellationToken ct) => throw new NotSupportedException();
    public Task<RepositoryStatus?> StatusAsync(string gameId) => throw new NotSupportedException();
    public Task SyncAsync(string gameId, CancellationToken ct) => throw new NotSupportedException();
    public Task<string> RestoreAsync(string url, CancellationToken ct) => throw new NotSupportedException();
}
