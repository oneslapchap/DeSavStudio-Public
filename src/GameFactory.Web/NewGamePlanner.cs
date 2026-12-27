using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

internal sealed record NewGameConcept(string Genre, string? Goal, string Format, string Brief, string Theme,
    IReadOnlyList<string>? Mechanics = null, PrototypeDirections? Directions = null);

// Store only vocabulary the runtime understands in approval metadata. Never store the player's wording here.
internal sealed record PrototypeDirections(string[] Include, string[] Avoid, string? ArtStyle = null, string? Weather = null,
    bool AddCourse = false, bool Graphics = false, int? CourseCount = null, bool DeepGraphics = false, int? VisualTarget = null)
{
    internal int CoursesToAdd => CourseCount ?? (AddCourse ? 1 : 0);
    internal string GraphicsInstruction => VisualTarget switch
    {
        >= 5 and var detail => $"Studio will set renderer detail to {detail} of {PrototypeGame.MaxVisualDetail}. " +
            "Art-direct one memorable signature scene appropriate to this genre. Choose a cohesive supported art style and atmosphere, " +
            "distinctive actor silhouettes, layered foreground and background colors, and one material or weather cue that belongs to this world. " +
            "Use a bounded score particle effect shaped and colored for the action. Keep targets and hazards legible within the platform's visual budget. " +
            "Honor any scene, materials or effects the owner specifies. ",
        int detail => $"Studio will set renderer detail to {detail} of {PrototypeGame.MaxVisualDetail}. ",
        _ => ""
    };

    internal string Instruction => (Include.Length == 0 ? "" : $"Required activities or features: {string.Join(", ", Include)}. ") +
        (Include.Contains("liquid") && !Include.Any(a => a is "swim" or "sail") ? "For liquid, include swim or sail. " : "") +
        (Avoid.Length == 0 ? "" : $"Exclude: {string.Join(", ", Avoid)}. ") +
        (ArtStyle is null ? "" : $"Use artStyle {ArtStyle}. ") +
        (Weather is null ? "" : $"Use weather {Weather}. ") +
        (Graphics ? "Prioritize lighting, materials and scene readability. Studio applies a renderer pass. Keep the existing weather unless another is requested. " : "") +
        GraphicsInstruction +
        (CoursesToAdd > 0 ? $"Design the final new course of {CoursesToAdd}. Vary a decision through pace, target, twist, weather or physics. Studio builds any intervening courses and keeps previous courses. " : "");

    internal PrototypeDirections For(string mode)
    {
        bool Relevant(string id) => id is "rewind" or "highlights" ||
            (mode == "expedition" ? id != "ghost" : mode == "race" && id == "ghost");
        return new([.. Include.Where(Relevant)], [.. Avoid.Where(Relevant)], ArtStyle, Weather);
    }

    internal PrototypeDesign Frame(PrototypeDesign design) => design with
    {
        Weather = Weather ?? design.Weather, ArtStyle = ArtStyle ?? design.ArtStyle
    };

    internal PrototypeDirections WithGraphicsBoost(PrototypeGame source, int? boost)
    {
        if (boost is null) return this;
        if (boost < 0 || boost > PrototypeGame.MaxVisualDetail)
            throw new ArgumentException("Choose a graphics increase within the selected version’s detail range.");
        return this with { Graphics = boost > 0, DeepGraphics = DeepGraphics || boost >= 3, VisualTarget = Math.Min(PrototypeGame.MaxVisualDetail, source.VisualDetail + boost.Value) };
    }

    internal void Check(PrototypeGame game)
    {
        if (VisualTarget is int detail && game.VisualDetail != detail)
            throw new InvalidDataException("This version differs from the selected graphics detail.");
        if (ArtStyle is not null && game.ArtStyle != ArtStyle)
            throw new InvalidDataException("This demo changed the requested art direction.");
        if (Weather is not null && game.Weather != Weather)
            throw new InvalidDataException("This demo changed the requested weather.");
        var enabled = game.Actions.Concat(game.Extras).ToHashSet();
        if (Include.Any(item => !enabled.Contains(item)) || Avoid.Any(enabled.Contains))
            throw new InvalidDataException("This demo changed the requested activities or special features.");
    }
}

