using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Core;

// Only data crosses from the model into the fixed Godot runtime.
public sealed record GameDesign(string Title, string Theme, string Hero, string Movement, string Goal,
    int Moves, string[] Board);

public sealed record OriginalGame(int SchemaVersion, string GameId, int Seed, GameDesign Design,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dimension = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Edition = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Monetization = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Platform = null)
{
    [JsonIgnore] public bool Endless => Mode == "endless";
    [JsonIgnore] public string View => Dimension == "3d" ? "3D" : "2D";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 5
    };

    public static bool IsId(string id) =>
        id is { Length: 43 } && id.StartsWith("original-", StringComparison.Ordinal)
        && Guid.TryParseExact(id.AsSpan(9, 32), "N", out _) && id[41] == '-' && id[42] is >= '0' and <= '3';

    public static OriginalGame Read(string json)
    {
        if (GameCampaign.Count(json) > 1) json = GameCampaign.Latest(ArcadeSpecs.Validate(json).Json);
        var game = JsonSerializer.Deserialize<OriginalGame>(json, Options)
            ?? throw new InvalidDataException("A game specification is required.");
        if (game.SchemaVersion != 1 || !IsId(game.GameId) || game.Seed < 0)
            throw new InvalidDataException("Invalid original game identity.");
        CheckDesign(game.Design);
        GameOffers.Validate(game.Monetization);
        GamePlatform.Validate(game.Platform);
        if (game.Dimension is not (null or "2d" or "3d") || game.Mode is not (null or "puzzle" or "endless") ||
            game.Edition is < 0 or > 10000)
            throw new InvalidDataException("Unsupported game view, format or edition.");
        if (game.Endless && (game.Design.Goal != "collect" || game.Design.Movement != "walk"))
            throw new InvalidDataException("Endless play needs a walkable gem arena.");
        return game;
    }

    public static JsonElement Create(string id, int seed, string json)
    {
        var design = JsonSerializer.Deserialize<GameDesign>(json, Options)
            ?? throw new InvalidDataException("A game design is required.");
        CheckDesign(design);
        return JsonSerializer.SerializeToElement(new OriginalGame(1, id, seed, design), Options);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    private static void CheckDesign(GameDesign design)
    {
        if (design is null || string.IsNullOrWhiteSpace(design.Title) || design.Title.Length > 36 ||
            design.Title.Any(char.IsControl) || design.Theme is not ("reef" or "ember" or "orchid" or "grove") ||
            design.Hero is not ("fox" or "robot" or "ship") ||
            design.Movement is not ("walk" or "slide" or "trail") ||
            design.Goal is not ("collect" or "escape" or "deliver" or "paint") ||
            design.Moves is < 4 or > 100)
        {
            throw new InvalidDataException("Unsupported title, appearance, rules or move limit.");
        }

        var board = design.Board;
        if (board is not { Length: >= 4 and <= 8 } || board[0] is not { Length: >= 5 and <= 10 } ||
            board.Any(row => row is null || row.Length != board[0].Length || row.Any(tile => !".#@*XEBo".Contains(tile))))
        {
            throw new InvalidDataException("Expected a rectangular board with supported tiles.");
        }

        string tiles = string.Concat(board);
        int Count(char tile) => tiles.Count(value => value == tile);
        if (Count('@') != 1 || Count('E') != (design.Goal == "escape" ? 1 : 0) ||
            (Count('*') > 0) != (design.Goal == "collect") ||
            (Count('B') > 0) != (design.Goal == "deliver") || Count('B') != Count('o') ||
            Count('B') > 3 || Count('*') > 8 || Count('.') < 3)
        {
            throw new InvalidDataException("Board tiles do not match the objective.");
        }
    }
}
