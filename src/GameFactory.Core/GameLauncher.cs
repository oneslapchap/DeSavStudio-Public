using System.Diagnostics;

namespace GameFactory.Core;

public static class GameLauncher
{
    public static string Executable
    {
        get
        {
            const string macGodot = "/Applications/Godot.app/Contents/MacOS/Godot";
            return Environment.GetEnvironmentVariable("DESAV_GODOT")
                ?? (OperatingSystem.IsMacOS() && File.Exists(macGodot) ? macGodot : "godot");
        }
    }

    public static Process Start(string root, string manifest, string gameId, bool headless = false, bool testingMode = false,
        string? recordReplay = null, string? playReplay = null, bool coverage = false)
    {
        var start = new ProcessStartInfo(Executable) { UseShellExecute = false };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "HOME", "USER", "TMPDIR", "LANG", "LC_ALL", "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "DESAV_LOCALE" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                start.Environment[name] = value;
            }
        }
        if (recordReplay is not null) start.Environment["DESAV_RECORD_REPLAY"] = recordReplay;
        if (playReplay is not null) start.Environment["DESAV_PLAY_REPLAY"] = playReplay;
        if (testingMode) start.Environment["DESAV_TEST_MODE"] = "1";
        var scene = gameId switch
        {
            _ when PrototypeGame.IsId(gameId) => "res://games/prototype/main.tscn",
            _ when OriginalGame.IsId(gameId) => "res://games/original/main.tscn",
            "lantern-orchard" => "res://orchard.tscn",
            "tidal-post" => "res://games/tidal-post/main.tscn",
            "clockwork-rain" => "res://games/clockwork-rain/main.tscn",
            "lantern-relay" => "res://games/lantern-relay/main.tscn",
            _ => throw new InvalidDataException("No approved scene for this game.")
        };
        foreach (var argument in new[] { "--path", Path.Combine(root, "game"), "--log-file", Path.ChangeExtension(manifest, ".log"), scene, "--", "--spec", manifest })
        {
            start.ArgumentList.Add(argument);
        }
        if (headless)
        {
            start.ArgumentList.Insert(0, "--headless");
            start.ArgumentList.Add("--self-test");
            if (coverage && PrototypeGame.IsId(gameId)) start.ArgumentList.Add("--coverage");
        }

        return Process.Start(start) ?? throw new IOException("Godot did not start.");
    }
}
