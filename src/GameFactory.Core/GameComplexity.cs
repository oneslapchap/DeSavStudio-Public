namespace GameFactory.Core;

// Scope for a playable slice. Difficulty, pace and the authorized run budget are independent.
public static class GameComplexity
{
    public const int Default = 2;

    public static int Validate(int value) => value is >= 1 and <= 5 ? value :
        throw new ArgumentOutOfRangeException(nameof(value), "Choose a complexity from 1 to 5.");

    public static string Label(int value) => Validate(value) switch
    {
        1 => "Focused",
        2 => "Balanced",
        3 => "Layered",
        4 => "Immersive",
        _ => "Ambitious"
    };

    public static string Hint(int value) => Validate(value) switch
    {
        1 => "Make one satisfying action easy to learn, with a clear goal and immediate feedback.",
        2 => "Build a short polished encounter around a meaningful choice and a memorable payoff.",
        3 => "Let changing conditions reward different tactics. Make the consequences easy to see.",
        4 => "Make the setting react to the player. Use motion, light and physical detail to guide decisions.",
        _ => "Give a small world depth. Let the same controls support several strategies as conditions evolve."
    };

    public static string Direction(int value) =>
        $"Approved complexity {value}/5 · {Label(value)}. {Hint(value)} " +
        "Keep a few cohesive mechanics. Deepen their simulation, timing and visual feedback before adding features. " +
        "Preserve the owner's specific idea. Complexity never requires extra difficulty or a longer game.";
}
