using GameFactory.Repositories;
using GameFactory.Learning;
using GameFactory.Production;
using GameFactory.Attempts;
using GameFactory.Dispatch;
using Microsoft.AspNetCore.DataProtection;
using GameFactory.Library;
using GameFactory.Storage;
using GameFactory.Web;
using GameFactory.Web.Components;

var projectRoot = FindProjectRoot();
var tools = new ToolRegistry(projectRoot);
tools.Configure();
if (args is ["--tools"])
{
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(await tools.Inventory(default)));
    return;
}
var studioData = Path.GetFullPath(Environment.GetEnvironmentVariable("DESAV_DATA_DIRECTORY")
    ?? "studio-data", projectRoot);
Directory.CreateDirectory(studioData);
var workspace = await LibraryWorkspace.OpenAsync(projectRoot, studioData, args is ["--restore-backup", _]);
var database = Path.Combine(workspace, "library.sqlite3");

if (args is ["--production-check"])
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
    await ProductionCheck.Build(projectRoot,studioData,tools, database,timeout.Token);
    return;
}

if (args is ["--restore-backup", var backup])
{
    var destination = database;
    await SqliteGameLibrary.RestoreAsync(backup, destination);
    Console.WriteLine(destination);
    return;
}

// Disposable workspaces must opt in explicitly to any remote writes.
var syncEnabled = Environment.GetEnvironmentVariable("DESAV_GAME_REPOS") switch
{
    "1" => true,
    null => false,
    _ => false
};
var repositories = new GameRepositoryService(projectRoot, database, syncEnabled,
    Environment.GetEnvironmentVariable("DESAV_GAME_REPO_PATTERN") ?? GameRepositoryService.DefaultPattern,
    Environment.GetEnvironmentVariable("DESAV_GITHUB_OWNER") ?? string.Empty);
if (args is ["--sync-game", _] or ["--restore-game", _] or ["--migrate-games"] or ["--prepare-games", _])
{
    try
    {
        if (args is ["--restore-game", var url])
        {
            // Restore the exact remote versions first. Initializing a new
            // dashboard here would add unrelated games and give a matching
            // starter version the date of the import instead of its original date.
            Console.WriteLine(await repositories.RestoreAsync(url, default));
            return;
        }
        var library = new SqliteGameLibrary(database);
        var studio = new Studio(library, projectRoot, studioData, Microsoft.Extensions.Logging.Abstractions.NullLogger<Studio>.Instance);
        await studio.InitializeAsync();
        if (args is ["--prepare-games", var destination])
        {
            await LegacyGames.ImportAsync(library, projectRoot, studioData, default);
            await repositories.PrepareAsync(destination, default);
            Console.WriteLine(Path.GetFullPath(destination));
        }
        else
        {
            if (!repositories.Enabled) throw new RepositoryException("Approve game pushes and set DESAV_GAME_REPOS=1 first.");
            string[] games;
            if (args is ["--sync-game", var id]) games = [id];
            else
            {
                await LegacyGames.ImportAsync(library, projectRoot, studioData, default);
                games = (await library.ReadAsync()).VisibleVersions.Select(v => v.GameId).Distinct().Order().ToArray();
            }
            foreach (var game in games)
            {
                await repositories.SyncAsync(game, default);
                var status = await repositories.StatusAsync(game);
                Console.WriteLine($"{game} {status?.Url} {status?.LatestCommit} {status?.State}");
            }
        }
    }
    catch (RepositoryException error)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Any(arg => arg is "--restore-game" or "--sync-game" or "--prepare-games" or "--migrate-games"))
{
    Console.Error.WriteLine("Expected --restore-game URL, --sync-game GAME_ID, --prepare-games NEW_FOLDER or --migrate-games.");
    Environment.ExitCode = 2;
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();

var portText = Environment.GetEnvironmentVariable("DESAV_PORT") ?? "5067";
if (!int.TryParse(portText, out var port) || port is < 1024 or > 65535)
{
    throw new ArgumentException("DESAV_PORT must be between 1024 and 65535.");
}

builder.WebHost.ConfigureKestrel(server => server.Listen(System.Net.IPAddress.Loopback, port));
builder.Services.AddSingleton(tools);
builder.Services.AddDataProtection().SetApplicationName("DeSav Studio")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(studioData, "data-protection")));
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(_ => new LearningJournal(Path.Combine(workspace, "learning")));
builder.Services.AddSingleton(repositories);
builder.Services.AddSingleton<IGameRepositories>(repositories);
builder.Services.AddHostedService<RepositoryWorker>();
builder.Services.AddSingleton(_ => new ProductionQueue(Path.Combine(studioData, "production")));
builder.Services.AddSingleton(provider => new LocalResourceProbe(studioData, provider.GetRequiredService<ILogger<LocalResourceProbe>>()));
builder.Services.AddHostedService<LocalProductionWorker>();
CodexProduction.Register(builder.Services, projectRoot, studioData);
builder.Services.AddSingleton<IAttemptLedger>(_ => new SqliteAttemptLedger(Path.Combine(studioData, "attempts.sqlite3")));
builder.Services.AddSingleton(new ToolSpendLedger(studioData));
builder.Services.AddSingleton(p => new ProductionReview(projectRoot, studioData, tools, p.GetRequiredService<ToolSpendLedger>(),
    p.GetRequiredService<ILogger<ProductionReview>>()));
