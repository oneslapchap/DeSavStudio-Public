#:project ../../src/GameFactory.Repositories/GameFactory.Repositories.csproj
#:property AssemblyName=PortableExports
#:property PublishAot=false

// Run from the Studio root. --native uses installed official templates in
// disposable projects. It never executes, signs or publishes the exported games.
using System.IO.Compression;
using System.Security.Cryptography;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;

var root = Directory.GetCurrentDirectory();
var source = PrototypeGame.Read(await File.ReadAllTextAsync(
    Path.Combine(root, "tests", "Integration", "fixtures", "tempest-reach.json")));
var version = new GameVersion("portable-demo", source.GameId, source.Design.Title, source.ToJson(), null, DateTimeOffset.UnixEpoch);
var scratch = Directory.CreateTempSubdirectory("desav-portable-test-");
var exporter = new PortablePlaytestExporter(root, scratch.FullName);
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
try
{
    var ct = limit.Token;
    Check(PortablePlaytestExporter.Missing("../web") is not null, "strict target names");
    try
    {
        await exporter.ExportAsync(version, "web", new CancellationToken(true));
        throw new Exception("Cancelled export was started");
    }
    catch (OperationCanceledException) { }
    var editor = Environment.GetEnvironmentVariable("DESAV_GODOT");
    try
    {
        Environment.SetEnvironmentVariable("DESAV_GODOT", Path.Combine(scratch.FullName, "missing-editor"));
        foreach (var target in new[] { "web", "windows", "linux" })
        {
            Check(PortablePlaytestExporter.Missing(target)?.Contains("DESAV_GODOT") == true, target + " dependency hint");
            await Reject(version, target, "DESAV_GODOT");
        }
    }
    finally { Environment.SetEnvironmentVariable("DESAV_GODOT", editor); }
    await Reject(version, "../windows", "Choose");
    Check(!scratch.EnumerateFileSystemInfos().Any(), "invalid exports leave no artifacts");
    Console.WriteLine("PORTABLE_PREFLIGHT_PASS dependencies, unsupported target, cancellation");
    if (args.Length == 0) return;
    if (args[0] != "--native") throw new ArgumentException("Use --native [web|windows|linux]");

    var targets = args.Length == 1 ? new[] { "web", "windows", "linux" } : args[1..];
    foreach (var target in targets)
    {
        if (PortablePlaytestExporter.Missing(target) is { } problem) throw new Exception(problem);
        await Reject(version with { Name = "sk-" + new string('x', 24) }, target, "credential");
        var game = source with { Platform = target == "web" ? GamePlatform.Web : GamePlatform.Desktop };
        var selected = version with { Manifest = game.ToJson() };
        var path = await exporter.ExportAsync(selected, target, ct);
        Check(Path.GetDirectoryName(path) == Path.Combine(scratch.FullName, "playtests") && path.EndsWith(".zip"),
            "private ZIP location");
        using var zip = ZipFile.OpenRead(path);
        Check(zip.Entries.All(e => e.FullName == e.Name && e.Length > 0 && (e.ExternalAttributes >> 16 & 0xf000) == 0x8000),
            "flat regular files");
        var pack = zip.GetEntry(target == "web" ? "index.pck" : "Game.pck") ?? throw new Exception("Missing pack");
        using (var stream = pack.Open())
        {
            var bytes = new byte[checked((int)pack.Length)];
            await stream.ReadExactlyAsync(bytes, ct);
            Check(bytes.AsSpan().StartsWith("GDPC"u8) &&
                bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(selected.Manifest)) >= 0 &&
                bytes.AsSpan().IndexOf("shared/sounds/bank.json"u8) >= 0 &&
                bytes.AsSpan().IndexOf("studio_replay.gd"u8) < 0 && bytes.AsSpan().IndexOf("export_credentials.cfg"u8) < 0,
                "selected version, sound and isolated runtime");
        }
        if (target == "web")
        {
            using var reader = new StreamReader(zip.GetEntry("index.html")!.Open());
            var html = await reader.ReadToEndAsync(ct);
            Check(html.Contains("const GODOT_THREADS_ENABLED = false;") &&
                html.Contains("\"ensureCrossOriginIsolationHeaders\":false") &&
                zip.GetEntry("index.wasm") is { Length: > 1_000_000 } && zip.GetEntry("index.js") is not null &&
                zip.GetEntry("index.audio.worklet.js") is not null && zip.GetEntry("index.audio.position.worklet.js") is not null &&
                !zip.Entries.Any(e => e.Name.Contains("worker.js")), "single-thread Web with audio");
        }
        else
        {
            var binary = zip.GetEntry(target == "linux" ? "Game.x86_64" : "Game.exe") ?? throw new Exception("Missing executable");
            Check(zip.Entries.Count == 2 && (target != "linux" || (binary.ExternalAttributes >> 16 & 0x40) != 0),
                "matching desktop executable and pack");
            await using var executable = binary.Open();
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(executable, ct));
            Check(digest == (target == "linux"
                ? "b82e14a8372e07ac58abf333459175bbe2c156e2c66258390dcc7adb4900a535"
                : "582330ed96d4981bc408e6db5cf2c46033c5e46c43254f229a6ab1ee1711f9eb"), "official x86-64 executable");
        }
        Console.WriteLine($"PORTABLE_EXPORT_PASS {target} files={zip.Entries.Count} bytes={new FileInfo(path).Length}");
    }
    Check(Directory.GetFiles(Path.Combine(scratch.FullName, "playtests")).Length == targets.Length, "one ZIP per export");
}
finally { scratch.Delete(recursive: true); }

async Task Reject(GameVersion game, string target, string reason)
{
    try { await exporter.ExportAsync(game, target, limit.Token); }
    catch (RepositoryException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new Exception($"Invalid {target} export accepted");
}

static void Check(bool ok, string step)
{
    if (!ok) throw new InvalidOperationException("Portable export check failed for " + step);
}
