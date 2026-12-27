using System.Text.Json;
using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// A polish pass edits one playable version. Existing campaigns keep their history and exact length.
internal static class GamePolish
{
    internal static string Brief(GameVersion source, string idea)
    {
        var direction = string.IsNullOrWhiteSpace(idea)
            ? "Review the opening and the main encounter. Make a coherent pass across at least two of controls, visual feedback, surroundings and balance. Tie each change to a player action or cue."
            : $"Build a noticeable improvement around the owner's request. Review how it reads in the opening and during the core action, then revise the weakest part. Owner's direction: {idea}";
        var keep = PrototypeGame.IsId(source.GameId)
            ? "Preserve the title, genre, main action, avatar and theme. Build on the existing physics, agent cues and rules. Retain all prior activities, features and challenges. Keep the pitch accurate."
            : OriginalGame.IsId(source.GameId)
                ? "Keep the title, hero, movement and goal. Refine the layout, palette or move budget."
                : "Refine the timing, balance or layout within the original game rules.";
        return $"Polish the selected game. Preserve its identity and format. No extra levels. {keep} {direction}";
    }

    internal static string FixBrief(BugReport report) =>
        "Bug fix only. Reproduce the reported issue mentally. Change only the smallest relevant game settings. " +
        "Keep the title, controls, genre, characters, theme, level count, original goals and unrelated rules. " +
        "If the issue requires engine code or cannot be fixed by the schema, return the original settings unchanged. " +
        $"Observed: {report.Actual}\nExpected: {report.Expected}\nReproduction steps: {report.Steps}";

    internal static string Baseline(GameVersion source) =>
        PrototypeGame.IsId(source.GameId) ? JsonSerializer.Serialize(PrototypeGame.Read(source.Manifest).Design with
            { Complexity = null, Tuning = null, VisualDetail = null }, JsonSerializerOptions.Web) :
        OriginalGame.IsId(source.GameId) ? JsonSerializer.Serialize(OriginalGame.Read(source.Manifest).Design, JsonSerializerOptions.Web) :
        CodexGameplay.Brief(source.GameId, source.Manifest);

