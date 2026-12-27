using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;

internal static class SoundBankTests
{
    // Digests of the sorted path -> SHA-256 maps emitted by Studio 97194d4
    // for the fixtures below, before sound assets or the import ignore rule.
    private static readonly (string Id, string Off, string Rewarded)[] Silent =
    [
        ("original-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb-0",
            "35992d372b41889d05f58d94af485123ab7db1b89b2c1922799fa1fd12a387e6",
            "be3f5299180497a11681b214b3fbad63293f20ad51d60ac25a7d332597520e35"),
        ("lantern-orchard",
            "8c23ddafe57363a8aebee59c747faf378218bf69a7d29bd8224e1b635cee46f8",
            "a251b8c5f3379f3f3ea2760a7090c4e1a41d1c659f693a70c97e9765c2921c81"),
        ("tidal-post",
            "994fc485af72e5d9ca36487f51dc09b4233646d39576421dbbae7401510ed869",
            "c0a034b834b1ce519e6714e56a4658ad592e9b7706064bd367e75e921dbd62c4"),
        ("clockwork-rain",
            "7cc959e855d5a4bc16c521f30f25674dc548f922e5e0b1c9d5178e9d1b9ac292",
            "ba6db2007d259d45c6ba5ac6206dd45030d30c12f68568c572b9708f9a9a736d"),
        ("lantern-relay",
            "65b224e4b823696815549b93ab1663062ca43fd050f475687d55b67fba76a8b6",
            "8a71a03f773b2accc46f02e4a802c2c3ef6fa26b738c8af2d9a13530b285e04e"),
    ];

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Check(bool success, string condition)
    {
        if (!success) throw new Exception($"Sound packaging test failed: {condition}");
    }

    internal static GameVersion Fixture(string id, bool offers)
    {
        var json = OriginalGame.IsId(id) ? new OriginalGame(1, id, 42,
            new GameDesign("Paper Crossing", "grove", "fox", "walk", "escape", 12,
                ["@...E", ".#...", "...X.", "....."])).ToJson() : ArcadeSpecs.Generate(id, 42);
        return new("legacy", id, "Paper Crossing", GameOffers.Apply(json, offers ? "rewarded" : "off"),
            null, DateTimeOffset.UnixEpoch.AddDays(20000));
    }

    internal static async Task RunAsync(string root, DirectoryInfo scratch, CancellationToken ct)
    {
        var archive = new GameArchive(new StandalonePackage(root));
        var soundPath = Path.Combine(root, "game", SoundBank.Folder);
        var pins = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(Path.Combine(soundPath, "bank.json")))!;
        Check(pins.Count > 0, "empty local bank");
        void CheckCurrent(GameVersion v, bool stageOffers)
        {
            var files = archive.Files(v, null);
            var project = Encoding.UTF8.GetString(files["project.godot"]);
            var expected = stageOffers ? StandalonePackage.SoundAndOfferAutoload : StandalonePackage.SoundAutoload;
            Check(StandalonePackage.ValidAutoload(project, files) && project.EndsWith(expected, StringComparison.Ordinal) &&
                project.Split("[autoload]").Length == 2 && !StandalonePackage.ValidAutoload(project + expected, files),
                "one exact GameSound autoload and opted-in stage offers");
            Check(Encoding.UTF8.GetString(files["README.md"]).Contains("Press O or choose Sound in the pause menu."),
                "play instructions include sound controls");
            var exported = archive.PlaytestFiles(v);
            using var doc = JsonDocument.Parse(files["components.lock.json"]);
            var hashes = doc.RootElement.GetProperty("sha256");
            foreach (var path in pins.Keys.Select(name => SoundBank.Folder + name).Append(SoundBank.Script).Append(SoundBank.Manifest))
            {
                var hash = Digest(files[path]);
                Check(hashes.GetProperty(path).GetString() == hash && Digest(exported[path]) == hash,
                    "pinned project and playtest " + path);
                if (SoundBank.IsClip(path)) Check(hash == pins[Path.GetFileName(path)], "local audio identity");
            }
            Check(files.Keys.Count(SoundBank.IsClip) == pins.Count &&
                !files.Keys.Any(p => p.EndsWith(".import") || p.StartsWith(".godot/")) &&
                Encoding.UTF8.GetString(files[".gitignore"]).Contains("*.ogg.import"), "no generated imports");
        }

