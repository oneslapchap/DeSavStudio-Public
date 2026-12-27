using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;

// Independent fixtures use read-only Git objects from the Studio's own
// reviewed history. The application never needs that history or runs a
// historical Studio binary. Synthetic game repositories are local only.
internal static class HistoricalPrototypeTests
{
    private static readonly string[] Commits =
    [
        "564c269ba3bd4e75ec65e97c8be244ef23660307",
        "276da12a9737eb9faa0542fda1527cb845ed0919",
        "cd9b776112fd23b2b5b0eeaa0a5bb7fd87e10f15",
        "b5beaeacd46e2f914b391fed662ae3e623b4e46d",
        "ead804ade1ee78b546eeb2f1e89cc0b97e8eb052",
        "69c4722153f27f2a291c0f631030f7e3f9205d8c",
        "06eececb1f5efa8b194f9729c4c6d68f1fe70b70",
        "5de1f760b8501aa551830343023a8113c3863818",
        "ce925b981e9d3a543ede81aae1685d1fc4e204e7",
        "014ebe0b1d8deeb77301ff007382a06ea62566d7",
        "e883c34596b1c2f87b97bc1a905632ae7448e206",
        "ca5448edb9d3a637861566ea46e2aacc2a765df6",
        "30452d377a0b6ef65547e048325773c65e40344b",
        "af7c139808b3435e726907200097aeccffefa7e1",
        "2277857c113baf071102d66a898773598cb57908",
        "988e108296f31e62f07488e3175db1efa1f63e5f",
        "bb84c5864215a9d33ed0e131e1e035a6700a73f3",
        "b6d76876790e6e8ce1691785ea51ad3efaeb1b30",
        "3cd551b19e6bfba5e3ea6090dc09363784419eb0",
        "8c936912e1687656e55420e3a6972df522704dfd",
        "64905b305282e0105b0c92d43fbeea9e9b4749db",
        "c2dd21b9e57bac2de5d9926b4d89691aee1db1e2",
        "2b75c3276ae122c749370b2b1897c83e38e4fdb6",
        "9c78f3f8befcb6485a2e9ed641dbf5579ec61eef",
        "3207edf8cb2b2f022865665a75ed85cf29ddbe0d",
    ];

    private const string LockPath = "components.lock.json";
    private const string Main = "games/prototype/main.gd";
    private const int SoundRelease = 11;
    private const int FlightRelease = 12;
    private const int ReefRelease = 13;
    private const int CourseRelease = 14;
    private const int PricingRelease = 18;
    private const int PlatformRelease = 19;
    private const int VisualPolishRelease = 20;
    private const string HarvestCamera = "Swim through the reef with WASD, arrows or a drag. Follow the glowing fish to the pearls. " +
        "Tap Pulse or use Space near pearls and jellyfish. C changes the camera. L steadies the view.";
    private const string SwitchCamera = "Run across rooftops. Steer with a drag or A and D. W and S adjust speed. " +
        "Swipe up or press Space at the gold arrows to jump. Jump again to kick off a red wall. C changes the camera. L steadies the view.";
    private const string IslandControls = "Move with the arrows or drag. Use Space or the action button. " +
        "Dive at the pearls in the water. Press F for flight.";
    private const string IslandCamera = "Move with the arrows or drag. Use Space or the action button. " +
        "Press C or tap the camera to survey the islands. L reduces camera motion. Dive at the pearls in the water. Press F for flight.";
    private const string GlideControls = "Tap or press Space to rise. Time your flight through the gaps.";
    private const string GlideCamera = "Drag or use WASD and the arrows to bank and climb. Dive to build speed. " +
        "Ride rising air, dodge red spires and aim through the center of the gold rings. C changes the camera. L steadies the view.";
    private const string HarvestControls = "Steer with the arrows or pointer to gather treasures and avoid hazards.";
    private const string SwitchControls = "Change lanes to slip past obstacles. Use the arrows or tap.";
    private const string LegacySail = "Turn with the arrows and hold Up or Space to trim the sail. Or hold a point to steer toward it. Round the buoys.";
    private static readonly JsonSerializerOptions Indent = new() { WriteIndented = true, NewLine = "\n" };