    internal static async Task<string> BuildAsync(string root, GameVersion source, int seed, string? proposal,
        Action<UpgradeProgress>? progress, CancellationToken ct, bool fix = false, string? workspace = null, string? localOffer = null,
        int complexity = GameComplexity.Default, bool addCourse = false, PrototypeLocks locks = default,
        bool refineOnly = false, PrototypeDirections? directions = null, bool automatic = false, bool preserveEdition = false,
        bool rebuildArtwork = true, bool improveGeometry = false)
    {
        ct.ThrowIfCancellationRequested();
        GameComplexity.Validate(complexity);
        CheckLockScope(source, fix, locks);
        var courseCount = directions?.CoursesToAdd ?? (addCourse ? 1 : 0);
        addCourse = courseCount > 0;
        progress?.Invoke(new(15, fix ? "Preparing the proposed correction." : locks != default
            ? "Refining the game while keeping your locked settings." : "Refining pacing, presentation and balance."));
        string result;
        if (PrototypeGame.IsId(source.GameId))
        {
            var parent = PrototypeGame.Read(source.Manifest);
            var prior = parent.Design;
            if (addCourse) CourseUpgrade.RequireSpace(parent, courseCount);
            var grade = parent.Edition + (fix || preserveEdition && !addCourse ? 0 : Math.Max(1, courseCount));
            var level = Math.Max(complexity, parent.Complexity);
            var graphics = directions?.Graphics == true;
            var visualRequest = graphics || directions?.ArtStyle is not null || directions?.Weather is not null;
            var localGeneralPass = proposal is null && !visualRequest;
            var generalGraphics = !locks.Look && !addCourse && !refineOnly && (localGeneralPass || automatic);
            var polishGraphics = !fix && (graphics || generalGraphics);
            var visualStep = directions?.DeepGraphics == true && parent.VisualDetail < 3 ? 3 - parent.VisualDetail : 1;
            int? detail = polishGraphics ? Math.Min(parent.VisualDetail + visualStep, PrototypeGame.MaxVisualDetail) : prior.VisualDetail;
            if (directions?.VisualTarget is int detailTarget)
                detail = detailTarget == 0 ? null : detailTarget;
            var next = proposal is not null ? PrototypeGame.Read(proposal).Design :
                addCourse ? CourseUpgrade.Local(parent) : visualRequest ? prior : Tune(prior, grade, level, locks.Feel);
            next = next with { Title = prior.Title, Genre = prior.Genre, Theme = prior.Theme,
                Avatar = prior.Avatar, Mechanic = prior.Mechanic, ArtStyle = next.ArtStyle ?? prior.ArtStyle,
                Complexity = fix ? prior.Complexity : level, Tuning = prior.Tuning, VisualDetail = detail };
            next = next with
            {
                FieldStrength = next.FieldStrength ?? prior.FieldStrength,
                ScoreEffect = next.ScoreEffect ?? prior.ScoreEffect,
                Encounters = fix || next.Encounters is not { Length: > 0 } ? prior.Encounters :
                    [.. parent.Encounters.Union(next.Encounters)]
            };
            if (!fix)
            {
                if (graphics && !addCourse && !improveGeometry)
                    next = next with { ArtStyle = directions?.VisualTarget is >= 5 ? next.ArtStyle : prior.ArtStyle, Weather = prior.Weather };
                next = directions?.Frame(next) ?? next;
                next = next with
                {
                    Challenges = [.. parent.BonusRounds.Union(next.Challenges ?? [])],
                    Activities = [.. parent.Actions.Union(next.Activities ?? [])],
                    Features = [.. parent.Extras.Union(next.Features ?? [])],
                    SaveMode = PreserveSaving(parent.SaveMode, next.SaveMode),
                    Surface = parent.Actions.Any(a => a is "sail" or "swim") ? "water" : next.Surface
                };
                if (refineOnly)
                {
                    if (addCourse) throw new InvalidDataException("A refinement cannot extend a game.");
                    next = next with
                    {
                        Challenges = prior.Challenges, Target = prior.Target, Activities = prior.Activities,
                        Features = prior.Features, SaveMode = prior.SaveMode, Power = prior.Power, Rules = prior.Rules,
                        Monetization = prior.Monetization
                    };
                    // A proposed extra round can be the only change. Improve the
                    // guidance instead of growing the demo or repeating the call.
                    if (next.Pace == prior.Pace && next.Twist == prior.Twist && next.Accent == prior.Accent &&
                        next.Weather == prior.Weather && next.Surface == prior.Surface && next.Physics == prior.Physics &&
                        next.ArtStyle == prior.ArtStyle && (next.Cues ?? []).SequenceEqual(parent.Cues))
                        next = next with { Cues = Tune(prior, grade, level, true).Cues };
                }
                next = locks.Apply(parent, next, addCourse);
            }
            var updated = parent with
            {
                Seed = seed, Edition = grade, Design = next,
                PreviousCourses = addCourse ? CourseUpgrade.Expand(parent, next, seed, courseCount, locks) : parent.PreviousCourses
            };
            if (!fix)
            {
                if (updated.VisualDetail > parent.VisualDetail)
                    progress?.Invoke(new(35, "Applying the lighting, material and scene contrast pass."));
                if (rebuildArtwork && !locks.Look)
                    updated = await PrototypeArtwork.AttachAsync(updated, root,
                        text => progress?.Invoke(new(38, text)), ct, parent, improveGeometry);
                directions?.Check(updated);
            }
            result = updated.ToJson();
        }
        else
        {
            var spec = JsonNode.Parse(source.Manifest)!.AsObject();
            var update = proposal is null ? null : JsonNode.Parse(proposal)!.AsObject();
            spec["seed"] = seed;
            if (OriginalGame.IsId(source.GameId))
            {
                var parent = OriginalGame.Read(source.Manifest);
                var old = parent.Design;
                var design = proposal is null ? TunePuzzle(old, parent) : OriginalGame.Read(proposal).Design;
                if (old.Goal != design.Goal || old.Movement != design.Movement)
                    throw new InvalidDataException("A polish pass must preserve the goal and movement.");
                spec["design"] = JsonSerializer.SerializeToNode(design with { Title = old.Title, Hero = old.Hero },
                    JsonSerializerOptions.Web);
                if (!fix && !preserveEdition) spec["edition"] = parent.Edition + 1;
            }
            else if (update is not null)
            {
                foreach (var key in new[] { "flowers", "windInterval", "dangerLimit", "variant", "tuning" })
                    if (update[key] is { } value) spec[key] = value.DeepClone();
            }
            else if (source.GameId == "lantern-orchard")
            {
                int wind = spec["windInterval"]!.GetValue<int>();
                spec["windInterval"] = wind == 8 ? 6 : wind + 1;
                spec["dangerLimit"] = Math.Min(7, spec["dangerLimit"]!.GetValue<int>() + 1);
            }
            else if (source.GameId == "tidal-post")
                spec["variant"] = (spec["variant"]!.GetValue<int>() + 1) % 4;
            else
                spec["tuning"] = ((spec["tuning"]?.GetValue<int>() ?? 0) + 1) % 4;
            result = ArcadeSpecs.Validate(spec.ToJsonString()).Json;
        }
        var offers = proposal is null ? localOffer ?? GameOffers.Read(source.Manifest) : GameOffers.Read(proposal);
        result = GameOffers.Apply(result, refineOnly ? GameOffers.Read(source.Manifest) : offers);
        Check(source, result, seed, fix, addCourse, locks, directions?.Graphics == true, courseCount, preserveEdition);
        progress?.Invoke(new(65, fix ? "Checking the candidate in Godot." : "Checking the polished version in Godot."));
        var report = await CodexCandidateTest.VerifyAsync(root, result, source.GameId, ct, workspace);
        if (PrototypeGame.IsId(source.GameId) && PrototypeGame.Read(result).Courses.Count > 0 &&
            report.Rounds.Any(r => (r.Mode == "main" || r.Mode.StartsWith("course", StringComparison.Ordinal)) && r.Status != "win"))
            throw new InvalidDataException("A course did not pass its playtest. The selected version is unchanged.");
        if (directions?.DeepGraphics == true)
        {
            var candidate = PrototypeGame.Read(result);
            if (candidate.HasPerspective)
            {
                var previous = PrototypeGame.Read(source.Manifest);
                using var lab = new GodotLab(root);
                var views = new[] { RenderScenario.Opening, new RenderScenario(3, 1, true, true) };
                int lostVisibility = 0;
                for (int i = 0; i < views.Length; i++)
                {
                    progress?.Invoke(new(75 + i * 8, $"Comparing objective visibility in rendered view {i + 1} of {views.Length}."));
                    var baseline = await lab.InspectAsync(previous, ct, views[i]);
                    var updated = await lab.InspectAsync(candidate, ct, views[i]);
                    if (Math.Min(baseline.TargetSamples, updated.TargetSamples) >= 5 &&
                        updated.MinTargetContrast < 2 && updated.MinTargetContrast < baseline.MinTargetContrast * .7)
                        lostVisibility++;
                }
                if (lostVisibility == views.Length)
                    throw new InvalidDataException("The graphics playtest found unreadable objective cues in both views.");
            }
        }
        return result;
    }

