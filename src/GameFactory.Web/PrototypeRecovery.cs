using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Only open briefs can use these local designs. Nothing from a rejected
// response is reused, including a proposed title, offer, or character.
internal static class PrototypeRecovery
{
    internal static string Offer(CodexBatchPlan plan, CodexJobPlan job)
    {
        if (job.PreviousPass is not null) return GameOffers.Read(job.Source!.Manifest);
        if (plan.Offer != GameOffers.Automatic) return plan.Offer;
        if (job.Source is { } source && GameOffers.AutomaticModels.Contains(GameOffers.Read(source.Manifest)))
            return GameOffers.Read(source.Manifest);
        return "rewarded";
    }

    private sealed record Setting(string Place, string Theme, string Accent, string Weather, string Style);
    private static readonly Setting[] Settings =
    [
        new("Cinder", "dusk", "#ffab65", "breeze", "graphic"),
        new("Saffron", "desert", "#ffcf57", "clear", "stylized"),
        new("Kelp", "reef", "#4de8bc", "rain", "natural"),
        new("Silverpine", "forest", "#f2cd88", "fireflies", "natural"),
        new("Alpenglow", "glacier", "#82e8ff", "aurora", "natural"),
        new("Velvet", "neon", "#ff8fc2", "rain", "graphic"),
        new("Moonflower", "garden", "#c5e85e", "fireflies", "stylized"),
        new("Lumen", "cosmos", "#8fdfff", "aurora", "graphic")
    ];

    private sealed record Encounter(string Name, string Genre, string Choice, string Avatar, string Species);
    private static Encounter Concept(string mechanic, bool spatial) => mechanic switch
    {
        "workshop" => new("Foundry", "PC workshop", "Build a machine within budget. Trade peak speed for enough cooling to pass the final benchmark.", "bot", "drones"),
        "race" => new("Apex", "Circuit racing", "Draft behind a rival to charge your boost. Decide which corner gives you enough road to pass.", "bot", "birds"),
        "city" => new("Dispatch", "Harbor courier", "Move parcels and passengers across the harbor. Switch cars or cut across the parks on foot to beat traffic.", "bot", "birds"),
        "expedition" => new("Shoals", "Island recovery", "Choose between a short swim in a strong current and a longer route on foot. Gather supplies on the islands.", "bot", "birds"),
        "harvest" when spatial => new("Deep", "Pearl diving", "Trace the shoal to find a pearl. Save a pulse for the jellyfish or use it to reach the next pearl.", "bot", "fish"),
        "harvest" => new("Cache", "Salvage", "Slip past the mines and collect scattered treasures. Decide when to bank energy and when to spend it.", "ship", "fish"),
        "switch" when spatial => new("Eaves", "Rooftop parkour", "Judge each gap on the rooftops. Leap from the gold mark or use a wall kick to correct a late jump.", "bot", "birds"),
        "switch" => new("Rush", "Lane runner", "Find a clear lane before each obstacle. Change early for safety or hold your line and cut across late.", "bot", "drones"),
        "duel" => new("Feint", "Arena duel", "Read the rival’s stance. Dodge at the last instant, then choose a fast counter or an aerial combo.", "bot", "motes"),
        "glide" when spatial => new("Lift", "Thermal flight", "Trade altitude for speed through the rings. Use rising air to set up the next turn.", "bird", "birds"),
        "glide" => new("Drift", "Rhythm flight", "Time a climb for each gap. Delay your next tap to dip under the upper edge.", "bird", "birds"),
        "sail" when spatial => new("Channel", "Offshore sailing", "Steer for the next pair of lanterns. Ease the sail for the turn or use the swell to carry you through.", "ship", "birds"),
        "sail" => new("Inlet", "Inshore sailing", "Catch the breeze to round each buoy. Trim the sail before the turn to hold a tighter line.", "ship", "birds"),
        "orbit" => new("Arc", "Orbital chase", "Reverse your orbit to catch the next target. Choose a safe arc around the hazards.", "comet", "motes"),
        "stack" => new("Spire", "Precision building", "Place each piece to keep the tower wide. Wait for alignment or commit before the next swing.", "orb", "drones"),
        "sling" => new("Volley", "Ballistics", "Pull back to launch. Weigh a shallow shot against a high arc to reach each target.", "orb", "motes"),
        "echo" => new("Echo", "Sequence memory", "Watch which symbols light up and replay the pattern. Group the flashes as the sequence grows.", "bee", "butterflies"),
        "deflect" => new("Ricochet", "Rebound puzzle", "Move the paddle to send the ball back at a new angle. Line up the last target without losing the ball.", "orb", "motes"),
        _ => throw new InvalidDataException("This interaction has no local recovery design.")
    };