// Free previews describe the creative assignment. The approved generation call invents and builds the game.
internal sealed class NewGamePlanner
{
    private const string Rpg = @"(?:action[ -])?rpgs?|arpgs?|role[ -]?playing(?: games?)?";
    private const string Bank = @"bank(?:ing)? (?:your |the )?(?:loot|bonus|treasure|points)";
    private const string Inventory = Rpg + @"|inventor(?:y|ies)|loot(?:ing)?|equipment|item drops?|(?:equip|upgrade|collect) gear";
    private const string Liquid = @"(?:liquid|water|fluid)[ -](?:physics|dynamics|simulat(?:ion|or)s?|currents?)|liquids?|" +
        @"(?:simulat(?:e|ed|ing)|flowing|dynamic) (?:water|fluids?)";
    private const string Gather = @"gather(?:ing)?|forag(?:e|ing)";
    private const string Swim = @"swim(?:s|ming|mer)?|div(?:e|ing)|snorkel(?:l?ing)?|underwater";
    private const string Sail = @"sail(?:s|ing|boats?|ors?|ships?)?|regatta|yachts?|windsurf(?:ing)?|boat rac(?:e|ing)|ships?|schooners?|galleons?";

    private static readonly (string Mechanic, string Pattern)[] Requests =
    [
        ("expedition", @"expedition|adventure|open world|exploration|" + Rpg),
        ("city", @"(?:open[ -]world|free[ -]roam(?:ing)?) (?:city|driving|cars?|streets?)|(?:city|urban|downtown) (?:exploration|adventure|driv\w*|traffic|deliver\w*|simulat\w*)|(?:explore|drive (?:around|through|in)) (?:a |the )?(?:city|town)|(?:taxi|cab) (?:driver|driving|simulator)|courier simulat\w*"),
        ("workshop", @"(?:pcs?|computers?|gaming rigs?)[ -](?:build\w*|parts|assembl\w*|simulat\w*)|(?:build\w*|assembl\w*|customiz\w*|configur\w*) (?:a |an |my |the |your )?(?:gaming )?(?:pcs?|computers?|rigs?)"),
        ("duel", @"duel(?:s|ling)?|fight(?:s|er|ing)?|combat|brawl(?:er|ing)?|aerial combos?|weapon switching"),
        ("race", @"rac(?:e|es|ing)|rally|kart(?:ing)?|racecar|motorsport|drifting"),
        ("sail", Sail),
        ("orbit", @"orbit(?:al|ing)?|circular runner"),
        ("stack", @"stack(?:ing)?|balance tower|tower building"),
        ("sling", @"sling(?:shot)?|catapult|archery|projectile|aim and launch"),
        ("echo", @"echo|memory|memorize|repeat the sequence"),
        ("glide", @"glid(?:e|ers?|ing)|flap(?:ping)?|flight|fly(?:ing)?|wingsuits?|aero?planes?|airplanes?|soaring|sky[ -]diving"),
        ("deflect", @"paddle|deflect|brick[ -]breaker|breakout|tennis"),
        ("harvest", @"harvest|forag(?:e|ing)|gather(?:ing)?"),
        ("switch", @"lane(?:s| switching)?|runners?|traffic|parkour|rooftop (?:jumps?|runs?)|platform(?:ers?|ing)|wall[ -]run(?:s|ning)?")
    ];