        foreach (var (id, off, rewarded) in Silent)
        {
            foreach (var offers in new[] { false, true })
            {
                var v = Fixture(id, offers);
                var older = archive.Files(v, null, legacyStage: true);
                var map = older.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary(e => e.Key, e => Digest(e.Value));
                Check(Digest(JsonSerializer.SerializeToUtf8Bytes(map)) == (offers ? rewarded : off), "silent package " + id);
                CheckCurrent(v, offers);
                if (offers)
                {
                    var game = scratch.CreateSubdirectory(id).FullName;
                    GameArchive.Write(game, archive.Files(v, null));
                    await archive.VerifyAsync(game, v, ct);
                }
            }
        }
        var prototype = new PrototypeGame(1, $"prototype-{Guid.NewGuid():N}-0", 42, "3d", 0,
            new PrototypeDesign("Windy Bay", "Sailing", "Turn past every buoy.", "sail", "reef", "ship", "gusts", 2, 4,
                "#ffe178", "focus", ["combo", "battery"], Surface: "water", Monetization: "rewarded"));
        CheckCurrent(new("prototype", prototype.GameId, "Windy Bay", prototype.ToJson(), null, DateTimeOffset.UtcNow), false);
        ValidateInputs(root, scratch, pins.First());
        await RestoreAsync(root, scratch, archive, ct);
        Console.WriteLine($"SOUND_PACKAGES_PASS clips={pins.Count} all_games playtests import_ignore autoload legacy_restore tamper");
    }

    private static void ValidateInputs(string root, DirectoryInfo scratch, KeyValuePair<string, string> clip)
    {
        var game = scratch.CreateSubdirectory("bank checks").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(game, SoundBank.Folder)).FullName;
        var manifest = Path.Combine(folder, "bank.json");
        var path = Path.Combine(folder, clip.Key);
        var source = Path.Combine(root, "game", SoundBank.Folder, clip.Key);
        File.Copy(Path.Combine(root, "game", SoundBank.Script), Path.Combine(game, SoundBank.Script));
        File.Copy(source, path);
        File.WriteAllText(path + ".import", "stale import cache");
        File.WriteAllText(Path.Combine(folder, "unlisted.ogg"), "unlisted");
        void Set(string name, string hash) => File.WriteAllText(manifest,
            JsonSerializer.Serialize(new Dictionary<string, string> { [name] = hash }));
        void Reject(string reason)
        {
            try { SoundBank.Read(game); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid bank accepted: " + reason);
        }

        Set(clip.Key, clip.Value);
        Check(SoundBank.Read(game).Count == 3, "only listed clips");
        var checkout = scratch.CreateSubdirectory("changed bank").FullName;
        GameArchive.Write(checkout, SoundBank.Read(game));
        foreach (var target in new[] { SoundBank.Manifest, SoundBank.Script, SoundBank.Folder + clip.Key })
        {
            var file = Path.Combine(checkout, target);
            File.AppendAllText(file, " ");
            try { SoundBank.Read(game, checkout); throw new Exception($"Modified {target} accepted."); }
            catch (InvalidDataException) { }
            File.Copy(Path.Combine(game, target), file, overwrite: true);
        }
        Set("../" + clip.Key, clip.Value);
        Reject("path traversal");
        Set(clip.Key, new string('0', 64));
        Reject("wrong digest");
        var key = JsonSerializer.Serialize(clip.Key);
        File.WriteAllText(manifest, $"{{{key}:\"{clip.Value}\",{key}:\"{clip.Value}\"}}");
        Reject("duplicate key");
        File.WriteAllText(path, "invalid container");
        Set(clip.Key, Digest(File.ReadAllBytes(path)));
        Reject("wrong media header with matching digest");
        using (var stream = File.OpenWrite(path)) stream.SetLength(4 * 1024 * 1024 + 1);
        Reject("oversized file");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(folder, "linked.ogg"), source);
            Set("linked.ogg", clip.Value);
            Reject("symbolic link");
        }
    }

    private static async Task RestoreAsync(string root, DirectoryInfo scratch, GameArchive archive, CancellationToken ct)
    {
        var github = new FixtureGitHub(scratch.FullName);
        var git = github.Git;
        var original = Fixture("lantern-orchard", false);
        var marker = GameArchive.Prefix(original.GameId) + Guid.NewGuid().ToString("N");
        var service = new GameRepositoryService(root, Path.Combine(scratch.FullName, "restored.sqlite3"),
            true, GameRepositoryService.DefaultPattern, github, git);
        async Task<RemoteRepository> Seed(string name, IReadOnlyDictionary<string, byte[]> files)
        {
            var repo = await github.CreatePrivateAsync(github.Account, name, marker, ct);
            var folder = scratch.CreateSubdirectory(name).FullName;
            await git.RunAsync(folder, ct, "init", "--initial-branch=main");
            GameArchive.Write(folder, files);
            await git.RunAsync(folder, ct, ["add", "--", .. files.Keys]);
            await git.CommitAsync(folder, original.Id, original.Created, ct);
            await git.RunAsync(folder, ct, "push", github.PathFor(repo), "refs/heads/main:refs/heads/main");
            return repo;
        }

        async Task Reject(string name, Dictionary<string, byte[]> files)
        {
            var remote = await Seed(name, files);
            var history = new GitHistory(git, archive, marker, scratch.CreateSubdirectory("verify-" + name).FullName);
            await history.OpenAsync(remote, false, ct);
            try { await history.ReadAsync(null, true, ct); }
            catch (RepositoryException e) when (e.Message.Contains("trusted package")) { return; }
            throw new Exception("Tampered package accepted: " + name);
        }

        // Recreate the Windows output of da58652 for the mobile, offers-off
        // fixture. Its compiled literals used CRLF, and the appended sections
        // used explicit LF escapes. Git stored these mixed endings verbatim.
        var windows = archive.Files(original, marker).ToDictionary();
        string Text(string path) => Encoding.UTF8.GetString(windows[path]);
        void SetText(string path, string value) => windows[path] = Encoding.UTF8.GetBytes(value);
        void ConvertPrefix(string path, string suffix)
        {
            var value = Text(path);
            var end = value.IndexOf(suffix, StringComparison.Ordinal);
            Check(end >= 0, "legacy Windows fixture suffix in " + path);
            SetText(path, value[..end].ReplaceLineEndings("\r\n") + value[end..]);
        }
        ConvertPrefix(".gitignore", "*.ogg.import\n");
        ConvertPrefix("README.md", "\n## Sound\n");
        SetText("game.json", Text("game.json").ReplaceLineEndings("\r\n"));
        SetText("test.sh", Text("test.sh").ReplaceLineEndings("\r\n"));
        SetText(SoundBank.Manifest, Text(SoundBank.Manifest).ReplaceLineEndings("\r\n"));
        var windowsLock = JsonNode.Parse(windows["components.lock.json"])!;
        windowsLock["sha256"]![SoundBank.Manifest] = Digest(windows[SoundBank.Manifest]);
        windows["components.lock.json"] = JsonSerializer.SerializeToUtf8Bytes(windowsLock,
            new JsonSerializerOptions { WriteIndented = true, NewLine = "\r\n" });
        var windowsRemote = await Seed("windows", windows);
        var windowsHistory = new GitHistory(git, archive, marker, scratch.CreateSubdirectory("verify-windows").FullName);
        await windowsHistory.OpenAsync(windowsRemote, false, ct);
        var windowsVersion = (await windowsHistory.ReadAsync(null, true, ct)).Single().Version;
        Check(windowsVersion == (original with { Manifest = original.Manifest.ReplaceLineEndings("\r\n") }),
            "restore a legacy Windows game with its exact manifest");
        SetText("README.md", Text("README.md") + "Edited instructions\n");
        await Reject("windows-edited", windows);

        var current = archive.Files(original, marker).ToDictionary();
        var key = current.Keys.First(SoundBank.IsClip);
        current[key] = [.. current[key], 1];
        await Reject("changed-audio", current);
        var forged = JsonNode.Parse(current["components.lock.json"])!;
        forged["sha256"]![key] = Digest(current[key]);
        current["components.lock.json"] = JsonSerializer.SerializeToUtf8Bytes(forged, new JsonSerializerOptions { WriteIndented = true });
        await Reject("forged-pin", current);
        var old = archive.Files(original, marker, legacyStage: true);
        var mixed = old.ToDictionary();
        mixed.Add(key, current[key]);
        await Reject("silent-with-extra-file", mixed);
        var remote = await Seed("silent", old);
        Check(await service.RestoreAsync(remote.Url, ct) == original.GameId, "restore a silent game");
        var oldHead = (await service.StatusAsync(original.GameId))!.LatestCommit;
        var next = Fixture(original.GameId, true) with { Id = "with-sound", ParentId = original.Id, Created = DateTimeOffset.UtcNow };
        await new SqliteGameLibrary(Path.Combine(scratch.FullName, "restored.sqlite3")).SaveVersionAsync(next);
        await service.SyncAsync(original.GameId, ct);
        Check((await git.RunAsync(github.PathFor(remote), ct, "rev-parse", "main^")).Trim() == oldHead,
            "first sound revision preserves the silent parent");
    }
}
