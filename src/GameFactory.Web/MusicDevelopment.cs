using GameFactory.Core;

namespace GameFactory.Web;

// Only mix choices are authored here. The original, approved recordings remain pinned to the game.
internal static class MusicDevelopment
{
    internal static bool Complete(PrototypeGame game) => game.MusicTracks.Count >= PrototypeSoundtrack.Bank.Count;

    internal static PrototypeGame Improve(PrototypeGame game, string direction)
    {
        if (Complete(game))
            throw new InvalidDataException("This prototype already uses all four approved music tracks.");

        var words = direction.ToLowerInvariant().Split(
            [' ', '\t', '\r', '\n', ',', '.', '!', '?', ':', ';', '-', '/'], StringSplitOptions.RemoveEmptyEntries);
        bool Wants(params string[] options) => words.Intersect(options).Any();
        bool deep = Wants("deep", "deeper", "bass", "bassier", "heavy", "heavier", "rumble", "weight", "powerful");
        bool clear = Wants("distinct", "clear", "clearer", "crisp", "crisper", "separate", "clarity", "contrast");
        var old = game.MusicTracks;
        // Prefer the requested recording or mood, then choose a track for the next unfilled role.
        string? mood = deep || Wants("dark", "darker", "dramatic") ? "temple" :
            Wants("fast", "intense", "energetic", "electronic") ? "circuit" :
            Wants("relaxing", "calm", "ocean", "ambient") ? "tide" :
            Wants("playful", "light", "cheerful") ? "craft" : null;
        string[] order = old.Count switch
        {
            1 when old[0] == "craft" => ["tide", "temple"],
            1 when old[0] == "temple" => ["circuit", "tide"],
            1 => ["temple", "circuit"],
            2 => ["circuit", "temple", "tide"],
            _ => ["craft", "tide"]
        };
        var bank = PrototypeSoundtrack.Bank;
        var next = words.Where(bank.Contains).Concat(mood is null ? [] : [mood])
            .Concat(order).Concat(bank).First(track => !old.Contains(track));
        int depth = Math.Min(3, (game.Soundtrack?.Depth ?? 0) + (deep ? 2 : 1));
        int clarity = Math.Min(3, (game.Soundtrack?.Clarity ?? 0) + (clear ? 2 : 1));
        return game with { Soundtrack = new([.. old, next], depth, clarity) };
    }
}
