using System.Text.Json;

namespace GameFactory.Web.Components.Editor;

internal sealed record LevelPreview(string GameId, int Seed, int Value, int[] Flowers, int WindInterval)
{
    public bool IsOrchard => GameId == "lantern-orchard";
    public int Minimum => IsOrchard ? 4 : 0;
    public int Maximum => IsOrchard ? 7 : 3;
    public double TideAdvance { get; init; }
    public string ControlLabel => IsOrchard ? "Shadow delay" : "Level variant";
    public string ValueLabel => IsOrchard ? $"{Value} s" : Value.ToString();
    public (int First, int Second) TankGoals => Value switch
    {
        0 => (3, 3),
        1 => (4, 3),
        2 => (3, 4),
        _ => (4, 4)
    };

    // Values follow the approved Godot fixture previews. Saved manifests remain the source of truth.
    public (string Crossing, double Closes)[] TideSchedule =>
    [
        ("Harbor to North Spit", 12 + Value - TideAdvance),
        ("Harbor to Reed Bank", 22 - Value - TideAdvance),
        ("North Spit to Reed Bank", 19 - TideAdvance),
        ("North Spit to Beacon", 15 - Value - TideAdvance),
        ("Reed Bank to South Reef", 22 + Value - TideAdvance),
        ("Beacon to South Reef", 26 - TideAdvance)
    ];

    public static LevelPreview Read(string gameId, string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.GetProperty("gameId").GetString() != gameId)
        {
            throw new InvalidDataException("This level manifest belongs to a different game.");
        }

        int seed = root.GetProperty("seed").GetInt32();
        return gameId switch
        {
            "lantern-orchard" => new LevelPreview(gameId, seed, root.GetProperty("dangerLimit").GetInt32(),
                root.GetProperty("flowers").EnumerateArray().Select(flower => flower.GetInt32()).ToArray(),
                root.GetProperty("windInterval").GetInt32()),
            "tidal-post" or "clockwork-rain" or "lantern-relay" => new LevelPreview(gameId, seed,
                root.GetProperty("variant").GetInt32(), [], 0)
                { TideAdvance = root.TryGetProperty("previousLevels", out var levels) ? levels.GetArrayLength() * 0.3 : 0 },
            _ => throw new InvalidDataException("A preview is unavailable for this game.")
        };
    }

    public static LevelPreview CheckedRead(string gameId, string manifest)
    {
        var preview = Read(gameId, manifest);
        if (preview.Seed < 0 || preview.Value < preview.Minimum || preview.Value > preview.Maximum ||
            (preview.IsOrchard && (preview.Flowers.Length != 3 ||
                preview.Flowers.Any(height => height is < 28 or > 62) || preview.WindInterval is < 4 or > 8)))
        {
            throw new InvalidDataException("This level contains a value outside the supported range.");
        }
        return preview;
    }
}

internal sealed class LevelEditHistory(int initialValue)
{
    private readonly Stack<int> undo = new();
    private int committed = initialValue;

    public int Value { get; set; } = initialValue;
    public bool CanUndo => Value != committed || undo.Count != 0;

    public void Commit()
    {
        if (Value != committed)
        {
            undo.Push(committed);
            committed = Value;
        }
    }

    public void Undo()
    {
        if (Value != committed)
        {
            Value = committed;
        }
        else if (undo.TryPop(out int previous))
        {
            Value = committed = previous;
        }
    }
}
