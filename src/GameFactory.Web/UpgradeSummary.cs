using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Compare the saved game data, independently of the prompt or playtest outcome.
internal static class UpgradeSummary
{
    internal static IReadOnlyList<string> Created(GameVersion version)
    {
        if (PrototypeGame.IsId(version.GameId))
        {
            var game = PrototypeGame.Read(version.Manifest);
            var design = game.Design;
            List<string> summary =
            [
                $"Built a {game.Dimension.ToUpperInvariant()} {design.Genre} game. {design.Pitch}",
                $"{game.Artwork}. {Name(game.ArtStyle)} art, {game.Weather} weather and {game.Field} physics at {game.ForcePercent}%."
            ];
            if (design.ScoreEffect is { } effect) summary.Add($"Added {effect} on scoring.");
            if (game.AnimationDetail > 0) summary.Add($"Animation and movement feedback · tier {game.AnimationDetail}.");
            if (game.InterfaceDetail > 0) summary.Add($"Interface accessibility · tier {game.InterfaceDetail}.");
            if (game.AiDetail > 0) summary.Add($"Rival tactics · tier {game.AiDetail}.");
            if (game.WorldDetail > 0) summary.Add($"World layout · tier {game.WorldDetail}.");
            if (game.PerformanceDetail > 0) summary.Add($"Rendering optimizations · tier {game.PerformanceDetail}.");
            if (game.StoryLines is { } lines) summary.Add($"Added {lines.Length} dialogue beats.");
            if (game.Photorealistic) summary.Add("Applied natural surface materials and atmospheric lighting.");
            if (game.Soundtrack is not null)
                summary.Add($"Set up adaptive music with {game.MusicTracks.Count} tracks from the local sound bank.");
            if (game.Courses.Count > 0) summary.Add($"Built {game.Courses.Count + 1} playable courses.");
            if (game.BonusRounds.Count > 0) summary.Add($"Added {Join(game.BonusRounds.ToArray())} challenges.");
            if (game.Encounters.Count > 0) summary.Add($"Added treasure rivals · {Join(game.Encounters.Select(Name).ToArray())}.");
            if (game.Extras.Count > 0) summary.Add($"Included {Join(game.Extras.Select(Label).ToArray())}.");
            return summary;
        }
        if (!OriginalGame.IsId(version.GameId)) return [];
        var board = OriginalGame.Read(version.Manifest);
        var count = GameCampaign.Count(version.Manifest);
        var scope = board.Endless ? "an endless arena" : count == 1 ? "one level" : $"{count} levels";
        return [$"Built {scope} around {Label(board.Design.Goal)} with {Label(board.Design.Movement)} movement."];
    }

    internal static IReadOnlyList<string> Describe(GameVersion before, GameVersion after)
    {
        if (before.GameId != after.GameId || before.Manifest == after.Manifest) return [];
        List<string> summary = [];
        if (GameOffers.Read(before.Manifest) != GameOffers.Read(after.Manifest))
            summary.Add(GameOffers.Read(after.Manifest) == GameOffers.Off
                ? "Removed all test monetization." : "Updated monetization. " + GameOffers.Summary(after.Manifest));
        if (PrototypeGame.IsId(after.GameId))
            return [.. summary, .. Prototype(PrototypeGame.Read(before.Manifest), PrototypeGame.Read(after.Manifest))];

        var oldLevels = Levels(before.Manifest);
        var newLevels = Levels(after.Manifest);
        var delta = newLevels.Count - oldLevels.Count;
        if (delta > 0)
            summary.Add($"Added {delta} {(delta == 1 ? "level" : "levels")} for a total of {newLevels.Count}.");
        if (delta < 0)
            summary.Add($"This version has {-delta} fewer {(-delta == 1 ? "level" : "levels")} ({newLevels.Count} total).");

        // The root is the last level. Compare it with the same level number in
        // the other version, even if a later upgrade added a different finale.
        var common = Math.Min(oldLevels.Count, newLevels.Count);
        List<(int Level, string Text)> edits = [];
        for (var i = 0; i < common; i++)
        {
            if (oldLevels[i] == newLevels[i]) continue;
            var changes = OriginalGame.IsId(after.GameId)
                ? Puzzle(OriginalGame.Read(oldLevels[i]), OriginalGame.Read(newLevels[i]))
                : CodexGameplay.Changes(after.GameId, oldLevels[i], newLevels[i])
                    .Select(change => $"{change.Setting} changed from {change.Before} to {change.After}");
            foreach (var text in changes) edits.Add((i + 1, text));
        }
        foreach (var group in edits.GroupBy(edit => edit.Text))
        {
            var numbers = group.Select(edit => edit.Level.ToString()).ToArray();
            var scope = Math.Max(oldLevels.Count, newLevels.Count) == 1 ? "" :
                numbers.Length == 1 ? $" on level {numbers[0]}" : $" on levels {Join(numbers)}";
            summary.Add($"{group.Key}{scope}.");
        }
        return summary;
    }

