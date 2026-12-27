using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Web;

internal static class LockTests
{
    internal static void Run()
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Prototype lock check failed for " + reason);
        }

        static void Reject(Action change)
        {
            try { change(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("An upgrade bypassed an approved lock.");
        }

        var old = new PrototypeDesign("Canyon Dawn", "Race", "Follow a rival through the bend.", "race", "desert",
            "bot", "precision", 3, 5, "#eba921", "guard", ["insurance", "combo"], "breeze", "dry", "wind",
            Challenges: ["sprint", "expert"], Cues: [new("Scouts", "drones", "guide", 16, 10, 10, 10)], ArtStyle: "natural");
        var parent = new PrototypeGame(1, "prototype-0123456789abcdef0123456789abcdef-0", 11, "3d", 0, old);
        var source = new GameVersion("start", parent.GameId, old.Title, parent.ToJson(), null, DateTimeOffset.UnixEpoch);
        var proposed = old with
        {
            Pace = 5, Twist = "rush", Target = 7, Physics = "lunar", Surface = "ice", Power = "surge",
            Rules = ["battery", "recovery"], ArtStyle = "graphic", Weather = "snow", Accent = "#211ebb",
            Features = ["ghost"], Cues = [new("Inside line", "drones", "follow", 12, 4, 8, 8)]
        };
        var feel = new PrototypeLocks(true, false);
        var look = new PrototypeLocks(false, true);
        var both = new PrototypeLocks(true, true);
        Require(default(PrototypeLocks).Instruction == "" && default(PrototypeLocks).Apply(parent, proposed, false) == proposed,
            "unlocked defaults");
        Require(both.Instruction.Contains("Keep gameplay feel") && both.Instruction.Contains("Keep visual direction"),
            "both prompt instructions");
        var stable = feel.Apply(parent, proposed, false);
        Require(stable.Weather == proposed.Weather && stable.Accent == proposed.Accent && stable.ArtStyle == proposed.ArtStyle,
            "unlocked presentation");
        var familiar = look.Apply(parent, proposed, false);
        Require(familiar.Pace == proposed.Pace && familiar.Target == proposed.Target && familiar.Power == proposed.Power &&
            familiar.Rules == proposed.Rules, "unlocked controls");

        var kept = both.Apply(parent, proposed, false);
        var game = parent with { Design = kept, Seed = 12, Edition = 1 };
        GamePolish.Check(source, game.ToJson(), 12, locks: both);
        Require(game.Cues.SequenceEqual(proposed.Cues!) && game.Extras.Contains("ghost") &&
            game.ActiveRules.SequenceEqual(parent.ActiveRules), "new cues and content with original rules");
        // A valid game with an extra feature must still be rejected at publication
        // if even one protected field drifted after verification.
        PrototypeDesign[] changes =
        [
            kept with { Pace = 4 }, kept with { Target = 7 }, kept with { Twist = "rush" },
            kept with { Physics = "tide" }, kept with { Surface = "ice" }, kept with { Power = "focus" },
            kept with { Rules = ["battery", "combo"] }, kept with { Weather = "snow" },
            kept with { ArtStyle = "stylized" }, kept with { Accent = "#211ebb" }
        ];
        foreach (var changed in changes)
            Reject(() => GamePolish.Check(source, (game with { Design = changed }).ToJson(), 12, locks: both));

        var course = game with
        {
            Design = both.Apply(parent, CourseUpgrade.Local(parent), true),
            PreviousCourses = [PrototypeCourse.Capture(parent)]
        };
        Require(course.Design.Target != old.Target && course.Weather == parent.Weather, "new course target");
        GamePolish.Check(source, course.ToJson(), 12, addCourse: true, locks: both);
        string Summary(PrototypeGame start, PrototypeGame end, string target) => string.Join(" ",
            UpgradeSummary.Describe(source with { Manifest = (start with { Platform = target }).ToJson() },
                source with { Manifest = (end with { Platform = target }).ToJson() }));
        var browser = Summary(parent, course, GamePlatform.Web);
        var computer = Summary(parent, course, GamePlatform.Desktop);
        Require(browser.Contains("Switch with T or") && !browser.Contains("Tab") && !browser.Contains("High") &&
            computer.Contains("Switch with Tab") && computer.Contains("Standard to High"), "target-specific course summary");
        Require(!Summary(game, game with { Edition = 2 }, GamePlatform.Web).Contains("high settings") &&
            !Summary(game, game with { Edition = 2 }, GamePlatform.Desktop).Contains("Standard to High"),
            "later summaries respect graphics limits");
        Reject(() => both.Check(parent, course with { Design = course.Design with { Pace = 5 } }, true));
        Reject(() => GamePolish.Check(source, game.ToJson(), 12, fix: true, locks: both));
        Reject(() => GamePolish.Check(source with { GameId = "lantern-orchard" }, game.ToJson(), 12, locks: look));

        // Free polish has room to improve even with saturated agents, no extra
        // challenges requested, or an older manifest without an agent system.
        foreach (var prior in new[] { parent, parent with { Design = old with { Cues = null, Power = null, Rules = null } } })
        {
            var tuned = GamePolish.Tune(prior.Design, 1, 2, keepFeel: true);
            var local = game with { Design = both.Apply(prior, tuned, false) };
            GamePolish.Check(source with { Manifest = prior.ToJson() }, local.ToJson(), 12, locks: both);
            Require(!local.Cues.SequenceEqual(prior.Cues), "local guidance refinement");
        }
        Console.WriteLine("PROTOTYPE_LOCKS_PASS defaults, individual and joint locks, publication, courses and local polish");
    }
}
