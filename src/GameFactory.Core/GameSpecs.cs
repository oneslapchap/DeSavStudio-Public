using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Core;

public static class GameSpecs
{
    private const int SchemaVersion = 1;
    private const string GameId = "lantern-orchard";
    private const string GeneratorVersion = "1.0.0";
    private const string EngineVersion = "4.8";
    private const int MaximumSpecificationLength = 16_384;
    private static readonly string[] Assets = ["orchard-procedural-art-v1", "orchard-procedural-audio-v1"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 8,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public static string Generate(int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);

        // These offsets anchor v1 at the seed-42 fixture. Integer arithmetic
        // makes the serialized result independent of runtime RNG changes.
        uint variation = unchecked((uint)(seed - 42));
        int[] flowers = [28 + Vary(ref variation, 35, 7), 28 + Vary(ref variation, 35, 21), 28 + Vary(ref variation, 35, 31)];
        int windInterval = 4 + Vary(ref variation, 5, 2);
        int dangerLimit = 5 + Vary(ref variation, 3, 0);

        return Serialize(new GameSpecification(SchemaVersion, GameId, GeneratorVersion, EngineVersion, seed,
            ComponentRegistry.GetPins(), Assets, flowers, windInterval, dangerLimit));
    }

    public static string Validate(string json, bool repair = false)
    {
        if (json is null || json.Length > MaximumSpecificationLength)
            throw new InvalidDataException("A specification is required and must be at most 16384 characters.");

        GameSpecification spec;
        try
        {
            spec = JsonSerializer.Deserialize<GameSpecification>(json, JsonOptions)
                ?? throw new InvalidDataException("The specification must be a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The specification does not match the v1 JSON structure.", exception);
        }

        if (spec.SchemaVersion != SchemaVersion || spec.GameId != GameId ||
            spec.GeneratorVersion != GeneratorVersion || spec.EngineVersion != EngineVersion)
            throw new InvalidDataException("Unsupported schema, game, generator or engine version.");
        if (spec.Seed < 0)
            throw new InvalidDataException("Seed must be nonnegative.");

        GameOffers.Validate(spec.Monetization);
        ComponentRegistry.Resolve(spec.Components);
        if (spec.Assets is null || !Assets.SequenceEqual(spec.Assets, StringComparer.Ordinal))
            throw new InvalidDataException("The asset list must contain the pinned logical IDs in order.");
        if (spec.Flowers is not { Length: 3 } || spec.Flowers.Any(position => position is < 28 or > 62))
            throw new InvalidDataException("Provide three flower positions between 28 and 62.");
        if (spec.WindInterval is < 4 or > 8)
            throw new InvalidDataException("Wind interval must be between 4 and 8.");

        int dangerLimit = spec.DangerLimit;
        if (repair && dangerLimit is 3 or 8)
            dangerLimit = Math.Clamp(dangerLimit, 4, 7);
        if (dangerLimit is < 4 or > 7)
            throw new InvalidDataException("Danger limit must be between 4 and 7.");

        return Serialize(spec with { Components = ComponentRegistry.GetPins(), DangerLimit = dangerLimit });
    }

    private static int Vary(ref uint state, int count, int startingOffset)
    {
        state = unchecked(state * 1_664_525);
        state ^= state >> 13;
        return (int)((state % (uint)count + (uint)startingOffset) % (uint)count);
    }

    private static string Serialize(GameSpecification spec) => JsonSerializer.Serialize(spec, JsonOptions);

    private sealed record GameSpecification(
        int SchemaVersion,
        string GameId,
        string GeneratorVersion,
        string EngineVersion,
        int Seed,
        Dictionary<string, string> Components,
        string[] Assets,
        int[] Flowers,
        int WindInterval,
        int DangerLimit,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Monetization = null);
}