    private static List<string> Levels(string json)
    {
        if (GameCampaign.Count(json) == 1) return [json];
        var last = JsonNode.Parse(json)!.AsObject();
        var levels = last["previousLevels"]!.AsArray().Select(node => node!.ToJsonString()).ToList();
        last.Remove("previousLevels");
        levels.Add(last.ToJsonString());
        return levels;
    }

    private static IEnumerable<string> Puzzle(OriginalGame before, OriginalGame after)
    {
        var (a, b) = (before.Design, after.Design);
        static string Size(GameDesign design) => $"{design.Board[0].Length} by {design.Board.Length}";
        if (!a.Board.SequenceEqual(b.Board))
        {
            var area = after.Endless ? "Arena" : "Board";
            yield return Size(a) == Size(b) ? $"{area} layout changed" : $"{area} size changed from {Size(a)} to {Size(b)}";
        }
        if (!after.Endless && a.Moves != b.Moves) yield return $"Move limit changed from {a.Moves} to {b.Moves}";
        if (a.Goal != b.Goal) yield return $"Goal changed from {Label(a.Goal)} to {Label(b.Goal)}";
        if (a.Movement != b.Movement) yield return $"Movement changed from {Label(a.Movement)} to {Label(b.Movement)}";
        if (a.Theme != b.Theme) yield return $"Palette changed from {Name(a.Theme)} to {Name(b.Theme)}";
        if (a.Hero != b.Hero) yield return $"Hero changed from {a.Hero} to {b.Hero}";
        if (a.Title != b.Title) yield return $"Title changed from “{a.Title}” to “{b.Title}”";
        if (before.View != after.View) yield return $"View changed from {before.View} to {after.View}";
        if (after.Platform == GamePlatform.Desktop && before.Edition == 0 && after.Edition > 0)
            yield return "Raised desktop board rendering scale from 1.5× to 2×";
        if (before.Endless != after.Endless)
            yield return after.Endless ? "Switched to an endless score chase" : "Switched to a puzzle";
        if (before.Endless && after.Endless && (before.Edition > 0) != (after.Edition > 0))
            yield return after.Edition > 0
                ? "Raised the combo limit from 5 to 10 and added a bonus every fifth gem"
                : "Lowered the combo limit from 10 to 5 and removed the fifth-gem bonus";
    }

