using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

internal static class CodexCandidateTest
{
    internal static async Task<PlaytestReport> VerifyAsync(string projectRoot, string manifest, string gameId,
        CancellationToken ct, string? workspace = null)
    {
        var scene = PrototypeGame.IsId(gameId) ? "prototype" : OriginalGame.IsId(gameId) ? "original" : gameId;
        string[] sceneFiles = scene switch
        {
            "prototype" => [.. PrototypeGame.RuntimeFiles],
            "original" => ["main.tscn", "main.gd", "round.gd", "endless.gd", "board_2d.gd",
                "board_3d.gd", "art3d_sculpt.gd", "art3d_familiars.gd"],
            "lantern-orchard" => [],
            "tidal-post" => ["main.tscn", "main.gd", "routes.gd", "chart.gd", "self_test.gd"],
            "clockwork-rain" => ["main.tscn", "main.gd", "round.gd", "view.gd", "self_test.gd"],
            "lantern-relay" => ["main.tscn", "main.gd", "round.gd", "view.gd", "replay.gd", "self_test.gd"],
            _ => throw new InvalidOperationException("The selected playtest scene is not trusted.")
        };

        // Copy only the checked-in runtime and its self-tests. Never import model-authored code
        // or share the dashboard's Godot cache with a background playtest.
        var scratch = Directory.CreateTempSubdirectory("desav-playtest-");
        try
        {
            var game = Path.Combine(projectRoot, "game");
            var target = Path.Combine(scratch.FullName, "game");
            string[] sharedFiles =
            [
                "project.godot", "orchard.tscn", "orchard.gd", "orchard_round.gd", "orchard_spec.gd",
                "orchard_view.gd", "shared/arcade.gd", "shared/mobile_fit.gd", "shared/campaign.gd", "shared/campaign_map.gd", "shared/campaign_art.gd",
                "mobile/lantern-orchard.json", "tests/orchard_self_test.gd"
            ];
            if (scene == "prototype")
            {
                CopyFixture(game, target, "shared/player_saves.gd");
                CopyFixture(game, target, "shared/offer_preview.gd");
            }
            else if (GameOffers.Read(manifest) is not (GameOffers.Off or GameOffers.Paid))
            {
                CopyFixture(game, target, "shared/stage_offers.gd");
                await File.WriteAllTextAsync(Path.Combine(target, "override.cfg"),
                    GameFactory.Repositories.StandalonePackage.OfferAutoload, ct);
            }
            if (GameOffers.Read(manifest) == GameOffers.RemoveAds)
            {
                CopyFixture(game, target, "shared/ad_free.gd");
                if (scene != "prototype") CopyFixture(game, target, "shared/player_saves.gd");
            }
            foreach (var relative in sharedFiles.Concat(sceneFiles.Select(file => Path.Combine("games", scene, file))))
            {
                ct.ThrowIfCancellationRequested();
                CopyFixture(game, target, relative);
            }

            var manifestPath = Path.Combine(scratch.FullName, "candidate.json");
            await File.WriteAllTextAsync(manifestPath, manifest, ct);
            var seconds = scene == "prototype" ? 45 : 15;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var process = Start(scratch.FullName, manifestPath, gameId);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException error) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new IOException($"Godot did not finish its gameplay checks within {seconds} seconds.", error);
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

            var logPath = Path.ChangeExtension(manifestPath, ".log");
            var log = new FileInfo(logPath);
            if (!log.Exists || log.Length > 256 * 1024)
            {
                throw new IOException("Godot did not emit a bounded self-test log.");
            }

            var lines = await File.ReadAllLinesAsync(logPath, ct);
            if (lines.Any(line => line.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal)))
            {
                throw new IOException("The trusted Godot runtime reported a script error.");
            }
            if (process.ExitCode == 1 && lines.Any(line =>
                line.StartsWith("SELF_TEST_FAILED ", StringComparison.Ordinal) ||
                gameId == "lantern-relay" && line.StartsWith("ERROR: Lantern Relay self-test failed: ", StringComparison.Ordinal)))
            {
                throw new InvalidDataException(scene == "original"
                    ? "Godot could not verify a winning route of at least three moves. Try a simpler board or a higher move limit."
                    : "The game candidate failed its gameplay assertions.");
            }

            var expectedPass = gameId == "lantern-orchard" ? "SELF_TEST_PASS mouse " : $"SELF_TEST_PASS {scene} ";
            if (scene == "prototype")
            {
                var prototype = PrototypeGame.Read(manifest);
                expectedPass += $"{prototype.Design.Mechanic} {prototype.Dimension}";
            }
            if (scene == "original")
            {
                var gameSpec = OriginalGame.Read(manifest);
                var expectedBoard = $"BOARD_READY {gameSpec.Dimension ?? "2d"} ";
                if (!lines.Any(line => line.StartsWith(expectedBoard, StringComparison.Ordinal)))
                    throw new IOException("Godot did not load the chosen board renderer.");
                if (gameSpec.Endless) expectedPass += "endless ";
            }
            if (GameCampaign.Count(manifest) > 1 && !lines.Any(line => line.StartsWith("CAMPAIGN_PASS ", StringComparison.Ordinal)))
                throw new IOException("Godot did not confirm the campaign and ability checks.");
            if (process.ExitCode != 0 || !lines.Any(line => line.StartsWith(expectedPass, StringComparison.Ordinal)))
            {
                throw new IOException("Godot did not confirm gameplay success for the selected scene.");
            }
            var report = PlaytestHistory.FromLog(manifest, gameId, lines);
            ProductionTrace.Record("Godot",clock.Elapsed,"Gameplay verification rounds", report.Rounds.Length);
            if (workspace is not null) await PlaytestHistory.SaveAsync(workspace, manifest, report, ct);
            return report;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static System.Diagnostics.Process Start(string scratch, string manifestPath, string gameId)
    {
        try
        {
            return GameLauncher.Start(scratch, manifestPath, gameId, headless: true, coverage: true);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException("Godot could not be started for the local playtest.", error);
        }
    }

    internal static void CopyFixture(string game, string target, string relative)
    {
        var source = Path.Combine(game, relative);
        for (var entry = source; ; entry = Path.GetDirectoryName(entry)!)
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Trusted Godot playtest files cannot be symbolic links.");
            }
            if (string.Equals(entry, game, StringComparison.Ordinal))
            {
                break;
            }
        }
        var destination = Path.Combine(target, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }
}
