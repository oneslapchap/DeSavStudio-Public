using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

[assembly: InternalsVisibleTo("MobilePlaytests")]

namespace GameFactory.Repositories;

/// <summary>Local ARM64 debug APKs, unsigned Android App Bundles and Xcode projects for a single verified game.</summary>
public sealed class MobilePlaytestExporter(string projectRoot, string dataDirectory)
{
    private const string AndroidSha = "1814b37b1cb96da6ea6215fefeba2fe48c352f6c1c1a082493dc2bd2031cb023";
    private const string BundleSha = "2080fcfd2ce973b4bf3553caf114ee4b5be013983cd82ca3ddd89a9d09305be1";
    private const string NoTeam = "UNASSIGNED";
    private const string IosSha = "03c70ecf0ae27885ca93ce942e74dd4c0d5f7354370f7fa2152ba68c24174d1e";
    private const string Install = "Install the official Godot 4.8 Standard export templates and retry.";
    private const string Xcode = "Open Xcode to review its license and finish setup. Select full Xcode with the iPhoneOS SDK.";
    private const string Team = "Clear DESAV_IOS_TEAM_ID to choose a team in Xcode, or enter a 10-character development team ID.";
    private const string Unsafe = "The generated mobile playtest was incomplete or contained unexpected files.";
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateFolder = PrivateFile | UnixFileMode.UserExecute;

    internal sealed record Tools(bool Ios, string Godot, string Template, string Hash,
        string? Sdk = null, string? Jdk = null, string? BuildTools = null, bool Bundle = false);

