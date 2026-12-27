using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

/// <summary>Local Web and x86-64 desktop ZIPs. No signing, store account or publishing step.</summary>
public sealed class PortablePlaytestExporter(string projectRoot, string dataDirectory)
{
    private sealed record Release(string Platform, string Entry, string Template, long Bytes, string Sha256);

    private static readonly Release Web = new("Web", "index.html", "web_nothreads_release.zip", 9_705_503,
        "db4f4b1b66353f7e33e0f190dc2e608e50970a1995e8ad9628e8d2852e57105a");
    private static readonly Release Windows = new("Windows Desktop", "Game.exe", "windows_release_x86_64.exe", 104_544_768,
        "582330ed96d4981bc408e6db5cf2c46033c5e46c43254f229a6ab1ee1711f9eb");
    private static readonly Release Linux = new("Linux", "Game.x86_64", "linux_release.x86_64", 75_827_976,
        "b82e14a8372e07ac58abf333459175bbe2c156e2c66258390dcc7adb4900a535");
    private static readonly string Install = OperatingSystem.IsMacOS()
        ? "Run sh scripts/setup-mac.sh --targets to install the official Godot 4.8 export templates."
        : "Install the official Godot 4.8 Standard export templates and retry.";
    private const string Engine = "Install Godot 4.8 Standard or configure DESAV_GODOT.";
    private const string Unsafe = "The exported game was incomplete or contained unexpected files.";
    private const string Storage = "Check access to the local playtest files, Godot templates and available disk space.";

    public static string? Missing(string target)
    {
        try { _ = Detect(target); return null; }
        catch (RepositoryException error) { return error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return Storage; }
    }

