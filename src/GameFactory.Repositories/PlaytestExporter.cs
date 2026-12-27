using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using GameFactory.Library;

namespace GameFactory.Repositories;

/// <summary>Local, ad hoc macOS playtest builds. No developer identity, store or publishing step.</summary>
public sealed class PlaytestExporter(string projectRoot, string dataDirectory)
{
    private const string Template = "Library/Application Support/Godot/export_templates/4.8.stable/macos.zip";
    private const string TemplateSha = "f96640cbbf5c126cd32f021459a08635e184aa04a7d98aabf10cbaec97946197";
    private const string Install = "Install the official Godot 4.8 Standard export templates from Editor → Manage Export Templates, then retry.";

    public static string? Missing()
    {
        if (!OperatingSystem.IsMacOS()) return "Build this archive on a Mac with Godot 4.8 Standard.";
        try
        {
            _ = PortablePlaytestExporter.GodotExecutable();
            var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Template);
            return new FileInfo(source) is { Exists: true, LinkTarget: null, Length: 118_562_250 }
                ? null : "Check the macOS export template. Run sh scripts/setup-mac.sh --targets on this Mac.";
        }
        catch (RepositoryException e) { return e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { return Install; }
    }

    public async Task<string> ExportAsync(GameVersion version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS())
            throw new RepositoryException("Create macOS playtest builds on a Mac with Godot 4.8 Standard.");
        var archive = new GameArchive(new StandalonePackage(projectRoot));
        var files = archive.PlaytestFiles(version);
        var config = Encoding.UTF8.GetString(files["project.godot"]);
        if (!StandalonePackage.ValidAutoload(config, files))
            throw new RepositoryException("Playtests cannot contain Studio autoloads.");

        var id = Digest(version.GameId)[..24];
        var revision = Digest($"{version.GameId}\n{version.Id}\n{version.Manifest}");
        var stem = $"{GameArchive.Name(version, "{GameName}", 0)}-{revision[..8]}";
        var app = PlaytestIdentity.MacTitle(version);
        var number = $"{1 + Convert.ToUInt16(revision[..4], 16) % 9999}.{Convert.ToByte(revision[4..6], 16) % 100}.{Convert.ToByte(revision[6..8], 16) % 100}";
        var scratch = Directory.CreateTempSubdirectory("desav-playtest-");
        try
        {
            await StageTemplateAsync(scratch.FullName, ct);
            var project = scratch.CreateSubdirectory("game").FullName;
            PlaytestIdentity.AddIcons(version, files, adaptive: false);
            files["project.godot"] = Encoding.UTF8.GetBytes(config.Replace(
                $"config/name=\"DeSav {version.GameId}\"", $"config/name=\"{app}\"\nconfig/icon=\"res://playtest.svg\"\nconfig/use_custom_user_dir=true\nconfig/custom_user_dir_name=\"DeSav Playtests/{id}\"", StringComparison.Ordinal));
            GameArchive.Write(project, files);
            await archive.VerifyAsync(project, version, ct);
            await File.WriteAllTextAsync(Path.Combine(project, "export_presets.cfg"), $$"""
                [preset.0]
                name="Playtest"
                platform="macOS"
                runnable=true
                export_filter="all_resources"
                include_filter="{{SoundBank.ExportFilter}}"
                exclude_filter=""
                script_export_mode=2

                [preset.0.options]
                application/bundle_identifier="com.desavgames.playtest.g{{id}}"
                application/icon="res://playtest.svg"
                application/short_version="{{number}}"
                application/version="{{number}}"
                binary_format/architecture="universal"
                codesign/codesign=1
                notarization/notarization=0
                """, ct);
            var zip = Path.Combine(scratch.FullName, "playtest.zip");
            await BuildAsync(scratch.FullName, project, zip, ct);
            await CheckBundleAsync(zip, app, scratch.CreateSubdirectory("inspect").FullName, ct);
            ct.ThrowIfCancellationRequested();
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(dataDirectory), "playtests"));
            var output = Path.Combine(folder.FullName, $"{stem}-macOS-{Guid.NewGuid():N}.zip");
            File.Move(zip, output, overwrite: false);
            return output;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static async Task StageTemplateAsync(string home, CancellationToken ct)
    {
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Template);
        if (!File.Exists(source) || new FileInfo(source).LinkTarget != null) throw new RepositoryException(Install);
        // Keep the editor's home isolated. Only the pinned release template crosses into the workspace.
        var target = Path.Combine(home, Template);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
        await using var template = File.OpenRead(target);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(template, ct));
        if (hash != TemplateSha) throw new RepositoryException("The macOS template did not match its checksum. " + Install);
    }

    private static async Task BuildAsync(string home, string project, string zip, CancellationToken ct)
    {
        var start = new ProcessStartInfo(PortablePlaytestExporter.GodotExecutable())
        {
            UseShellExecute = false, WorkingDirectory = project, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "USER", "TMPDIR", "LANG", "LC_ALL" })
            start.Environment[key] = Environment.GetEnvironmentVariable(key);
        start.Environment["HOME"] = home;
        foreach (var argument in new[] { "--headless", "--path", project, "--export-release", "Playtest", zip })
            start.ArgumentList.Add(argument);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        using var process = new Process { StartInfo = start };
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!process.Start()) throw new RepositoryException("Could not launch Godot 4.8 Standard.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new RepositoryException("Install Godot 4.8 Standard or configure DESAV_GODOT.");
        }
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token), process.WaitForExitAsync(limit.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException("Godot did not finish the macOS export within two minutes.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
        }
        if (process.ExitCode != 0 || !File.Exists(zip))
            throw new RepositoryException("Godot could not export a playable macOS app. Check disk space and the macOS template.");
    }

    internal static async Task CheckBundleAsync(string zip, string app, string scratch, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        const string failure = "The Mac app is incomplete or its ad hoc signature failed verification.";
        if (app.Length == 0 || app != Path.GetFileName(app) || app is "." or "..") throw new RepositoryException(failure);
        var root = $"{app}.app/Contents/";
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Info.plist", "PkgInfo", $"MacOS/{app}", $"Resources/{app}.pck",
            "Resources/icon.icns", "Resources/PrivacyInfo.xcprivacy", "_CodeSignature/CodeResources"
        };
        // Test the actual ZIP round trip using only the pinned template's
        // regular files. Do not execute the exported app or invoke a signer.
        using (var bundle = ZipFile.OpenRead(zip))
        {
            foreach (var file in bundle.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!file.FullName.StartsWith(root, StringComparison.Ordinal) ||
                    !allowed.Remove(file.FullName[root.Length..]) ||
                    (file.ExternalAttributes >> 16 & 0xf000) != 0x8000 || file.Length is <= 0 or > 256 * 1024 * 1024 ||
                    file.FullName == root + $"MacOS/{app}" && (file.ExternalAttributes >> 16 & 0x40) == 0)
                    throw new RepositoryException(failure);
                var target = Path.Combine(scratch, file.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await file.ExtractToFileAsync(target, ct);
            }
            if (allowed.Count != 0) throw new RepositoryException(failure);
        }

        var start = new ProcessStartInfo("/usr/bin/codesign")
        {
            UseShellExecute = false, WorkingDirectory = scratch, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--verify", "--deep", "--strict", Path.Combine(scratch, $"{app}.app") }
        };
        start.Environment.Clear();
        start.Environment["HOME"] = scratch;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = Process.Start(start) ?? throw new RepositoryException(failure);
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token), process.WaitForExitAsync(limit.Token));
            if (process.ExitCode != 0) throw new RepositoryException(failure);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException("Mac app signature verification timed out.");
        }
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
}