    private static IReadOnlyList<string> Prototype(PrototypeGame before, PrototypeGame after)
    {
        var (a, b) = (before.Design, after.Design);
        List<string> summary = [];
        void Change(string setting, string from, string to)
        {
            if (from != to) summary.Add($"{setting} changed from {from} to {to}.");
        }
        void Items(IReadOnlyList<string> prior, IReadOnlyList<string> next, string noun = "")
        {
            void Report(string verb, IEnumerable<string> ids)
            {
                var names = ids.Select(id => noun.Length == 0 ? Label(id) : Name(id)).ToArray();
                if (names.Length == 0) return;
                var suffix = noun.Length == 0 ? "" : $" {noun}{(names.Length > 1 ? "s" : "")}";
                summary.Add($"{verb} {(noun.Length == 0 ? "" : "the ")}{Join(names)}{suffix}.");
            }
            Report("Added", next.Except(prior));
            Report("Removed", prior.Except(next));
        }

        Change("Complexity", $"{before.Complexity} out of 5", $"{after.Complexity} out of 5");
        void Tier(int x, int y, string label)
        {
            if (y > x) summary.Add($"{label} · tier {x} → {y}.");
        }
        Tier(before.AnimationDetail, after.AnimationDetail,"Animation and movement feedback");
        Tier(before.InterfaceDetail,after.InterfaceDetail,"Interface readability");
        Tier(before.PerformanceDetail,after.PerformanceDetail,"Rendering optimizations");
        Tier(before.WorldDetail,after.WorldDetail,"World layout");
        Tier(before.AiDetail,after.AiDetail,"Rival tactics");
        Tier(before.StoryLines?.Length ?? 0,after.StoryLines?.Length ?? 0,"Dialogue beats");
        if (!before.Photorealistic && after.Photorealistic)
            summary.Add("Applied natural surface materials and atmospheric lighting.");
        if (!before.MusicTracks.SequenceEqual(after.MusicTracks))
        {
            string[] roles = ["the opening", "active play", "high pressure", "the result screen"];
            for (var i = 0; i < after.MusicTracks.Count; i++)
                if (before.MusicTracks.ElementAtOrDefault(i) != after.MusicTracks[i])
                    summary.Add($"Added a crossfade to {Name(after.MusicTracks[i])} for {roles[i]}.");
        }
        if (after.Soundtrack is { } audio)
        {
            if (audio.Depth > (before.Soundtrack?.Depth ?? 0))
                summary.Add($"Deepened impacts and added a low layer to power cues (depth {audio.Depth} of 3).");
            if (audio.Clarity > (before.Soundtrack?.Clarity ?? 0))
                summary.Add($"Separated reward and result cues with layered effects and music ducking (clarity {audio.Clarity} of 3).");
        }
        if (after.Platform == GamePlatform.Desktop && before.Edition == 0 && after.Edition > 0)
            summary.Add("Desktop graphics can now scale up from Standard to High when the frame rate allows.");
        if (after.Courses.Count > before.Courses.Count)
        {
            var key = after.Platform == GamePlatform.Web ? "T" : "Tab";
            var count = after.Courses.Count - before.Courses.Count;
            var added = count == 1 ? after.CourseLabel(after.Courses.Count + 1) :
                $"{count} courses for {after.Courses.Count + 1} total";
            summary.Add($"Added {added}. Earlier layouts remain playable in this build. Switch with {key} or select the round name.");
        }
        Items(before.BonusRounds, after.BonusRounds, "challenge");
        if (!before.BonusRounds.SequenceEqual(after.BonusRounds) && before.BonusRounds.ToHashSet().SetEquals(after.BonusRounds))
            summary.Add($"Changed the challenge order to {Join(after.BonusRounds.Select(Name).ToArray())}.");
        Items(before.Encounters, after.Encounters, "treasure rival");
        Items(before.Actions, after.Actions);
        Items(before.Extras, after.Extras);
        Change("Saving", Label(before.SaveMode), Label(after.SaveMode));
        Change("Power", Name(before.PowerName), Name(after.PowerName));
        Change("Round perk", Perk(before.Edition), Perk(after.Edition));
        Items(before.ActiveRules, after.ActiveRules, "rule");
        Change("Pace", $"{a.Pace} out of 5", $"{b.Pace} out of 5");
        var old = a.Tuning ?? PrototypeTuning.Neutral;
        var tuned = b.Tuning ?? PrototypeTuning.Neutral;
        Change("Simulation speed", $"{old.Rate}%", $"{tuned.Rate}%");
        Change("Steering response", $"{old.Response}%", $"{tuned.Response}%");
        Change("Steering dead zone", $"{old.Center} units", $"{tuned.Center} units");
        Change("Camera field of view adjustment", $"{old.View}°", $"{tuned.View}°");
        Change("Highlight reduction", $"{old.Glare}%", $"{tuned.Glare}%");
        Change("Round target", a.Target.ToString(), b.Target.ToString());
        Change("Twist", Name(a.Twist), Name(b.Twist));
        Change("Environmental force strength", $"{before.ForcePercent}%", $"{after.ForcePercent}%");
        Change("Scoring particles", a.ScoreEffect ?? "Default", b.ScoreEffect ?? "Default");
        Change("Avatar artwork", before.Artwork, after.Artwork);
        if (after.VisualDetail > before.VisualDetail)
            summary.Add(after.HasPerspective
                ? $"Graphics pass {after.VisualDetail} added cooler fill light and stronger material and scene contrast."
                : $"Graphics pass {after.VisualDetail} added depth to the backdrop and shading to game pieces.");
        int geometryCap = after.Platform switch { GamePlatform.Desktop => 6, GamePlatform.Web => 2, _ => 4 };
        if (after.Dimension == "3d" && before.VisualDetail < Math.Min(geometryCap, after.VisualDetail))
            summary.Add(after.Design.Mechanic switch
            {
                "sail" => "Refined the sail mesh, reflections and spray.",
                "race" => "Rounded the vehicle body and tyres.",
                "glide" => "Refined the glider wings.",
                "expedition" => "Increased shoreline detail.",
                "city" => "Refined the courier and vehicle models.",
                "workshop" => "Increased detail on the cooling fans.",
                "switch" or "duel" or "harvest" => "Refined the character model.",
                _ => "Increased detail on rounded game pieces."
            });
        if (after.HasPerspective && after.Platform != GamePlatform.Web)
        {
            if (before.VisualDetail < 3 && after.VisualDetail >= 3)
                summary.Add("Increased 3D render resolution at Standard and High detail.");
            if (before.VisualDetail < 4 && after.VisualDetail >= 4)
                summary.Add("Added 4× edge smoothing at High detail on supported devices.");
        }
        Change("Art direction", before.ArtStyle, after.ArtStyle);
        Change("Weather", before.Weather, after.Weather);
        Change("Surface", before.Surface, after.Surface);
        Change("Physics", before.Field, after.Field);
        Change("Theme", Name(a.Theme), Name(b.Theme));
        Change("Accent color", a.Accent.ToUpperInvariant(), b.Accent.ToUpperInvariant());
        if (before.HasPerspective && after.HasPerspective)
        {
            if (before.Edition == 0 && after.Edition > 0)
                summary.Add("Refined 3D lighting colors and added a brief glint to completed objectives.");
            else if (before.Edition == 1 && after.Edition >= 2)
                summary.Add(after.Platform == GamePlatform.Web ? "Deepened the color grading within the WebGL detail limit."
                    : "Deepened the color grading and sharpened 3D detail on high settings.");
        }
        else if (!before.HasPerspective && !after.HasPerspective && (before.Edition > 0) != (after.Edition > 0))
            summary.Add(after.Edition > 0 ? "Added extra particles to the background and scoring animations."
                : "Restored the original particle count in the background and scoring animations.");
        Change("Avatar", a.Avatar, b.Avatar);
        Change("View", before.View, after.View);
        Change("Main action", Name(a.Mechanic), Name(b.Mechanic));
        Change("Genre", a.Genre, b.Genre);
        Change("Title", $"“{a.Title}”", $"“{b.Title}”");
        summary.AddRange(Flocks(before.Cues, after.Cues));
        if (summary.Count == 0 && a.Pitch != b.Pitch) summary.Add("Updated the game description.");
        return summary;
    }

