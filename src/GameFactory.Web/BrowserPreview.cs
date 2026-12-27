using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace GameFactory.Web;

// Only freshly exported, validated Web ZIPs reach this service. Keep the game
// on a separate loopback origin, with no Studio APIs, file listings or CORS.
internal sealed class BrowserPreview(string dataDirectory) : IAsyncDisposable
{
    private sealed record Build(string Path, byte[] Zip);
    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["index.js"] = "application/javascript",
        ["index.wasm"] = "application/wasm",
        ["index.pck"] = "application/octet-stream",
        ["index.audio.worklet.js"] = "application/javascript",
        ["index.audio.position.worklet.js"] = "application/javascript",
        ["index.png"] = "image/png",
        ["index.icon.png"] = "image/png",
        ["index.apple-touch-icon.png"] = "image/png"
    };

    private readonly SemaphoreSlim access = new(1, 1);
    private readonly string folder = Path.Combine(Path.GetFullPath(dataDirectory), "playtests");
    private WebApplication? server;
    private volatile Build[] builds = [];
    private bool closed;

    internal async Task<string> OpenAsync(string archive, CancellationToken ct)
    {
        await access.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(closed, this);
            var source = new FileInfo(archive);
            if (source is not { Exists: true, LinkTarget: null, Length: > 0 and <= 67108864 } ||
                source.DirectoryName != folder || source.Directory?.LinkTarget != null ||
                !source.Name.EndsWith(".zip", StringComparison.Ordinal))
                throw new InvalidDataException("Choose a local Web playtest.");
            // Freeze the export. Replacing a file on disk cannot change a running game.
            byte[] data = new byte[source.Length];
            await using (var stream = source.OpenRead()) await stream.ReadExactlyAsync(data, ct);
            using (var zip = new ZipArchive(new MemoryStream(data, writable: false)))
            {
                if (zip.Entries.Count != Types.Count || zip.Entries.Any(e => e.Length is <= 0 or > 134217728) ||
                    !Types.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(zip.Entries.Select(e => e.FullName)))
                    throw new InvalidDataException("Unexpected files in the Web export.");
            }
            server ??= await StartAsync(ct);
            var prefix = "/" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(18)) + "/";
            builds = [new(prefix, data), .. builds.Take(1)];
            return server.Urls.Single() + prefix + "index.html";
        }
        finally { access.Release(); }
    }

    private async Task<WebApplication> StartAsync(CancellationToken ct)
    {
        // Reuse the local browser storage origin if possible, with a fallback
        // when another Studio is using that port. The game path is always new.
        var portFile = new FileInfo(Path.Combine(folder, ".preview-port"));
        int port = 0;
        if (portFile is { Exists: true, LinkTarget: null, Length: > 0 and <= 5 } &&
            int.TryParse(await File.ReadAllTextAsync(portFile.FullName, ct), out int saved) && saved is >= 1024 and <= 65535)
            port = saved;
        WebApplication app;
        try { app = await ListenAsync(port, ct); }
        catch (IOException) when (port != 0) { app = await ListenAsync(0, ct); }
        if (!portFile.Exists && portFile.LinkTarget is null)
        {
            try
            {
                await using var output = File.Open(portFile.FullName, FileMode.CreateNew, FileAccess.Write);
                await output.WriteAsync(System.Text.Encoding.ASCII.GetBytes(new Uri(app.Urls.Single()).Port.ToString()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return app;
    }

    private async Task<WebApplication> ListenAsync(int port, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, port);
        });
        var app = builder.Build();
        app.Run(RespondAsync);
        try { await app.StartAsync(ct); return app; }
        catch { await app.DisposeAsync(); throw; }
    }

    private async Task RespondAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Content-Security-Policy"] = "default-src 'self'; base-uri 'none'; frame-ancestors 'none'; " +
            "object-src 'none'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval' blob:; style-src 'self' 'unsafe-inline'; " +
            "worker-src 'self' blob:; img-src 'self' data: blob:; media-src 'self' blob:";
        if (request.Host.Value != $"127.0.0.1:{context.Connection.LocalPort}" ||
            request.Headers.TryGetValue("Origin", out var origin) && origin != $"http://{request.Host.Value}")
        {
            response.StatusCode = 403;
            return;
        }
        if (request.Method is not ("GET" or "HEAD")) { response.StatusCode = 405; return; }
        var path = request.Path.Value ?? "";
        var game = builds.FirstOrDefault(b => path.StartsWith(b.Path, StringComparison.Ordinal));
        if (game is null || !Types.TryGetValue(path[game.Path.Length..], out var type))
        {
            response.StatusCode = 404;
            return;
        }
        using var pack = new ZipArchive(new MemoryStream(game.Zip, writable: false));
        var entry = pack.GetEntry(path[game.Path.Length..])!;
        response.ContentType = type;
        response.ContentLength = entry.Length;
        if (request.Method == "HEAD") return;
        await using var file = entry.Open();
        await file.CopyToAsync(response.Body, context.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await access.WaitAsync();
        try
        {
            closed = true;
            if (server is not null)
            {
                await server.StopAsync(TimeSpan.FromSeconds(4));
                await server.DisposeAsync();
                server = null;
            }
            builds = [];
        }
        finally { access.Release(); }
    }
}
