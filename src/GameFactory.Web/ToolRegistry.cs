using System.Diagnostics;
using System.Text.RegularExpressions;
using GameFactory.Core;

namespace GameFactory.Web;

internal record ToolStatus(string Name, string Capability, string Health, string Version, string Authentication,
    string Setup, string? Path = null);

internal sealed class ToolRegistry(string root)
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ??
        Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") ?? Path.Combine(Home, "Library/Android/sdk");
    private static readonly string[] Bin = ["/opt/homebrew/bin", "/usr/local/bin", "/usr/local/share/dotnet",
        Path.Combine(Home, ".local/bin"), "/usr/bin", "/bin"];
    private const string Setup = "sh scripts/setup-mac.sh --production";
    private const string Mobile = "sh scripts/setup-mac.sh --mobile";

    internal string? Find(string id)
    {
        static string? Check(string? s) => !string.IsNullOrEmpty(s) && Path.IsPathFullyQualified(s) && File.Exists(s) &&
            (OperatingSystem.IsWindows() || (File.GetUnixFileMode(s) &
                (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0) ? s : null;
        if (Environment.GetEnvironmentVariable("DESAV_" + id.Replace('-', '_').ToUpperInvariant()) is { Length: > 0 } custom)
            return Check(custom);
        var known = id switch
        {
            "blender" => BlenderAssets.Executable,
            "godot" => Check(GameLauncher.Executable),
            "adb" => Check(Path.Combine(Sdk, "platform-tools/adb")),
            "java" => Check(Path.Combine(Environment.GetEnvironmentVariable("JAVA_HOME") ??
                "/Library/Java/JavaVirtualMachines/temurin-17.jdk/Contents/Home", "bin/java")),
            "playwright" or "playwright-mcp" or "gltf-transform" => Check(Path.Combine(root, "scripts/toolchain/node_modules/.bin", id)),
            "gdlint" or "gdparse" => Check(Path.Combine(root, "scripts/toolchain/.venv/bin", id)),
            _ => null
        };
        if (known is not null) return known;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Concat(Bin).Where(Path.IsPathFullyQualified).Select(dir => Check(Path.Combine(dir, id))).FirstOrDefault(p => p != null);
    }

    internal void Configure()
    {
        foreach (var id in new[] { "godot", "blender", "magick", "ffmpeg", "sox", "gltf-transform", "codex" })
        {
            var key = "DESAV_" + id.Replace('-', '_').ToUpperInvariant();
            if (Environment.GetEnvironmentVariable(key) is null && Find(id) is { } path)
                Environment.SetEnvironmentVariable(key, path);
        }
    }

    // Only fixed invocations, never a command or URL taken from a game.
    internal ProcessStartInfo Command(string executable, params string[] args)
    {
        var cmd = new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        cmd.Environment.Clear();
        cmd.Environment["PATH"] = string.Join(Path.PathSeparator, Bin);
        cmd.Environment["LANG"] = "en_US.UTF-8";
        cmd.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        foreach (var name in new[] { "HOME", "TMPDIR", "DEVELOPER_DIR", "DESAV_MAGICK", "DESAV_FFMPEG", "DESAV_SOX", "DESAV_GLTF_TRANSFORM" })
            if (Environment.GetEnvironmentVariable(name) is { } value) cmd.Environment[name] = value;
        foreach (var arg in args) cmd.ArgumentList.Add(arg);
        return cmd;
    }

    internal static async Task<string> Run(ProcessStartInfo cmd, int seconds, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var process = Process.Start(cmd) ?? throw new IOException("Unable to start local tool.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var errors = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            var text = await output;
            var diagnostic = await errors;
            if (process.ExitCode != 0) throw new IOException("The local command failed.");
            return string.IsNullOrWhiteSpace(text) ? diagnostic : text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The local tool timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(true); } catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync();
            }
        }
    }

    private record Probe(string Id, string Capability, string Args = "--version", string Install = Setup, string? Pattern = null);
    private static readonly Probe[] Probes =
    [
        new("godot","Runtime, CLI, profiling and movie writer", Pattern: @"^4\.8\b"),
        new("blender","Offline Blender Python mesh baking", Pattern: @"^(?:4\.[5-9]|5\.)"),
        new("dotnet",".NET SDK", Pattern: @"^10\."), new("python3","Asset pipeline", Pattern: @"^3\.(?:1[0-9]|[2-9]\d)\."),
        new("node","Asset and browser tools", Pattern: @"^(?:[2-9]\d)\."), new("git","Version history"),
        new("gh","Private repository sync"), new("git-lfs","Large files"), new("codex","Approved design work"),
        new("cmake","Native builds"), new("ninja","Native builds"),
        new("magick","Texture compression and rendered frames","-version",Pattern:@"^7\."),
        new("gltf-transform","GLB textures, animation keys and meshes"), new("ktx","GPU texture compression", Install:"Khronos KTX-Software if the target uses KTX2"),
        new("ffmpeg","Gameplay clips and mix inspection","-version"), new("sox","Audio analysis and processing"),
        new("fluidsynth","Local SoundFont playback",Install:"brew install fluid-synth"),
        new("playwright","Browser regression tests"), new("playwright-mcp","Local accessibility review"),
        new("gdlint","GDScript Toolkit"), new("opencv_version","Computer vision", "", "brew install opencv"),
        new("tesseract","Text recognition",Install:"brew install tesseract"),
        new("java","OpenJDK 17 for Android","-version",Mobile,@"^17\."),
        new("adb","Android device bridge","version",Mobile), new("xcodebuild","Xcode","-version",Mobile),
        new("xcrun","Xcode Instruments","--find xctrace","Install Xcode"),
        new("xcrun","Metal graphics debugging","--find metal","Install Xcode and Metal Toolchain"),
        new("fastlane","Optional store workflows",Install:"Manual setup only for an approved distribution workflow")
    ];
    private async Task<ToolStatus> Inspect(Probe spec, CancellationToken ct)
    {
        var name = spec.Id;
        var auth = name is "gh" or "codex" ? "Not checked" : "Local";
        var path = Find(name);
        if (path is null) return new(name, spec.Capability, "Missing", "—", auth, spec.Install);
        try
        {
            var raw = await Run(Command(path, spec.Args.Split(' ', StringSplitOptions.RemoveEmptyEntries)), 12, ct);
            var version = Regex.Match(raw, @"\d+(?:\.\d+)+(?:-\d+)?").Value;
            if (name == "sox" && version.Length == 0)
                version = Regex.Match(new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? "", @"sox/([\d.]+(?:_\d+)?)").Groups[1].Value;
            if (name == "xcrun" && File.Exists(raw.Trim())) version = "Xcode";
            if (name is "gh" or "codex")
            {
                // Both checks are offline. Discard all account and token output.
                try
                {
                    if (name == "gh")
                        auth = File.Exists(Path.Combine(Home, ".config/gh/hosts.yml")) ||
                            new[] { "GH_TOKEN", "GITHUB_TOKEN" }.Any(k => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k)))
                            ? "Configured, unverified" : "Run setup with --login";
                    else
                    {
                        await Run(Command(path, "login", "status"), 5, ct);
                        auth = "Local session found";
                    }
                }
                catch (IOException) { auth = "Run setup with --login"; }
            }
            var healthy = version != "" && (spec.Pattern is null || Regex.IsMatch(version, spec.Pattern));
            return new(name, spec.Capability, healthy ? "Probe passed" : "Check version", version, auth, spec.Install, path);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        { return new(name, spec.Capability, "Probe failed", "—", auth, spec.Install, path); }
    }

    internal async Task<List<ToolStatus>> Inventory(CancellationToken ct)
    {
        var tools = new List<ToolStatus>();
        foreach (var batch in Probes.Chunk(5))
            tools.AddRange(await Task.WhenAll(batch.Select(spec => Inspect(spec, ct))));
        void Files(string name, string feature, string version, string setup, params string[] paths)
        {
            var found = paths.All(File.Exists);
            tools.Add(new(name, feature, found ? "Files present" : "Missing", found ? version : "—", "Local", setup, found ? paths[0] : null));
        }
        var templates = Path.Combine(Home, "Library/Application Support/Godot/export_templates/4.8.stable");
        Files("Export templates", "Godot playtest builds", "4.8.stable", Mobile,
            new[] { "macos.zip", "linux_release.x86_64", "windows_release_x86_64.exe", "web_nothreads_release.zip",
                "android_debug.apk", "android_source.zip", "ios.zip" }.Select(f => Path.Combine(templates,f)).ToArray());
        Files("Android SDK", "Android export", "36 / 36.1.0", Mobile, Path.Combine(Sdk,"platforms/android-36/android.jar"),
            Path.Combine(Sdk,"build-tools/36.1.0/zipalign"));
        Files("Android NDK", "Native Android", "29", Mobile, Path.Combine(Sdk,"ndk/29.0.14206865/ndk-build"));
        var mesh = Path.Combine(root,"scripts/toolchain/node_modules/meshoptimizer/package.json");
        var meshVersion = File.Exists(mesh) ? Regex.Match(File.ReadAllText(mesh), @"""version""\s*:\s*""([\d.]+)""").Groups[1].Value : "";
        Files("Meshoptimizer","glTF Transform dependency",meshVersion,Setup,mesh);
        foreach (var (app, feature) in new Dictionary<string,string> {
            ["Krita"]="Painting", ["GIMP"]="Raster editing", ["Inkscape"]="Vectors", ["Material Maker"]="Materials",
            ["Audacity"]="Audio editing", ["LMMS"]="Sequencing", ["Bfxr"]="Sound design", ["OBS"]="Live capture",
            ["FMOD Studio"]="Middleware", ["ComfyUI"]="Local diffusion graph" })
        {
            var file = new[] { "/Applications", Path.Combine(Home,"Applications") }.Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateDirectories(d,app+"*.app"))
                .Where(d => Path.GetFileName(d) == app+".app" || Path.GetFileName(d).StartsWith(app+" "))
                .Select(d => Path.Combine(d,"Contents/Info.plist")).FirstOrDefault(File.Exists);
            string version = "—";
            if (file != null)
            {
                try
                {
                    var value = await Run(Command("/usr/bin/plutil", "-extract", "CFBundleShortVersionString", "raw", file), 3, ct);
                    version = Regex.Match(value, @"\d+(\.\d+)*").Value;
                }
                catch (IOException) { }
            }
            tools.Add(new(app, feature, file == null ? "Not detected" : "App detected",version,"Manual","Optional artist workstation tool",file));
        }
        foreach (var suite in new[] { "gut", "gdUnit4" })
            Files(suite, "Optional Godot test add-on","project","Only if using its runner",Path.Combine(root,"game/addons",suite,"plugin.cfg"));
        foreach (var (name,key) in new Dictionary<string,string> { ["Meshy"]="MESHY_API_KEY", ["Tripo AI"]="TRIPO_API_KEY",
            ["OpenAI Image API"]="OPENAI_API_KEY", ["FLUX"]="BFL_API_KEY", ["ElevenLabs"]="ELEVENLABS_API_KEY", ["Stable Audio"]="STABILITY_API_KEY" })
            tools.Add(new(name,"External generation","Disabled","—",string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))
                ? "No environment key" : "Key present, unverified","Requires a reviewed adapter, authorization and budget"));
        foreach (var name in new[] { "Poly Haven","ambientCG","Kenney","Quaternius","Mixamo","OpenGameArt","Freesound","Google Fonts","Fab" })
            tools.Add(new(name,"Asset source","Reviewed import only","—","No connection","Supply local files, creator, source, license and rights evidence"));
        return tools;
    }
}
