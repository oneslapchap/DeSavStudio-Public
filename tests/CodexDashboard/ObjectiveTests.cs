using System.Text;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Web;

internal static class ObjectiveTests
{
    internal static void Run()
    {
        var planner = new NewGamePlanner();
        static string[] Modes(NewGameConcept[] jobs) => jobs.SelectMany(j => j.Mechanics!).ToArray();
        static string[] Goals(NewGameConcept[] jobs) => Modes(jobs).Select(m => PrototypeObjectives.Group(m, "3d")).ToArray();

        Check(PrototypeObjectives.Group("glide", "3d") == PrototypeObjectives.Group("sail", "3d") &&
            PrototypeObjectives.Group("glide", "2d") != PrototypeObjectives.Group("sail", "2d") &&
            PrototypeObjectives.Group("switch", "2d") == PrototypeObjectives.Group("glide", "2d") &&
            PrototypeObjectives.Group("switch", "3d") != PrototypeObjectives.Group("glide", "3d"),
            "judge the actual task in each view");
        foreach (var mechanic in new[] { "sail", "glide" })
        {
            var original = Saved(mechanic, 1);
            var polish = Saved(mechanic, 2, original);
            var library = new LibrarySnapshot([polish, original], [], [], new(), new Dictionary<string, bool>())
            {
                DeletedGameIds = new HashSet<string> { original.GameId }
            };
            foreach (var idea in new[] { "", "Rain and realistic lighting", "A comic book world", "Moonlit gardens" })
            {
                var jobs = planner.Plan(idea, "3d", 4, library.Versions, complexity: 5);
                Check(library.VisibleVersions.Count == 0 && !Modes(jobs).Any(m => m is "sail" or "glide"),
                    "open and art directions remember gates in Trash");
                Check(jobs.All(job => job.Brief.Contains("rings and between buoys") &&
                    !job.Brief.Contains("Private") && !job.Brief.Contains(original.GameId) &&
                    job.Brief.Contains(job.Theme, StringComparison.OrdinalIgnoreCase) &&
                    (idea == "" || job.Theme == job.Genre + "." && job.Brief.EndsWith(idea, StringComparison.Ordinal))),
                    "approval and prompt share player decisions without revealing history");
                if (idea.StartsWith("Rain"))
                    Check(jobs.All(job => job.Directions is { Weather: "rain", ArtStyle: "natural" }),
                        "appearance survives objective selection");
            }
            foreach (var (request, wanted) in new[] { ("Fly over the peaks", "glide"),
                ("Flying through rings", "glide"), ("Sailing in rain", "sail") })
            {
                var job = planner.Plan(request, "3d", 1, library.Versions).Single();
                Check(job.Mechanics!.SequenceEqual([wanted]) && !job.Brief.Contains("Avoid another gate"),
                    "explicit direction outranks history");
            }
        }

        for (var trial = 0; trial < 8; trial++)
        {
            var first = planner.Plan("", "3d", 4, []);
            var prior = first.Select((job, i) => Saved(job.Mechanics![0], i)).ToArray();
            var second = planner.Plan("", "3d", 4, prior);
            foreach (var batch in new[] { first, second })
            {
                var goals = Goals(batch);
                Check(batch.All(j => j.Mechanics is { Count: > 0 }) && goals.Distinct().Count() == goals.Length,
                    "every possible approval has distinct sibling objectives");
            }
            Check(!Goals(second).Intersect(prior.Select(v => PrototypeObjectives.Group(PrototypeGame.Read(v.Manifest)))).Any(),
                "use untried goals before recycling familiar ones");
        }

        // The latest save is a child of the earliest project. Input order is
        // deliberately different from play history, as in imports from another Mac.
        var cycle = PrototypeGame.Mechanics.Where(m => m != "duel").OrderBy(m => m is "sail" or "glide" ? 0 : 1)
            .Select((m, i) => Saved(m, i)).ToList();
        var latest = Saved("sail", 100, cycle.Single(v => PrototypeGame.Read(v.Manifest).Design.Mechanic == "sail"));
        cycle.Insert(1, latest);
        var afterCycle = planner.Plan("Snow", "3d", 4, cycle);
        Check(!Modes(afterCycle).Any(m => m is "sail" or "glide") && Goals(afterCycle).Distinct().Count() >= 4,
            "recent objectives remain in reserve after all mechanics have appeared");
        // All goals have appeared, but expedition, orbit and deflect are still
        // unused. The provider may choose any option in a brainstorm.
        string[] played = ["sail", "glide", "harvest", "duel", "race", "switch", "city", "workshop", "stack", "sling", "echo"];
        var saturated = played.Select((mode, index) => Saved(mode, index)).ToList();
        foreach (var idea in new[] { "", "Rain and realistic lighting" })
        {
            var fresh = Modes(planner.Plan(idea, "3d", 1, saturated, allowMature: true, complexity: 5));
            Check(fresh.Length > 0 && !fresh.Intersect(played).Any(), "try unused controls before recycling the oldest 3D scenes");
        }
        Check(Modes(planner.Plan("A sailing game", "3d", 1, saturated)).SequenceEqual(["sail"]),
            "an explicit sailing brief still wins after a full rotation");
        saturated.AddRange(new[] { "expedition", "orbit", "deflect" }.Select((mode, i) => Saved(mode, i + 20)));
        Check(!Modes(planner.Plan("", "3d", 1, saturated, allowMature: true)).Any(m => m is "sail" or "glide"),
            "favor less frequent goals once every control has been used");
        foreach (var idea in new[] { "Avoid gates", "No sailing or flying", "Without flying and sailing" })
            Check(!Modes(planner.Plan(idea, "3d", 4, [])).Any(m => m is "sail" or "glide"), "gate exclusions");
        foreach (var idea in new[] { "No more sailing", "Not another sailing game", "I don't want another sailing game" })
            Check(!Modes(planner.Plan(idea, "3d", 4, [])).Contains("sail"), "a request to avoid another sailboat is an exclusion");

        var limited = PrototypeObjectives.Assign(["sail", "glide", "city"], "3d", 4, 2, []);
        Check(limited.Length == 4 && limited.Take(3).SelectMany(m => m).Distinct().Count() == 3 &&
            limited.Take(2).Select(m => PrototypeObjectives.Group(m.Single(), "3d")).Distinct().Count() == 2,
            "fill restricted batches using every goal, then control, before repeating");
        var restricted = PrototypeObjectives.Assign(["sail", "glide", "stack"], "3d", 1, 2,
            [PrototypeGame.Read(latest.Manifest), PrototypeGame.Read(Saved("stack", 10).Manifest)]);
        Check(restricted.Single().SequenceEqual(["stack"]), "prefer a different goal to the latest gate course");
        var direction = new string('界', 510);
        var longJob = planner.Plan(direction, "3d", 1, cycle).Single();
        Check(longJob.Brief.EndsWith(direction, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(longJob.Brief) <= 2000,
            "optional history hints fit the provider byte budget and preserve owner text");
        Console.WriteLine("OBJECTIVES_PASS gates dimensions decisions trash exclusions siblings rotation shortages budget");
    }

    private static GameVersion Saved(string mechanic, int turn, GameVersion? parent = null)
    {
        var id = parent?.GameId ?? $"prototype-{Guid.NewGuid():N}-0";
        var design = new PrototypeDesign("Private title", "Private genre", "Private pitch", mechanic,
            "reef", "ship", "gusts", 2, 4, "#ffe178", "focus", ["combo", "battery"], Surface: "water",
            Activities: mechanic == "expedition" ? ["run", "gather", "dash"] : null);
        var manifest = new PrototypeGame(1, id, 42, "3d", parent is null ? 0 : 1, design).ToJson();
        return new(Guid.NewGuid().ToString("N"), id, design.Title, manifest, parent?.Id, DateTimeOffset.UnixEpoch.AddDays(turn));
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception($"Objective planner failed to {message}.");
    }
}
