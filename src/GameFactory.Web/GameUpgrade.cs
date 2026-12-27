using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

internal static class GameUpgrade
{
    internal static string Title(GameVersion version) => version.GameId switch
    {
        "lantern-orchard" => "Lantern Orchard",
        "tidal-post" => "Tidal Post",
        "clockwork-rain" => "Clockwork Rain",
        "lantern-relay" => "Lantern Relay",
        _ when PrototypeGame.IsId(version.GameId) => PrototypeGame.Read(version.Manifest).Design.Title,
        _ => OriginalGame.Read(version.Manifest).Design.Title
    };

    private static readonly string[] NumberWords =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"
    ];
    private static readonly string Quantity = $@"(?<count>[+-]?\d+(?:\.\d+)?|{string.Join('|', NumberWords)})";
    private static readonly Regex LevelRequest = new($@"
        (?<![\w.-])
        (?:
            (?<total>(?:expand|extend|grow|increase|raise|bring|take|make)\s+
                (?:(?:the|this|my)\s+)?(?:(?:game|campaign|it|level\s+count)\s+)?(?:up\s+)?to\s+
                {Quantity}\s+(?:total\s+)?)
          | (?:add|include|create|append|build|design|extend\s+by|expand\s+by)\s+
                (?:(?:{Quantity}|a|an|another|some)\s+)?(?:(?:more|extra|additional|new|bonus)\s+)*
          | (?:{Quantity}\s+)?(?:more|extra|additional|another)\s+(?:new\s+)?
          | {Quantity}\s+new\s+
        )
        (?:levels?|stages?)\b(?!\s+(?:of|details?|graphics|designs?|effects?|art|music|difficulty|icons?|themes?|select|variety)\b)",
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // Only an explicit request can turn a polish pass into a longer campaign.
    internal static int? RequestedTotal(GameVersion source, string idea)
    {
        if (string.IsNullOrWhiteSpace(idea)) return null;
        int? total = null;
        var text = idea.ToLowerInvariant().Replace('’', '\'');
        foreach (var clause in Regex.Split(text, @"[,;!?\n]|\.(?!\d)|\b(?:but|instead|however)\b"))
        {
            foreach (Match request in LevelRequest.Matches(clause))
            {
                if (Regex.IsMatch(clause[..request.Index], @"\b(?:no|not|never|don'?t|without|avoid|skip|stop|except)\b"))
                    continue;
                var word = request.Groups["count"].Value;
                var count = word.Length == 0 ? 1 : Array.IndexOf(NumberWords, word);
                if (count < 0 && !int.TryParse(word, out count))
                    throw new ArgumentException($"Use a whole number of levels, up to {GameCampaign.Limit} in total.");
                var requested = CheckTarget(source, request.Groups["total"].Success
                    ? count : (long)GameCampaign.Count(source.Manifest) + count);
                if (total.HasValue && total != requested)
                    throw new ArgumentException("Specify one number of levels to add or one total campaign length.");
                total = requested;
            }
        }
        return total;
    }

    private static int CheckTarget(GameVersion source, long target)
    {
        if (PrototypeGame.IsId(source.GameId) || IsEndless(source))
            throw new ArgumentException("This game has no levels. Remove the level request to polish it, or select a puzzle or campaign.");
        var current = GameCampaign.Count(source.Manifest);
        if (current >= GameCampaign.Limit)
            throw new ArgumentException($"This campaign already has {GameCampaign.Limit} levels. Polish it or extend an earlier version.");
        if (target <= current || target > GameCampaign.Limit)
            throw new ArgumentException($"Choose a total of {current + 1}–{GameCampaign.Limit} levels, or omit the level request to polish this version.");
        return (int)target;
    }

    // Recovery also supports old approvals, including campaigns that mixed movement rules.
    internal static bool Matches(GameVersion source, string manifest, int target, int seed)
    {
        if (PrototypeGame.IsId(source.GameId) || target is < 1 or > GameCampaign.Limit) return false;
        if (IsEndless(source))
        {
            var previous = OriginalGame.Read(source.Manifest);
            var next = OriginalGame.Read(manifest);
            return target == 1 && next.GameId == source.GameId && next.Seed == seed && next.Endless && next.Edition == previous.Edition + 1 &&
                next.View == previous.View && previous.Design.Title == next.Design.Title &&
                previous.Design.Hero == next.Design.Hero && !previous.Design.Board.SequenceEqual(next.Design.Board);
        }
        var count = GameCampaign.Count(source.Manifest);
        if (target <= count || GameCampaign.Count(manifest) != target) return false;
        var result = JsonNode.Parse(manifest)!;
        var levels = result["previousLevels"]!.AsArray();
        var original = JsonNode.Parse(source.Manifest)!.AsObject();
        var history = original["previousLevels"]?.AsArray();
        original.Remove("previousLevels");
        if (result["gameId"]?.GetValue<string>() != source.GameId || result["seed"]?.GetValue<int>() != seed ||
            !JsonNode.DeepEquals(original, levels[count - 1])) return false;
        for (int i = 0; i < count - 1; i++)
            if (!JsonNode.DeepEquals(history![i], levels[i])) return false;
        return true;
    }

    internal static bool IsEndless(GameVersion source) =>
        OriginalGame.IsId(source.GameId) && OriginalGame.Read(source.Manifest).Endless;

    internal static bool HasMovementChanges(GameVersion source)
    {
        if (!OriginalGame.IsId(source.GameId) || GameCampaign.Count(source.Manifest) == 1) return false;
        using var doc = JsonDocument.Parse(source.Manifest);
        var movement = doc.RootElement.GetProperty("design").GetProperty("movement").GetString();
        return doc.RootElement.GetProperty("previousLevels").EnumerateArray().Any(stage =>
            stage.GetProperty("design").GetProperty("movement").GetString() != movement);
    }

    // Repair old campaigns whose local board generator silently changed the movement rule.
    // Always write a new child, retaining the supplied version for rollback.
    internal static async Task<string> RepairMovementAsync(string root, GameVersion source, Action<string> progress, CancellationToken ct)
    {
        if (!HasMovementChanges(source)) throw new InvalidOperationException("This campaign already has consistent movement.");
        using var doc = JsonDocument.Parse(source.Manifest);
        var stages = doc.RootElement.GetProperty("previousLevels").EnumerateArray()
            .Select(stage => OriginalGame.Read(stage.GetRawText())).Append(OriginalGame.Read(source.Manifest)).ToArray();
        var current = source with { Manifest = stages[0].ToJson() };
        for (int i = 1; i < stages.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stage = stages[i];
            if (stage.Design.Movement != stages[0].Design.Movement || i == stages.Length - 1)
                stage = stage with { Seed = Random.Shared.Next(int.MaxValue),
                    Design = stage.Design with { Movement = stages[0].Design.Movement } };
            var updated = await VerifyPuzzleAsync(root, stage, current, i + 1, stages.Length, progress, ct);
            current = current with { Manifest = updated };
        }
        return current.Manifest;
    }

    internal const int LayoutLimit = 64;

    // Build in memory. Publish only after every appended level has passed its Godot replay.
    internal static async Task<string> AddLevelsAsync(string root, GameVersion source, int target, string finale,
        Action<string>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CheckTarget(source, target);
        var proposed = ArcadeSpecs.Validate(finale);
        if (proposed.GameId != source.GameId || GameCampaign.Count(proposed.Json) != 1)
            throw new InvalidDataException("The finale must be one new level for the selected game.");
        var puzzle = OriginalGame.IsId(source.GameId) ? OriginalGame.Read(proposed.Json) : null;
        if (puzzle?.Endless == true) throw new InvalidDataException("A campaign needs a puzzle finale.");
        var reservedBoard = puzzle is null ? null : string.Join('/', puzzle.Design.Board);
        var current = source;
        for (int number = GameCampaign.Count(source.Manifest) + 1; number <= target; number++)
        {
            ct.ThrowIfCancellationRequested();
            var last = number == target;
            string manifest;
            if (puzzle is not null)
            {
                var previous = OriginalGame.Read(current.Manifest);
                var design = last ? puzzle.Design : PuzzleLayouts.Build(previous.Design, number);
                var stage = previous with
                {
                    Monetization = last ? puzzle.Monetization : previous.Monetization,
                    Seed = last ? puzzle.Seed : Random.Shared.Next(int.MaxValue),
                    Design = design with { Title = previous.Design.Title, Hero = previous.Design.Hero, Movement = previous.Design.Movement }
                };
                manifest = await VerifyPuzzleAsync(root, stage, current, number, target, progress, ct, last ? null : reservedBoard);
            }
            else
            {
                manifest = await AddBuiltInLevelAsync(root, current, number, target, proposed.Json, progress, ct);
            }
            current = current with { Manifest = manifest };
        }
        ct.ThrowIfCancellationRequested();
        return current.Manifest;
    }

    private static async Task<string> AddBuiltInLevelAsync(string root, GameVersion current, int number, int target,
        string finale, Action<string>? progress, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= LayoutLimit; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var stage = number == target ? finale : ArcadeSpecs.Generate(current.GameId, Random.Shared.Next(int.MaxValue));
            if (number == target - 1 && CodexGameplay.Changes(current.GameId, stage, finale).Count == 0) continue;
            try
            {
                var manifest = Extend(current, stage);
                progress?.Invoke($"Building and testing level {number} of {target} in Godot.");
                await CodexCandidateTest.VerifyAsync(root, manifest, current.GameId, ct);
                return manifest;
            }
            catch (InvalidDataException) when (number != target) { }
        }
        throw new InvalidOperationException($"Local level {number} failed its playtest. No partial campaign was saved.");
    }

    // A verified, data-only puzzle may still have bad geometry. Try a larger move budget
    // and a less obstructed route before constructing another layout with the same rules.
    internal static async Task<string> VerifyPuzzleAsync(string root, OriginalGame puzzle, GameVersion? parent,
        int number, int target, Action<string>? progress, CancellationToken ct, string? reservedBoard = null)
    {
        var label = puzzle.Endless ? "endless arena" : target == 1 ? "puzzle" : $"level {number} of {target}";
        var attempted = new HashSet<string>();
        var design = puzzle.Design;
        if (puzzle.Endless && (design.Goal != "collect" || design.Movement != "walk"))
        {
            var rows = design.Board.Select(row => row.Replace('B', '*').Replace('o', '.').Replace('E', '*')).ToArray();
            design = design with { Goal = "collect", Movement = "walk", Board = rows };
            if (!string.Concat(rows).Contains('*')) design = PuzzleLayouts.Arena(design, puzzle.Edition);
        }
        for (int attempt = 0; attempt < LayoutLimit; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            GameDesign candidate;
            if (attempt == 0) candidate = design;
            else if (!puzzle.Endless && attempt == 1 && design.Moves < 100)
                candidate = design with { Moves = Math.Min(100, Math.Max(design.Moves * 2, 2 * design.Board.Length * design.Board[0].Length)) };
            else if (!puzzle.Endless && attempt == 2 && design.Goal is "collect" or "escape" &&
                design.Movement != "slide" && PuzzleLayouts.OpenRoute(design, ct) is { } opened)
                candidate = opened;
            else candidate = puzzle.Endless ? PuzzleLayouts.Arena(design, puzzle.Edition) :
                PuzzleLayouts.Build(design, number) with { Theme = design.Theme };
            string key = string.Join('/', candidate.Board);
            if (key == reservedBoard || !attempted.Add($"{key} {candidate.Moves}")) continue;
            progress?.Invoke(attempt == 0 ? $"Building and testing {label} in Godot." :
                $"Repairing {label} locally · attempt {attempt + 1} of {LayoutLimit}. No extra Codex call.");
            try
            {
                var stage = ArcadeSpecs.Validate((puzzle with { Design = candidate }).ToJson()).Json;
                if (parent is not null && puzzle.Endless &&
                    OriginalGame.Read(parent.Manifest).Design.Board.SequenceEqual(candidate.Board)) continue;
                var manifest = parent is null || puzzle.Endless ? stage : Extend(parent, stage);
                await CodexCandidateTest.VerifyAsync(root, manifest, puzzle.GameId, ct);
                return manifest;
            }
            catch (InvalidDataException)
            {
                // A confirmed board rejection is safe to retry. Process, timeout and
                // cancellation failures must propagate without spending another call.
            }
        }
        throw new InvalidDataException($"No verified route for the {label} after {LayoutLimit} local attempts. Try a simpler layout.");
    }

    internal static string Extend(GameVersion source, string addition)
    {
        if (!OriginalGame.IsId(source.GameId) && CodexGameplay.Changes(source.GameId, source.Manifest, addition).Count == 0)
            throw new InvalidDataException("This level repeats the selected version. Try a different layout.");
        return GameCampaign.Append(source.Manifest, addition);
    }

    internal static GameVersion Version(GameVersion source, string id, string manifest)
    {
        var title = IsEndless(source)
            ? $"{Title(source)} · Arcade edition {OriginalGame.Read(manifest).Edition + 1}"
            : $"{Title(source)} · {GameCampaign.Count(manifest)} levels";
        if (HasMovementChanges(source) && GameCampaign.Count(source.Manifest) == GameCampaign.Count(manifest))
            title += $" · {OriginalGame.Read(manifest).Design.Movement} restored";
        return new(id, source.GameId, title, manifest, source.Id, DateTimeOffset.UtcNow);
    }
}
