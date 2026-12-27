using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

/// <summary>Build a self-contained Godot project from trusted runtime files and one data-only manifest.</summary>
public sealed class StandalonePackage(string projectRoot)
{
    private const string StageOffers = "StageOffers=\"*res://shared/stage_offers.gd\"\n";
    public const string OfferAutoload = "\n[autoload]\n" + StageOffers;
    public const string SoundAutoload = "\n[autoload]\nGameSound=\"*res://shared/game_sound.gd\"\n";
    public const string SoundAndOfferAutoload = SoundAutoload + StageOffers;
    private const string OrchardModels = "[\"interstitial\", \"upgrade\", \"rewarded\", \"skip\"]";
    private const string StoreModels = "[\"interstitial\", \"upgrade\", \"rewarded\", \"skip\", \"adfree\", \"paid\"]";
    private static bool HasOfferUi(string model) => model is not (GameOffers.Off or GameOffers.Paid);

    internal static bool ValidAutoload(string config, IReadOnlyDictionary<string, byte[]> files)
    {
        if (files.ContainsKey("studio_replay.gd") || !files.ContainsKey(SoundBank.Script) ||
            !files.ContainsKey(SoundBank.Manifest) || !files.Keys.Any(SoundBank.IsClip) ||
            files.ContainsKey("shared/ad_free.gd") && !files.ContainsKey("shared/player_saves.gd")) return false;
        return ValidAutoload(config, files.ContainsKey("shared/stage_offers.gd"));
    }

