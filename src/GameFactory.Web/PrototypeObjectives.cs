using GameFactory.Core;

namespace GameFactory.Web;

// Group by the task that earns progress. A new camera, setting, avatar or power
// can change the controls without changing what the player needs to accomplish.
internal static class PrototypeObjectives
{
    // Change the question the designer starts with, even after every control
    // scheme has appeared. These are lenses, never extra required mechanics.
    private static readonly string[] Questions =
    [
        "Can the same action that keeps you safe also cost you your best opportunity?",
        "What can a player learn from watching the world instead of reading instructions?",
        "Could holding back be a more skillful choice than spending a power immediately?",
        "Which familiar risk from an unrelated sport or craft could change the player's tactics?",
        "Can a change in timing make the same encounter reward two styles of play?",
        "What surprising interaction can two existing rules create when used together?",
        "What difficult choice could a player discover by making a small, recoverable mistake?",
        "What would a skilled player notice in the environment a second before a newcomer?"
    ];

    internal static string Question(int offset) => Questions[offset % Questions.Length];

    internal static string Group(PrototypeGame game) => Group(game.Design.Mechanic, game.Dimension);

    internal static string Group(string mechanic, string dimension) => (mechanic, dimension) switch
    {
        ("sail" or "glide", "3d") => "gates",
        ("glide" or "switch", "2d") => "dodge",
        ("harvest" or "expedition" or "orbit", _) => "collect",
        ("sling" or "deflect", _) => "targets",
        _ => mechanic
    };

    internal static string Decision(string mechanic, string dimension) => mechanic switch
    {
        "sail" when dimension == "3d" => "read the swells to steer between buoys",
        "sail" => "trim the sail to round each buoy",
        "glide" when dimension == "3d" => "trade altitude for speed to fly through rings",
        "glide" => "time each climb to clear a gap",
        "switch" when dimension == "3d" => "time wall kicks to land on rooftops",
        "switch" => "change lanes to dodge obstacles",
        "harvest" when dimension == "3d" => "follow fish and time pulses to recover pearls",
        "harvest" => "weave past hazards to gather treasure",
        "expedition" => "choose safe routes to recover island treasures",
        "orbit" => "reverse orbit to collect beacons",
        "sling" => "judge launch angles to hit targets",
        "deflect" => "angle rebounds to break targets",
        "stack" => "time drops to balance a tower",
        "echo" => "memorize and repeat a sequence",
        "city" => "plan city deliveries around traffic",
        "workshop" => "balance cost and cooling to build a working PC",
        "race" => "time boosts to overtake rivals",
        "duel" => "dodge and counter to defeat a rival",
        _ => throw new ArgumentException("Unknown prototype interaction.", nameof(mechanic))
    };

    internal static string[][] Assign(string[] eligible, string dimension, int count, int complexity, PrototypeGame[] prior)
    {
        var objectives = prior.Select(Group).Distinct().ToList();
        var played = prior.CountBy(Group).ToDictionary();
        var mechanics = prior.Select(game => game.Design.Mechanic).Distinct().ToList();
        bool World(string mode) => (dimension == "3d" || complexity >= 4) &&
            (mode is "city" or "sail" or "expedition" or "workshop" or "race" or "duel" or "glide" ||
                dimension == "3d" && (mode is "harvest" or "switch"));

        // After every objective has appeared there may still be untried controls.
        // For instance, a dive and an expedition both count as collecting treasure.
        // Keep the most recent objective in reserve even if its controls can change.
        var groups = eligible.OrderBy(m => mechanics.Contains(m))
            .ThenByDescending(World).ThenByDescending(mechanics.IndexOf)
            .ThenBy(_ => Random.Shared.Next()).GroupBy(m => Group(m, dimension))
            .Select(group =>
            {
                var age = objectives.IndexOf(group.Key);
                var modes = group.ToArray();
                var rank = age switch
                {
                    -1 => 0,
                    > 0 when !mechanics.Contains(modes[0]) => 1,
                    >= 3 => 2,
                    _ => 3
                };
                return (Modes: modes, Rank: rank, Plays: played.GetValueOrDefault(group.Key), Age: age);
            })
            .OrderBy(g => g.Rank)
            .ThenBy(g => g.Rank == 2 ? g.Plays : 0)
            .ThenByDescending(g => g.Rank != 3 && World(g.Modes[0]))
            .ThenByDescending(g => g.Age).ToArray();

        // If exclusions leave too few objectives, use every remaining distinct
        // interaction before repeating any one of them to fill the approved batch.
        if (groups.Length < count)
        {
            var pool = groups.Select(g => g.Modes[0]).Concat(groups.SelectMany(g => g.Modes.Skip(1))).ToArray();
            return Enumerable.Range(0, count).Select(i => new[] { pool[i % pool.Length] }).ToArray();
        }

        // Every offered option is selectable by the provider. Keep familiar
        // alternatives out of the approval while fresher options are available.
        var best = groups[0];
        var options = best.Rank == 3 ? 1 : groups.TakeWhile(g =>
            g.Rank == best.Rank && (best.Rank != 2 || g.Plays == best.Plays) &&
            World(g.Modes[0]) == World(best.Modes[0])).Count();
        var choices = groups.Take(Math.Clamp(options, count, 3 * count)).Select(g => g.Modes[0]).ToArray();
        return Enumerable.Range(0, count).Select(i => choices.Where((_, j) => j % count == i).ToArray()).ToArray();
    }
}
