using System.Diagnostics;
using System.Runtime.InteropServices;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;

namespace GameFactory.Web;

internal sealed class MediaException(string message) : Exception(message);

internal interface IStoreCapture
{
    Task RenderAsync(GameVersion version, string destination, Action<string> progress, CancellationToken ct);
}

// Build from the same package as a new independent clone. Only this disposable
// copy loads the input driver. Godot Movie Maker sees the viewport and mixer.
internal sealed class StoreCapture(string projectRoot) : IStoreCapture
{
    private const string Xcrun = "/usr/bin/xcrun";

    internal static void Stage(string root, string scratch, GameVersion version, bool inspection = false)
    {
        var game = Directory.CreateDirectory(Path.Combine(scratch, "game")).FullName;
        var files = new StandalonePackage(root).Build(version);
        foreach (var (name, data) in files)
        {
            if (name != "game.json" && name != "project.godot" && name != "shared/sounds/bank.json" &&
                Path.GetExtension(name) is not (".gd" or ".tscn" or ".ogg")) continue;
            var target = Path.GetFullPath(name, game);
            if (!target.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Invalid package path.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var file = File.Open(target, FileMode.CreateNew);
            file.Write(data);
        }
        var scripts = Path.Combine(root, "scripts", "media");
        CodexCandidateTest.CopyFixture(scripts, game, "store_capture.gd");
        if (!inspection) CodexCandidateTest.CopyFixture(scripts, scratch, "encode.swift");
        File.AppendAllText(Path.Combine(game, "project.godot"), "StoreCapture=\"*res://store_capture.gd\"\n");
        var (width, height) = inspection ? (960, 540) : (2796, 1290);
        File.WriteAllText(Path.Combine(game, "override.cfg"), $"""
            [application]
            boot_splash/show_image=false
            [editor]
            movie_writer/mix_rate=48000
            [audio]
            driver/mix_rate=48000
            [display]
            window/size/mode=1
            window/size/viewport_width={width}
            window/size/viewport_height={height}
            window/size/window_width_override={width}
            window/size/window_height_override={height}
            window/size/borderless=true
            window/size/no_focus=true
            window/dpi/allow_hidpi=false
            window/stretch/aspect="expand"
            """);
    }

    public async Task RenderAsync(GameVersion version, string destination, Action<string> progress, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists(Xcrun))
            throw new MediaException("Use a Mac with Godot and Apple Command Line Tools. Run xcode-select --install to add the tools.");
        ct.ThrowIfCancellationRequested();
        var scratch = Directory.CreateTempSubdirectory("desav-store-");
        try
        {
            var root = scratch.FullName;
            if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < 10L * 1024 * 1024 * 1024)
                throw new MediaException("Free at least 10 GB for the temporary frames and try again.");
            if (!Path.IsPathFullyQualified(destination) || Directory.EnumerateFileSystemEntries(destination).Any())
                throw new MediaException("Choose a fresh output folder.");
            var frames = Directory.CreateDirectory(Path.Combine(root, "movie")).FullName;
            var compiler = Path.Combine(root, "encoder");
            progress("Preparing the selected game and local video encoder.");
            Stage(projectRoot, root, version);
            var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";
            await Run(root, Xcrun, ["swiftc", "-target", $"{arch}-apple-macosx13.0", "-O", "encode.swift", "-o", compiler],
                null, null, "Could not build the video encoder. Check Xcode or install Apple Command Line Tools.", ct);
            progress("Recording 22 seconds of gameplay, five stills and the in-game mix.");
            await Run(root, GameLauncher.Executable, ["--path", Path.Combine(root, "game"), "--log-file", Path.Combine(root, "movie.log"),
                    "--resolution", "2796x1290", "--fixed-fps", "30", "--disable-vsync", "--quit-after", "760",
                    "--write-movie", Path.Combine(frames, "mix.png")],
                destination, "STORE_CAPTURE_PASS frames=660", "Godot could not capture this version. Check Godot 4.8 and your Mac display.", ct);
            progress("Compressing the trailer and checking all 660 frames.");
            await Run(root, compiler, ["--input", frames, "--output", Path.Combine(destination, "trailer.mp4")],
                null, "ENCODE_PASS 1920x886 frames=660 fps=30 seconds=22 video=h264 audio=aac bytes=",
                "The trailer failed local video or audio verification. Check the Mac encoder and available disk space.", ct);
        }
        finally
        {
            try { scratch.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task<string> Run(string root, string program, string[] arguments, string? output, string? marker,
        string failure, CancellationToken ct, bool inspection = false)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program) {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "USER", "LANG", "LC_ALL", "DEVELOPER_DIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        foreach (var name in new[] { "HOME", "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "TMPDIR" })
            start.Environment[name] = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        if (output is not null)
        {
            start.Environment["DESAV_CAPTURE_DIR"] = output;
            start.Environment["DESAV_TEST_MODE"] = "1"; // Also suppress older stage offers.
            if (inspection)
            {
                start.Environment["DESAV_VISUAL_REVIEW"] = "1";
                foreach (var name in new[] { "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR" })
                    if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
            }
        }
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(inspection ? TimeSpan.FromSeconds(75) : TimeSpan.FromMinutes(output is null ? 6 : 20));
        using var proc = new Process { StartInfo = start };
        try
        {
            if (!proc.Start()) throw new MediaException(failure);
        }
        catch (System.ComponentModel.Win32Exception) { throw new MediaException(failure); }
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        try { await proc.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new MediaException("Local media creation timed out. " + failure);
        }
        finally
        {
            if (!proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (proc.HasExited) { }
                await proc.WaitForExitAsync();
            }
            await Task.WhenAll(stdout, stderr);
        }
        var lines = (await stdout).Split('\n', StringSplitOptions.TrimEntries);
        if (proc.ExitCode != 0 || (await stderr).Contains("SCRIPT ERROR:") || (await stderr).Contains("STORE_CAPTURE_FAIL") ||
            marker is not null && lines.Count(s => s.StartsWith(marker, StringComparison.Ordinal)) != 1)
            throw new MediaException(failure);
        return (await stdout) + "\n" + (await stderr);
    }
}
