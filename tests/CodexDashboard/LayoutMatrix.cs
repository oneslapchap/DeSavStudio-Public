using System.Diagnostics;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Web;

internal static class LayoutMatrix
{
    // One headless process replays every rule combination with the actual game transitions.
    // These are synthetic inputs. No subscription adapter or personal save directory is used.
    public static async Task CheckAsync(string root, CancellationToken ct)
    {
        var cases = new List<GameDesign>();
        foreach (var goal in new[] { "escape", "collect", "deliver", "paint" })
        foreach (var movement in new[] { "walk", "slide", "trail" })
        for (int level = 2; level <= GameCampaign.Limit; level++)
        {
            var template = new GameDesign("Synthetic", "orchid", "robot", movement, goal, 12, []);
            var design = PuzzleLayouts.Build(template, level);
            if (design.Movement != movement || design.Goal != goal || design.Hero != template.Hero)
                throw new InvalidDataException($"Changed gameplay on level {level}.");
            var game = new OriginalGame(1, $"original-{Guid.NewGuid():N}-0", 0, design);
            cases.Add(OriginalGame.Read(game.ToJson()).Design);
        }

        var temp = Directory.CreateTempSubdirectory("desav-layout-matrix-");
        try
        {
            var folder = temp.FullName;
            File.Copy(Path.Combine(root, "game", "project.godot"), Path.Combine(folder, "project.godot"));
            File.Copy(Path.Combine(root, "game", "games", "original", "round.gd"), Path.Combine(folder, "round.gd"));
            await File.WriteAllTextAsync(Path.Combine(folder, "cases.json"),
                JsonSerializer.Serialize(cases, new JsonSerializerOptions(JsonSerializerDefaults.Web)), ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "matrix.gd"), """
                extends SceneTree
                const Round = preload("res://round.gd")
                func _initialize() -> void:
                    var cases = JSON.parse_string(FileAccess.get_file_as_string("res://cases.json"))
                    for design in cases:
                        var game := Round.new(design)
                        var path := game.winning_path()
                        game.restart()
                        for i in path.length():
                            game.move(Round.DIRECTIONS[int(path[i])])
                        if path.length() < 3 or game.outcome != "You win":
                            printerr("Unsolved layout ", JSON.stringify(design))
                            quit(1)
                            return
                    print("LAYOUT_MATRIX_PASS %d" % cases.size())
                    quit()
                """, ct);
            var binary = Environment.GetEnvironmentVariable("DESAV_GODOT") ??
                (OperatingSystem.IsMacOS() ? "/Applications/Godot.app/Contents/MacOS/Godot" : "godot");
            var log = Path.Combine(folder, "matrix.log");
            var start = new ProcessStartInfo(binary) { UseShellExecute = false };
            start.Environment["HOME"] = start.Environment["XDG_DATA_HOME"] = folder;
            foreach (var arg in new[] { "--headless", "--path", folder, "--log-file", log, "--script", "res://matrix.gd" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new Exception("Godot did not launch");
            try { await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
            var output = await File.ReadAllTextAsync(log, ct);
            if (process.ExitCode != 0 || !output.Contains($"LAYOUT_MATRIX_PASS {cases.Count}") || output.Contains("SCRIPT ERROR"))
                throw new Exception($"Local layout checks failed. {output}");
        }
        finally { temp.Delete(true); }
    }
}
