using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class Fixture
{
    // One fake CLI per executable name. No SDK, keychain, editor or device is used.
    public static void Run(string tool, string[] args)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sandbox = Directory.GetParent(Environment.GetEnvironmentVariable("PATH")!.Split(':')[0])!.FullName;
        var mode = File.ReadAllText(Path.Combine(sandbox, "mode"));
        Check(home != Path.Combine(sandbox, "profile"));
        foreach (var key in new[] { "DESAV_IOS_TEAM_ID", "GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD", "GH_TOKEN", "DESAV_UNRELATED" })
            Check(Environment.GetEnvironmentVariable(key) is null);
        switch (tool)
        {
            case "xcrun":
                Check(args is ["--sdk", "iphoneos", "--show-sdk-path"] && mode != "no-xcode");
                return;
            case "zipalign":
                if (args is ["-c", "-P", "16", "4", var apk]) Check(File.Exists(apk));
                else
                {
                    Check(args is ["-P", "16", "4", _, _]);
                    File.Copy(args[3], args[4]);
                }
                return;
            case "apksigner":
                if (args is ["sign", "--key", var key, "--cert", var cert, "--out", var output, var input])
                {
                    Check(key.StartsWith(Path.Combine(sandbox, "profile/"), StringComparison.Ordinal));
                    var mask = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    Check(File.GetUnixFileMode(Path.GetDirectoryName(key)!) == (mask | UnixFileMode.UserExecute));
                    foreach (var path in new[] { key, cert })
                        Check(File.GetUnixFileMode(path) == mask && new FileInfo(path).Length > 0);
                    File.Copy(input, output);
                    using var zip = ZipFile.Open(output, ZipArchiveMode.Update);
                    zip.CreateEntryFromFile(cert, "fixture.der");
                }
                else
                {
                    Check(args is ["verify", _] && mode != "signature");
                    using var zip = ZipFile.OpenRead(args[1]);
                    Check(zip.GetEntry("fixture.der") is { Length: > 0 });
                }
                return;
            case "godot":
                Godot(args, sandbox, home, mode);
                return;
            default:
                throw new InvalidOperationException("Unexpected tool invocation.");
        }
    }

    private static void Godot(string[] args, string sandbox, string home, string mode)
    {
        Check(args is ["--headless", "--path", _, ..]);
        var project = args[2];
        var config = File.ReadAllText(Path.Combine(project, "project.godot"));
        var manifest = File.ReadAllBytes(Path.Combine(project, "game.json"));
        using var game = JsonDocument.Parse(manifest);
        Check(config.Contains($"config/name=\"DeSav {game.RootElement.GetProperty("gameId").GetString()}\"") &&
            config.Contains("pointing/emulate_mouse_from_touch=false") &&
            config.Split("[autoload]").Length == 2 && config.EndsWith("[autoload]\nGameSound=\"*res://shared/game_sound.gd\"\n", StringComparison.Ordinal));
        Check(File.Exists(Path.Combine(project, "shared/game_sound.gd")));
        var bank = File.ReadAllBytes(Path.Combine(project, "shared/sounds/bank.json"));
        var sounds = JsonSerializer.Deserialize<Dictionary<string, string>>(bank)!;
        Check(sounds.Count > 0);
        foreach (var (name, hash) in sounds)
        {
            var source = Path.Combine(project, "shared/sounds", name);
            Check(!File.Exists(source + ".import") && Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source))) == hash);
        }
        Check(!File.Exists(Path.Combine(project, "studio_replay.gd")) && !File.Exists(Path.Combine(project, "export_credentials.cfg")));
        Check(File.Exists(Path.Combine(project, "games/prototype/main.gd")));
        var path = Path.Combine(project, "export_presets.cfg");
        if (args[3] == "--log-file")
        {
            Check(!File.Exists(path));
            var text = "Godot Engine v4.8.stable.official.6b1d9928d - mocked\n";
            if (args.Contains("--self-test") && mode != "selftest")
                text += "SELF_TEST_PASS prototype expedition 3d fixture\n";
            File.WriteAllText(args[4], text);
            return;
        }
        var aab = args is [_, _, _, "--install-android-build-template", "--export-release", "Android Bundle", _];
        if (aab) args = [.. args[..3], .. args[4..]];
        else Check(args is [_, _, _, "--export-debug", _, _]);
        var preset = File.ReadAllText(path);
        string Option(string name) => preset.Split('\n').Single(line => line.StartsWith(name + "=", StringComparison.Ordinal))
            .Split('=', 2)[1].Trim().Trim('"');
        Check(config.Contains("textures/vram_compression/import_etc2_astc=true") && Option("exclude_filter") == "" &&
            config.Contains("window/stretch/aspect=\"expand\"") &&
            config.Contains("config/icon=\"res://playtest.svg\"") && File.Exists(Path.Combine(project, "playtest.svg")));
        Check(Option("include_filter") == "game.json,shared/sounds/bank.json" && Option("export_filter") == "all_resources" &&
            !preset.Contains("release") && !preset.Contains("keystore"));
        if (mode == "fail")
        {
            Console.Error.WriteLine("PRIVATE_RAW_ERROR " + preset);
            Environment.Exit(1);
        }
        if (mode == "sleep")
        {
            File.WriteAllText(Path.Combine(sandbox, "waiting"), "");
            Thread.Sleep(TimeSpan.FromMinutes(2));
            return;
        }
        var entries = new Dictionary<string, byte[]>();
        if (args[4] == "iOS Development")
        {
            Check(Path.GetExtension(args[5]) == ".zip" && Option("application/export_project_only") == "true");
            Check(Option("application/app_store_team_id") == (mode == "no-team" ? "UNASSIGNED" : "TESTTEAM01"));
            var internalName = "DeSav " + game.RootElement.GetProperty("gameId").GetString();
            entries["Game.xcodeproj/project.pbxproj"] = Encoding.UTF8.GetBytes(Option("application/bundle_identifier") +
                $"\nproductName = \"{internalName}\";\nINFOPLIST_KEY_CFBundleDisplayName = \"{internalName}\";");
            entries["Game/Game-Info.plist"] = """
                <key>NSCameraUsageDescription</key><string></string>
                <key>NSMicrophoneUsageDescription</key>
                  <string></string>
                <key>NSPhotoLibraryUsageDescription</key><string></string>
                <key>NSLocationUsageDescription</key><string>Keep this setting</string>
                """u8.ToArray();
            entries["Game.xcframework/Info.plist"] = [1];
            entries["Game.pck"] = manifest;
            if (mode == "no-team")
            {
                entries["Game.xcodeproj/project.pbxproj"] = Encoding.UTF8.GetBytes(
                    $"DEVELOPMENT_TEAM = UNASSIGNED;\nproductName = \"{internalName}\";");
                entries["Game/export_options.plist"] = "<string>UNASSIGNED</string>"u8.ToArray();
            }
        }
        else
        {
            Check(args[4] == (aab ? "Android Bundle" : "Android Debug") && Path.GetExtension(args[5]) == (aab ? ".aab" : ".apk"));
            Check(!preset.Contains("app_store_team_id") && !preset.Contains("TESTTEAM01"));
            Check(Option("package/name") == game.RootElement.GetProperty("design").GetProperty("title").GetString());
            Check(Option("launcher_icons/main_192x192") == "res://playtest.svg" &&
                Option("launcher_icons/adaptive_foreground_432x432") == "res://mark.svg" &&
                Option("launcher_icons/adaptive_background_432x432") == "res://sky.svg" &&
                Option("launcher_icons/adaptive_monochrome_432x432") == "res://mono.svg" &&
                File.Exists(Path.Combine(project, "mark.svg")) && File.Exists(Path.Combine(project, "sky.svg")) &&
                File.Exists(Path.Combine(project, "mono.svg")));
            Check(Option("gradle_build/use_gradle_build") == (aab ? "true" : "false") &&
                Option("gradle_build/export_format") == (aab ? "1" : "0") && Option("package/signed") == "false" &&
                Option("permissions/internet") == "false");
            foreach (var arch in new[] { "arm64-v8a", "armeabi-v7a", "x86", "x86_64" })
                Check(Option("architectures/" + arch) == (arch == "arm64-v8a" ? "true" : "false"));
            var settings = File.ReadAllText(Directory.GetFiles(home, "editor_settings-4.8.tres", SearchOption.AllDirectories).Single());
            Check(settings.Contains(Environment.GetEnvironmentVariable("JAVA_HOME")!) &&
                settings.Contains(Environment.GetEnvironmentVariable("ANDROID_HOME")!));
            if (aab)
            {
                Check(Environment.GetEnvironmentVariable("GRADLE_USER_HOME")!.StartsWith(Path.Combine(sandbox, "profile/")));
                Check(Environment.GetEnvironmentVariable("ANDROID_USER_HOME") == Path.Combine(home, ".android"));
                entries["BundleConfig.pb"] = [1];
                entries["assetPackInstallTime/manifest/AndroidManifest.xml"] = [1];
                if (mode == "signed") entries["META-INF/key.RSA"] = [1];
            }
            var assets = aab ? "assetPackInstallTime/assets/" : "assets/";
            entries[aab ? "base/manifest/AndroidManifest.xml" : "AndroidManifest.xml"] = Encoding.UTF8.GetBytes(Option("package/unique_name"));
            entries[aab ? "base/dex/classes.dex" : "classes.dex"] = [1];
            entries[assets + "assets.sparsepck"] = [1];
            entries[assets + ".godot/uid_cache.bin"] = [1];
            entries[assets + ".godot/exported/123/export-main.scn"] = [1];
            entries[assets + ".godot/imported/icon.svg-222.ctex"] = [1];
            entries[assets + "shared/sounds/bank.json"] = mode == "wrong-bank" ? [0] : bank;
            foreach (var clip in sounds.Keys)
            {
                if (mode == "missing-clip" && clip == sounds.Keys.First()) continue;
                entries[assets + $".godot/imported/{clip}-{new string('a', 32)}.oggvorbisstr"] = [1];
            }
            if (mode == "extra-clip")
                entries[assets + $".godot/imported/unlisted.ogg-{new string('a', 32)}.oggvorbisstr"] = [1];
            if (mode == "editor") entries[assets + ".godot/editor/debug.cfg"] = [1];
            entries[(aab ? "base/" : "") + "lib/arm64-v8a/libgodot_android.so"] = [1];
            entries[assets + "game.json"] = mode == "wrong-game" ? [0] : manifest;
        }
        if (mode == "unsafe") entries["signing/debug.pk8"] = [1];
        if (mode == "incomplete") entries.Clear();
        if (mode is "loose" or "no-team")
        {
            foreach (var (name, value) in entries)
            {
                var destination = Path.Combine(Path.GetDirectoryName(args[5])!, name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, value);
            }
            return;
        }
        using var bundle = ZipFile.Open(args[5], ZipArchiveMode.Create);
        foreach (var (name, value) in entries)
        {
            using var stream = bundle.CreateEntry(name).Open();
            stream.Write(value);
        }
    }

    private static void Check(bool valid)
    {
        if (!valid) Environment.Exit(2);
    }
}