    internal static PrototypeGame? Create(CodexJobPlan job, IEnumerable<GameVersion> history, string offer)
    {
        if (job.Source is not null || job.Mechanics is not { Count: > 0 } options || job.Format != "prototype") return null;
        var random = new Random(job.Seed);
        var prior = history.Where(v => PrototypeGame.IsId(v.GameId)).Select(v => PrototypeGame.Read(v.Manifest)).ToArray();
        var titles = prior.Select(g => g.Design.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var played = prior.Select(g => g.GameplayKey).ToHashSet(StringComparer.Ordinal);
        // Try combinations in memory before generating assets or running a playtest.
        var start = random.Next(options.Count);
        for (int attempt = 0; attempt < 48; attempt++)
        {
            var mechanic = options[(start + attempt) % options.Count];
            var scene = Concept(mechanic, job.Dimension == "3d");
            var place = Settings[random.Next(Settings.Length)];
            var title = $"{place.Place} {scene.Name}";
            if (titles.Contains(title)) continue;
            bool expedition = mechanic == "expedition";
            var water = expedition || mechanic is "sail" or "harvest";
            var slow = mechanic is "stack" or "echo" or "workshop";
            var style = job.Complexity;
            var risk = random.Next(3);
            var (power, rule) = risk switch
            {
                0 => ("focus", "pressure"),
                1 => ("guard", "insurance"),
                _ => ("surge", "overdrive")
            };
            var features = new List<string>();
            if (expedition)
            {
                features.Add("liquid");
                if (style >= 3) features.Add("inventory");
                if (style >= 4) features.Add("tides");
            }
            if (mechanic == "race") features.Add("ghost");
            if (style >= 3 && !slow) features.Add("highlights");
            if (style >= 4 && mechanic is not ("workshop" or "echo")) features.Add("rewind");
            var cues = new List<PrototypeCue>
            {
                new("First light", scene.Species, "guide", 12, 6, 5, 6),
                new("The crossing", scene.Species, "shelter", 18, 8, 4, 8)
            };
            if (style >= 3) cues.Add(new("Home stretch", scene.Species, "follow", 24, 6, 4, 8));
            var design = new PrototypeDesign(title, scene.Genre, scene.Choice, mechanic, place.Theme, scene.Avatar,
                slow ? "precision" : PrototypeGame.Twists[random.Next(PrototypeGame.Twists.Count)],
                slow ? 2 : 3, mechanic == "workshop" ? 6 : Math.Clamp(3 + style, 5, 7), place.Accent,
                power, slow ? ["combo", "battery"] : ["battery", rule], slow ? "clear" : place.Weather,
                water ? "water" : "dry", water ? "tide" : mechanic is "glide" ? "wind" : "natural", [],
                expedition ? ["run", "swim", "gather"] : [], [.. cues], [.. features],
                expedition || mechanic is "city" or "workshop" ? "continuous" : "checkpoints",
                place.Style, offer == GameOffers.Off ? null : offer, style);
            var game = new PrototypeGame(1, job.GameId, job.Seed, job.Dimension, 0, design);
            if (!played.Contains(game.GameplayKey)) return game;
        }
        return null;
    }
}