    private static bool ValidAutoload(string config, bool stageOffers)
    {
        var allowed = stageOffers ? SoundAndOfferAutoload : SoundAutoload;
        return config.EndsWith(allowed, StringComparison.Ordinal) &&
            !Regex.IsMatch(config[..^allowed.Length], @"\[\s*autoload\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private const string Engine = "4.8.stable.official.6b1d9928d";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public IReadOnlyDictionary<string, byte[]> Build(GameVersion version) => Build(version, null);

    // OriginalGame.Read also checks that all previous levels share this target.
    internal static bool HasOriginalPlatform(GameVersion version) =>
        OriginalGame.IsId(version.GameId) && OriginalGame.Read(version.Manifest).Platform is not null;

    internal static bool SupportsLegacyStage(GameVersion version) =>
        !PrototypeGame.IsId(version.GameId) && GameOffers.Read(version.Manifest) is not (GameOffers.Paid or GameOffers.RemoveAds)
        && !HasOriginalPlatform(version);

    internal IReadOnlyDictionary<string, byte[]> Build(GameVersion version, HistoricalRuntime? historical, bool legacyStage = false, string templateNewLine = "\n")
    {
        var (id, json) = ArcadeSpecs.Validate(version.Manifest);
        if (id != version.GameId) throw new InvalidDataException("Game identity differs from its manifest.");
        var scene = Scene(id);
        var model = GameOffers.Read(json);
        if (legacyStage && (historical is not null || !SupportsLegacyStage(version)) ||
            historical is not null && historical.GameId != id)
            throw new InvalidDataException("This historical runtime does not match the game.");
        var sound = historical?.HasSound ?? !legacyStage;
        var main = scene == "lantern-orchard" ? "orchard" : $"games/{scene}/main";
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var offers = HasOfferUi(model);
        foreach (var path in historical?.Sources.Keys ?? Sources(scene, model))
        {
            if (historical is not null)
            {
                files.Add(path, historical.Sources[path]);
                continue;
            }
            var text = ReadSource(Path.Combine(projectRoot, "game"), path);
            if (legacyStage && scene == "original") text = SilentOriginal(path, text);
            if (path == "project.godot")
            {
                text = ReplaceRequired(text, "config/name=\"Lantern Orchard\"", $"config/name=\"DeSav {id}\"");
                text = ReplaceRequired(text, "res://orchard.tscn", $"res://{main}.tscn");
                var stageOffers = offers && scene != "prototype";
                if (sound) text += stageOffers ? SoundAndOfferAutoload : SoundAutoload;
                else if (stageOffers) text += OfferAutoload;
            }
            if (path == main + ".gd")
            {
                // Both editor Play and the headless test use the packaged data, including after a scene reload.
                text = ReplaceRequired(text, "var args := OS.get_cmdline_user_args()",
                    "var args := PackedStringArray([\"--spec\", \"res://game.json\"])\n\targs.append_array(OS.get_cmdline_user_args())");
            }
            if (path is "shared/arcade.gd" or "orchard_spec.gd")
            {
                text = ReplaceRequired(text,
                    "if not path.is_absolute_path() or path.begins_with(\"res://\") or path.begins_with(\"user://\"):",
                    "if path != \"res://game.json\":");
                if (path == "orchard_spec.gd")
                    text = ReplaceRequired(text, "res://mobile/lantern-orchard.json", "res://game.json");
            }
            // Preserve the exact stage sources from earlier releases, including
            // the silent packages. Only Remove Ads loads its save helper.
            if (model != GameOffers.RemoveAds && path == "shared/stage_offers.gd")
                text = WithoutStorePreview(text);
            if (model is not (GameOffers.RemoveAds or GameOffers.Paid) && path == "orchard_spec.gd")
                text = text.Replace(StoreModels, OrchardModels, StringComparison.Ordinal);
            if (!offers && path == "shared/campaign.gd")
                text = ReplaceRequired(text, "\tvar offers = scene.get_node_or_null(\"/root/StageOffers\")\n\tif offers:\n\t\toffers.prepare_practice(layer)\n", "");
            if (model == GameOffers.Off && path == "orchard_spec.gd")
            {
                text = ReplaceRequired(text, $"\tif spec.has(\"monetization\") and spec.monetization not in {OrchardModels}:\n\t\treturn {{}}\n", "");
                text = ReplaceRequired(text, " + int(spec.has(\"monetization\"))", "");
            }
            files.Add(path, Utf8.GetBytes(text));
        }
        if (sound)
        {
            if (historical is null)
                foreach (var (path, bytes) in SoundBank.Read(Path.Combine(projectRoot, "game")))
                    files.Add(path, bytes);
            if (files.ContainsKey("shared/stage_offers.gd") != (offers && scene != "prototype") ||
                files.ContainsKey("shared/ad_free.gd") != (model == GameOffers.RemoveAds) ||
                !ValidAutoload(Utf8.GetString(files["project.godot"]), files))
                throw new InvalidDataException("Unexpected standalone autoload settings.");
        }

        using var manifest = JsonDocument.Parse(json);
        var hashes = files.ToDictionary(file => file.Key, file => Convert.ToHexStringLower(SHA256.HashData(file.Value)));
        var components = manifest.RootElement.TryGetProperty("components", out var pins)
            ? pins : historical is { SinglePin: true }
                ? JsonSerializer.SerializeToElement(new { prototype = $"sha256:{hashes[main + ".gd"]}" })
                : scene == "prototype"
                ? JsonSerializer.SerializeToElement(new
                {
                    prototype = $"sha256:{hashes[main + ".gd"]}",
                    player_saves = $"sha256:{hashes["shared/player_saves.gd"]}",
                    weather = $"sha256:{hashes["games/prototype/weather.gd"]}",
                    timeline = $"sha256:{hashes["games/prototype/timeline.gd"]}",
                    playtester = $"sha256:{hashes["games/prototype/playtester.gd"]}"
                })
                : JsonSerializer.SerializeToElement(new { original = $"sha256:{hashes[main + ".gd"]}" });
        files.Add("components.lock.json", JsonSerializer.SerializeToUtf8Bytes(
            new { godot = Engine, components, sha256 = hashes }, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }));
        files.Add("game.json", Utf8.GetBytes(json.Replace("\r\n", "\n", StringComparison.Ordinal)));
        string Template(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", templateNewLine, StringComparison.Ordinal);
        files.Add(".gitignore", Utf8.GetBytes(Template("""
            .godot/
            *.uid
            .DS_Store
            *.log
            .env
            .env.*
            *.key
            *.pem
            *.p12
            *.jks
            *.keystore
            *.mobileprovision
            export_credentials.cfg
            builds/
            *.pck

            """)));
        if (sound) files[".gitignore"] = [.. files[".gitignore"], .. "*.ogg.import\n"u8];
        var levels = GameCampaign.Count(json);
        var campaignCheck = levels > 1 ? $"grep -q '^CAMPAIGN_PASS .* levels={levels} ' \"$log\"" : "";
        files.Add("test.sh", Utf8.GetBytes(Template($$"""
            #!/bin/sh
            set -eu
            cd "$(dirname "$0")"
            godot=${DESAV_GODOT:-godot}
            [ "$("$godot" --version)" = "{{Engine}}" ] || { echo "Install Godot {{Engine}}" >&2; exit 1; }
            "$godot" --headless --path . --import
            log=$(mktemp)
            trap 'rm -f "$log"' EXIT
            "$godot" --headless --path . --quit-after 1200 --log-file "$log" -- --self-test
            if grep -q '^SCRIPT ERROR:' "$log"; then exit 1; fi
            grep -q '^{{PassMarker(id, json)}}' "$log"
            {{campaignCheck}}

            """)));
        files.Add("README.md", Utf8.GetBytes(Template($$"""
            # Standalone Godot game

            This checkout includes the game, its procedural assets and gameplay tests.
            Install Godot 4.8 Standard (`{{Engine}}`). No Studio checkout, .NET SDK, plug-ins or downloaded assets are required.

            ## Build, test and play

            Open `project.godot` in Godot and press F5 to play. To build the import cache and run the headless
            gameplay test from this directory, use the commands below. On macOS, set
            `export DESAV_GODOT=/Applications/Godot.app/Contents/MacOS/Godot` first if Godot is outside your PATH.

            ```sh
            sh test.sh
            "${DESAV_GODOT:-godot}" --path .
            ```

            {CONTROLS}
            {{(levels > 1 ? "Win each level to unlock the next. Press L for the map and E for your power." : "")}}

            ## Reproduce this version

            The scene loads `game.json` from this checkout. `components.lock.json` pins the engine, components
            and SHA-256 digests of the included runtime files. Check out the desired commit to replay an older version.
            To export from the editor, install matching export templates and include `game.json`{{(sound ? " and `shared/sounds/bank.json`" : "")}} in the
            non-resource export filter. Write generated packages to `builds/`.

            """).Replace("{CONTROLS}", PlayInstructions(scene, json, historical), StringComparison.Ordinal)));
        if (model == GameOffers.Paid)
            files["README.md"] = Utf8.GetBytes(Utf8.GetString(files["README.md"]) + "\n## Paid download\n\n" +
                GameOffers.Summary(json) + "\n");
        else if (offers)
            files["README.md"] = Utf8.GetBytes(Utf8.GetString(files["README.md"]) + "\n## Test monetization\n\n" +
                GameOffers.Summary(json) + " You can always continue playing for free.\n");
        if (sound)
            files["README.md"] = Utf8.GetBytes(Utf8.GetString(files["README.md"]) + "\n## Sound\n\n" +
                "Press O or choose Sound in the pause menu. Adjust levels with the arrow keys or touch sliders. Press M to mute.\n");
        return files;
    }

    private static string Scene(string id) => PrototypeGame.IsId(id) ? "prototype" : OriginalGame.IsId(id) ? "original" : id;

    // Reconstruct the original silent templates locally. Require byte identity
    // with the reviewed 3cd551b sources before applying standalone launch edits.
    private static string SilentOriginal(string path, string text)
    {
        var expected = path switch
        {
            "games/original/main.gd" => "e2cbe08f20390117f2f36196ffb6f1451af8da9b8e57bd033c95776c1e0fecad",
            "games/original/board_2d.gd" => "60eeffca7b39c9227a7ac02cd2b08201b218e802949cc7e56555165ae83260d0",
            "games/original/board_3d.gd" => "2020fec2d764904e1360b59d3641d16542d7801656571ffbfb390b6d7b710718",
            _ => null
        };
        if (expected is null) return text;
        var silent = Regex.Replace(text, @"^\t*# BEGIN PLATFORM\n.*?^\t*# END PLATFORM\n", "",
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.NonBacktracking);
        if (Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(silent))) != expected)
            throw new InvalidDataException("Review the original game's silent package template.");
        return silent;
    }