    private static string Profile
    {
        get
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.IsPathFullyQualified(profile) && Directory.Exists(profile)
                ? profile : throw new RepositoryException("A local user profile is required for mobile export.");
        }
    }

    private static string Support(string home) => Path.Combine(home,
        OperatingSystem.IsMacOS() ? "Library/Application Support" : ".local/share");
    private static string GodotRoot(string home) =>
        Path.Combine(Support(home), OperatingSystem.IsMacOS() ? "Godot" : "godot");
    private static string Template(string home, bool ios, bool bundle) =>
        Path.Combine(GodotRoot(home), "export_templates", "4.8.stable", ios ? "ios.zip" : bundle ? "android_source.zip" : "android_debug.apk");

    public static string? Missing(bool ios, bool bundle = false)
    {
        try { _ = Detect(ios, bundle); return null; }
        catch (RepositoryException error) { return error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return "Check access to the local mobile toolchain and Godot export templates."; }
    }

    private static bool Executable(string path) => File.Exists(path) && !OperatingSystem.IsWindows() &&
        (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

    private static string? Which(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, name)).FirstOrDefault(Executable);

    private static bool CompleteJdk(string? jdk) => !string.IsNullOrWhiteSpace(jdk) && Path.IsPathFullyQualified(jdk) &&
        new[] { "java", "javac", "keytool" }.All(tool => Executable(Path.Combine(jdk, "bin", tool)));

    private static string TeamId()
    {
        var team = Environment.GetEnvironmentVariable("DESAV_IOS_TEAM_ID") ?? "";
        if (string.IsNullOrWhiteSpace(team)) return NoTeam;
        return Regex.IsMatch(team, @"\A[A-Z0-9]{10}\z") ? team : throw new RepositoryException(Team);
    }

    internal static Tools Detect(bool ios, bool bundle = false)
    {
        if (OperatingSystem.IsWindows() || ios && !OperatingSystem.IsMacOS())
            throw new RepositoryException(ios ? Xcode : "Use a Mac or Linux host for an Android debug playtest.");
        const string mac = "/Applications/Godot.app/Contents/MacOS/Godot";
        var godot = Environment.GetEnvironmentVariable("DESAV_GODOT") ?? (Executable(mac) ? mac : Which("godot"));
        if (godot is null || !Executable(godot))
            throw new RepositoryException("Install Godot 4.8 Standard or configure DESAV_GODOT.");
        var template = Template(Profile, ios, bundle);
        if (!File.Exists(template)) throw new RepositoryException(Install);
        if (ios)
        {
            var xcrun = Which("xcrun") ?? throw new RepositoryException(Xcode);
            var probe = Directory.CreateTempSubdirectory("desav-ios-probe-");
            try
            {
                RunAsync(xcrun, ["--sdk", "iphoneos", "--show-sdk-path"], probe.FullName, null,
                    Xcode, CancellationToken.None, 5).GetAwaiter().GetResult();
            }
            finally { probe.Delete(recursive: true); }
            _ = TeamId();
            return new(true, godot, template, IosSha);
        }

        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        if (sdk is null && OperatingSystem.IsMacOS()) sdk = Path.Combine(Profile, "Library/Android/sdk");
        if (string.IsNullOrWhiteSpace(sdk) || !Path.IsPathFullyQualified(sdk) || !Executable(Path.Combine(sdk, "platform-tools/adb")))
            throw new RepositoryException("Set ANDROID_HOME to an Android SDK with platform-tools.");
        if (!Executable(Path.Combine(sdk, "cmdline-tools/latest/bin/sdkmanager")))
            throw new RepositoryException("Install Android SDK Command-line Tools (latest) in SDK Manager.");
        var build = Path.Combine(sdk, "build-tools", "36.1.0");
        if (!Executable(Path.Combine(build, "zipalign")) || !Executable(Path.Combine(build, "apksigner")))
            throw new RepositoryException("Install Android SDK Build-Tools 36.1.0. Choose Show Package Details in SDK Manager.");
        if (!File.Exists(Path.Combine(sdk, "platforms", "android-36", "android.jar")))
            throw new RepositoryException("Install Android SDK Platform 36 in SDK Manager.");
        if (bundle && !Executable(Path.Combine(sdk, "ndk/29.0.14206865/ndk-build")))
            throw new RepositoryException("Install NDK (Side by side) 29.0.14206865 in SDK Manager using Show Package Details.");
        if (bundle && !Executable(Path.Combine(sdk, "cmake/3.22.1/bin/cmake")))
            throw new RepositoryException("Install CMake 3.22.1 in SDK Manager using Show Package Details.");
        var jdk = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (jdk is null && OperatingSystem.IsMacOS())
            jdk = new[] { "/Library/Java/JavaVirtualMachines/temurin-17.jdk/Contents/Home",
                "/Applications/Android Studio.app/Contents/jbr/Contents/Home" }.FirstOrDefault(CompleteJdk);
        if (!CompleteJdk(jdk))
            throw new RepositoryException("Set JAVA_HOME to a complete supported JDK, such as OpenJDK 17.");
        return new(false, godot, template, bundle ? BundleSha : AndroidSha, sdk, jdk, build, bundle);
    }

    public Task<string> ExportAsync(GameVersion version, bool ios, CancellationToken ct, bool bundle = false)
    {
        ct.ThrowIfCancellationRequested();
        return ExportAsync(version, Detect(ios, bundle), ct);
    }

    internal async Task<string> ExportAsync(GameVersion version, Tools tools, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var archive = new GameArchive(new StandalonePackage(projectRoot));
        var files = archive.PlaytestFiles(version);
        var config = Encoding.UTF8.GetString(files["project.godot"]);
        // Preserve the per-game config/name, mobile viewport and touch settings across every export.
        if (!StandalonePackage.ValidAutoload(config, files) ||
            !config.Contains($"config/name=\"DeSav {version.GameId}\"", StringComparison.Ordinal))
            throw new RepositoryException("The standalone mobile project has unexpected launch settings.");

        var id = "g" + Digest(version.GameId)[..24];
        var revision = Digest($"{version.GameId}\n{version.Id}\n{version.Manifest}")[..10];
        var app = GameArchive.Name(version, "{GameName}", 0);
        // Keep the bundle ID and Godot's internal name stable across upgrades.
        // Only a plain label belongs in the Android preset and Xcode settings.
        var label = PlaytestIdentity.Title(version);
        var scratch = Directory.CreateTempSubdirectory("desav-mobile-");
        try
        {
            var home = scratch.FullName;
            await StageAsync(home, tools, ct);
            var project = scratch.CreateSubdirectory("game").FullName;
            if (PrototypeGame.IsId(version.GameId))
                config = config.Replace("window/stretch/aspect=\"keep\"", "window/stretch/aspect=\"expand\"", StringComparison.Ordinal);
            PlaytestIdentity.AddIcons(version, files, adaptive: !tools.Ios);
            files["project.godot"] = Encoding.UTF8.GetBytes(config
                .Replace("[application]", "[application]\nconfig/icon=\"res://playtest.svg\"", StringComparison.Ordinal)
                .Replace("[rendering]",
                "[rendering]\ntextures/vram_compression/import_etc2_astc=true", StringComparison.Ordinal));
            GameArchive.Write(project, files);
            await archive.VerifyAsync(project, version, ct);
            var preset = tools.Ios ? "iOS Development" : tools.Bundle ? "Android Bundle" : "Android Debug";
            var bundle = "com.desavgames.playtest." + id;
            await File.WriteAllTextAsync(Path.Combine(project, "export_presets.cfg"),
                Preset(preset, tools.Ios, tools.Bundle, bundle, label), ct);
            var build = scratch.CreateSubdirectory("build").FullName;
            var raw = Path.Combine(build, tools.Ios ? id + ".zip" : tools.Bundle ? "game.aab" : "debug.apk");
            string[] arguments = tools.Bundle
                ? ["--headless", "--path", project, "--install-android-build-template", "--export-release", preset, raw]
                : ["--headless", "--path", project, "--export-debug", preset, raw];
            await RunAsync(tools.Godot, arguments, home, tools, tools.Bundle
                ? "The Android bundle build failed. Check internet access for Gradle, SDK licenses and available space, then retry."
                : "Godot could not export the mobile playtest. Check the SDK and export template.", ct, tools.Bundle ? 1800 : 180);

            var artifact = tools.Ios
                ? await XcodeZipAsync(home, build, raw, version.GameId, label, ct)
                : tools.Bundle ? CheckAab(raw, files)
                : await SignApkAsync(home, tools, raw, files, ct);
            var suffix = tools.Ios ? "iPhone-Xcode" : tools.Bundle ? "Android-unsigned" : "Android-debug";
            var filename = $"{app}-{revision}-{suffix}-{Guid.NewGuid():N}{Path.GetExtension(artifact)}";
            return await SaveAsync(artifact, filename, ct);
        }
        catch (InvalidDataException) { throw new RepositoryException(Unsafe); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new RepositoryException("Check available disk space and access to the local mobile playtest files."); }
        finally { scratch.Delete(recursive: true); }
    }

    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task StageAsync(string home, Tools tools, CancellationToken ct)
    {
        var target = Template(home, tools.Ios, tools.Bundle);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using (var source = File.OpenRead(tools.Template))
        await using (var copy = File.Open(target, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            await source.CopyToAsync(copy, ct);
            copy.Position = 0;
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, ct)) != tools.Hash)
                throw new RepositoryException("The mobile template checksum failed. " + Install);
        }
        if (tools.Ios) return;
        var settings = OperatingSystem.IsMacOS() ? GodotRoot(home) : Path.Combine(home, ".config/godot");
        Directory.CreateDirectory(settings);
        await File.WriteAllTextAsync(Path.Combine(settings, "editor_settings-4.8.tres"), $$"""
            [gd_resource type="EditorSettings" format=3]

            [resource]
            export/android/android_sdk_path = {{JsonSerializer.Serialize(tools.Sdk)}}
            export/android/java_sdk_path = {{JsonSerializer.Serialize(tools.Jdk)}}
            export/android/shutdown_adb_on_exit = false
            """, ct);
    }

    private static string Preset(string preset, bool ios, bool aab, string bundle, string name)
    {
        var options = ios ? $$"""
            application/app_store_team_id="{{TeamId()}}"
            application/bundle_identifier="{{bundle}}"
            application/name="{{name}}"
            application/export_project_only=true
            """ : $$"""
            gradle_build/use_gradle_build={{(aab ? "true" : "false")}}
            gradle_build/export_format={{(aab ? 1 : 0)}}
            architectures/armeabi-v7a=false
            architectures/arm64-v8a=true
            architectures/x86=false
            architectures/x86_64=false
            package/unique_name="{{bundle}}"
            package/name="{{name}}"
            launcher_icons/main_192x192="res://playtest.svg"
            launcher_icons/adaptive_foreground_432x432="res://mark.svg"
            launcher_icons/adaptive_background_432x432="res://sky.svg"
            launcher_icons/adaptive_monochrome_432x432="res://mono.svg"
            package/signed=false
            permissions/internet=false
            version/code={{DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1577836800}}
            """;
        return $$"""
            [preset.0]
            name="{{preset}}"
            platform="{{(ios ? "iOS" : "Android")}}"
            runnable=true
            export_filter="all_resources"
            include_filter="{{SoundBank.ExportFilter}}"
            exclude_filter=""
            script_export_mode=2

            [preset.0.options]
            {{options}}
            """;
    }

    // Keep one identity for debug updates. Generate the pair in a private sibling
    // directory and atomically install it, including when two exports race.
    private (string Key, string Certificate) DebugIdentity()
    {
        if (OperatingSystem.IsWindows()) throw new RepositoryException("Android debug signing requires a Unix host.");
        var support = Support(Profile);
        var directory = Path.Combine(support, "DeSav Studio Android Playtests");
        foreach (var root in new[] { projectRoot, dataDirectory })
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(root), directory);
            if (!relative.StartsWith("../", StringComparison.Ordinal))
                throw new RepositoryException("The private Android debug identity must be outside the project and Studio data.");
        }
        foreach (var path in new[] { Profile, Path.GetDirectoryName(support)!, support, directory })
            if (new DirectoryInfo(path).LinkTarget is not null)
                throw new RepositoryException("The Android debug identity cannot use a symbolic link.");
        if (!Directory.Exists(directory))
        {
            var stage = directory + "-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage, PrivateFolder);
            try
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=DeSav Local Android Debug", rsa,
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var now = DateTimeOffset.UtcNow;
                using var cert = request.Create(request.SubjectName,
                    X509SignatureGenerator.CreateForRSA(rsa, RSASignaturePadding.Pkcs1),
                    now.AddDays(-1), now.AddYears(30), RandomNumberGenerator.GetBytes(16));
                var bytes = rsa.ExportPkcs8PrivateKey();
                try { WritePrivate(Path.Combine(stage, "debug.pk8"), bytes); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
                WritePrivate(Path.Combine(stage, "debug.der"), cert.RawData);
                try { Directory.Move(stage, directory); }
                catch (IOException) when (Directory.Exists(directory)) { }
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        var key = Path.Combine(directory, "debug.pk8");
        var certFile = Path.Combine(directory, "debug.der");
        const string invalidKey = "Check the existing private Android debug identity and its permissions.";
        if (new DirectoryInfo(directory).LinkTarget is not null || File.GetUnixFileMode(directory) != PrivateFolder)
            throw new RepositoryException(invalidKey);
        foreach (var file in new[] { key, certFile })
            if (new FileInfo(file) is not { LinkTarget: null, Exists: true, Length: > 0 } ||
                File.GetUnixFileMode(file) != PrivateFile)
                throw new RepositoryException(invalidKey);
        return (key, certFile);
    }

    private static void WritePrivate(string path, byte[] bytes)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = PrivateFile
        });
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    private async Task<string> SignApkAsync(string home, Tools tools, string raw,
        IReadOnlyDictionary<string, byte[]> files, CancellationToken ct)
    {
        const string failure = "Android APK alignment or debug signature verification failed. Check the Android SDK build-tools and JDK.";
        CheckApk(raw, files);
        var aligned = Path.Combine(home, "aligned.apk");
        var signed = Path.Combine(home, "signed.apk");
        var align = Path.Combine(tools.BuildTools!, "zipalign");
        var signer = Path.Combine(tools.BuildTools!, "apksigner");
        await RunAsync(align, ["-P", "16", "4", raw, aligned], home, tools, failure, ct);
        ct.ThrowIfCancellationRequested();
        var (key, cert) = DebugIdentity();
        await RunAsync(signer, ["sign", "--key", key, "--cert", cert, "--out", signed, aligned], home, tools, failure, ct);
        await RunAsync(signer, ["verify", signed], home, tools, failure, ct);
        await RunAsync(align, ["-c", "-P", "16", "4", signed], home, tools, failure, ct);
        CheckApk(signed, files);
        return signed;
    }

    private static void CheckApk(string file, IReadOnlyDictionary<string, byte[]> files)
    {
        using var apk = OpenBundle(file);
        foreach (var name in new[] { "AndroidManifest.xml", "classes.dex", "lib/arm64-v8a/libgodot_android.so", "assets/assets.sparsepck" })
            if (apk.GetEntry(name) is not { Length: > 0 }) throw new RepositoryException(Unsafe);
        if (apk.Entries.Any(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal) &&
                !e.FullName.StartsWith("lib/arm64-v8a/", StringComparison.Ordinal) && e.Length > 0))
            throw new RepositoryException(Unsafe);
        CheckAndroidAssets(apk, "assets/", files);
    }

    private static string CheckAab(string file, IReadOnlyDictionary<string, byte[]> files)
    {
        using var aab = OpenBundle(file);
        foreach (var name in new[] { "BundleConfig.pb", "base/manifest/AndroidManifest.xml", "base/dex/classes.dex",
            "base/lib/arm64-v8a/libgodot_android.so", "assetPackInstallTime/manifest/AndroidManifest.xml",
            "assetPackInstallTime/assets/assets.sparsepck" })
            if (aab.GetEntry(name) is not { Length: > 0 }) throw new RepositoryException(Unsafe);
        if (aab.Entries.Any(e => e.FullName.StartsWith("base/lib/", StringComparison.Ordinal) &&
                !e.FullName.StartsWith("base/lib/arm64-v8a/", StringComparison.Ordinal) && e.Length > 0 ||
                e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(e.Name).ToLowerInvariant() is ".rsa" or ".dsa" or ".ec" or ".sf"))
            throw new RepositoryException(Unsafe);
        CheckAndroidAssets(aab, "assetPackInstallTime/assets/", files);
        return file;
    }

    private static void CheckAndroidAssets(ZipArchive archive, string prefix, IReadOnlyDictionary<string, byte[]> files)
    {
        CheckManifest(archive, prefix + "game.json", files["game.json"]);
        CheckManifest(archive, prefix + SoundBank.Manifest, files[SoundBank.Manifest]);
        var missing = files.Keys.Where(SoundBank.IsClip).ToHashSet(StringComparer.Ordinal);
        foreach (var clip in archive.Entries.Where(e => e.FullName.StartsWith(prefix + ".godot/imported/", StringComparison.Ordinal)
            && e.Name.EndsWith(".oggvorbisstr", StringComparison.Ordinal)))
        {
            // RuntimeCache already checked the complete Godot import naming format.
            var name = clip.Name[..(clip.Name.IndexOf(".ogg-", StringComparison.Ordinal) + 4)];
            if (clip.Length == 0 || !missing.Remove(SoundBank.Folder + name)) throw new RepositoryException(Unsafe);
        }
        if (missing.Count != 0) throw new RepositoryException(Unsafe);
    }

    private static void CheckManifest(ZipArchive archive, string path, byte[] manifest)
    {
        var game = archive.GetEntry(path);
        if (game?.Length != manifest.Length) throw new RepositoryException(Unsafe);
        using var source = game.Open();
        var data = new byte[manifest.Length];
        source.ReadExactly(data);
        if (!data.AsSpan().SequenceEqual(manifest)) throw new RepositoryException(Unsafe);
    }

    private static async Task<string> XcodeZipAsync(string home, string build, string output,
        string gameId, string label, CancellationToken ct)
    {
        // Godot writes the internal project name to the home screen even
        // when application/name was specified. Change only the display fields.
        var noTeam = TeamId() == NoTeam;
        static bool Metadata(string name) => name is "project.pbxproj" or "export_options.plist" ||
            name.EndsWith("-Info.plist", StringComparison.Ordinal);

        string Clean(string name, string text)
        {
            if (name.EndsWith("-Info.plist", StringComparison.Ordinal))
            {
                // These playtests do not ask for camera, photo or microphone
                // access. Xcode warns about Godot's empty purpose strings.
                return Regex.Replace(text,
                    @"<key>NS(?:Camera|PhotoLibrary|Microphone)UsageDescription</key>\s*<string>\s*</string>",
                    "", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            }
            // Godot requires a team for a project-only export. The placeholder
            // never reaches Xcode or a provisioning request.
            if (noTeam)
            {
                text = text.Replace($" = {NoTeam};", " = \"\";", StringComparison.Ordinal)
                    .Replace($"<string>{NoTeam}</string>", "<string></string>", StringComparison.Ordinal);
                if (text.Contains(NoTeam, StringComparison.Ordinal)) throw new RepositoryException(Unsafe);
            }
            // A game title itself may include the word UNASSIGNED.
            if (name == "project.pbxproj")
            {
                foreach (var key in new[] { "INFOPLIST_KEY_CFBundleDisplayName", "productName" })
                    text = text.Replace($"{key} = \"DeSav {gameId}\";", $"{key} = \"{label}\";", StringComparison.Ordinal);
            }
            return text;
        }

        // Prefer normalizing the loose project before compression. Exporters
        // that return a ZIP get the same checks without extracting its paths.
        var loose = !File.Exists(output);
        if (loose)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
            if (Directory.EnumerateFileSystemEntries(build, "*", options)
                .Any(path => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new RepositoryException(Unsafe);
            foreach (var file in Directory.EnumerateFiles(build, "*", SearchOption.AllDirectories)
                .Where(f => Metadata(Path.GetFileName(f))))
            {
                if (new FileInfo(file).Length > 1024 * 1024) throw new RepositoryException(Unsafe);
                var input = await File.ReadAllTextAsync(file, ct);
                var result = Clean(Path.GetFileName(file), input);
                if (input != result) await File.WriteAllTextAsync(file, result, ct);
            }
            output = Path.Combine(home, "project.zip");
            await ZipFile.CreateFromDirectoryAsync(build, output, CompressionLevel.Fastest, false, ct);
        }

        using var zip = OpenBundle(output, update: !loose);
        foreach (var end in new[] { ".xcodeproj/project.pbxproj", ".xcframework/Info.plist", ".pck" })
            if (!zip.Entries.Any(entry => entry.Length > 0 && entry.FullName.EndsWith(end, StringComparison.Ordinal)))
                throw new RepositoryException(Unsafe);
        if (!loose)
        {
            foreach (var file in zip.Entries.Where(e => Metadata(e.Name)))
            {
                if (file.Length > 1024 * 1024) throw new RepositoryException(Unsafe);
                using var data = file.Open();
                using var reader = new StreamReader(data, leaveOpen: true);
                var input = await reader.ReadToEndAsync(ct);
                var result = Clean(file.Name, input);
                if (input == result) continue;
                data.Position = 0;
                data.SetLength(0);
                await data.WriteAsync(Encoding.UTF8.GetBytes(result), ct);
            }
        }
        return output;
    }

    private static bool RuntimeCache(string name)
    {
        // Godot exports compiled scenes and reference indices in this namespace.
        var prefix = name.StartsWith("assetPackInstallTime/", StringComparison.Ordinal)
            ? "assetPackInstallTime/assets/.godot/" : "assets/.godot/";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var relative = name[prefix.Length..];
        return relative is "uid_cache.bin" or "global_script_class_cache.cfg" ||
            relative.StartsWith("exported/", StringComparison.Ordinal) && relative.EndsWith(".scn", StringComparison.Ordinal) ||
            relative.StartsWith("imported/", StringComparison.Ordinal) && relative.EndsWith(".ctex", StringComparison.Ordinal) ||
            SoundBank.IsImported(relative);
    }

    private static ZipArchive OpenBundle(string file, bool update = false)
    {
        if (new FileInfo(file) is not { Exists: true, LinkTarget: null, Length: > 0 })
            throw new RepositoryException(Unsafe);
        var archive = ZipFile.Open(file, update ? ZipArchiveMode.Update : ZipArchiveMode.Read);
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (!names.Add(name) || Path.IsPathRooted(name) || name.Contains('\\') || name.Contains(':') ||
                    (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 ||
                    name.Contains("/.godot/", StringComparison.Ordinal) && !RuntimeCache(name) ||
                    name.Split('/').Any(part => part is ".." or "." or ".git" or "export_credentials.cfg" or
                        "export_presets.cfg" or "studio_replay.gd" or ".env" || part.StartsWith(".env.", StringComparison.Ordinal) ||
                        Path.GetExtension(part).ToLowerInvariant() is
                        ".pk8" or ".p8" or ".pem" or ".p12" or ".pfx" or ".key" or ".keystore" or ".jks" or
                        ".mobileprovision" or ".ipa" or ".app"))
                    throw new RepositoryException(Unsafe);
            }
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }

    private async Task<string> SaveAsync(string artifact, string filename, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(dataDirectory), "playtests"));
        if (folder.LinkTarget != null) throw new RepositoryException("Choose a local playtests folder without symbolic links.");
        var output = Path.Combine(folder.FullName, filename);
        var pending = Path.Combine(folder.FullName, "." + Guid.NewGuid().ToString("N") + ".partial");
        var ownsPending = false;
        try
        {
            await using (var source = File.OpenRead(artifact))
            await using (var destination = File.Open(pending, FileMode.CreateNew, FileAccess.Write))
            {
                ownsPending = true;
                await source.CopyToAsync(destination, ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(pending, output, overwrite: false);
            return output;
        }
        finally { if (ownsPending) File.Delete(pending); }
    }

    private static async Task RunAsync(string executable, string[] arguments, string home, Tools? tools,
        string failure, CancellationToken ct, int seconds = 180)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = home, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "USER", "LANG", "LC_ALL", "DEVELOPER_DIR" })
            start.Environment[key] = Environment.GetEnvironmentVariable(key);
        start.Environment["HOME"] = home;
        start.Environment["TMPDIR"] = home + Path.DirectorySeparatorChar;
        if (tools is { Ios: false })
        {
            start.Environment["ANDROID_HOME"] = tools.Sdk;
            start.Environment["ANDROID_SDK_ROOT"] = tools.Sdk;
            start.Environment["JAVA_HOME"] = tools.Jdk;
            if (tools.Bundle)
            {
                // Keep downloaded build tools between exports without inheriting user Gradle scripts or signing settings.
                if (OperatingSystem.IsWindows()) throw new RepositoryException("Gradle requires a Unix host.");
                var cache = Directory.CreateDirectory(Path.Combine(Support(Profile), "DeSav Studio Gradle"), PrivateFolder);
                if (cache.LinkTarget is not null || File.GetUnixFileMode(cache.FullName) != PrivateFolder ||
                    new[] { "gradle.properties", "init.gradle", "init.gradle.kts", "init.d" }.Any(entry =>
                        Path.Exists(Path.Combine(cache.FullName, entry))))
                    throw new RepositoryException("Check the permissions and contents of the private DeSav Studio Gradle cache.");
                start.Environment["GRADLE_USER_HOME"] = cache.FullName;
                start.Environment["GRADLE_OPTS"] = $"-Dorg.gradle.daemon=false -Dorg.gradle.workers.max=4 -Duser.home=\"{home}\"";
                start.Environment["ANDROID_USER_HOME"] = Path.Combine(home, ".android");
            }
        }
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var process = new Process { StartInfo = start };
        ct.ThrowIfCancellationRequested();
        try { if (!process.Start()) throw new RepositoryException(failure); }
        catch (System.ComponentModel.Win32Exception) { throw new RepositoryException(failure); }
        try
        {
            process.StandardInput.Close();
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token), process.WaitForExitAsync(limit.Token));
            if (process.ExitCode != 0) throw new RepositoryException(failure);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new RepositoryException(failure); }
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
