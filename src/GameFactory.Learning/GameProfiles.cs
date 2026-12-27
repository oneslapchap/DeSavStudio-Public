namespace GameFactory.Learning;

public static class GameProfiles
{
    // Session durations are design targets. Observed outcomes stay unset until measured.
    public static GameDna ForGame(string gameId, string versionId, string? parentVersionId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(versionId);
        return gameId switch
        {
            "lantern-orchard" => new(versionId, gameId, parentVersionId, "timing puzzle",
                ["lure moth", "switch light", "manage danger"],
                "Lure a moth, wake a flower, switch before the shadow catches it.",
                "Bloom all three flowers before losing three moths", ["tap a lane", "click a lane"],
                "moderate", 30, "night orchard", "synthesized cues", "three flowers",
                "Held light increases shadow danger", "none", "off",
                "Wake flowers in a shadowed orchard", ["lifecycle", "lantern-input", "moth-flight"]),
            "tidal-post" => new(versionId, gameId, parentVersionId, "route puzzle",
                ["plan route", "backtrack route", "manage deadlines"],
                "Trace a route across linked islands, then sail it before crossings close.",
                "Deliver every parcel before high tide", ["drag route", "retrace route"],
                "moderate", 45, "nautical chart", "synthesized cues", "four deliveries",
                "Tide closes crossings on fixed deadlines", "none", "off",
                "Deliver mail between tidal islands", ["lifecycle", "arcade-input", "arcade-audio", "tidal-routes"]),
            "clockwork-rain" => new(versionId, gameId, parentVersionId, "timing puzzle",
                ["rotate gate", "route drops", "balance tank capacity"],
                "Rotate the gate before each drop crosses and direct water to a tank.",
                "Fill both cisterns before losing three reserve lights", ["drag to rotate", "swipe to rotate", "arrow keys"],
                "moderate", 45, "kinetic machinery", "synthesized cues", "two cisterns",
                "Overflow or drain loses a reserve light", "none", "off",
                "Collect rain in a mechanical catchment", ["lifecycle", "arcade-input", "arcade-audio", "rain-gates"]),
            "lantern-relay" => new(versionId, gameId, parentVersionId, "turn-based timing puzzle",
                ["lure moth", "switch light", "spend relay charge"],
                "Wait for the beam to align or spend a charge to bridge it.",
                "Light three targets within eight turns", ["tap a lane", "click a lane", "bridge", "wait"],
                "moderate", 35, "night relay", "synthesized cues", "three lamps",
                "The beam rotates each turn", "two relay charges", "off",
                "Carry light across an orchard relay", ["lifecycle", "arcade-input", "arcade-audio", "lantern-relay"]),
            _ => throw new ArgumentException("The selected game has no built-in learning profile.", nameof(gameId))
        };
    }
}
