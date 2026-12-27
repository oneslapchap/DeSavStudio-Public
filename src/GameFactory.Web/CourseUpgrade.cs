using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Courses share the game's controls and systems. Studio captures earlier
// layouts locally so prompts stay small even after many upgrades.
internal static class CourseUpgrade
{
    internal static bool Requested(string idea, PrototypeGame game) => RequestedCount(idea, game) > 0;

    internal static int RequestedCount(string idea, PrototypeGame game, bool implicitContent = true)
    {
        if (string.IsNullOrWhiteSpace(idea)) return 0;
        var words = new[] { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" };
        string noun = game.CourseNoun is { } course ? $"|{Regex.Escape(course)}s?" : "";
        string places = $@"courses?|routes?|maps?|locations?|areas?|levels?|stages?{noun}";
        string count = $@"(?<count>[+-]?\d+(?:\.\d+)?|{string.Join('|', words)})";
        string pattern = $@"\b(?:(?<total>(?:extend|expand|increase|raise|bring|take)\s+(?:(?:the\s+)?(?:game|course count|level count)\s+)?to\s+){count}\s+(?:total\s+)?|(?:add|create|build|design|include)\s+(?:(?:{count}|a|an|some)\s+)?(?:(?:more|new|additional|extra|bonus|playable)\s+)*|(?:{count}\s+)?(?:more|another|new|additional|extra|bonus)\s+(?:playable\s+)?)(?:{places}{(!implicitContent || game.CourseNoun is null ? "" : "|content")})\b(?!\s+of\b)";
        int requested = 0;
        foreach (var clause in Regex.Split(idea.ToLowerInvariant().Replace('’', '\''), @"[,;!?\n]|\.(?!\d)|\b(?:but|instead|however)\b"))
        {
            foreach (Match match in Regex.Matches(clause, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            {
                if (Regex.IsMatch(clause[..match.Index], @"\b(?:no|not|never|don'?t|without|avoid|skip|stop|except)\b")) continue;
                var quantity = match.Groups["count"].Value;
                int amount = quantity.Length == 0 ? 1 : Array.IndexOf(words, quantity);
                if (amount < 0 && !int.TryParse(quantity, out amount))
                    throw new ArgumentException("Enter a whole number of courses to add.");
                if (match.Groups["total"].Success) amount -= game.Courses.Count + 1;
                if (amount is < 1 or > PrototypeGame.MaxPreviousCourses)
                    throw new ArgumentException("Choose a positive number of courses within the nine-course limit.");
                if (requested > 0 && requested != amount)
                    throw new ArgumentException("Specify one number of courses to add or one total.");
                requested = amount;
            }
        }
        return requested;
    }

    internal static void RequireSpace(PrototypeGame? game, int count = 1)
    {
        if (game?.CourseNoun is null)
            throw new ArgumentException("This format supports polishing the existing round. Choose a game with courses to add another.");
        if (count < 1 || count > PrototypeGame.MaxPreviousCourses - game.Courses.Count)
            throw new ArgumentException($"This version has {game.Courses.Count + 1} of nine course slots in use. Choose a smaller expansion or an earlier version.");
    }

    // One additional layout per expansion. Vary a decision and a visible
    // condition even when the owner chooses a fully local, free pass.
    internal static PrototypeDesign Local(PrototypeGame parent)
    {
        var old = parent.Design;
        var weather = old.Mechanic switch
        {
            "sail" => parent.Weather == "rain" ? "breeze" : "rain",
            "glide" or "race" => parent.Weather == "snow" ? "clear" : "snow",
            "switch" or "city" => parent.Weather == "rain" ? "fireflies" : "rain",
            _ => parent.Weather == "aurora" ? "clear" : "aurora"
        };
        var twist = old.Mechanic switch
        {
            "sail" or "glide" => "gusts",
            "race" or "switch" or "duel" => "precision",
            "harvest" => "drift",
            _ => "pulse"
        };
        return old with
        {
            Weather = weather, Twist = old.Twist == twist ? "calm" : twist,
            Target = old.Target >= 9 ? 5 : old.Target + 1,
            Accent = old.Accent.Equals("#78ebe2", StringComparison.OrdinalIgnoreCase) ? "#ffb946" : "#78ebe2"
        };
    }

    internal static PrototypeCourse[] Expand(PrototypeGame parent, PrototypeDesign finale, int seed, int count, PrototypeLocks locks)
    {
        List<PrototypeCourse> history = [.. parent.Courses, PrototypeCourse.Capture(parent)];
        var random = new Random(seed);
        var seeds = history.Select(course => course.Seed).Append(seed).ToHashSet();
        var previous = parent;
        for (int i = 1; i < count; i++)
        {
            int nextSeed;
            do { nextSeed = random.Next(); } while (!seeds.Add(nextSeed));
            var design = locks.Apply(parent, Local(previous), true);
            // Give adjacent layouts different objectives, including the finale.
            int target = Enumerable.Range(1, 8).Select(offset => 3 + (parent.Design.Target + i + offset - 4) % 8)
                .First(value => value != finale.Target && value != previous.Design.Target);
            previous = previous with { Seed = nextSeed, Edition = parent.Edition + i, Design = design with { Target = target } };
            history.Add(PrototypeCourse.Capture(previous));
        }
        return [.. history];
    }

    internal static bool Matches(PrototypeGame source, PrototypeGame next, int count, PrototypeLocks locks)
    {
        if (count == 0) return source.Courses.SequenceEqual(next.Courses);
        if (source.CourseNoun is null || next.Courses.Count != source.Courses.Count + count ||
            !source.Courses.SequenceEqual(next.Courses.Take(source.Courses.Count)) ||
            next.Courses[source.Courses.Count] != PrototypeCourse.Capture(source)) return false;
        var added = next.Courses.Skip(source.Courses.Count).Append(PrototypeCourse.Capture(next)).ToArray();
        var seeds = source.Courses.Select(course => course.Seed).ToHashSet();
        seeds.Add(source.Seed);
        for (int index = 1; index < added.Length; index++)
        {
            var a = added[index - 1];
            var b = added[index];
            if (!seeds.Add(b.Seed) || b.Edition != a.Edition + 1 ||
                locks.Feel && (b.Pace, b.Twist, b.Physics) != (source.Design.Pace, source.Design.Twist, source.Field) ||
                locks.Look && (b.ArtStyle, b.Weather, b.Accent) != (source.ArtStyle, source.Weather, source.Design.Accent) ||
                (a.Twist, a.Pace, a.Target, a.Physics, a.Weather) == (b.Twist, b.Pace, b.Target, b.Physics, b.Weather)) return false;
        }
        return true;
    }
}