    private static string WithoutStorePreview(string text)
    {
        const string start = "\t# BEGIN STORE PREVIEW\n";
        const string end = "\t# END STORE PREVIEW\n";
        var first = text.IndexOf(start, StringComparison.Ordinal);
        var last = text.IndexOf(end, StringComparison.Ordinal);
        if (first < 0 && last < 0) return text; // Reviewed source before Remove Ads.
        if (first < 0 || last < first || text.LastIndexOf(start, StringComparison.Ordinal) != first ||
            text.LastIndexOf(end, StringComparison.Ordinal) != last)
            throw new InvalidDataException("Review the standalone stage offer template.");
        return text.Remove(first, last + end.Length - first);
    }

    private static IEnumerable<string> Sources(string scene, string model)
    {
        string[] filenames = scene switch
        {
            "lantern-orchard" => ["orchard.tscn", "orchard.gd", "orchard_spec.gd", "orchard_round.gd",
                "orchard_view.gd", "tests/orchard_self_test.gd", "shared/mobile_fit.gd"],
            "prototype" => [.. PrototypeGame.RuntimeFiles],
            "original" => ["main.tscn", "main.gd", "round.gd", "endless.gd", "board_2d.gd",
                "board_3d.gd", "art3d_sculpt.gd", "art3d_familiars.gd"],
            "tidal-post" => ["main.tscn", "main.gd", "routes.gd", "chart.gd", "self_test.gd"],
            "clockwork-rain" => ["main.tscn", "main.gd", "round.gd", "view.gd", "self_test.gd"],
            "lantern-relay" => ["main.tscn", "main.gd", "round.gd", "view.gd", "replay.gd", "self_test.gd"],
            _ => throw new InvalidDataException("Unsupported game runtime.")
        };
        yield return "project.godot";
        if (model == GameOffers.RemoveAds) yield return "shared/ad_free.gd";
        if (scene == "prototype" || model == GameOffers.RemoveAds) yield return "shared/player_saves.gd";
        if (scene == "prototype")
        {
            yield return "shared/offer_preview.gd";
            foreach (var name in filenames) yield return $"games/prototype/{name}";
            yield break;
        }
        if (HasOfferUi(model)) yield return "shared/stage_offers.gd";
        yield return "shared/campaign.gd";
        yield return "shared/campaign_map.gd";
        yield return "shared/campaign_art.gd";
        if (scene != "original") yield return "shared/arcade.gd";
        foreach (var name in filenames) yield return scene == "lantern-orchard" ? name : $"games/{scene}/{name}";
    }

