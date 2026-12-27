using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameFactory.Core;

namespace GameFactory.Web;

internal static class BlenderAssets
{
    private const int MaxBytes = 8192;
    private static readonly JsonSerializerOptions MeshJson = new()
    {
        MaxDepth = 2,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static string? Executable
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("DESAV_BLENDER");
            if (!string.IsNullOrWhiteSpace(configured)) return FindExecutable(configured);
            const string app = "Applications/Blender.app/Contents/MacOS/Blender";
            return FindExecutable(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), app))
                ?? FindExecutable("/" + app);
        }
    }

    private static string? FindExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        try
        {
            var file = new FileInfo(path);
            if (file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            if (OperatingSystem.IsWindows())
                return file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ? file.FullName : null;
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(file.FullName) & execute) != 0 ? file.FullName : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static async Task<AvatarMesh?> BakeAsync(string root, string kind, int seed, string style, CancellationToken ct,
        int detail = 0, int previousTriangles = 0, int maximumDetail = 4)
    {
        ct.ThrowIfCancellationRequested();
        if (kind is not ("ship" or "bird" or "bee" or "leaf" or "bot") || seed < 0 ||
            style is not ("stylized" or "natural" or "graphic") || detail < 0 || detail > maximumDetail ||
            maximumDetail > 4 || previousTriangles is < 0 or > AvatarMesh.MaxTriangles)
            throw new ArgumentException("Choose a supported Blender avatar, seed and art style.");
        if (Executable is not { } blender) return null;
        var script = TrustedScript(root);
        var work = Directory.CreateTempSubdirectory("desav-blender-");
        try
        {
            var output = Path.Combine(work.FullName, "avatar.json");
            var start = new ProcessStartInfo(blender)
            {
                UseShellExecute = false, WorkingDirectory = work.FullName, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            var home = work.CreateSubdirectory("home").FullName;
            var temp = work.CreateSubdirectory("tmp").FullName;
            start.Environment.Clear();
            start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
            start.Environment["TMPDIR"] = start.Environment["TEMP"] = start.Environment["TMP"] = temp;
            start.Environment["BLENDER_USER_RESOURCES"] = Path.Combine(home, "resources");
            start.Environment["PATH"] = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/usr/bin:/bin";
            if (OperatingSystem.IsWindows())
                start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var arg in new[] { "--background", "--factory-startup", "--disable-autoexec", "--offline-mode",
                "--python-exit-code", "1", "--python", script, "--", kind, seed.ToString(CultureInfo.InvariantCulture), style, output })
                start.ArgumentList.Add(arg);
            if (detail > 0 || previousTriangles > 0)
            {
                start.ArgumentList.Add(detail.ToString(CultureInfo.InvariantCulture));
                start.ArgumentList.Add(previousTriangles.ToString(CultureInfo.InvariantCulture));
                start.ArgumentList.Add(maximumDetail.ToString(CultureInfo.InvariantCulture));
            }

            await RunAsync(start, ct);
            ct.ThrowIfCancellationRequested();
            return await ReadMeshAsync(output, ct);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static string TrustedScript(string root)
    {
        var folder = Path.GetFullPath(root);
        foreach (var part in new[] { "", "scripts", "art" })
        {
            folder = Path.Combine(folder, part);
            if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Blender requires the original Studio art folder without symbolic links.");
        }
        // The entry point imports exactly one sibling using runpy.
        foreach (var file in new[] { "bake_avatar.py", "sculpt.py" })
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Install the trusted Studio Blender scripts without symbolic links.");
        }
        return Path.Combine(folder, "bake_avatar.py");
    }

    private static async Task RunAsync(ProcessStartInfo start, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new IOException("Blender did not start.");
        }
        catch (Win32Exception)
        {
            throw new IOException("Blender did not start. Configure DESAV_BLENDER with a Blender 4.5 executable.");
        }
        try
        {
            process.StandardInput.Close();
            // The JSON file is the only result. Never retain tool logs or expose paths on the dashboard.
            var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
            await Task.WhenAll(process.WaitForExitAsync(limit.Token), output, errors).WaitAsync(limit.Token);
            if (process.ExitCode != 0)
                throw new IOException("Blender could not build the avatar. Check the Blender 4.5 installation.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("Blender exceeded the 45 second avatar build limit.");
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

    private static async Task<AvatarMesh> ReadMeshAsync(string path, CancellationToken ct)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || file.Length is < 1 or > MaxBytes)
            throw new InvalidDataException("Blender did not produce a bounded avatar file.");
        await using var stream = file.OpenRead();
        var bytes = new byte[file.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        if (stream.ReadByte() != -1) throw new InvalidDataException("The avatar changed during import.");
        try
        {
            var mesh = JsonSerializer.Deserialize<AvatarMesh>(bytes, MeshJson)
                ?? throw new InvalidDataException("Missing Blender avatar.");
            mesh.Validate();
            return mesh;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Blender must return an avatar with integer vertices and triangle indices only.");
        }
    }
}