builder.Services.AddSingleton<IGameLibrary>(p => new ReviewedLibrary(new SqliteGameLibrary(database), p.GetRequiredService<ProductionReview>()));
builder.Services.AddHostedService<ProductionReviewWorker>();
builder.Services.AddSingleton(provider => new Studio(provider.GetRequiredService<IGameLibrary>(), projectRoot,
    studioData, provider.GetRequiredService<ILogger<Studio>>()));
builder.Services.AddSingleton<IStudio>(provider => provider.GetRequiredService<Studio>());
builder.Services.AddSingleton(_ => new BrowserPreview(studioData));
builder.Services.AddSingleton<Func<IPrototypeLab>>(() => new GodotLab(projectRoot));
builder.Services.AddSingleton(service => new StoreMedia(service.GetRequiredService<IGameLibrary>(), repositories,
    studioData, new StoreCapture(projectRoot), service.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping));

var app = builder.Build();
app.Use(async (context, next) =>
{
    if (context.Request.Host.Host is not ("127.0.0.1" or "localhost"))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    if (context.Request.Headers.TryGetValue("Origin", out var origin) &&
        !string.Equals(origin.ToString(), $"http://{context.Request.Host.Value}", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.MapGet("/review-media/{id}/{index:int}", async (string id, int index, IGameLibrary library, ProductionReview review, HttpContext context) =>
{
    if (index is < 0 or > 3) return Results.NotFound();
    var version = (await library.ReadAsync()).VisibleVersions.SingleOrDefault(x => x.Id == id);
    if (version == null || review.Visuals(version) is not { } visual) return Results.NotFound();
    var media = index == 3 ? visual.Recording : visual.Screenshots.ElementAtOrDefault(index);
    if (media == null) return Results.NotFound();
    context.Response.Headers.CacheControl = "private, no-store";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    return Results.File(media, index != 3 ? "image/png" : Path.GetExtension(media) == ".mp4" ? "video/mp4" : "video/x-msvideo",
        enableRangeProcessing: true);
});
app.MapStaticAssets();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
await app.Services.GetRequiredService<Studio>().InitializeAsync();
var startingLibrary = await app.Services.GetRequiredService<IStudio>().ReadAsync();
var catalog = app.Services.GetRequiredService<LearningJournal>();
var orchard = startingLibrary.Versions.Single(version => version.Id == "initial-lantern-orchard");
var relay = startingLibrary.Versions.Single(version => version.Id == "initial-lantern-relay");
catalog.SaveProfile(GameProfiles.ForGame(orchard.GameId, orchard.Id));
catalog.SaveProfile(GameProfiles.ForGame(relay.GameId, relay.Id, orchard.Id));
await app.RunAsync();

static string FindProjectRoot()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "DeSavStudio.slnx")))
        {
            return directory.FullName;
        }
    }
    throw new DirectoryNotFoundException("Cannot locate the DeSav Studio project.");
}