    private static string PreserveSaving(string previous, string? proposal) =>
        previous == "continuous" || proposal is null || proposal == "scores" ? previous : proposal;

    internal static PrototypeDesign Tune(PrototypeDesign design, int edition, int complexity, bool keepFeel)
    {
        // When pace and target are locked, refine the guidance instead.
        // Early prototypes can predate agents altogether.
        if (keepFeel && design.Cues is not { Length: > 0 })
        {
            var species = design.Mechanic switch
            {
                "harvest" => "fish",
                "glide" or "sail" or "expedition" or "city" => "birds",
                "race" or "workshop" => "drones",
                _ => "motes"
            };
            design = design with { Cues = [new("Wayfinders", species, "guide", 10, 6, 6, 7)] };
        }
        else if ((keepFeel || complexity >= 3) && design.Cues is { Length: > 0 } stages)
        {
            var cues = stages.ToArray();
            var index = Math.Max(0, edition - 1) % cues.Length;
            var cue = cues[index];
            cues[index] = cue.Behavior is "guide" or "follow"
                ? cue with { Cohesion = Math.Min(10, cue.Cohesion + 1), Agility = Math.Min(10, cue.Agility + 1) }
                : cue with { Separation = Math.Min(10, cue.Separation + 1) };
            if (keepFeel && cues[index] == cue)
                cues[index] = cue with { Count = cue.Count >= 18 ? cue.Count - 3 : cue.Count + 2 };
            design = design with { Cues = cues };
        }
        var existing = design.Challenges ?? [];
        var extra = PrototypeGame.Challenges.Except(existing).OrderBy(name => name switch
        {
            "storm" when design.Mechanic is "sail" or "glide" => -2,
            "endurance" when design.Mechanic is "expedition" or "harvest" => -2,
            "moonlight" when design.Mechanic is "sling" or "orbit" => -2,
            "relax" when design.Mechanic is "echo" or "stack" => -2,
            _ => 0
        }).FirstOrDefault();
        if (complexity > 1 && existing.Length < 2 && extra is not null)
            design = design with { Challenges = [.. existing, extra] };
        if (keepFeel) return design;
        if (edition % 2 == 1)
            return design with { Pace = design.Pace > 3 ? design.Pace - 1 : design.Pace == 3 ? 2 : design.Pace + 1 };
        return design with { Target = design.Target > 6 ? design.Target - 1 : design.Target == 6 ? 5 : design.Target + 1 };
    }

