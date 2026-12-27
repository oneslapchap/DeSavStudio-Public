using System.Text.Json;
using GameFactory.Core;

namespace GameFactory.Web;

internal sealed record GameplayChange(string Setting, string Before, string After);

internal static class CodexGameplay
{
    internal static string Original(string gameId) => ArcadeSpecs.Generate(gameId, Studio.OriginalSeed);

    internal static string Brief(string gameId, string original) =>
        string.Join(", ", Settings(gameId, original).Select(setting => $"{setting.Key}: {setting.Value}"));

    internal static IReadOnlyList<GameplayChange> Changes(string gameId, string original, string candidate)
    {
        var baseline = Settings(gameId, original);
        return Settings(gameId, candidate)
            .Where(setting => setting.Value != baseline[setting.Key])
            .Select(setting => new GameplayChange(setting.Key, baseline[setting.Key], setting.Value))
            .ToArray();
    }

    private static Dictionary<string, string> Settings(string gameId, string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        var spec = document.RootElement;
        if (gameId == "lantern-orchard")
        {
            return new()
            {
                ["Flower heights"] = string.Join(", ", spec.GetProperty("flowers").EnumerateArray().Select(value => value.GetInt32())),
                ["Wind interval"] = spec.GetProperty("windInterval").GetRawText(),
                ["Danger limit"] = spec.GetProperty("dangerLimit").GetRawText()
            };
        }

        var settings = new Dictionary<string, string>
        {
            [gameId == "tidal-post" ? "Route layout and tides" : "Level layout"] = spec.GetProperty("variant").GetRawText()
        };
        if (gameId == "clockwork-rain")
        {
            settings["Difficulty tuning"] = spec.TryGetProperty("tuning", out var tuning) ? tuning.GetRawText() : "Original rules";
        }
        if (gameId == "lantern-relay")
        {
            // Match RelayRound's original turn limit and its explicit tuning scale.
            settings["Turn limit"] = spec.TryGetProperty("tuning", out var tuning) ? (10 - tuning.GetInt32()).ToString() : "8";
        }

        return settings;
    }
}
