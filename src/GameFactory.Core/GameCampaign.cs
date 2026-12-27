using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameFactory.Core;

// The root remains the newest playable level. Earlier levels are complete, flat,
// validated manifests, so replays don't depend on a particular Library database.
public static class GameCampaign
{
    public const int Limit = 16;

    public static int Count(string manifest)
    {
        using var doc = JsonDocument.Parse(manifest);
        return doc.RootElement.TryGetProperty("previousLevels", out var levels) ? levels.GetArrayLength() + 1 : 1;
    }

    public static string Latest(string manifest)
    {
        var level = JsonNode.Parse(manifest)!.AsObject();
        return level.Remove("previousLevels") ? level.ToJsonString() : manifest;
    }

    internal static string Validate(JsonElement root, string id, JsonElement previous)
    {
        if (previous.ValueKind != JsonValueKind.Array || previous.GetArrayLength() is < 1 or >= Limit ||
            root.EnumerateObject().Select(p => p.Name).Distinct().Count() != root.EnumerateObject().Count())
            throw new InvalidDataException("Invalid campaign level list.");
        var current = JsonNode.Parse(root.GetRawText())!.AsObject();
        current.Remove("previousLevels");
        var result = JsonNode.Parse(ArcadeSpecs.Validate(current.ToJsonString()).Json)!.AsObject();
        if (result["mode"]?.GetValue<string>() == "endless")
            throw new InvalidDataException("Endless games do not contain levels.");
        var levels = new JsonArray();
        foreach (var level in previous.EnumerateArray())
        {
            if (level.ValueKind != JsonValueKind.Object || level.TryGetProperty("previousLevels", out _))
                throw new InvalidDataException("A campaign cannot contain another campaign.");
            var validated = ArcadeSpecs.Validate(level.GetRawText());
            if (validated.GameId != id) throw new InvalidDataException("All levels must belong to this game.");
            var stage = JsonNode.Parse(validated.Json)!;
            if (stage["platform"]?.GetValue<string>() != result["platform"]?.GetValue<string>())
                throw new InvalidDataException("All levels must use the same platform.");
            if (stage["mode"]?.GetValue<string>() == "endless" ||
                (stage["dimension"]?.GetValue<string>() ?? "2d") != (result["dimension"]?.GetValue<string>() ?? "2d"))
                throw new InvalidDataException("All campaign levels must share the same game format and view.");
            levels.Add(stage);
        }
        result["previousLevels"] = levels;
        var json = result.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > 16384) throw new InvalidDataException("Campaign exceeds the game size limit.");
        return json;
    }

    public static string Append(string source, string addition)
    {
        var previous = JsonNode.Parse(ArcadeSpecs.Validate(source).Json)!.AsObject();
        var latest = JsonNode.Parse(ArcadeSpecs.Validate(addition).Json)!.AsObject();
        if (latest.ContainsKey("previousLevels")) throw new InvalidDataException("Expected a single new level.");
        var levels = previous["previousLevels"]?.AsArray() ?? new JsonArray();
        previous.Remove("previousLevels");
        levels.Add(previous);
        if (levels.Count >= Limit) throw new InvalidDataException("This campaign is full. Select an earlier version to start a new branch.");
        if (previous["design"] is { } design && latest["design"] is { } nextDesign)
        {
            nextDesign["title"] = design["title"]!.GetValue<string>();
            nextDesign["hero"] = design["hero"]!.GetValue<string>();
            if (levels.Any(level => JsonNode.DeepEquals(level!["design"]!["board"], nextDesign["board"])))
                throw new InvalidDataException("This board is already in the campaign. Choose a different layout.");
        }
        if (previous["platform"] is { } platform) latest["platform"] = platform.DeepClone();
        if (previous["components"] is { } pins) latest["components"] = pins.DeepClone();
        latest["previousLevels"] = levels;
        return ArcadeSpecs.Validate(latest.ToJsonString()).Json;
    }

    public static string Ability(string id) => id switch
    {
        "lantern-orchard" => "Bloom boosts all unfinished flowers",
        "tidal-post" => "Low tide delays flooding by four seconds",
        "clockwork-rain" => "Rainmaker fills the emptier tank by one drop",
        "lantern-relay" => "Recharge adds a bridge charge",
        _ => "Rewind undoes your last move, even after a loss"
    };
}
