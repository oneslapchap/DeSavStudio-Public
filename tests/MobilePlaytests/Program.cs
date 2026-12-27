using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;

// Run from the repository root or pass its path. Every executable and profile
// used below belongs to this process's disposable sandbox.
if (OperatingSystem.IsWindows()) return;
if (args is ["--fixture", var tool, .. var parameters])
{
    Fixture.Run(Path.GetFileName(tool), parameters);
    return;
}
var root = args.Length > 0 ? Path.GetFullPath(args[0]) : Directory.GetCurrentDirectory();
var scratch = Directory.CreateTempSubdirectory("desav-mobile-fixture-");
try
{
    var profile = scratch.CreateSubdirectory("profile").FullName;
    var sdk = scratch.CreateSubdirectory("android sdk").FullName;
    var jdk = scratch.CreateSubdirectory("jdk").FullName;
    var bin = scratch.CreateSubdirectory("tools").FullName;
    var data = scratch.CreateSubdirectory("data").FullName;
    var modeFile = Path.Combine(scratch.FullName, "mode");
    void Mode(string value) => File.WriteAllText(modeFile, value);
    Mode("ok");
    Set("HOME", profile);
    Set("PATH", bin + ":/usr/bin:/bin");
    Set("DESAV_GODOT", Path.Combine(bin, "godot"));
    Set("DESAV_UNRELATED", "private-test-value");
    Set("GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD", "private-test-value");
    Set("DESAV_IOS_TEAM_ID", null);
    Set("ANDROID_HOME", Path.Combine(scratch.FullName, "missing-sdk"));
    Set("ANDROID_SDK_ROOT", Path.Combine(scratch.FullName, "missing-sdk"));
    Set("JAVA_HOME", Path.Combine(scratch.FullName, "missing-jdk"));
    Set("DEVELOPER_DIR", null);
    Check(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == profile, "isolated profile");

    var templateRoot = Path.Combine(profile, OperatingSystem.IsMacOS() ? "Library/Application Support/Godot" : ".local/share/godot",
        "export_templates", "4.8.stable");
    Directory.CreateDirectory(templateRoot);
    var iosPath = Path.Combine(templateRoot, "ios.zip");
    var bundlePath = Path.Combine(templateRoot, "android_source.zip");
    static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    var host = Environment.ProcessPath!;
    var command = Quote(host);
    if (Path.GetFileName(host) == "dotnet") command += " " + Quote(typeof(Fixture).Assembly.Location);
    foreach (var binary in new[] { "tools/godot", "tools/xcrun", "android sdk/platform-tools/adb", "android sdk/cmdline-tools/latest/bin/sdkmanager",
             "android sdk/build-tools/36.1.0/zipalign", "android sdk/build-tools/36.1.0/apksigner",
             "android sdk/ndk/29.0.14206865/ndk-build", "android sdk/cmake/3.22.1/bin/cmake",
             "jdk/bin/java", "jdk/bin/javac", "jdk/bin/keytool" })
    {
        var path = Path.Combine(scratch.FullName, binary);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"#!/bin/sh\nexec {command} --fixture \"$0\" \"$@\"\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    var platform = Directory.CreateDirectory(Path.Combine(sdk, "platforms/android-36"));
    File.WriteAllText(Path.Combine(platform.FullName, "android.jar"), "fixture");
    Check(MobilePlaytestExporter.Missing(false)?.Contains("templates") == true, "missing template diagnostic");
    byte[] template = "synthetic template"u8.ToArray();
    File.WriteAllBytes(Path.Combine(templateRoot, "android_debug.apk"), template);
    File.WriteAllBytes(iosPath, template);
    Check(MobilePlaytestExporter.Missing(false, true)?.Contains("templates") == true, "separate AAB template");
    File.WriteAllBytes(bundlePath, template);
    var hash = Convert.ToHexStringLower(SHA256.HashData(template));
    Check(MobilePlaytestExporter.Missing(false)?.Contains("ANDROID_HOME") == true, "missing Android SDK");
    Set("ANDROID_HOME", sdk);
    Check(MobilePlaytestExporter.Missing(false)?.Contains("JAVA_HOME") == true, "missing JDK");
    Set("JAVA_HOME", jdk);
    Check(MobilePlaytestExporter.Missing(false) is null, "Android tools ready");
    if (OperatingSystem.IsMacOS())
    {
        Mode("no-xcode");
        Check(MobilePlaytestExporter.Missing(true)?.Contains("license") == true, "missing Xcode or license");
        Mode("ok");
        Check(MobilePlaytestExporter.Missing(true) is null, "project export does not require a team");
    }
    Set("DESAV_IOS_TEAM_ID", "TESTTEAM01");
    if (OperatingSystem.IsMacOS()) Check(MobilePlaytestExporter.Missing(true) is null, "iOS tools ready");
    var android = MobilePlaytestExporter.Detect(false) with { Hash = hash };
    var bundle = MobilePlaytestExporter.Detect(false, true) with { Hash = hash };
    Check(bundle.Bundle && bundle.Template == bundlePath, "separate bundle template");
    var cmake = Path.Combine(sdk, "cmake/3.22.1/bin/cmake");
    File.Move(cmake, cmake + ".hidden");
    Check(MobilePlaytestExporter.Missing(false, true)?.Contains("CMake") == true &&
        MobilePlaytestExporter.Missing(false) is null, "bundle-only tools");
    File.Move(cmake + ".hidden", cmake);
    if (OperatingSystem.IsMacOS())
    {
        var standard = Path.Combine(profile, "Library/Android/sdk");
        Directory.CreateDirectory(Path.GetDirectoryName(standard)!);
        Directory.CreateSymbolicLink(standard, sdk);
        Set("ANDROID_HOME", null);
        Set("ANDROID_SDK_ROOT", null);
        Check(MobilePlaytestExporter.Detect(false).Sdk == standard, "standard SDK path in isolated home");
        Set("ANDROID_HOME", sdk);
    }
    var ios = OperatingSystem.IsMacOS() ? MobilePlaytestExporter.Detect(true) with { Hash = hash }
        : new MobilePlaytestExporter.Tools(true, android.Godot, iosPath, hash);
    var exporter = new MobilePlaytestExporter(root, data);
    var v1 = VersionFor('a', 1);
    var v2 = VersionFor('a', 2);
    var other = VersionFor('b', 1);
    CheckIcons(v1, v2, other);
    if (OperatingSystem.IsMacOS()) await CheckRejectedMacAppsAsync(scratch);
    await RejectAsync(() => exporter.ExportAsync(v1, false, default), "untrusted template");
    Check(!Directory.EnumerateFiles(profile, "*.pk8", SearchOption.AllDirectories).Any(), "no key during preflight");
    var aab = await exporter.ExportAsync(v1, bundle, default);
    Check(aab.EndsWith(".aab") && !Directory.EnumerateFiles(profile, "*.pk8", SearchOption.AllDirectories).Any(),
        "unsigned AAB export uses no key");
    Set("DESAV_IOS_TEAM_ID", null);
    Mode("no-team");
    var unassigned = PrototypeGame.Read(v1.Manifest);
    unassigned = unassigned with { Design = unassigned.Design with { Title = "UNASSIGNED" } };
    var unsigned = await exporter.ExportAsync(v1 with { Manifest = unassigned.ToJson() }, ios, default);
    Check(Entry(unsigned, "Game.xcodeproj/project.pbxproj") == "DEVELOPMENT_TEAM = \"\";\nproductName = \"UNASSIGNED\";" &&
        Entry(unsigned, "Game/export_options.plist") == "<string></string>", "no placeholder signing identity in project");
    Set("DESAV_IOS_TEAM_ID", "TESTTEAM01");
    Mode("ok");
    var zip = await exporter.ExportAsync(v1, ios, default);
    Check(!Directory.EnumerateFiles(profile, "*.pk8", SearchOption.AllDirectories).Any(), "no key during iOS export");
    Mode("loose");
    var loose = await exporter.ExportAsync(v2, ios, default);
    Mode("ok");
    var apk = await exporter.ExportAsync(v1, android, default);
    var next = await exporter.ExportAsync(v2, android, default);
    var separate = await exporter.ExportAsync(other, android, default);
    var id = Entry(apk, "AndroidManifest.xml");
    Check(id.StartsWith("com.desavgames.playtest.g") && id == Entry(next, "AndroidManifest.xml") &&
        id == Entry(aab, "base/manifest/AndroidManifest.xml") && id == Entry(zip, "Game.xcodeproj/project.pbxproj").Split('\n')[0] &&
        id == Entry(loose, "Game.xcodeproj/project.pbxproj").Split('\n')[0] &&
        id != Entry(separate, "AndroidManifest.xml"), "stable and game-specific mobile identity");
    foreach (var (archive, title) in new[] { (zip, "Demo 1"), (loose, "Demo 2") })
    {
        var settings = Entry(archive, "Game.xcodeproj/project.pbxproj");
        Check(settings.Contains($"productName = \"{title}\";") &&
            settings.Contains($"INFOPLIST_KEY_CFBundleDisplayName = \"{title}\";") &&
            !settings.Contains("prototype-"), "game title on the iPhone home screen");
    }
    foreach (var archive in new[] { zip, loose, unsigned })
    {
        var info = Entry(archive, "Game/Game-Info.plist");
        Check(info.Trim() == "<key>NSLocationUsageDescription</key><string>Keep this setting</string>",
            "remove only unused empty privacy fields");
    }
    var tricky = PrototypeGame.Read(v1.Manifest);
    var rename = tricky with { Design = tricky.Design with { Title = "Žiema & 海 $(HOME) \"A\"; [B]" } };
    Check(PlaytestIdentity.Title(v1 with { Manifest = rename.ToJson() }) == "Žiema 海 HOME A B",
        "display names support Unicode and cannot inject build settings");
    Check(PlaytestIdentity.MacTitle(v1 with { Manifest = rename.ToJson() }) == "Ziema HOME A B",
        "safe internal Mac filenames for mixed Unicode");
    var foreign = tricky with { Design = tricky.Design with { Title = "海 鳥" } };
    Check(PlaytestIdentity.MacTitle(v1 with { Manifest = foreign.ToJson() }).StartsWith("DeSav Game "),
        "non-Latin Mac bundle fallback keeps its own ID");
    var hidden = tricky with { Design = tricky.Design with { Title = "...- / .." } };
    Check(PlaytestIdentity.Title(v1 with { Manifest = hidden.ToJson() }) == "DeSav Game",
        "titles cannot turn a Mac application into a hidden file or path component");
    Check(Entry(apk, "assets/game.json") == Entry(aab, "assetPackInstallTime/assets/game.json") &&
        Entry(apk, "assets/game.json") == Entry(zip, "Game.pck") &&
        Entry(apk, "assets/game.json") != Entry(next, "assets/game.json") &&
        Entry(next, "assets/game.json") == Entry(loose, "Game.pck"), "selected version packaged");
    Check(Entry(apk, "fixture.der") == Entry(next, "fixture.der") && apk != next && File.Exists(apk), "debug signing identity reused");
    Check(!Directory.EnumerateFiles(data, "*.pk8", SearchOption.AllDirectories).Any(), "no private key in Studio data");

    foreach (var mode in new[] { "signature", "selftest", "fail", "wrong-game", "unsafe", "incomplete", "editor",
        "wrong-bank", "missing-clip", "extra-clip" })
    {
        Mode(mode);
        await RejectAsync(() => exporter.ExportAsync(v1, android, default), mode);
        if (mode != "signature")
            await RejectAsync(() => exporter.ExportAsync(v1, bundle, default), "bundle " + mode);
        if (mode is "fail" or "unsafe" or "incomplete")
            await RejectAsync(() => exporter.ExportAsync(v1, ios, default), mode);
    }
    Mode("signed");
    await RejectAsync(() => exporter.ExportAsync(v1, bundle, default), "unexpected bundle signature");
    Mode("ok");
    var identity = Directory.EnumerateFiles(profile, "*.pk8", SearchOption.AllDirectories).Single();
    File.SetUnixFileMode(identity, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
    await RejectAsync(() => exporter.ExportAsync(v1, android, default), "unsafe debug key permissions");
    File.SetUnixFileMode(identity, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    Set("DESAV_IOS_TEAM_ID", "bad");
    await RejectAsync(() => exporter.ExportAsync(v1, ios, default), "malformed team ID");
    Set("DESAV_IOS_TEAM_ID", "TESTTEAM01");
    Mode("sleep");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var pending = exporter.ExportAsync(v1, android, deadline.Token);
    while (!pending.IsCompleted && !File.Exists(Path.Combine(scratch.FullName, "waiting"))) await Task.Delay(20);
    Check(!pending.IsCompleted, "mock export started");
    deadline.Cancel();
    try { await pending; throw new Exception("Export ignored cancellation."); }
    catch (OperationCanceledException) { }
    var folder = Path.Combine(data, "playtests");
    Check(Directory.GetFiles(folder).Length == 7 && Directory.GetFiles(folder, "*.partial").Length == 0,
        "failure and cancellation produce no artifacts");
    Console.WriteLine("MOBILE_PLAYTESTS_PASS mock APK, AAB, debug signing, Xcode ZIP with and without a team, sound assets, isolation, identity, rejection, cancellation");
}
finally { scratch.Delete(recursive: true); }

static void Set(string key, string? value) => Environment.SetEnvironmentVariable(key, value);
static void Check(bool condition, string message)
{
    if (!condition) throw new Exception("Mobile playtest check failed for " + message);
}

static async Task CheckRejectedMacAppsAsync(DirectoryInfo scratch)
{
    foreach (var mode in new[] { "traversal", "symlink", "not-executable", "bad-signature" })
    {
        var folder = scratch.CreateSubdirectory(mode).FullName;
        var source = Path.Combine(folder, "candidate.zip");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            foreach (var file in new[] { "Info.plist", "MacOS/Demo", "Resources/Demo.pck", "Resources/icon.icns",
                "Resources/PrivacyInfo.xcprivacy", "PkgInfo", "_CodeSignature/CodeResources" })
            {
                var name = file == "Info.plist" && mode == "traversal" ? "../../../unsafe" : file;
                var entry = zip.CreateEntry("Demo.app/Contents/" + name);
                var permissions = file == "Info.plist" && mode == "symlink" ? 0xa1ff :
                    file == "MacOS/Demo" && mode != "not-executable" ? 0x81ed : 0x81a4;
                entry.ExternalAttributes = permissions << 16;
                using var output = entry.Open();
                output.Write("invalid fixture"u8);
            }
        }
        var verify = Directory.CreateDirectory(Path.Combine(folder, "inspection")).FullName;
        await RejectAsync(() => PlaytestExporter.CheckBundleAsync(source, "Demo", verify, default), mode);
        Check(!File.Exists(Path.Combine(folder, "unsafe")), "Mac bundle inspection is isolated");
    }
    Console.WriteLine("MAC_ARCHIVE_REJECTIONS_PASS traversal symlink not-executable bad-signature");
}

static void CheckIcons(GameVersion first, GameVersion upgrade, GameVersion other)
{
    static byte[] Logo(GameVersion version)
    {
        var icons = new Dictionary<string, byte[]>();
        PlaytestIdentity.AddIcons(version, icons, adaptive: false);
        return icons.Single().Value;
    }

    var logo = Logo(first);
    Check(logo.SequenceEqual(Logo(upgrade)) && !logo.SequenceEqual(Logo(other)),
        "new game identity and stable icon across upgrades");
    var silhouettes = new HashSet<string>();
    var masks = new HashSet<string>();
    foreach (var subject in PrototypeGame.Mechanics.Concat(["dive", "escape", "paint", "collect", "relay", "clockwork"]))
    {
        var files = new Dictionary<string, byte[]>();
        PlaytestIdentity.AddIcons(subject, first.GameId, files, adaptive: true);
        Check(files.Count == 4 && silhouettes.Add(Encoding.UTF8.GetString(files["mark.svg"])) &&
            masks.Add(Encoding.UTF8.GetString(files["mono.svg"])), "distinct glyph and alpha mask " + subject);
        foreach (var (file, bytes) in files)
        {
            var svg = XElement.Parse(Encoding.UTF8.GetString(bytes));
            var dimension = file == "playtest.svg" ? "1024" : "432";
            Check(bytes.Length < 8192 && svg.Name.LocalName == "svg" && (string?)svg.Attribute("width") == dimension &&
                (string?)svg.Attribute("height") == dimension && svg.Descendants().All(e =>
                    e.Name.LocalName is "g" or "path" or "rect" or "circle" or "ellipse" or "defs" or "linearGradient" or "stop" &&
                    !e.Attributes().Any(a => a.Name.LocalName == "href" || a.Value.Contains("://"))),
                "self-contained icon " + subject + " " + file);
        }
    }
    Console.WriteLine($"PLAYTEST_ICONS_PASS subjects={silhouettes.Count} adaptive_layers version_stability");
}

static GameVersion VersionFor(char letter, int edition)
{
    var design = new PrototypeDesign("Demo " + edition, "Adventure", "Find the lighthouse.", "expedition", "reef",
        "ship", "calm", 3, 5, "#aaff88", "guard", ["combo", "battery"], "rain", "water", "tide",
        Activities: ["run", "sail", "fight", "fly"]);
    var game = new PrototypeGame(1, $"prototype-{new string(letter, 32)}-0", 44, "3d", edition, design);
    return new($"v{edition}", game.GameId, design.Title, game.ToJson(), null, DateTimeOffset.UnixEpoch);
}

static string Entry(string path, string name)
{
    using var zip = ZipFile.OpenRead(path);
    using var source = zip.GetEntry(name)!.Open();
    using var buffer = new MemoryStream();
    source.CopyTo(buffer);
    return name.EndsWith(".der") ? Convert.ToHexString(buffer.ToArray()) : Encoding.UTF8.GetString(buffer.ToArray());
}

static async Task RejectAsync(Func<Task> action, string reason)
{
    try { await action(); throw new Exception("Expected rejection for " + reason); }
    catch (RepositoryException error)
    {
        Check(!error.Message.Contains("PRIVATE_RAW_ERROR") && !error.Message.Contains("TESTTEAM01"), "sanitized diagnostics");
    }
}