    internal static string GodotExecutable()
    {
        static bool Executable(string path) => Path.IsPathFullyQualified(path) && File.Exists(path) &&
            (OperatingSystem.IsWindows() ||
             (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);

        const string mac = "/Applications/Godot.app/Contents/MacOS/Godot";
        var godot = Environment.GetEnvironmentVariable("DESAV_GODOT") ?? (Executable(mac) ? mac :
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, OperatingSystem.IsWindows() ? "godot.exe" : "godot"))
                .FirstOrDefault(Executable));
        if (godot is null || !Executable(godot)) throw new RepositoryException(Engine);
        return godot;
    }

    private static (Release Release, string Executable, string Template) Detect(string target)
    {
        var release = target switch
        {
            "web" => Web,
            "windows" => Windows,
            "linux" => Linux,
            _ => throw new RepositoryException("Choose a Web, Windows or Linux playtest.")
        };
        var godot = GodotExecutable();
        var support = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Application Support")
            : Environment.GetFolderPath(OperatingSystem.IsWindows() ? Environment.SpecialFolder.ApplicationData :
                Environment.SpecialFolder.LocalApplicationData);
        var installed = Path.Combine(support, OperatingSystem.IsLinux() ? "godot" : "Godot",
            "export_templates", "4.8.stable", release.Template);
        // Keep dashboard checks cheap. Every export hashes its private copy before use.
        if (!Path.IsPathFullyQualified(installed) ||
            new FileInfo(installed) is not { Exists: true, LinkTarget: null } source || source.Length != release.Bytes)
            throw new RepositoryException($"Missing or invalid {release.Template}. {Install}");
        return (release, godot, installed);
    }

    public async Task<string> ExportAsync(GameVersion version, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scratch = Directory.CreateTempSubdirectory("desav-portable-");
        try
        {
            var (release, godot, installed) = Detect(target);
            var archive = new GameArchive(new StandalonePackage(projectRoot));
            var files = archive.PlaytestFiles(version);
            var config = Encoding.UTF8.GetString(files["project.godot"]);
            var name = $"config/name=\"DeSav {version.GameId}\"";
            if (!StandalonePackage.ValidAutoload(config, files) || !config.Contains(name, StringComparison.Ordinal))
                throw new RepositoryException("Unexpected launch settings in the standalone project.");

            var template = Path.Combine(scratch.FullName, release.Template);
            await using (var source = File.OpenRead(installed))
            await using (var copy = File.Open(template, FileMode.CreateNew, FileAccess.Write))
                await source.CopyToAsync(copy, ct);
            if (!await MatchesAsync(template, release, ct))
                throw new RepositoryException($"The {release.Platform} template checksum failed. {Install}");

            // Keep the storage identity stable across upgrades. Never insert an
            // unchecked title into the Web page, filenames or export preset.
            var id = Digest(version.GameId)[..24];
            var settings = $"""
                config/name="{PlaytestIdentity.MacTitle(version)}"
                config/icon="res://playtest.svg"
                config/use_custom_user_dir=true
                config/custom_user_dir_name="DeSav Playtests/{id}"
                """;
            config = config.Replace(name, settings, StringComparison.Ordinal);
            if (PrototypeGame.IsId(version.GameId))
                config = config.Replace("window/stretch/aspect=\"keep\"", "window/stretch/aspect=\"expand\"", StringComparison.Ordinal);
            if (release == Web)
                config = config.Replace("[rendering]", "[rendering]\ntextures/vram_compression/import_etc2_astc=true", StringComparison.Ordinal);
            files["project.godot"] = Encoding.UTF8.GetBytes(config);
            PlaytestIdentity.AddIcons(version, files, adaptive: false);

            var project = scratch.CreateSubdirectory("game").FullName;
            GameArchive.Write(project, files);
            await archive.VerifyAsync(project, version, ct);
            await File.WriteAllTextAsync(Path.Combine(project, "export_presets.cfg"), Preset(release, template), ct);
            var build = scratch.CreateSubdirectory("build").FullName;
            await BuildAsync(godot, scratch.FullName, project, Path.Combine(build, release.Entry), ct);
            var names = await CheckAsync(release, template, build, files, ct);

            var revision = Digest($"{version.GameId}\n{version.Id}\n{version.Manifest}")[..10];
            var stem = GameArchive.Name(version, "{GameName}", 0);
            return await SaveAsync(build, names, $"{stem}-{revision}-{target}-{Guid.NewGuid():N}.zip", ct);
        }
        catch (InvalidDataException) { throw new RepositoryException(Unsafe); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new RepositoryException(Storage); }
        finally { scratch.Delete(recursive: true); }
    }

    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task<bool> MatchesAsync(string file, Release release, CancellationToken ct)
    {
        if (new FileInfo(file) is not { Exists: true, LinkTarget: null } item || item.Length != release.Bytes) return false;
        await using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) == release.Sha256;
    }

    private static string Preset(Release release, string template)
    {
        var options = release == Web ? """
            variant/thread_support=false
            variant/extensions_support=false
            html/export_icon=true
            html/canvas_resize_policy=2
            html/focus_canvas_on_start=true
            progressive_web_app/enabled=false
            progressive_web_app/ensure_cross_origin_isolation_headers=false
            texture_format/etc2_astc=true
            """ : """
            binary_format/architecture="x86_64"
            binary_format/embed_pck=false
            debug/export_console_wrapper=0
            """;
        if (release == Windows) options += """

            application/modify_resources=false
            application/export_angle=2
            application/export_d3d12=2
            codesign/enable=false
            """;
        return $$"""
            [preset.0]
            name="Portable"
            platform="{{release.Platform}}"
            runnable=true
            export_filter="all_resources"
            include_filter="{{SoundBank.ExportFilter}}"
            exclude_filter=""
            script_export_mode=2

            [preset.0.options]
            custom_template/release={{JsonSerializer.Serialize(template.Replace('\\', '/'))}}
            texture_format/s3tc_bptc=true
            {{options}}
            """;
    }

    private static async Task BuildAsync(string executable, string home, string project, string output, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = project, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, ArgumentList = { "--headless", "--path", project, "--export-release", "Portable", output }
        };
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "USER", "LANG", "LC_ALL", "SystemRoot" })
            start.Environment[key] = Environment.GetEnvironmentVariable(key);
        start.Environment["HOME"] = home;
        start.Environment["TMPDIR"] = home + Path.DirectorySeparatorChar;
        if (OperatingSystem.IsWindows())
            foreach (var key in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                start.Environment[key] = home;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        using var process = new Process { StartInfo = start };
        ct.ThrowIfCancellationRequested();
        try { if (!process.Start()) throw new RepositoryException(Engine); }
        catch (System.ComponentModel.Win32Exception) { throw new RepositoryException(Engine); }
        try
        {
            process.StandardInput.Close();
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token), process.WaitForExitAsync(limit.Token));
            if (process.ExitCode != 0)
                throw new RepositoryException("Godot could not export the game. Check disk space and the release template.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new RepositoryException("Godot did not finish the export within three minutes."); }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
        }
    }

    private static async Task<string[]> CheckAsync(Release release, string template, string build,
        IReadOnlyDictionary<string, byte[]> files, CancellationToken ct)
    {
        var pack = release == Web ? "index.pck" : "Game.pck";
        string[] names = release == Web
            ? [release.Entry, pack, "index.js", "index.wasm", "index.audio.worklet.js", "index.audio.position.worklet.js",
                "index.png", "index.icon.png", "index.apple-touch-icon.png"]
            : [release.Entry, pack];
        if (!Directory.EnumerateFileSystemEntries(build).Select(Path.GetFileName).ToHashSet().SetEquals(names))
            throw new RepositoryException(Unsafe);
        foreach (var name in names)
            if (new FileInfo(Path.Combine(build, name)) is not { Exists: true, LinkTarget: null, Length: > 0 and <= 128 * 1024 * 1024 })
                throw new RepositoryException(Unsafe);

        // These are unencrypted Godot packs. Check the actual version, sound
        // lock and every imported clip rather than accepting a header alone.
        var data = await File.ReadAllBytesAsync(Path.Combine(build, pack), ct);
        if (!data.AsSpan().StartsWith("GDPC"u8) || data.AsSpan().IndexOf(files["game.json"]) < 0 ||
            data.AsSpan().IndexOf(files[SoundBank.Manifest]) < 0)
            throw new RepositoryException(Unsafe);
        foreach (var clip in files.Keys.Where(SoundBank.IsClip))
            if (data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Path.GetFileName(clip) + "-")) < 0)
                throw new RepositoryException(Unsafe);

        if (release == Web)
        {
            var page = Path.Combine(build, release.Entry);
            if (new FileInfo(page).Length > 64 * 1024) throw new RepositoryException(Unsafe);
            var html = await File.ReadAllTextAsync(page, ct);
            if (!html.Contains("const GODOT_THREADS_ENABLED = false;", StringComparison.Ordinal) ||
                !html.Contains("<script src=\"index.js\">", StringComparison.Ordinal) ||
                !html.Contains("\"index.pck\"", StringComparison.Ordinal) ||
                !html.Contains("\"ensureCrossOriginIsolationHeaders\":false", StringComparison.Ordinal))
                throw new RepositoryException(Unsafe);
            // The JS, audio worklets and WASM must come unmodified from the
            // verified, single-thread release template.
            using var zip = ZipFile.OpenRead(template);
            foreach (var name in names.Where(name => name.EndsWith(".js", StringComparison.Ordinal) || name == "index.wasm"))
            {
                var source = zip.GetEntry("godot" + name["index".Length..]) ?? throw new RepositoryException(Unsafe);
                await using var expected = source.Open();
                await using var actual = File.OpenRead(Path.Combine(build, name));
                var digest = await SHA256.HashDataAsync(expected, ct);
                var actualDigest = await SHA256.HashDataAsync(actual, ct);
                if (actual.Length != source.Length || !digest.SequenceEqual(actualDigest))
                    throw new RepositoryException(Unsafe);
            }
        }
        else if (!await MatchesAsync(Path.Combine(build, release.Entry), release, ct))
            throw new RepositoryException(Unsafe);
        return names;
    }

    private async Task<string> SaveAsync(string build, string[] names, string filename, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(dataDirectory), "playtests"));
        if (folder.LinkTarget != null) throw new RepositoryException("Choose a local playtests folder without symbolic links.");
        var final = Path.Combine(folder.FullName, filename);
        var partial = Path.Combine(folder.FullName, "." + Guid.NewGuid().ToString("N") + ".partial");
        var ownsPartial = false;
        try
        {
            await using (var stream = File.Open(partial, FileMode.CreateNew, FileAccess.Write))
            {
                ownsPartial = true;
                await using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var name in names)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                    // Regular files, with the execute bit retained on Linux.
                    entry.ExternalAttributes = (name == Linux.Entry ? 0x81ed : 0x81a4) << 16;
                    await using var source = File.OpenRead(Path.Combine(build, name));
                    await using var destination = entry.Open();
                    await source.CopyToAsync(destination, ct);
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(partial, final, overwrite: false);
            return final;
        }
        finally { if (ownsPartial) File.Delete(partial); }
    }
}
