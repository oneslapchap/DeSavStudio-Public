using GameFactory.Core;

namespace GameFactory.Web;

internal record AreaBudget(int Minutes, string Brief = "");
internal record AreaSpec(string Id, string Name, string Hint);

internal static class ProductionAreas
{
    internal const string Narrative = "Narrative and dialogue";
    internal const string Music = "Music and sound";
    internal const string Animation = "Animation";
    internal const string Interface = "UI and accessibility";
    internal const string Performance = "Performance";
    internal const string Ai = "Enemy AI";
    internal const string World = "World and level design";
    internal const string Progression = "Progression and balance";
    internal const string Camera = "Camera and controls";

    internal static readonly AreaSpec[] Options = [
        new("music",Music,"Deeper effects and distinct, intense action music."),
        new("animation",Animation,"Use subtle animation or develop the full range of movement."),
        new("ai",Ai,"Moderate opponents or full tactical behavior in a duel, race or expedition."),
        new("world",World,"Add a subtle layout variation or build up to a complex route."),
        new("interface",Interface,"Add clearer feedback. Use subtle for the first tier."),
        new("performance",Performance,"Moderate optimization or the full set of rendering optimizations."),
        new("progression",Progression,"Make recovery easier or increase the challenge."),
        new("camera",Camera,"Pull back the camera or make steering more responsive."),
        new("narrative",Narrative,"Write brief dialogue with a mystery that resolves after the last objective.")
    ];

    internal static bool Local(string area) => area != Narrative && Options.Any(o => o.Name == area);
    internal static bool Supports(PrototypeGame game, string area) => area switch
    {
        Ai => game.HasRivals,
        Camera => game.CanTuneCamera,
        _ => true
    };
    internal static string Description(string area) => area switch
    {
        Music => "Add adaptive transitions and layer effects from four approved local tracks.",
        Ai => "Develop the opponent's positioning, anticipation and tactics.",
        World => "Build up the layout and vary late encounters while retaining the main objective.",
        Performance => "Apply platform-specific rendering and reuse optimizations.",
        Animation => "Build up movement and action feedback.",
        Interface => "Improve the legibility of the interface and feedback.",
        Camera => "Tune view angle and steering within supported controls.",
        Progression => "Add recovery or challenge rules while keeping earlier rewards.",
        _ => "Write one short in-world line of character dialogue as the pitch, under 120 characters. No directions or markdown."
    };

    internal static PrototypeGame Improve(PrototypeGame game, string name, string brief)
    {
        if (!Supports(game,name)) throw new InvalidDataException("This area requires a different interaction.");
        var words = brief.ToLowerInvariant().Split([' ', '.', ',', '-', '\n', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        bool Wants(params string[] terms) => words.Intersect(terms).Any();
        int cap = Wants("subtle","light","minimal","gentle") ? 1 : Wants("medium","moderate","balanced") ? 2 : 3;
        int Step(int current) => current < cap ? current + 1 : current;
        var next = name switch
        {
            Music => MusicDevelopment.Improve(game, brief),
            Animation => game with { AnimationDetail = Step(game.AnimationDetail) },
            Interface => game with { InterfaceDetail = Step(game.InterfaceDetail) },
            Performance => game with { PerformanceDetail = Step(game.PerformanceDetail) },
            World => game with { WorldDetail = Step(game.WorldDetail) },
            Ai => game with { AiDetail = Step(game.AiDetail) },
            Progression => Balance(game,Wants("harder","challenge","difficult","intense","challenging")),
            Camera => Controls(game, Wants("close","closer","lower"), Wants("smooth","smoother","softer","slower"),cap),
            _ => throw new ArgumentException("Unsupported production area.")
        };
        if (next == game) throw new InvalidDataException("The selected area has reached its supported limit.");
        return next;
    }

    private static PrototypeGame Balance(PrototypeGame game, bool challenge)
    {
        string[] options = challenge ? ["momentum","gambit","pressure"] : ["recovery","comeback","insurance"];
        var rule = options.Except(game.ActiveRules).FirstOrDefault();
        if (rule == null) return game;
        return game with { Design = game.Design with { Power = game.PowerName, Rules = [..game.ActiveRules,rule] } };
    }

    private static PrototypeGame Controls(PrototypeGame game, bool close, bool smooth, int cap)
    {
        var old = game.Design.Tuning ?? PrototypeTuning.Neutral;
        var tuning = old with
        {
            View = game.HasMovableLens ? Math.Clamp(old.View + (close ? -1 : 1), -cap, cap) : old.View,
            Response = game.Complexity == 5 && game.UsesAnalogSteering
                ? Math.Clamp(old.Response + (smooth ? -4 : 4), 100 - cap*4, 100 + cap*4) : old.Response
        };
        return game with { Design = game.Design with { Tuning = tuning } };
    }
}
