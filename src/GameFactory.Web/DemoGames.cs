using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Read-only presets for trying the built-in renderer and controls without a
// model call. No generated Library entries, game checkouts or player data live here.
internal sealed record DemoGame(string Key, string ImageDescription, PrototypeGame Game)
{
    internal string VersionId => $"demo-{Key}-v1";
    internal GameVersion Version() => new(VersionId, Game.GameId, Game.Design.Title, Game.ToJson(), null, DateTimeOffset.UtcNow);

    // Restoration can bring back the original and several upgrades in a single request.
    internal string? LibraryTarget(LibrarySnapshot snapshot)
    {
        if (snapshot.DeletedGameIds.Contains(Game.GameId)) return null;
        var versions = snapshot.Versions.Where(v => v.GameId == Game.GameId).ToArray();
        if (!versions.Any(v => v.Id == VersionId && v.ParentId is null &&
            v.Manifest == ArcadeSpecs.Validate(Game.ToJson()).Json)) return null;
        var preferred = snapshot.PreferredVersionIds.GetValueOrDefault(Game.GameId);
        return versions.FirstOrDefault(v => v.Id == preferred)?.Id ??
            versions.OrderBy(v => v.ParentId is not null).ThenBy(v => v.Created)
                .ThenBy(v => v.Id, StringComparer.Ordinal).Last().Id;
    }
}

internal static class DemoGames
{
    internal static IReadOnlyList<DemoGame> All { get; } =
    [
        Build("voyage", 0, "A sailing ship on a heaving ocean with two lanterns and a lighthouse",
            "Tempest Reach", "Offshore sailing", "Time your tack on the crest and slip between pairs of lanterns before the squall drives you onto the rocks.",
            "sail", "reef", "ship", "drift", 5, "rain", "water", "tide"),
        Build("lanterns", 1, "A courier leaps between tiled roofs beneath a floating festival dragon",
            "The Last Lantern", "Rooftop parkour", "Trace golden launch marks and vault the lantern roofs to carry home the final spark.",
            "switch", "forest", "bot", "calm", 6, "fireflies", "dry", "natural"),
        Build("lagoon", 2, "A swimmer among bright fish, sunlight and jellyfish in the reef",
            "The Pearl Choir", "Underwater exploration", "Follow the lights through a glowing reef. Risk a close dive for each pearl or send a pulse to keep the jellyfish away.",
            "harvest", "reef", "bot", "calm", 9, "clear", "water", "tide"),
        Build("valley", 3, "A winged glider banks above a river through an alpine valley",
            "The Last Updraft", "Alpine flight", "Trace the golden rings and trade altitude for speed through a valley of waterfalls.",
            "glide", "forest", "bird", "calm", 5, "breeze", "dry", "wind")
    ];

    internal static DemoGame Find(string key) => All.FirstOrDefault(demo => demo.Key == key)
        ?? throw new ArgumentException("Choose a demo from this Studio.");

    private static DemoGame Build(string key, int index, string alternative, string title, string genre, string pitch,
        string mechanic, string theme, string avatar, string twist, int target, string weather, string surface, string physics)
    {
        bool reef = mechanic == "harvest";
        var design = new PrototypeDesign(title, genre, pitch, mechanic, theme, avatar, twist, 3, target,
            reef ? "#8CE5D3" : "#ffb346", "guard", ["combo", "recovery"], weather, surface, physics, [], [],
            [new(reef ? "Silver current" : "First light", reef ? "fish" : "birds", "guide", 9, 7, 8, 5),
             new(reef ? "Coral hush" : "Take shelter", reef ? "fish" : "birds", "shelter", 6, 6, 7, 7)],
            ["highlights"], "checkpoints", mechanic == "switch" ? "stylized" : "natural", Complexity: 5);
        var game = new PrototypeGame(1, $"prototype-8c82dbfe85aa4257b0035898625751f3-{index}", 4717, "3d", 0, design);
        return new(key, alternative, game);
    }
}