    private static void Check(bool success, string condition)
    {
        if (!success) throw new Exception($"Historical runtime test failed: {condition}");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task MustReject(Task<HistoricalRuntime> read, string message)
    {
        try { await read; }
        catch (RepositoryException) { return; }
        throw new Exception(message);
    }

    private static PrototypeGame Sail(string id, int edition) =>
        new(1, id, 42, "3d", edition, new PrototypeDesign("Citrine Bay", "Sailing", "Cross the line in a fresh breeze.",
            "sail", "reef", "ship", "gusts", 2, 4, "#ffe178", "focus", ["combo", "battery"], Surface: "water"));

    private static GameVersion Version(PrototypeGame game, string? parent = null) =>
        new($"bay-{game.Edition}", game.GameId, game.Design.Title, game.ToJson(), parent,
            DateTimeOffset.UnixEpoch.AddDays(20000 + game.Edition));

    private static PrototypeGame Islands(string id, int edition)
    {
        var game = Sail(id, edition);
        return game with { Design = game.Design with { Mechanic = "expedition", Activities = ["run", "sail", "swim", "fly"] } };
    }

    internal static void PrintCurrentPin(string root)
    {
        var package = new StandalonePackage(root);
        var files = package.Build(Version(Sail(HistoricalRuntime.CanonicalId, 0)));
        Console.WriteLine($"CURRENT_PROTOTYPE_LOCK_SHA256 {Hash(files[LockPath])}");
    }

    private static IEnumerable<GameVersion> Stages(string original, bool pricing = false)
    {
        string[] models = pricing
            ? [GameOffers.Off, "rewarded", GameOffers.RemoveAds, GameOffers.Paid]
            : [GameOffers.Off, "rewarded"];
        foreach (var id in ArcadeSpecs.Titles.Prepend(original))
        foreach (var model in models)
        {
            var fixture = SoundBankTests.Fixture(id, false);
            var v = fixture with { Manifest = GameOffers.Apply(fixture.Manifest, model) };
            yield return v;
            if (id == "tidal-post")
                yield return v with { Manifest = ArcadeSpecs.ChangeTidalInputVersion(v.Manifest, "1.1.0") };
        }
    }

    internal static void PrintStagePins(string root)
    {
        var package = new StandalonePackage(root);
        foreach (var v in Stages(HistoricalRuntime.OriginalId))
        {
            var input = JsonNode.Parse(v.Manifest)?["components"]?["arcade-input"]?.GetValue<string>();
            var variant = input == null ? "" : $" input={input}";
            Console.WriteLine($"STAGE_LOCK_SHA256 {v.GameId} offers={GameOffers.Read(v.Manifest)}{variant} {Hash(package.Build(v)[LockPath])}");
        }
    }

    // Print reviewable initializer entries only. This command never reads a
    // game checkout, modifies the catalog or authorizes a new runtime.
    internal static void PrintReleasePins(string root, string release)
    {
        if (release.Length is < 1 or > 40 || !char.IsAsciiLetterUpper(release[0]) || !release.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Use an identifier beginning with a capital letter.");
        var package = new StandalonePackage(root);
        var printed = new HashSet<string>();
        void Print(GameVersion game, string label)
        {
            var pin = Hash(package.Build(game)[LockPath]);
            if (printed.Add(pin)) Console.WriteLine($"        [\"{pin}\"] = Release.{release}, // {label}");
        }
        void PrintModels(GameVersion game, string label)
        {
            Print(game, $"{label} offers={GameOffers.Read(game.Manifest)}");
            if (GameOffers.Read(game.Manifest) != GameOffers.Off) return;
            foreach (var model in new[] { GameOffers.RemoveAds, GameOffers.Paid })
                Print(game with { Manifest = GameOffers.Apply(game.Manifest, model) }, $"{label} offers={model}");
        }
        Console.WriteLine("// Approved");
        PrintModels(Version(Sail(HistoricalRuntime.CanonicalId, 0)), "prototype");
        Console.WriteLine("// ApprovedStages");
        foreach (var v in Stages(HistoricalRuntime.OriginalId))
        {
            var input = JsonNode.Parse(v.Manifest)?["components"]?["arcade-input"]?.GetValue<string>();
            var label = OriginalGame.IsId(v.GameId) ? "original" : v.GameId;
            PrintModels(v, label + (input is null ? "" : $" input={input}"));
        }
    }

    private static async Task CheckStages(string root, string history, DirectoryInfo scratch,
        FixtureGitHub github, GameArchive archive, CancellationToken ct)
    {
        var versions = Stages($"original-{Guid.NewGuid():N}-3", pricing: true).ToArray();
        var git = github.Git;
        var paths = versions.SelectMany(v => archive.Files(v, null).Keys).Distinct()
            .Where(p => p == "project.godot" || p.EndsWith(".gd") || p.EndsWith(".tscn") ||
                        p.StartsWith(SoundBank.Folder, StringComparison.Ordinal)).ToArray();
        var releases = new List<(GameArchive Archive, int Index)>();
        // Every reviewed release with sound contributes its own stage locks.
        // Binary assets must pass both the current and historical bank checks.
        for (int i = SoundRelease; i < Commits.Length; i++)
        {
            var commit = Commits[i];
            var old = scratch.CreateSubdirectory("stages-" + commit).FullName;
            foreach (var path in paths)
            {
                if (i < PricingRelease && path is "shared/ad_free.gd" or "shared/player_saves.gd") continue;
                var target = Path.Combine(old, "game", path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (SoundBank.IsClip(path))
                    File.Copy(Path.Combine(root, "game", path), target);
                else
                    File.WriteAllText(target, await git.RunAsync(history, ct, "show", $"{commit}:game/{path}"));
            }
            releases.Add((new GameArchive(new StandalonePackage(old)), i));
        }
        var db = Path.Combine(scratch.FullName, "stage-history.sqlite3");
        var service = new GameRepositoryService(root, db, true, GameRepositoryService.DefaultPattern, github, git);
        var expected = new HashSet<GameVersion>();
        var locks = new HashSet<string>();
        var variants = new HashSet<(string Pin, string Model)>();
        foreach (var group in versions.GroupBy(v => v.GameId))
        {
            var marker = GameArchive.Prefix(group.Key) + Guid.NewGuid().ToString("N");
            var repo = await github.CreatePrivateAsync(github.Account, "old-" + group.Key, marker, ct);
            var folder = scratch.CreateSubdirectory(group.Key).FullName;
            await git.RunAsync(folder, ct, "init", "--initial-branch=main");
            string? parent = null;
            foreach (var (reviewed, index) in releases)
            foreach (var stage in group)
            {
                var model = GameOffers.Read(stage.Manifest);
                if (index < PricingRelease && model is GameOffers.Paid or GameOffers.RemoveAds) continue;
                var v = stage with { Id = "stage-" + expected.Count, ParentId = parent };
                var files = reviewed.Files(v, marker);
                var pin = Hash(files[LockPath]);
                if (!variants.Add((pin, model))) continue;
                locks.Add(pin);
                var wrong = model switch
                {
                    GameOffers.RemoveAds => "rewarded",
                    GameOffers.Paid when v.GameId == "lantern-orchard" => GameOffers.Off,
                    GameOffers.Off when v.GameId == "lantern-orchard" => GameOffers.Paid,
                    _ => GameOffers.RemoveAds
                };
                Task<HistoricalRuntime> Read(GameVersion candidate) => HistoricalRuntime.ReadAsync(candidate,
                    Encoding.UTF8.GetString(files[LockPath]), files, p => Task.FromResult(Encoding.UTF8.GetString(files[p])));
                await MustReject(Read(v with { Manifest = GameOffers.Apply(v.Manifest, wrong) }),
                    $"Accepted stage {v.GameId} {model} sources for {wrong}.");
                if (index <= PricingRelease && OriginalGame.IsId(v.GameId))
                foreach (var target in new[] { "web", "desktop" })
                {
                    var original = OriginalGame.Read(v.Manifest) with { Platform = target };
                    var targeted = v with { Manifest = original.ToJson() };
                    await MustReject(Read(targeted), $"Accepted {target} on a historical original game.");
                    Check(!StandalonePackage.SupportsLegacyStage(targeted), "no silent platform fallback");
                    try { archive.Files(targeted, marker, legacyStage: true); throw new Exception("Silent platform package built."); }
                    catch (InvalidDataException) { }
                }
                parent = v.Id;
                expected.Add(v);
                GameArchive.Write(folder, files);
                await git.RunAsync(folder, ct, "read-tree", "--empty");
                await git.RunAsync(folder, ct, ["add", "--", .. files.Keys]);
                await git.CommitAsync(folder, v.Id, v.Created, ct);
            }
            await git.RunAsync(folder, ct, "push", github.PathFor(repo), "refs/heads/main:refs/heads/main");
            Check(await service.RestoreAsync(repo.Url, ct) == group.Key, "stage import " + group.Key);
        }
        Check(locks.Count >= 43 && expected.Count >= 48 &&
            expected.SetEquals((await new SqliteGameLibrary(db).ReadAsync()).Versions),
            "all stage variants restored");
        Console.WriteLine($"HISTORICAL_STAGES_PASS locks={locks.Count} variants={expected.Count} clone build play offers input_versions");
    }

    private static void CheckPlatformControls(GameArchive archive, string id)
    {
        var stage = SoundBankTests.Fixture(HistoricalRuntime.OriginalId, false);
        var original = OriginalGame.Read(stage.Manifest);
        var expedition = Islands(id, 1) with { PreviousCourses = [PrototypeCourse.Capture(Islands(id, 0) with { Seed = 220 })] };
        string Instructions(GameVersion version) => Encoding.UTF8.GetString(archive.Files(version, null)["README.md"]);
        foreach (var target in new[] { GamePlatform.Web, GamePlatform.Desktop })
        {
            var label = GamePlatform.Label(target);
            var board = Instructions(stage with { Manifest = (original with { Platform = target }).ToJson() });
            Check(board.Contains(label) && board.Contains("WASD") && board.Contains("click the board"), "targeted board controls");
            var demo = Instructions(Version(expedition with { Platform = target }));
            var web = target == GamePlatform.Web;
            Check(demo.Contains(label) && demo.Contains(web ? "Press J to start." : "Press Space to start.") &&
                demo.Contains(web ? "Press G for flight." : "Press F for flight.") &&
                demo.Contains(web ? "Press T or tap" : "Press Tab or tap"), "targeted action controls");
        }
    }

    internal static async Task RunAsync(string root, string studioHistory, DirectoryInfo scratch, CancellationToken ct)
    {
        var id = $"prototype-{Guid.NewGuid():N}-2";
        // Force even the latest catalog entry down the historical path when
        // testing on the same release. The simulated successor is disposable.
        var successor = scratch.CreateSubdirectory("successor").FullName;
        var package = new StandalonePackage(root);
        var games = Stages(HistoricalRuntime.OriginalId, pricing: true).Prepend(Version(Sail(id, 0)));
        foreach (var path in games.SelectMany(v => package.Build(v).Keys)
            .Where(p => p == "project.godot" || p.EndsWith(".gd") || p.EndsWith(".tscn") ||
                        p.StartsWith("shared/sounds/", StringComparison.Ordinal)).Distinct())
        {
            var destination = Path.Combine(successor, "game", path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(root, "game", path), destination);
        }
        File.AppendAllText(Path.Combine(successor, "game", Main), "\n# Successor fixture\n");
        File.AppendAllText(Path.Combine(successor, "game", SoundBank.Script), "\n# New sound controller\n");
        File.AppendAllText(Path.Combine(successor, "game", SoundBank.Manifest), "\n");
        root = successor;
        var marker = GameArchive.Prefix(id) + Guid.NewGuid().ToString("N");
        var github = new FixtureGitHub(scratch.FullName);
        var git = github.Git;
        var archive = new GameArchive(new StandalonePackage(root));
        CheckPlatformControls(archive, id);
        await CheckStages(root, studioHistory, scratch, github, archive, ct);
        var origin = await github.CreatePrivateAsync(github.Account, "old-city", marker, ct);
        var folder = scratch.CreateSubdirectory("historical packages").FullName;
        await git.RunAsync(folder, ct, "init", "--initial-branch=main");
        var versions = new List<GameVersion>();
        Dictionary<string, byte[]>? last = null, previous = null;
        for (int i = 0; i < Commits.Length; i++)
        foreach (var model in i >= PricingRelease
            ? new[] { GameOffers.Off, GameOffers.Paid, GameOffers.RemoveAds }
            : new[] { GameOffers.Off })
        {
            var game = Sail(id, versions.Count);
            if (model != GameOffers.Off) game = game with { Design = game.Design with { Monetization = model } };
            if (i == 7) game = game with
            {
                Design = game.Design with { Mechanic = "glide", Avatar = "bird" },
                Mesh = new AvatarMesh([-400, 0, 0, 400, 0, 0, 0, 460, 0], [0, 1, 2])
            };
            if (i == 8) game = game with { Design = game.Design with { Monetization = "rewarded" } };
            if (i == SoundRelease) game = Islands(id, i);
            if (i == FlightRelease) game = game with { Design = game.Design with { Mechanic = "glide", Avatar = "bird" } };
            if (i == ReefRelease) game = game with { Design = game.Design with { Mechanic = "harvest", Avatar = "bot" } };
            if (i >= CourseRelease) game = game with
            {
                PreviousCourses = [PrototypeCourse.Capture(Sail(id, i - 1) with { Seed = 7713 })]
            };
            if (i >= PlatformRelease) game = game with { Platform = GamePlatform.Web };
            if (i >= VisualPolishRelease) game = game with { Design = game.Design with { VisualDetail = 3 } };
            var v = Version(game, versions.LastOrDefault()?.Id);
            versions.Add(v);
            last = await OldPackage(git, studioHistory, i, game, archive.Files(v, marker), ct);
            if (i == SoundRelease) previous = last;
            if (i >= 8)
            {
                var current = archive.Files(v, marker).ToDictionary();
                Task<HistoricalRuntime> Read(GameVersion? candidate = null) => HistoricalRuntime.ReadAsync(candidate ?? v, Encoding.UTF8.GetString(last[LockPath]), current,
                    path => SoundBank.IsClip(path) ? throw new Exception("Binary passed to Git text reader.")
                        : Task.FromResult(Encoding.UTF8.GetString(last[path])));
                var runtime = await Read();
                var polished = game with { Design = game.Design with { VisualDetail = 1 } };
                if (i < VisualPolishRelease)
                    await MustReject(Read(v with { Manifest = polished.ToJson() }), "Accepted graphics data on an older runtime.");
                if (i <= PricingRelease)
                {
                    var tuned = game with { Design = game.Design with { Complexity = 5, Tuning = new PrototypeTuning(Rate: 98) } };
                    await MustReject(Read(v with { Manifest = tuned.ToJson() }), "Accepted tuning on an older runtime.");
                    foreach (var target in new[] { "web", "desktop" })
                        await MustReject(Read(v with { Manifest = (game with { Platform = target }).ToJson() }),
                            $"Accepted {target} on a historical prototype.");
                }
                if (i == CourseRelease || i == PricingRelease)
                {
                    foreach (var wrong in new[] { GameOffers.Paid, GameOffers.RemoveAds })
                    {
                        if (i == PricingRelease && (model == GameOffers.RemoveAds) == (wrong == GameOffers.RemoveAds)) continue;
                        var newer = v with { Manifest = GameOffers.Apply(v.Manifest, wrong) };
                        await MustReject(Read(newer), "Accepted an incompatible store model on a historical runtime.");
                    }
                }
                if (i >= SoundRelease)
                {
                    var clip = current.Keys.First(SoundBank.IsClip);
                    current[clip] = [.. current[clip], 10];
                    try { await Read(); throw new Exception("Accepted mismatched local sound."); }
                    catch (RepositoryException) { }
                    current.Remove(clip);
                    try { await Read(); throw new Exception("Accepted missing local sound."); }
                    catch (RepositoryException) { }
                }
                var island = Islands(id, i);
                Check(runtime.HasSound == (i >= SoundRelease) &&
                    runtime.Controls(island) == (i >= FlightRelease ? IslandCamera : IslandControls) &&
                    runtime.Controls(island with { Dimension = "2d" }) == IslandControls,
                    "the historical camera and action text survives the new controller");
                var glider = game with { PreviousCourses = null, Design = game.Design with { Mechanic = "glide", Avatar = "bird", Activities = null } };
                Check(runtime.Controls(glider) == (i >= FlightRelease ? GlideCamera : GlideControls) &&
                    runtime.Controls(glider with { Dimension = "2d" }) == GlideControls, "historical glide instructions");
                foreach (var (mechanic, legacy, spatial) in new[] { ("harvest", HarvestControls, HarvestCamera), ("switch", SwitchControls, SwitchCamera) })
                {
                    var oldGame = glider with { Design = glider.Design with { Mechanic = mechanic } };
                    var expected = i >= ReefRelease ? spatial : legacy;
                    var packagedControls = i >= PlatformRelease ? expected.Replace("Space", "J", StringComparison.Ordinal) : expected;
                    Check(runtime.Controls(oldGame with { Dimension = "2d" }) == legacy && runtime.Controls(oldGame) == expected &&
                        Encoding.UTF8.GetString(archive.Files(Version(oldGame), marker, runtime)["README.md"]).Contains(packagedControls),
                        $"historical {mechanic} instructions");
                }
                var racer = game with { Design = game.Design with { Mechanic = "race", Features = ["ghost", "rewind"] } };
                var controls = runtime.Controls(racer);
                Check(controls.Contains("Press C or tap the camera") == (i >= 9) && controls.Contains("ghost") &&
                    controls.Contains("Rewind") && !runtime.Controls(racer with { Dimension = "2d" }).Contains("camera"),
                    "dimension-specific historic race controls");
                var duel = game with { Design = game.Design with { Mechanic = "duel" } };
                Check(runtime.Controls(duel).Contains("N reduces camera motion.") == (i >= 10) &&
                    !runtime.Controls(duel with { Dimension = "2d" }).Contains("camera"),
                    "dimension-specific historic duel controls");
            }
            GameArchive.Write(folder, last);
            await git.RunAsync(folder, ct, "read-tree", "--empty");
            await git.RunAsync(folder, ct, ["add", "--", .. last.Keys]);
            await git.CommitAsync(folder, v.Id, v.Created, ct);
        }
        await git.RunAsync(folder, ct, "push", github.PathFor(origin), "refs/heads/main:refs/heads/main");
        var database = Path.Combine(scratch.FullName, "restored.sqlite3");
        var library = new SqliteGameLibrary(database);
        var service = new GameRepositoryService(root, database, true, GameRepositoryService.DefaultPattern, github, git);
        Check(await service.RestoreAsync(origin.Url, ct) == id, "restored game identity");
        Check((await library.ReadAsync()).Versions.ToHashSet().SetEquals(versions), "all historical versions and parents");
        var originalHead = (await service.StatusAsync(id))!.LatestCommit;
        var upgrade = Islands(id, versions.Count);
        var next = Version(upgrade with { Design = upgrade.Design with { VisualDetail = 4 } }, versions.Last().Id);
        await library.SaveVersionAsync(next);
        await service.SyncAsync(id, ct);
        var appended = (await service.StatusAsync(id))!.LatestCommit;
        var bare = github.PathFor(origin);
        Check(appended != originalHead && (await git.RunAsync(bare, ct, "rev-parse", "main^")).Trim() == originalHead,
            "a new runtime appends without changing historical commits");
        Check(await git.RunAsync(bare, ct, "show", "main:" + LockPath) ==
            Encoding.UTF8.GetString(archive.Files(next, marker)[LockPath]), "new commits use the current runtime");
        var third = Path.Combine(scratch.FullName, "mixed.sqlite3");
        await new GameRepositoryService(root, third, true, GameRepositoryService.DefaultPattern, github, git)
            .RestoreAsync(origin.Url, ct);
        Check((await new SqliteGameLibrary(third).ReadAsync()).Versions.ToHashSet().SetEquals(versions.Append(next)),
            "restore across historical and current engines");
        Console.WriteLine($"HISTORICAL_RESTORE_PASS releases={Commits.Length} versions={versions.Count} clone build play append mixed_restore");

        // A single, otherwise valid root prevents an earlier good commit from
        // masking an unexpected Godot invocation during a negative case.
        var first = versions.Last() with { ParentId = null };
        last![GameArchive.Descriptor] = archive.Files(first, marker)[GameArchive.Descriptor];
        await Rejections(archive, scratch, github, marker, last, previous!, ct);
    }

    private static async Task<Dictionary<string, byte[]>> OldPackage(GitCommand git, string root, int index,
        PrototypeGame game, IReadOnlyDictionary<string, byte[]> current, CancellationToken ct)
    {
        var commit = Commits[index];
        var files = current.Where(f => !f.Key.EndsWith(".gd") && !f.Key.EndsWith(".tscn") &&
                                       !f.Key.StartsWith("shared/sounds/", StringComparison.Ordinal)).ToDictionary();
        if (index < SoundRelease)
            files[".gitignore"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files[".gitignore"]).Replace("*.ogg.import\n", ""));
        var paths = (await git.RunAsync(root, ct, "ls-tree", "-r", "--name-only", commit, "--", "game/games/prototype"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(p => p["game/".Length..]).ToList();
        if (index >= 3) paths.Add("shared/player_saves.gd");
        if (index >= 6) paths.Add("shared/offer_preview.gd");
        if (index >= PricingRelease && game.Design.Monetization == GameOffers.RemoveAds) paths.Add("shared/ad_free.gd");
        if (index >= SoundRelease)
        {
            paths.Add(SoundBank.Script);
            paths.Add(SoundBank.Manifest);
        }
        paths.Add("project.godot");
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var text = await git.RunAsync(root, ct, "show", $"{commit}:game/{path}");
            if (path == Main)
                text = text.Replace("var args := OS.get_cmdline_user_args()",
                    "var args := PackedStringArray([\"--spec\", \"res://game.json\"])\n\targs.append_array(OS.get_cmdline_user_args())");
            if (path == "project.godot")
            {
                text = text.Replace("config/name=\"Lantern Orchard\"", $"config/name=\"DeSav {game.GameId}\"")
                    .Replace("res://orchard.tscn", "res://games/prototype/main.tscn");
                if (index >= SoundRelease) text += "\n[autoload]\nGameSound=\"*res://shared/game_sound.gd\"\n";
            }
            files[path] = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"));
            hashes.Add(path, Hash(files[path]));
        }
        if (index >= SoundRelease)
            foreach (var (name, hash) in JsonSerializer.Deserialize<Dictionary<string, string>>(files[SoundBank.Manifest])!)
            {
                var path = SoundBank.Folder + name;
                Check(Hash(current[path]) == hash, "trusted local clip for the reviewed bank");
                files[path] = current[path];
                hashes.Add(path, hash);
            }
        var components = new Dictionary<string, string> { ["prototype"] = "sha256:" + hashes[Main] };
        if (index >= 3)
        {
            components["player_saves"] = "sha256:" + hashes["shared/player_saves.gd"];
            foreach (var key in new[] { "weather", "timeline", "playtester" })
                components[key] = "sha256:" + hashes[$"games/prototype/{key}.gd"];
        }
        files[LockPath] = JsonSerializer.SerializeToUtf8Bytes(
            new { godot = "4.8.stable.official.6b1d9928d", components, sha256 = hashes }, Indent);
        var readme = Encoding.UTF8.GetString(files["README.md"]);
        if (index < SoundRelease)
            readme = readme.Replace(" and `shared/sounds/bank.json`", "").Split("\n## Sound\n", StringSplitOptions.None)[0];
        if (game.Design.Mechanic == "expedition")
            readme = readme.Replace(game.Controls, index >= FlightRelease ? IslandCamera : IslandControls);
        if (game.Design.Mechanic == "glide")
            readme = readme.Replace(game.Controls, index >= FlightRelease ? GlideCamera : GlideControls);
        if (game.Design.Mechanic == "harvest")
            readme = readme.Replace(game.Controls, index >= ReefRelease ? HarvestCamera : HarvestControls);
        if (game.Design.Mechanic == "sail" && index < PlatformRelease)
        {
            var oldControls = index < 9 ? LegacySail :
                "Hold W, Up or Space to sail. Use A and D or the arrows to turn, S to ease off. " +
                "On touch, hold to sail, drag sideways to steer and pull down to slow. Pass between the lit buoys. " +
                "Press C or tap the camera to change view. Use L or Reduce motion in the pause menu to steady the camera and disable lightning.";
            readme = readme.Replace(game.Controls, oldControls);
        }
        if (index < 2) readme = readme.Replace(game.SaveDescription, "Scores and discoveries stay on your device.");
        files["README.md"] = Encoding.UTF8.GetBytes(readme);
        return files;
    }

    private static async Task Rejections(GameArchive archive, DirectoryInfo scratch, FixtureGitHub github,
        string marker, Dictionary<string, byte[]> valid, Dictionary<string, byte[]> previous, CancellationToken ct)
    {
        var git = github.Git;
        var sentinel = Path.Combine(scratch.FullName, "godot-started");
        var probe = Path.Combine(scratch.FullName, "record-godot");
        await File.WriteAllTextAsync(probe, "#!/bin/sh\ntouch \"$(dirname \"$0\")/godot-started\"\nexit 9\n", ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(probe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var engine = Environment.GetEnvironmentVariable("DESAV_GODOT");
        try
        {
            Environment.SetEnvironmentVariable("DESAV_GODOT", probe);
            async Task Reject(string name, Action<Dictionary<string, byte[]>> change)
            {
                var files = new Dictionary<string, byte[]>(valid);
                change(files);
                var path = scratch.CreateSubdirectory(name).FullName;
                await git.RunAsync(path, ct, "init", "--initial-branch=main");
                GameArchive.Write(path, files);
                await git.RunAsync(path, ct, ["add", "--", .. files.Keys]);
                if (name == "executable") await git.RunAsync(path, ct, "update-index", "--chmod=+x", "--", Main);
                if (name == "link")
                {
                    var blob = (await git.RunAsync(path, ct, "rev-parse", ":" + Main)).Trim();
                    await git.RunAsync(path, ct, "update-index", "--cacheinfo", $"120000,{blob},{Main}");
                }
                await git.CommitAsync(path, "fixture", DateTimeOffset.UtcNow, ct);
                var remote = await github.CreatePrivateAsync(github.Account, name, marker, ct);
                await git.RunAsync(path, ct, "push", github.PathFor(remote), "refs/heads/main:refs/heads/main");
                var history = new GitHistory(git, archive, marker, scratch.CreateSubdirectory("read-" + name).FullName);
                await history.OpenAsync(remote, false, ct);
                try { await history.ReadAsync(null, true, ct); }
                catch (RepositoryException e) when (e.Message.Contains("trusted package") || e.Message.Contains("credential"))
                {
                    Check(!File.Exists(sentinel), name + " ran Godot");
                    return;
                }
                throw new Exception($"Accepted an invalid historical game: {name}");
            }
            await Reject("link", _ => {});
            await Reject("executable", _ => {});
            await Reject("extra", f => f.Add("unapproved.gd", "extends Node"u8.ToArray()));
            await Reject("readme", f => f["README.md"] = "untrusted notes"u8.ToArray());
            await Reject("script", f => f[Main] = [.. f[Main], 10]);
            await Reject("controller", f => f[SoundBank.Script] = [.. f[SoundBank.Script], 10]);
            await Reject("audio", f =>
            {
                var clip = f.Keys.First(SoundBank.IsClip);
                f[clip] = [.. f[clip], 10];
            });
            await Reject("forged-bank", f =>
            {
                var clip = f.Keys.First(SoundBank.IsClip);
                var changed = JsonNode.Parse(f[LockPath])!;
                var bank = JsonNode.Parse(f[SoundBank.Manifest])!;
                f[clip] = [.. f[clip], 10];
                bank[Path.GetFileName(clip)] = Hash(f[clip]);
                f[SoundBank.Manifest] = JsonSerializer.SerializeToUtf8Bytes(bank, Indent);
                changed["sha256"]![clip] = Hash(f[clip]);
                changed["sha256"]![SoundBank.Manifest] = Hash(f[SoundBank.Manifest]);
                f[LockPath] = JsonSerializer.SerializeToUtf8Bytes(changed, Indent);
            });
            await Reject("replaced-controller", f =>
            {
                var changed = JsonNode.Parse(f[LockPath])!;
                f[SoundBank.Script] = [.. f[SoundBank.Script], 10];
                changed["sha256"]![SoundBank.Script] = Hash(f[SoundBank.Script]);
                f[LockPath] = JsonSerializer.SerializeToUtf8Bytes(changed, Indent);
            });
            await Reject("mixed-controller", f =>
            {
                var changed = JsonNode.Parse(f[LockPath])!;
                f[SoundBank.Script] = previous[SoundBank.Script];
                changed["sha256"]![SoundBank.Script] = Hash(f[SoundBank.Script]);
                f[LockPath] = JsonSerializer.SerializeToUtf8Bytes(changed, Indent);
            });
            await Reject("mixed", f =>
            {
                var changed = JsonNode.Parse(f[LockPath])!;
                var old = JsonNode.Parse(previous[LockPath])!;
                changed["components"]!["prototype"] = old["components"]!["prototype"]!.DeepClone();
                changed["sha256"]![Main] = old["sha256"]![Main]!.DeepClone();
                f[Main] = previous[Main];
                f[LockPath] = JsonSerializer.SerializeToUtf8Bytes(changed, Indent);
            });
            await Reject("forged", f =>
            {
                var changed = JsonNode.Parse(f[LockPath])!;
                f["project.godot"] = [.. f["project.godot"], .. "\n[autoload]\nExtra=\"*res://games/prototype/view.gd\"\n"u8];
                changed["sha256"]!["project.godot"] = Hash(f["project.godot"]);
                f[LockPath] = JsonSerializer.SerializeToUtf8Bytes(changed, Indent);
            });
            await Reject("credential", f =>
            {
                var descriptor = JsonNode.Parse(f[GameArchive.Descriptor])!;
                descriptor["Name"] = "gh" + "p_" + new string('x', 30);
                f[GameArchive.Descriptor] = JsonSerializer.SerializeToUtf8Bytes(descriptor);
            });
        }
        finally { Environment.SetEnvironmentVariable("DESAV_GODOT", engine); }
        Console.WriteLine("HISTORICAL_REJECTIONS_PASS link mode extra docs script mixed forged audio controller credential before_engine");
    }
}