    private static readonly (string Id, string Pattern)[] Actions =
    [
        ("run", @"run(?:ning)?"),
        ("fight", @"fight(?:s|er|ing)?|combat|brawl(?:ing)?"),
        ("swim", Swim),
        ("sail", Sail),
        ("fly", @"fly(?:ing)?|flight|glid(?:ing|e)"),
        ("rescue", @"rescu(?:e|ing)"),
        ("dash", @"dash(?:es|ing)?"),
        ("gather", Gather),
        ("ghost", @"ghost (?:car|racer|rival|runner|driver|lap)s?|race (?:a |my |the )?ghost|ghost racing"),
        ("terrain", @"(?:destructible|damage?able|breakable|deformable) (?:terrain|landscape|environment|rocks?|walls?)"),
        ("vehicles", @"(?:board|switch|steal|hijack|abandon)(?:ing)? (?:a |the )?(?:boats?|ships?|vehicles?)|pirate ships?"),
        ("tides", @"(?:changing|rising|low|high|shifting) tides?|tidal (?:world|islands?)"),
        ("boss", @"boss(?:es| fight)?"),
        ("companion", @"companions?|sidekick|animal partner"),
        ("rival", @"rival (?:crew|faction|team)s?|enem(?:y|ies)"),
        ("bank", Bank),
        ("inventory", Inventory),
        ("liquid", Liquid),
        ("rewind", @"rewind(?:ing)?|turn back time"),
        ("highlights", @"highlights?|best moment replay")
    ];

    internal static PrototypeDirections Directions(string idea, string mode)
    {
        var directions = ParseDirections(idea, mode == "sail");
        if (mode != "expedition" && directions.Include.Any(a => a is "inventory" or "liquid"))
            throw new ArgumentException("Inventory and liquid simulation need an expedition. Choose an expedition to upgrade.");
        const string visualRequest = @"(?:improv\w*|upgrad\w*|enhanc\w*|refin\w*|polish\w*|better|sharper|richer)\s+(?:(?:the|in-game|3d|2d|overall|game'?s?)\s+)*(?:graphics|visuals?|lighting|shadows?|materials?|rendering|textures?)";
        var graphics = Has(idea, visualRequest) && !Excludes(idea, visualRequest);
        var deep = DeepGraphicsRequested(idea);
        return directions.For(mode) with { Graphics = graphics || deep, DeepGraphics = deep };
    }

    internal static bool DeepGraphicsRequested(string idea)
    {
        const string request = @"(?:(?:substantially|significantly|dramatically)\s+(?:improve|upgrade|enhance|overhaul|increase)\s+(?:the\s+)?(?:graphics|visuals)|(?:improve|upgrade|enhance|overhaul|increase)\s+(?:the\s+)?(?:graphics|visuals)\s+(?:substantially|significantly|dramatically)|(?:major\s+)?graphics overhaul)";
        return Has(idea, request) && !Excludes(idea, request);
    }