    internal static string ReadSource(string root, string relative) =>
        File.ReadAllText(SourceFile(root, relative, 1024 * 1024), Utf8).ReplaceLineEndings("\n");

    internal static byte[] ReadBytes(string root, string relative, int limit)
    {
        var path = SourceFile(root, relative, limit);
        if (new FileInfo(path).Length < 1) throw new InvalidDataException("A package source is empty.");
        using var source = File.OpenRead(path);
        if (source.Length < 1 || source.Length > limit)
            throw new InvalidDataException("Unexpected package source size.");
        var bytes = new byte[checked((int)source.Length)];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1) throw new InvalidDataException("Package source changed while reading.");
        return bytes;
    }

    private static string SourceFile(string root, string relative, int maxBytes)
    {
        var path = root;
        foreach (var segment in relative.Split('/').Prepend(""))
        {
            path = Path.Combine(path, segment);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Game sources cannot contain symbolic links.");
        }
        if (new FileInfo(path).Length > maxBytes)
            throw new InvalidDataException("Runtime file exceeds the packaging limit.");
        return path;
    }

    private static string ReplaceRequired(string text, string expected, string replacement)
    {
        if (!text.Contains(expected, StringComparison.Ordinal))
            throw new InvalidDataException("The Godot template changed. Review standalone launch settings.");
        return text.Replace(expected, replacement, StringComparison.Ordinal);
    }

    private static string PlayInstructions(string scene, string json, HistoricalRuntime? historical)
    {
        var controls = scene == "prototype" ? PrototypeControls(json, historical) : Controls(scene);
        var target = GamePlatform.Read(json);
        if (target == GamePlatform.Mobile) return controls;

        var web = target == GamePlatform.Web;
        var heading = $"## {GamePlatform.Label(target)} controls\n\n";
        if (web) heading += "Click inside the game for keyboard focus. ";
        if (scene == "original")
            return heading + "Move with WASD or the arrow keys, or click the board in the direction you want to move. " +
                "Follow the objective on the board. P pauses and R restarts.";

        var start = web ? "Press J to start." : "Press Space to start.";
        if (web)
            controls = controls.Replace("Space", "J", StringComparison.Ordinal)
                .Replace("Press F for flight.", "Press G for flight.", StringComparison.Ordinal)
                .Replace("Tab", "T", StringComparison.Ordinal);
        return heading + start + " Use the left mouse button for taps and drags.\n\n" + controls;
    }

    private static string PrototypeControls(string json, HistoricalRuntime? historical)
    {
        var game = PrototypeGame.Read(json);
        var modes = game.BonusRounds.Count == 0 ? "" : $" Press Tab or tap the round name to change rounds. Extra rounds include {string.Join(", ", game.BonusRounds)}.";
        if (game.Courses.Count > 0)
            modes += $" {game.CourseLabel(game.Courses.Count + 1)} opens first. Press Tab or tap the round name before play to revisit earlier courses.";
        var controls = historical?.Controls(game) ?? game.Controls;
        var saves = historical?.SaveDescription(game) ?? game.SaveDescription;
        return $"{controls} Earn two charges to use {game.PowerName} with E or the power meter. " +
            $"H explains the current rules. P pauses and R restarts.{modes} {saves}";
    }

    private static string Controls(string scene) => scene switch
    {
        "lantern-orchard" => "Select lanterns with 1–3. Wake all three flowers and switch before the shadow catches the moth. Space pauses and R restarts.",
        "tidal-post" => "Drag across connected islands and release to deliver all four parcels before high tide. Space pauses and R restarts.",
        "clockwork-rain" => "Swipe or use arrow keys to turn the gate. Fill both cisterns without wasting drops. Space pauses and R restarts.",
        "lantern-relay" => "Use 1–3 to light lanterns in order. Space waits, B bridges, P pauses and R restarts.",
        _ => "Swipe or use arrow keys to move. Follow the objective on the board. Space pauses and R restarts."
    };

    private static string PassMarker(string id, string json) => Scene(id) switch
    {
        "lantern-orchard" => "SELF_TEST_PASS mouse ",
        "prototype" => $"SELF_TEST_PASS prototype {PrototypeGame.Read(json).Design.Mechanic} {PrototypeGame.Read(json).Dimension}",
        "original" when OriginalGame.Read(json).Endless => "SELF_TEST_PASS original endless ",
        "original" => "SELF_TEST_PASS original keys ",
        _ => $"SELF_TEST_PASS {id} "
    };

    // Call only after the commit and its complete tree have been authenticated by the repository service.
    // Copy from the clone, never from Studio. Import caches and editor-generated files stay disposable.
    public Task VerifyAsync(string checkout, GameVersion version, CancellationToken ct) =>
        VerifyAsync(checkout, version, ct, null);

    internal async Task VerifyAsync(string checkout, GameVersion version, CancellationToken ct,
        HistoricalRuntime? historical, bool legacyStage = false, byte[]? expectedBank = null)
    {
        var (id, json) = ArcadeSpecs.Validate(version.Manifest);
        if (id != version.GameId || ReadSource(checkout, "game.json") != json.ReplaceLineEndings("\n"))
            throw new InvalidDataException("This checkout does not contain the expected game.");
        var scratch = Directory.CreateTempSubdirectory("desav-standalone-");
        try
        {
            var game = Directory.CreateDirectory(Path.Combine(scratch.FullName, "game")).FullName;
            var model = GameOffers.Read(json);
            var sources = historical?.Sources.Keys ?? Sources(Scene(id), model);
            foreach (var path in sources.Append("game.json"))
            {
                ct.ThrowIfCancellationRequested();
                var target = Path.Combine(game, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (historical is not null && path != "game.json")
                {
                    // Copy exact verified bytes, including the archived Ogg
                    // streams and controller, without applying text conversions.
                    var expected = path == SoundBank.Manifest && expectedBank is not null ? expectedBank : historical.Sources[path];
                    var actual = ReadBytes(checkout, path, expected.Length);
                    if (!actual.AsSpan().SequenceEqual(expected))
                        throw new InvalidDataException("A verified game source changed before import.");
                    File.WriteAllBytes(target, actual);
                    continue;
                }
                var text = ReadSource(checkout, path);
                if (path == "project.godot" && !legacyStage &&
                    !ValidAutoload(text, Scene(id) != "prototype" && HasOfferUi(model)))
                    throw new InvalidDataException("A standalone autoload changed before import.");
                File.WriteAllBytes(target, Utf8.GetBytes(text));
            }
            if (historical is null && !legacyStage)
            {
                var sounds = SoundBank.Read(Path.Combine(projectRoot, "game"), checkout, expectedBank);
                GameArchive.Write(game, sounds);
            }
            await RunGodotAsync(scratch.FullName, game, "import", ["--import"], ct);
            var lines = await RunGodotAsync(scratch.FullName, game, "play", ["--quit-after", "1200", "--", "--self-test"], ct);
            var marker = PassMarker(id, json);
            if (!lines.Any(line => line.StartsWith(marker, StringComparison.Ordinal)))
                throw new InvalidDataException("Standalone gameplay verification failed.");
            if (OriginalGame.IsId(id))
            {
                var board = $"BOARD_READY {OriginalGame.Read(json).Dimension ?? "2d"} ";
                if (!lines.Any(line => line.StartsWith(board, StringComparison.Ordinal)))
                    throw new InvalidDataException("The selected game renderer did not start.");
            }
            var levels = GameCampaign.Count(json);
            var campaign = $"CAMPAIGN_PASS {(OriginalGame.IsId(id) ? "puzzle" : id)} levels={levels} ";
            if (levels > 1 && !lines.Any(line => line.StartsWith(campaign, StringComparison.Ordinal)))
                throw new InvalidDataException("Standalone campaign verification failed.");
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task<string[]> RunGodotAsync(string scratch, string game, string stage,
        string[] args, CancellationToken ct)
    {
        const string mac = "/Applications/Godot.app/Contents/MacOS/Godot";
        var godot = Environment.GetEnvironmentVariable("DESAV_GODOT")
            ?? (OperatingSystem.IsMacOS() && File.Exists(mac) ? mac : "godot");
        var log = Path.Combine(scratch, $"{stage}.log");
        var start = new ProcessStartInfo(godot)
        {
            UseShellExecute = false, WorkingDirectory = game,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "USER", "TMPDIR", "LANG", "LC_ALL" })
            start.Environment[key] = Environment.GetEnvironmentVariable(key);
        if (OperatingSystem.IsWindows())
        {
            start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var key in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                start.Environment[key] = scratch;
        }
        start.Environment["HOME"] = scratch;
        start.Environment["DESAV_TEST_MODE"] = "1";
        foreach (var arg in new[] { "--headless", "--path", game, "--log-file", log }.Concat(args))
            start.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new IOException("Godot did not start.");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException("Install Godot 4.8 Standard or configure DESAV_GODOT.", error);
        }
        // Avoid forwarding engine diagnostics, local paths or game data to the dashboard's logs.
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, limit.Token);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"Standalone {stage} timed out.");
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
        if (process.ExitCode != 0 || !File.Exists(log) || new FileInfo(log).Length > 256 * 1024)
            throw new IOException($"Standalone {stage} failed or did not produce a bounded log.");
        var lines = await File.ReadAllLinesAsync(log, ct);
        if (!lines.Any(line => line.StartsWith($"Godot Engine v{Engine} ", StringComparison.Ordinal)))
            throw new IOException($"Install Godot {Engine} for this standalone game.");
        if (lines.Any(line => line.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal) ||
            line.StartsWith("ERROR:", StringComparison.Ordinal) &&
            // Sandboxed macOS editor imports may be denied access to the system trust store.
            line != "ERROR: Condition \"ret != noErr\" is true. Returning: \"\""))
            throw new InvalidDataException($"Godot reported errors during standalone {stage}.");
        return lines;
    }
}