    private static GameDesign TunePuzzle(GameDesign old, OriginalGame parent)
    {
        if (parent.Endless) return PuzzleLayouts.Arena(old, parent.Edition + 1);
        string[] themes = ["reef", "grove", "ember", "orchid"];
        return old with { Moves = Math.Min(100, old.Moves + 2),
            Theme = themes[(Array.IndexOf(themes, old.Theme) + 1) % themes.Length] };
    }

    private static void CheckLockScope(GameVersion source, bool fix, PrototypeLocks locks)
    {
        if (locks != default && (fix || !PrototypeGame.IsId(source.GameId)))
            throw new InvalidDataException("Only a prototype upgrade can lock settings.");
    }

    internal static void Check(GameVersion source, string manifest, int seed, bool fix = false, bool addCourse = false,
        PrototypeLocks locks = default, bool graphics = false, int? courses = null, bool preserveEdition = false)
    {
        CheckLockScope(source, fix, locks);
        var courseCount = courses ?? (addCourse ? 1 : 0);
        addCourse = courseCount > 0;
        if (addCourse && (fix || !PrototypeGame.IsId(source.GameId)))
            throw new InvalidDataException("Only a prototype upgrade can add a course.");
        var original = JsonNode.Parse(source.Manifest)!;
        var result = JsonNode.Parse(manifest)!;
        var advance = fix || preserveEdition && !addCourse ? 0 : Math.Max(1, courseCount);
        var offerChanged = GameOffers.Read(source.Manifest) != GameOffers.Read(manifest);
        if (fix && offerChanged) throw new InvalidDataException("A bug fix must preserve the test monetization model.");
        if (fix && (!JsonNode.DeepEquals(original["seed"], result["seed"]) || JsonNode.DeepEquals(original, result)))
            throw new InvalidDataException("No focused game data fix was found. The report stays open for developer review.");
        if (result["gameId"]!.GetValue<string>() != source.GameId || result["seed"]!.GetValue<int>() != seed ||
            !JsonNode.DeepEquals(original["platform"], result["platform"]) ||
            new[] { "soundtrack","animationDetail","interfaceDetail","performanceDetail","aiDetail","worldDetail","storyLines" }
                .Any(key => !JsonNode.DeepEquals(original[key],result[key])) ||
            !JsonNode.DeepEquals(original["previousLevels"], result["previousLevels"]) ||
            !JsonNode.DeepEquals(original["components"], result["components"]))
            throw new InvalidDataException("The selected game and its saved history must stay intact.");
        if (PrototypeGame.IsId(source.GameId))
        {
            var before = PrototypeGame.Read(source.Manifest);
            var after = PrototypeGame.Read(manifest);
            locks.Check(before, after, addCourse);
            var a = before.Design;
            var b = after.Design;
            if (graphics && after.VisualDetail <= before.VisualDetail &&
                before.ArtStyle == after.ArtStyle && before.Weather == after.Weather &&
                a.ScoreEffect == b.ScoreEffect && JsonNode.DeepEquals(original["mesh"], result["mesh"]) &&
                a.Accent.Equals(b.Accent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This pass found no further graphics improvement. Request a specific art style, palette or weather change.");
            if (!CourseUpgrade.Matches(before, after, courseCount, locks))
                throw new InvalidDataException("Preserve all previous courses and vary the conditions for each new layout.");
            if (before.Dimension != after.Dimension || before.Edition + advance != after.Edition ||
                after.Complexity < before.Complexity || (fix && a.Complexity != b.Complexity) ||
                a.Title != b.Title || a.Genre != b.Genre || a.Avatar != b.Avatar || a.Theme != b.Theme ||
                a.Mechanic != b.Mechanic || a.Tuning != b.Tuning || after.VisualDetail < before.VisualDetail ||
                (fix && a.VisualDetail != b.VisualDetail) || (before.Mesh is not null && after.Mesh is null) ||
                (fix && !JsonNode.DeepEquals(original["mesh"], result["mesh"])) ||
                (fix && (!before.BonusRounds.SequenceEqual(after.BonusRounds) || before.SaveMode != after.SaveMode ||
                    !before.Actions.ToHashSet().SetEquals(after.Actions) || !before.Extras.ToHashSet().SetEquals(after.Extras))) ||
                (!fix && (before.Encounters.Except(after.Encounters).Any() || before.BonusRounds.Except(after.BonusRounds).Any() || before.Actions.Except(after.Actions).Any() ||
                    before.Extras.Except(after.Extras).Any() || PreserveSaving(before.SaveMode, after.SaveMode) != after.SaveMode)) ||
                (!offerChanged && JsonNode.DeepEquals(original["mesh"], result["mesh"]) && before.VisualDetail == after.VisualDetail && before.ForcePercent == after.ForcePercent &&
                 a.ScoreEffect == b.ScoreEffect && a.Pace == b.Pace && a.Target == b.Target && a.Accent == b.Accent && before.Weather == after.Weather &&
                 before.ArtStyle == after.ArtStyle && before.Surface == after.Surface && before.SaveMode == after.SaveMode && before.GameplayKey == after.GameplayKey &&
                 before.BonusRounds.ToHashSet().SetEquals(after.BonusRounds) && before.Cues.SequenceEqual(after.Cues)))
                throw new InvalidDataException("Polish must improve the same game beyond its description or seed.");
        }
        else if (OriginalGame.IsId(source.GameId))
        {
            var a = OriginalGame.Read(source.Manifest);
            var b = OriginalGame.Read(manifest);
            if (a.Edition + advance != b.Edition || a.View != b.View || a.Endless != b.Endless ||
                a.Design.Title != b.Design.Title || a.Design.Hero != b.Design.Hero ||
                a.Design.Movement != b.Design.Movement || a.Design.Goal != b.Design.Goal ||
                (!offerChanged && JsonNode.DeepEquals(original["design"], result["design"])))
                throw new InvalidDataException("Keep the puzzle identity and refine its board, palette or balance.");
        }
        else if (!offerChanged && CodexGameplay.Changes(source.GameId, source.Manifest, manifest).Count == 0)
            throw new InvalidDataException("This pass repeats the selected version.");
    }

    internal static GameVersion Version(GameVersion parent, string id, string manifest, IReadOnlyList<GameVersion> versions)
    {
        int pass = PrototypeGame.IsId(parent.GameId) ? PrototypeGame.Read(manifest).Edition :
            OriginalGame.IsId(parent.GameId) ? OriginalGame.Read(manifest).Edition : 1;
        if (!PrototypeGame.IsId(parent.GameId) && !OriginalGame.IsId(parent.GameId))
        {
            var byId = versions.Where(v => v.GameId == parent.GameId).ToDictionary(v => v.Id);
            var prior = parent;
            while (prior.ParentId is { } previous && byId.Remove(previous, out prior)) pass++;
        }
        return new(id, parent.GameId, $"{GameUpgrade.Title(parent)} · Polish {pass}", manifest, parent.Id, DateTimeOffset.UtcNow);
    }
}