    private static PrototypeDirections ParseDirections(string idea, bool upgradingShip = false)
    {
        // Banking loot already describes a distinct mechanic and need not imply equippable gear.
        var gearIdea = Regex.Replace(idea, $@"\b(?:{Bank})\b", "bank",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        List<string> include = [], avoid = [];
        foreach (var (id, pattern) in Actions)
        {
            var text = id == "inventory" ? gearIdea : idea;
            if (!Has(text, pattern)) continue;
            var excluded = Excludes(text, pattern);
            if (id is "inventory" or "liquid" or "gather" or "swim" or "sail")
                excluded |= Excludes(text, $@"(?:{Inventory}|{Liquid}|{Gather}|{Swim}|{Sail})\s+(?:and|or|nor)\s+(?:{pattern})");
            (excluded ? avoid : include).Add(id);
        }

        // A ship's water physics are part of the sailing simulation. The expedition
        // liquid feature is a separate mechanic for traversing and manipulating currents.
        if (upgradingShip || include.Contains("sail") && !Has(idea, "expedition") &&
            include.All(a => a is "sail" or "liquid" or "highlights" or "rewind"))
            include.Remove("liquid");
        if (include.Any(a => a is "inventory" or "liquid"))
        {
            if (avoid.Contains("run") || Excludes(idea, "expedition"))
                throw new ArgumentException("Inventory and liquid simulation need an expedition with running.");
            if (include.Contains("ghost"))
                throw new ArgumentException("Choose a ghost race or an expedition with inventory or liquid simulation.");
        }
        if (include.Contains("inventory"))
        {
            if (avoid.Contains("gather")) throw new ArgumentException("Inventory needs gathering to collect supplies.");
            if (!include.Contains("gather")) include.Add("gather");
        }
        if (include.Contains("liquid"))
        {
            var water = new[] { "swim", "sail" }.Except(avoid).ToArray();
            if (water.Length == 0) throw new ArgumentException("Liquid simulation needs swimming or sailing.");
            if (water.Length == 1 && !include.Contains(water[0])) include.Add(water[0]);
        }
        string? style = null;
        foreach (var (choice, pattern) in new[]
            { ("stylized", "styli[sz]ed|cartoon"), ("graphic", "comic(?: book)?|ink(?:ed)?|graphic novel"),
                ("natural", @"(?:photo[ -]?)?realistic|natural(?:istic)? (?:lighting|style|art)") })
            if (Has(idea, pattern) && !Excludes(idea, pattern))
            {
                if (style is not null) { style = null; break; }
                style = choice;
            }
        string? weather = null;
        bool excludedWeather = false;
        foreach (var (choice, pattern) in new[]
            { ("rain", @"rain(?:y|fall|ing|storm)?|lightning|thunder(?:storm)?s?|stormy (?:weather|seas?|ocean)|downpour"),
                ("snow", @"snow(?:y|fall|ing)?|blizzard"), ("clear", @"clear (?:skies|sky|weather)|sunny"),
                ("aurora", "auroras?|northern lights"), ("fireflies", @"firefl(?:y|ies)") })
        {
            if (!Has(idea, pattern)) continue;
            if (Excludes(idea, pattern)) { excludedWeather = true; continue; }
            if (weather is not null) { weather = null; excludedWeather = false; break; }
            weather = choice;
        }
        return new([.. include], [.. avoid], style, weather ?? (excludedWeather ? "clear" : null));
    }

    private static readonly (string Name, string Goal, string Pattern)[] Boards =
    [
        ("Maze escape", "escape", @"escape puzzle|escape room|maze|labyrinth|find the exit"),
        ("Box pushing", "deliver", @"sokoban|(?:box|crate|block)[ -]push(?:ing)?|push(?:ing)? (?:the )?(?:boxes|crates|blocks)"),
        ("Tile painting", "paint", @"tile[ -]painting|paint (?:every|all) (?:tiles?|squares?)"),
        ("Treasure collection", "collect", @"collection puzzle|collect(?:ing)? gems|treasure[ -]hunt"),
        ("Endless score chase", "collect", @"endless arcade|endless score chase|gem arena")
    ];

    private static bool Has(string text, string pattern) => Regex.IsMatch(text, $@"\b(?:{pattern})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool Excludes(string text, string pattern) =>
        Has(text, $@"(?:no|not|avoid|except|without|anything but|other than|(?:don['’]?t|do not) want)\s+" +
            $@"(?:(?:a|an|the|any|another|more)\s+)?(?:[\w-]+\s+(?:and|or|nor)\s+)?(?:{pattern})");

    internal NewGameConcept[] Plan(string idea, string dimension, int count, IReadOnlyList<GameVersion> history,
        bool allowMature = false, int complexity = GameComplexity.Default)
    {
        GameComplexity.Validate(complexity);
        var view = dimension.ToUpperInvariant();
        var permitted = Requests.Where(rule => allowMature || rule.Mechanic != "duel");
        var requested = permitted.Where(rule => Has(idea, rule.Pattern) && !Excludes(idea, rule.Pattern)).ToArray();
        var requestedActions = ParseDirections(idea);
        var adventure = requestedActions.For("expedition");
        var racing = requestedActions.For("race");
        var exploration = adventure.Include.Except(["rewind", "highlights"]).ToArray();
        if (requested.Any(r => r.Mechanic == "city") && exploration.All(a => a == "run") && !racing.Include.Contains("ghost"))
            requested = [Requests.Single(r => r.Mechanic == "city")];
        else if (requested.Any(r => r.Mechanic == "workshop") && exploration.Length == 0)
            requested = [Requests.Single(r => r.Mechanic == "workshop")];
        else if (requested.Any(r => r.Mechanic == "duel") && !requested.Any(r => r.Mechanic == "expedition") &&
            exploration.All(a => a == "fight"))
            requested = [Requests.Single(r => r.Mechanic == "duel")];
        else if (requested.Any(r => r.Mechanic == "sail") && exploration.SequenceEqual(["sail"]) &&
            !Has(idea, "expedition") && !racing.Include.Contains("ghost"))
            requested = [Requests.Single(r => r.Mechanic == "sail")];
        else if (requested.Any(r => r.Mechanic == "glide") && exploration.All(a => a == "fly") &&
            !Has(idea, "expedition") && !racing.Include.Contains("ghost"))
            requested = [Requests.Single(r => r.Mechanic == "glide")];
        else if (dimension == "3d" && exploration.Contains("swim") &&
            exploration.All(a => a is "swim" or "gather") && !racing.Include.Contains("ghost") &&
            !requested.Any(r => r.Mechanic == "expedition") && !Excludes(idea, Gather + "|harvest"))
            requested = [Requests.Single(r => r.Mechanic == "harvest")];
        else if (dimension == "3d" && (exploration.SequenceEqual(["run"]) || requested.Any(r => r.Mechanic == "switch")) &&
            exploration.All(a => a == "run") && !racing.Include.Contains("ghost") &&
            !requested.Any(r => r.Mechanic is "expedition" or "race") && !Excludes(idea, "parkour|runners?|platformers?"))
            requested = [Requests.Single(r => r.Mechanic == "switch")];
        else if (requested.Any(r => r.Mechanic == "expedition") || exploration.Length > 1 ||
            exploration.Any(a => a is not ("gather" or "sail" or "fly")))
            requested = [Requests[0]];
        else if (Has(idea, "boat rac(?:e|ing)|sailboat rac(?:e|ing)|yacht rac(?:e|ing)") && !Excludes(idea, "boat rac(?:e|ing)|sailboat rac(?:e|ing)|yacht rac(?:e|ing)"))
            requested = [Requests.Single(r => r.Mechanic == "sail")];
        else if (racing.Include.Contains("ghost"))
            requested = [Requests.Single(r => r.Mechanic == "race")];
        var boards = Boards.Where(rule => Has(idea, rule.Pattern) && !Excludes(idea, rule.Pattern))
            .OrderBy(rule => Regex.Match(idea, rule.Pattern, RegexOptions.IgnoreCase).Index).ToArray();
        if (boards.Length == 0 && requested.Length == 0 && Has(idea, "puzzles?") && !Excludes(idea, "puzzles?"))
            boards = Boards.Take(4).Where(item => !Excludes(idea, item.Pattern)).OrderBy(_ => Random.Shared.Next()).ToArray();

        if (boards.Length != 0 && requested.Length == 0)
        {
            return Enumerable.Range(0, count).Select(i =>
            {
                var (name, goal, _) = boards[i % boards.Length];
                bool arcade = name == "Endless score chase";
                var rules = arcade ? "One connected walking arena with at least twelve reachable tiles and 2–5 gems." :
                    "One standalone, solvable board. Keep it small and readable.";
                return new NewGameConcept(name, goal, arcade ? "endless" : "puzzle",
                    $"{view} basic prototype. {rules} Required goal: {goal}. Brainstorm a new layout and use this brief: {idea}", idea);
            }).ToArray();
        }

        // History includes Trash. Each game counts once, at its most recent saved
        // version, even if a restored version was saved before its parent arrived.
        var prior = history.Where(v => PrototypeGame.IsId(v.GameId)).OrderByDescending(v => v.Created)
            .DistinctBy(v => v.GameId).Select(v => PrototypeGame.Read(v.Manifest)).ToArray();
        bool noGates = Excludes(idea, @"(?:another |more )?(?:gates?|slaloms?|rings?|buoys?|checkpoints?)");
        var eligible = permitted.Where(rule => !Excludes(idea, rule.Pattern))
            .Where(rule => !noGates || PrototypeObjectives.Group(rule.Mechanic, dimension) != "gates")
            .Where(rule => rule.Mechanic != "expedition" || !adventure.Avoid.Contains("run"))
            .Where(rule => dimension != "3d" || (rule.Mechanic != "harvest" || !adventure.Avoid.Contains("swim")) &&
                (rule.Mechanic != "switch" || !adventure.Avoid.Contains("run")))
            .Select(x => x.Mechanic).ToArray();
        if (eligible.Length == 0) throw new ArgumentException("All playable controls were excluded. Try a broader brief.");
        if (requested.Any(rule => !eligible.Contains(rule.Mechanic)))
            throw new ArgumentException("That game needs an excluded activity. Choose a different activity or remove the exclusion.");
        var assignments = requested.Length == 0
            ? PrototypeObjectives.Assign(eligible, dimension, count, complexity, prior)
            : Enumerable.Range(0, count).Select(i => new[] { requested[i % requested.Length].Mechanic }).ToArray();
        var results = new NewGameConcept[count];
        var question = Random.Shared.Next(1_000_000);
        for (var i = 0; i < count; i++)
        {
            var options = assignments[i];
            var decisions = options.Select(m => PrototypeObjectives.Decision(m, dimension)).ToArray();
            var focus = decisions.Length == 1 ? decisions[0] : $"{string.Join(", ", decisions[..^1])} or {decisions[^1]}";
            var avoid = prior.Where(d => options.Contains(d.Design.Mechanic)).Take(3)
                .Select(d => d.GameplayKey).ToArray();
            var prompt = $"{view} technical demo. Brainstorm three concepts. Let players {focus}. " +
                "Choose one strong playable moment. Tune controls and feedback around it. " +
                (dimension == "3d" ? "Use a genuine 3D world with a dynamic camera. Reserve tabletop framing for precise play. " : "") +
                "No campaigns or extra levels. ";
            var directions = options.Length == 1 && options[0] == "expedition" ? adventure :
                options.Length == 1 && options[0] == "race" ? racing :
                new PrototypeDirections([.. adventure.Include.Intersect(racing.Include)], [.. adventure.Avoid.Union(racing.Avoid)], requestedActions.ArtStyle, requestedActions.Weather);
            prompt += directions.Instruction;
            var owner = string.IsNullOrWhiteSpace(idea) ? "" : $"Owner's direction: {idea}";
            void Hint(string text)
            {
                if (System.Text.Encoding.UTF8.GetByteCount(prompt + text + owner) <= 2000) prompt += text;
            }
            if (requested.Length == 0 && prior.Any(d => PrototypeObjectives.Group(d) == "gates") &&
                options.All(m => PrototypeObjectives.Group(m, dimension) != "gates"))
                Hint("Avoid another gate course. Passing through rings and between buoys is the same task. ");
            if (avoid.Length > 0)
                Hint($"Avoid repeating these interactions: {string.Join(", ", avoid)}. ");
            if (owner.Length == 0) Hint($"Creative starting point if useful: {PrototypeObjectives.Question(question + i)} ");
            var preview = char.ToUpperInvariant(focus[0]) + focus[1..];
            results[i] = new(owner.Length == 0 ? "Open brainstorm" : preview, null, "prototype",
                (prompt + owner).TrimEnd(), $"{preview}.", options, directions);
        }
        return results;
    }
}