    private static IEnumerable<string> Flocks(IReadOnlyList<PrototypeCue> before, IReadOnlyList<PrototypeCue> after)
    {
        // Stage order matters. A cue can keep its name while the flock changes.
        for (var i = 0; i < Math.Max(before.Count, after.Count); i++)
        {
            var a = before.ElementAtOrDefault(i);
            var b = after.ElementAtOrDefault(i);
            if (a == b) continue;
            if (b is null)
                yield return $"Removed flock stage {i + 1}, “{a!.Name}”.";
            else if (a is null)
                yield return $"Added flock stage {i + 1}, “{b.Name}”, with {b.Count} {b.Species} that {b.Behavior}.";
            else
            {
                List<string> edits = [];
                if (a.Name != b.Name) edits.Add($"the name from “{a.Name}” to “{b.Name}”");
                if (a.Species != b.Species || a.Count != b.Count)
                    edits.Add($"the group from {a.Count} {a.Species} to {b.Count} {b.Species}");
                if (a.Behavior != b.Behavior) edits.Add($"behavior from {a.Behavior} to {b.Behavior}");
                if (a.Cohesion != b.Cohesion) edits.Add($"cohesion from {a.Cohesion} to {b.Cohesion}");
                if (a.Separation != b.Separation) edits.Add($"spacing from {a.Separation} to {b.Separation}");
                if (a.Agility != b.Agility) edits.Add($"agility from {a.Agility} to {b.Agility}");
                yield return $"Flock stage {i + 1} changed {Join(edits.ToArray())}.";
            }
        }
    }

    private static string Join(string[] items) => items.Length switch
    {
        0 => "",
        1 => items[0],
        _ => $"{string.Join(", ", items[..^1])} and {items[^1]}"
    };

    private static string Name(string id) => char.ToUpperInvariant(id[0]) + id[1..];

    // Match the perk rotation in prototype/round.gd.
    private static string Perk(int edition) => (edition % 4) switch
    {
        _ when edition == 0 => "none",
        1 => "Extra heart", 2 => "Streak shield", 3 => "Last stand", _ => "Second wind"
    };

    private static string Label(string id) => id switch
    {
        "scores" => "scores and unlocks only", "checkpoints" => "objective checkpoints", "continuous" => "continuous saves",
        "walk" => "walking", "slide" => "sliding", "trail" => "leaving a trail of walls",
        "escape" => "finding the exit", "deliver" => "pushing boxes onto rings",
        "paint" => "painting every tile", "collect" => "collecting gems",
        "run" => "running", "sail" => "sailing", "swim" => "swimming", "fly" => "flying",
        "fight" => "combat", "dash" => "dashing", "rescue" => "rescues", "gather" => "gathering",
        "ghost" => "a racing ghost", "terrain" => "breakable rocks", "vehicles" => "vessel boarding",
        "boss" => "a boss fight", "tides" => "tidal crossings", "companion" => "Pip the companion",
        "rival" => "a rival crew", "bank" => "loot banking", "rewind" => "rewind", "highlights" => "highlight replays",
        "inventory" => "an inventory with gear upgrades and tonics", "liquid" => "simulated currents and waves",
        _ => id
    };
}
