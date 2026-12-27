using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Core;

public static class ArcadeSpecs
{
    private static readonly Dictionary<string, string> GameMechanics = new(StringComparer.Ordinal)
    {
        ["tidal-post"] = "tidal-routes",
        ["clockwork-rain"] = "rain-gates",
        ["lantern-relay"] = "lantern-relay"
    };

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        WriteIndented = true
    };

    public static IEnumerable<string> Titles => GameMechanics.Keys.Prepend("lantern-orchard");

    public static string Generate(string gameId, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        if (gameId == "lantern-orchard")
        {
            return GameSpecs.Generate(seed);
        }
        return JsonSerializer.Serialize(Definition(gameId, seed, seed % 4), Options);
    }

    public static (string GameId, string Json) Validate(string json, bool repair = false)
    {
        if (json.Length > 16_384)
        {
            throw new InvalidDataException("Game specification exceeds the allowed size.");
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("gameId", out var id) ||
                id.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("A game identifier is required.");
            }

            var gameId = id.GetString()!;
            if (PrototypeGame.IsId(gameId))
                return (gameId, PrototypeGame.Read(json).ToJson());
            if (document.RootElement.TryGetProperty("previousLevels", out var previous))
                return (gameId, GameCampaign.Validate(document.RootElement, gameId, previous));
            if (OriginalGame.IsId(gameId))
            {
                return (gameId, OriginalGame.Read(json).ToJson());
            }
            if (gameId == "lantern-orchard")
            {
                return (gameId, GameSpecs.Validate(json, repair));
            }

            var spec = JsonSerializer.Deserialize<Specification>(json, Options)
                ?? throw new InvalidDataException("A game specification object is required.");
            if (spec.Seed < 0 || spec.Variant is < 0 or > 3)
            {
                throw new InvalidDataException("Seed or variant is out of range.");
            }

            if (document.RootElement.TryGetProperty("tuning", out _) &&
                (gameId is not ("clockwork-rain" or "lantern-relay") || spec.Tuning is not (>= 0 and <= 3)))
            {
                throw new InvalidDataException("Tuning must be an integer from 0 to 3 for Clockwork Rain or Lantern Relay.");
            }

            GameOffers.Validate(spec.Monetization);
            var expected = Definition(gameId, spec.Seed, spec.Variant) with { Tuning = spec.Tuning, Monetization = spec.Monetization };
            if (gameId == "tidal-post" && spec.Components?.GetValueOrDefault("arcade-input") == "1.1.0")
            {
                expected.Components["arcade-input"] = "1.1.0";
            }
            if (spec.SchemaVersion != expected.SchemaVersion || spec.EngineVersion != expected.EngineVersion ||
                spec.GeneratorVersion != expected.GeneratorVersion || spec.Components is null ||
                spec.Components.Count != expected.Components.Count ||
                expected.Components.Any(pin => !spec.Components.TryGetValue(pin.Key, out var version) || version != pin.Value) ||
                spec.Assets is null || !expected.Assets.SequenceEqual(spec.Assets, StringComparer.Ordinal))
            {
                throw new InvalidDataException("Incompatible specification, component pins or asset IDs.");
            }
            return (gameId, JsonSerializer.Serialize(expected, Options));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The specification does not match the game contract.", error);
        }
    }

    public static string ChangeTidalInputVersion(string original, string target)
    {
        var validated = Validate(original);
        if (validated.GameId != "tidal-post" || target is not ("1.0.0" or "1.1.0"))
        {
            throw new InvalidDataException("This input migration is approved only for Tidal Post.");
        }
        var document = System.Text.Json.Nodes.JsonNode.Parse(validated.Json)!;
        document["components"]!["arcade-input"] = target;
        return Validate(document.ToJsonString()).Json;
    }

    public static IReadOnlyDictionary<string, string> Discover(string gameId)
    {
        if (gameId == "lantern-orchard")
        {
            return ComponentRegistry.GetPins();
        }
        if (PrototypeGame.IsId(gameId))
            return new Dictionary<string, string> { ["prototype"] = "1.0.0" };
        return Definition(gameId, 0, 0).Components;
    }

    private static Specification Definition(string gameId, int seed, int variant)
    {
        if (!GameMechanics.TryGetValue(gameId, out var mechanic))
        {
            throw new InvalidDataException("Unsupported game identifier.");
        }

        Dictionary<string, string> pins = new(StringComparer.Ordinal)
        {
            ["lifecycle"] = "1.0.0",
            ["arcade-input"] = "1.0.0",
            ["arcade-audio"] = "1.0.0",
            [mechanic] = "1.0.0"
        };
        return new Specification(1, gameId, "1.0.0", "4.8", seed, variant, pins, [$"{gameId}-procedural-v1"]);
    }

    private sealed record Specification(int SchemaVersion, string GameId, string GeneratorVersion, string EngineVersion,
        int Seed, int Variant, Dictionary<string, string> Components, string[] Assets,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Tuning = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Monetization = null);
}
