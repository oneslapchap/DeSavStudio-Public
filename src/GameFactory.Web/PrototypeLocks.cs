using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Locks belong to one approval. They never become part of the game or its
// saved settings. Each pass inherits the values of its verified parent.
internal static class PrototypeLockRules
{
    private const string Feel = "Keep gameplay feel. Preserve pace, twist, physics, surface, power and all active rules exactly. " +
        "Keep the target unless this pass adds a new course.";
    private const string Look = "Keep visual direction. Preserve art style, weather and accent color exactly.";

    extension(PrototypeLocks locks)
    {
        internal string Instruction => locks switch
        {
            (true, true) => Feel + " " + Look + " Refine agent cues or requested content.",
            (true, false) => Feel,
            (false, true) => Look,
            _ => ""
        };

        internal PrototypeDesign Apply(PrototypeGame parent, PrototypeDesign next, bool addCourse)
        {
            var prior = parent.Design;
            if (locks.Feel)
            {
                if (parent.Surface != "water" && next.Activities?.Any(a => a is "sail" or "swim") == true)
                    throw new InvalidDataException("Adding water activities to this game requires changing the locked surface.");
                next = next with
                {
                    Pace = prior.Pace, Target = addCourse ? next.Target : prior.Target,
                    Twist = prior.Twist, Physics = prior.Physics, FieldStrength = prior.FieldStrength, Surface = prior.Surface,
                    Power = prior.Power, Rules = prior.Rules?.ToArray()
                };
            }
            if (locks.Look)
                next = next with { ArtStyle = prior.ArtStyle, Weather = prior.Weather, Accent = prior.Accent, ScoreEffect = prior.ScoreEffect };
            return next;
        }

        internal void Check(PrototypeGame parent, PrototypeGame game, bool addCourse)
        {
            var (prior, next) = (parent.Design, game.Design);
            if (locks.Feel && (prior.Pace != next.Pace || (!addCourse && prior.Target != next.Target) ||
                prior.Twist != next.Twist || parent.Field != game.Field || parent.ForcePercent != game.ForcePercent || parent.Surface != game.Surface ||
                parent.PowerName != game.PowerName || !parent.ActiveRules.ToHashSet().SetEquals(game.ActiveRules)))
                throw new InvalidDataException("This upgrade changed the locked gameplay feel.");
            if (locks.Look && (parent.ArtStyle != game.ArtStyle || parent.Weather != game.Weather ||
                prior.Accent != next.Accent || prior.ScoreEffect != next.ScoreEffect))
                throw new InvalidDataException("This upgrade changed the locked visual direction.");
        }
    }
}
