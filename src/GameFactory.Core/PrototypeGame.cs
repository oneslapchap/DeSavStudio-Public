using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Core;

// Each cue gives the local flock a new objective, movement and appearance as the player progresses.
public sealed record PrototypeCue(string Name, string Species, string Behavior, int Count, int Cohesion, int Separation, int Agility);

// Studio chooses only bank keys. No paths, model-supplied audio, or changes to the simulation.
public sealed record PrototypeSoundtrack(string[] Tracks, int Depth, int Clarity)
{
    public static IReadOnlyList<string> Bank { get; } = ["tide", "temple", "circuit", "craft"];
}

// The local playtester owns these small corrections. Defaults reproduce the
// unmodified simulation and camera. Never accept them from a model response.
public sealed record PrototypeTuning(int Rate = 100, int Response = 100, int Center = 0, int View = 0, int Glare = 0)
{
    public static PrototypeTuning Neutral { get; } = new();
    public bool Supports(PrototypeGame game) => (game.Complexity == 5 ||
        game.VisualDetail >= 3 && Rate == 100 && Response == 100 && Center == 0) && Rate is >= 92 and <= 108 &&
        Response is >= 80 and <= 120 && Center is >= 0 and <= 8 && View is >= -4 and <= 4 && Glare is >= 0 and <= 12 &&
        (Response == 100 && Center == 0 || game.UsesAnalogSteering) &&
        (View == 0 || game.HasMovableLens) && (Glare == 0 || game.HasPerspective);
}

public sealed record PrototypeDesign(string Title, string Genre, string Pitch, string Mechanic, string Theme,
    string Avatar, string Twist, int Pace, int Target, string Accent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Power = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Rules = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Weather = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Surface = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Physics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Challenges = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Activities = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PrototypeCue[]? Cues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Features = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SaveMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArtStyle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Monetization = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Complexity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PrototypeTuning? Tuning = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? VisualDetail = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScoreEffect = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FieldStrength = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Encounters = null);

// A course preserves the seed, layout and conditions. Controls, accessibility,
// shared upgrades and the current offer policy stay consistent across the game.
public sealed record PrototypeCourse(int Seed, int Edition, int Pace, int Target, string Twist, string Weather,
    string Physics, string Accent, string Theme, string ArtStyle)
{
    public static PrototypeCourse Capture(PrototypeGame game) => new(game.Seed, game.Edition, game.Design.Pace,
        game.Design.Target, game.Design.Twist, game.Weather, game.Field, game.Design.Accent, game.Design.Theme, game.ArtStyle);
}

// The first playable prototype has one main activity. Course history is
// populated by Studio on a verified upgrade and never by the design provider.
public sealed record PrototypeGame(int SchemaVersion, string GameId, int Seed, string Dimension, int Edition, PrototypeDesign Design,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AvatarMesh? Mesh = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PrototypeCourse[]? PreviousCourses = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Platform = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PrototypeSoundtrack? Soundtrack = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Photorealistic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int AnimationDetail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int InterfaceDetail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int PerformanceDetail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int WorldDetail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int AiDetail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? StoryLines { get; init; }
    [JsonIgnore] public bool HasRivals => Design.Mechanic is "race" or "duel" or "expedition";
    [JsonIgnore] public bool CanTuneCamera => Complexity == 5 && (HasMovableLens || UsesAnalogSteering) ||
        VisualDetail >= 3 && HasMovableLens;
    public const int MaxPreviousCourses = 8;
    // Keep in sync with the original profile selection in shared/game_sound.gd.
    private string OpeningTrack => Design.Mechanic switch
    {
        "sail" or "expedition" or "glide" => "tide",
        "harvest" when Dimension == "3d" => "tide",
        "switch" when Dimension == "3d" => "temple",
        "switch" or "deflect" or "race" or "city" => "circuit",
        "duel" or "orbit" or "sling" => "temple",
        _ => "craft"
    };
    [JsonIgnore] public IReadOnlyList<string> MusicTracks => Soundtrack?.Tracks ?? [OpeningTrack];
    [JsonIgnore] public IReadOnlyList<PrototypeCourse> Courses => PreviousCourses ?? [];
    [JsonIgnore] public string? CourseNoun => Design.Mechanic switch
    {
        "sail" => "voyage", "race" => "track", "city" => "district", "workshop" => "contract",
        "expedition" => "expedition", "duel" => "bout", "glide" when Dimension == "3d" => "flight",
        "harvest" when Dimension == "3d" => "dive", "switch" when Dimension == "3d" => "run",
        _ => null
    };
    public string CourseLabel(int number) => CourseNoun is { } noun
        ? $"{char.ToUpperInvariant(noun[0])}{noun[1..]} {number}" : "Original";

    public static IReadOnlyList<string> Mechanics { get; } =
        ["orbit", "stack", "sling", "echo", "glide", "deflect", "harvest", "switch", "sail", "expedition", "race", "duel", "workshop", "city"];
    public static IReadOnlyList<string> ArtStyles { get; } = ["stylized", "graphic", "natural"];
    public static IReadOnlyList<string> ScoreEffects { get; } = ["sparks", "ripples", "shards"];
    public static IReadOnlyList<string> EncounterTypes { get; } = ["scout", "smuggler", "warden", "decoy"];
    public static IReadOnlyList<string> Themes { get; } =
        ["cosmos", "reef", "forest", "dusk", "glacier", "desert", "garden", "neon"];
    public static IReadOnlyList<string> Avatars { get; } =
        ["comet", "kite", "bird", "ship", "bee", "orb", "leaf", "bot"];
    public static IReadOnlyList<string> Twists { get; } = ["gusts", "pulse", "drift", "precision", "rush", "calm"];

    public static IReadOnlyList<string> Activities { get; } = ["run", "fight", "sail", "swim", "fly", "dash", "rescue", "gather"];
    public static IReadOnlyList<string> Features { get; } =
        ["ghost", "terrain", "vehicles", "boss", "tides", "companion", "rival", "bank", "inventory", "liquid",
            "rewind", "highlights"];
    public static IReadOnlyList<string> SaveModes { get; } = ["scores", "checkpoints", "continuous"];
    public static IReadOnlyList<string> RuntimeFiles { get; } =
        ["main.tscn", "main.gd", "touch_controls.gd", "round.gd", "view.gd", "diorama.gd", "weather.gd", "racing.gd", "sailing.gd",
            "art_direction.gd", "sculpted_meshes.gd", "duel.gd", "duel_view.gd", "workshop.gd", "workshop_view.gd",
            "race_world.gd", "race_models.gd", "race_road.gd",
            "diving.gd", "reef_world.gd", "reef_habitat.gd", "reef_models.gd",
            "parkour.gd", "parkour_world.gd", "parkour_route.gd", "parkour_models.gd",
            "soaring.gd", "flight_world.gd", "flight_models.gd", "flight_valley.gd",
            "duel_world.gd", "duel_models.gd", "duel_pose.gd", "duel_arena.gd",
            "workshop_world.gd", "workshop_parts.gd", "workshop_panels.gd",
            "archipelago.gd", "island_hero.gd", "island_water.gd", "island_models.gd",
            "city.gd", "city_view.gd", "city_world.gd", "city_vehicles.gd", "city_architecture.gd",
            "presentation.gd", "frame_budget.gd", "production_world.gd", "photoreal.gd",
            "perspective.gd", "world_hud.gd", "ocean_world.gd", "ocean_voyage.gd", "ocean_surface.gd",
            "ocean_coast.gd", "ocean_storm.gd", "voyager.gd", "voyager_mesh.gd",
            "expedition.gd", "voyages.gd", "encounters.gd", "inventory.gd", "liquid.gd",
            "flock.gd", "progress.gd", "reactions.gd",
            "timeline.gd", "run_save.gd", "playtester.gd"];
    public static IReadOnlyList<string> Species { get; } = ["birds", "fish", "drones", "motes", "butterflies"];
    public static IReadOnlyList<string> Behaviors { get; } = ["follow", "guide", "flee", "orbit", "patrol", "shelter"];

    public static IReadOnlyList<string> WeatherOptions { get; } = ["clear", "rain", "snow", "breeze", "aurora", "fireflies"];
    public static IReadOnlyList<string> Surfaces { get; } = ["dry", "water", "ice"];
    public static IReadOnlyList<string> Fields { get; } = ["natural", "wind", "tide", "lunar", "magnet"];
    public static IReadOnlyList<string> Challenges { get; } = ["sprint", "endurance", "storm", "expert", "relax", "moonlight"];

    public static IReadOnlyList<string> Powers { get; } = ["focus", "guard", "mend", "surge"];
    public static IReadOnlyList<string> Rules { get; } =
        ["combo", "battery", "gambit", "overtime", "recovery", "momentum", "pressure", "resonance",
            "insurance", "overdrive", "comeback", "patience"];

    [JsonIgnore] public int Complexity => Design.Complexity ?? GameComplexity.Default;
    [JsonIgnore] public IReadOnlyList<string> ActiveRules => Design.Rules ?? ["combo", "battery"];
    [JsonIgnore] public IReadOnlyList<string> BonusRounds => Design.Challenges ?? [];
    [JsonIgnore] public IReadOnlyList<string> Actions => Design.Activities ?? [];
    [JsonIgnore] public IReadOnlyList<string> Extras => Design.Features ?? [];
    [JsonIgnore] public IReadOnlyList<string> Encounters => Design.Encounters ?? [];
    [JsonIgnore] public string ArtStyle => Design.ArtStyle ?? "stylized";
    public const int MaxVisualDetail = 6;
    [JsonIgnore] public int VisualDetail => Design.VisualDetail ?? 0;
    [JsonIgnore] public string SaveMode => Design.SaveMode ?? "scores";
    [JsonIgnore] public string SaveDescription => SaveMode switch
    {
        "checkpoints" => "Continue from the last completed objective on this device.",
        "continuous" => "Resume this run on the same device. The game saves during play and on pause.",
        _ => "Best scores and unlocks stay on this device. Each play starts a fresh round."
    };
    [JsonIgnore] public IReadOnlyList<PrototypeCue> Cues => Design.Cues ?? [];
    [JsonIgnore] public string Field => Design.Physics ?? "natural";
    [JsonIgnore] public int ForcePercent => Design.FieldStrength ?? 100;
    [JsonIgnore] public string Weather => Design.Weather ?? "clear";
    [JsonIgnore] public string Surface => Design.Surface ?? Design.Theme switch { "reef" => "water", "glacier" => "ice", _ => "dry" };
    [JsonIgnore] public string PowerName => Design.Power ?? "focus";
    [JsonIgnore] public string GameplayKey =>
        $"{Design.Mechanic}/{Design.Twist}/{Field}/{PowerName}/{string.Join('+', ActiveRules.Order(StringComparer.Ordinal))}" +
        (Actions.Count == 0 ? "" : "/" + string.Join('+', Actions.Order(StringComparer.Ordinal))) +
        (Extras.Count == 0 ? "" : "/" + string.Join('+', Extras.Order(StringComparer.Ordinal))) +
        (Encounters.Count == 0 ? "" : "/encounters/" + string.Join('+', Encounters.Order(StringComparer.Ordinal)));
    [JsonIgnore] public string PowerDescription => PowerName switch
    {
        "guard" => "Block the next hit.",
        "mend" => "Spend energy to restore a heart.",
        "surge" => "Double rewards for a short time.",
        _ => "Slow the action for a short time."
    };

    public static string RuleDescription(string id) => id switch
    {
        "combo" => "String together successes for bonus points.",
        "battery" => "Scoring earns extra energy.",
        "gambit" => "Taking damage costs energy.",
        "overtime" => "Keep scoring to refill the clock.",
        "recovery" => "A streak can restore a heart.",
        "momentum" => "Each success picks up the pace.",
        "pressure" => "The action speeds up over time.",
        "resonance" => "Scoring during a power returns energy.",
        "insurance" => "A full charge can save your last heart.",
        "overdrive" => "Hold a full charge for more speed and bonus rewards.",
        "comeback" => "Get extra help on your last heart.",
        "patience" => "Energy gradually refills.",
        _ => throw new InvalidDataException("Unknown prototype rule.")
    };

    [JsonIgnore] public bool CanSculpt => Dimension == "3d" && Design.Avatar is "ship" or "bird" or "bee" or "leaf" or "bot" &&
        (Design.Mechanic is "orbit" or "stack" or "sling" or "echo" or "glide" or "deflect" or "harvest" or "switch" ||
            Design.Mechanic == "expedition" && Design.Avatar == "bot");
    [JsonIgnore] public string Artwork
    {
        get
        {
            if (Dimension == "2d") return "Illustrated 2D assets";
            var mesh = Mesh is not null ? $"Blender · custom {Design.Avatar} · {Mesh.Indices.Length / 3} triangles" :
                CanSculpt ? $"Blender · shared {Design.Avatar} mesh" : null;
            return (SceneDescription, mesh) switch
            {
                (null, null) => "Procedural 3D models",
                (null, _) => mesh!,
                (_, null) => SceneDescription!,
                _ => $"{SceneDescription} · {mesh}"
            };
        }
    }

    [JsonIgnore] public bool UsesAnalogSteering => Design.Mechanic is "race" or "duel" or "city" or "expedition" ||
        Dimension == "3d" && Design.Mechanic is "sail" or "switch" or "glide" or "harvest";
    [JsonIgnore] public bool HasMovableLens => HasPerspective && Design.Mechanic is not ("workshop" or "city");
    [JsonIgnore] public bool HasPerspective => Dimension == "3d" && SceneDescription is not null;

    private string? SceneDescription => Design.Mechanic switch
        {
            "harvest" => "3D coral reef · guided shoals · diving camera",
            "switch" => "3D rooftop parkour · wall runs · chase camera",
            "glide" => "3D flight · rising air · chase camera",
            "expedition" => "3D island journey · tidal coasts · trail and survey cameras",
            "duel" => "3D duel arena · articulated fighters · combat camera",
            "workshop" => "3D PC assembly · component close-ups · thermal feedback",
            "race" => "3D coastal circuit · slipstream effects · chase camera",
            "sail" => "3D sailing ship · wind-filled canvas · dynamic ocean",
            "city" => "3D harbour district · traffic · dynamic street camera",
            _ => null
        };

    [JsonIgnore] public string View => Dimension == "3d" ? "3D" : "2D";

    [JsonIgnore] public string Controls => (Design.Mechanic switch
    {
        "orbit" => "Tap or press Space to reverse your orbit. Collect the targets and dodge hazards.",
        "stack" => "Tap or press Space to drop the moving piece. Line it up with the stack.",
        "sling" => "Drag to aim and release to launch at the targets.",
        "echo" => "Watch the sequence, then tap the shapes in the same order.",
        "glide" when Dimension == "3d" => "Drag or use WASD and the arrows to bank and climb. Dive to build speed. " +
            "Ride rising air, dodge red spires and aim through the center of the gold rings. C changes the camera. L steadies the view.",
        "glide" => "Tap or press Space to rise. Time your flight through the gaps.",
        "deflect" => "Move the paddle with the arrows or pointer. Bounce the ball into the targets.",
        "harvest" when Dimension == "3d" => "Swim through the reef with WASD, arrows or a drag. Follow the glowing fish to the pearls. " +
            "Tap Pulse or use Space near pearls and jellyfish. C changes the camera. L steadies the view.",
        "harvest" => "Steer with the arrows or pointer to gather treasures and avoid hazards.",
        "city" => "Walk or drive with a drag or the arrows. Tap a job for directions. Use Space, a second finger or the action button to collect post, switch cars, pick up passengers and make deliveries. Explore the parks for a secret.",
        "workshop" => "Select PC parts with a tap or 1–4. Check socket, memory, wattage, cooling and budget. " +
            "Fit or swap components and test performance with Space or the on-screen button. Use arrows to browse parts and bays.",
        "duel" => "Tap or press Space for a combo. Swipe up or press W to launch, then again to plunge. " +
            "Swipe sideways or use Shift to dodge just before contact. Swipe down or press Q to change weapon. Move with A and D." +
            (Dimension == "3d" ? " Press C or tap the camera to change view. N reduces camera motion." : ""),
        "race" => "Steer with Left and Right, accelerate with Up and brake with Down. Draft rivals and press Space to boost. Drag to drive and tap Boost on touchscreens. Take the lead by the final checkpoint." +
            (Dimension == "3d" ? " Press C or tap the camera to change view. L reduces camera motion." : "") +
            (Extras.Contains("ghost") ? " Beat the ghost of your fastest winning run." : ""),
        "expedition" => "Move with the arrows or drag. Use Space or the action button." +
            (Dimension == "3d" ? " Press C or tap the camera to survey the islands. L reduces camera motion." : "") +
            (Actions.Contains("swim") ? " Dive at the pearls in the water." : "") +
            (Extras.Contains("terrain") ? " Break gold-veined rocks to open shortcuts." : "") +
            (Extras.Contains("vehicles") ? " Press B near a vessel to board, switch or leave." : "") +
            (Extras.Contains("boss") ? " Bait the charging boss into obstacles or fight it directly." : "") +
            (Extras.Contains("companion") ? " Pip learns to guide, gather or guard by watching you." : "") +
            (Extras.Contains("rival") ? " Intercept the red crew before they escape with the cache." : "") +
            (Encounters.Count > 0 ? " Tag treasure drones inside their gold rings to collect a bonus." : "") +
            (Extras.Contains("bank") ? " Press K to bank your bonus before taking damage." : "") +
            (Extras.Contains("tides") ? " Watch for low tide to reach hidden loot." : "") +
            (Extras.Contains("inventory") ? " Find gear in island chests. Tap Pack or press I to pause. Tap cards or use 1–4 to wear Boots or Vest and carry a Magnet or Bell." +
                " Select equipped gear to upgrade with shells. Gather fruit, then tap Tonic or press 5 for a heart and energy. Tap Close or press I or Escape." : "") +
            (Extras.Contains("liquid") ? " Ride currents for speed, steer across them for drifting beads and use your power (E) to send a wave." +
                (Actions.Contains("swim") ? " Dive to slip under the current." : "") : "") +
            (Actions.Contains("fly") ? " Press F for flight." : ""),
        "sail" when Dimension == "3d" => "Hold W, Up or Space to sail. Use A and D or the arrows to turn, S to ease off. " +
            "On touch, hold to sail, drag sideways to steer and pull down to slow. Pass between the lit buoys. " +
            "Press C or tap the camera to change view. Use L or Reduce motion in the pause menu to steady the camera and disable lightning.",
        "sail" => "Turn with the arrows and hold Up or Space to trim the sail. Or hold a point to steer toward it. Round the buoys.",
        "switch" when Dimension == "3d" => "Run across rooftops. Steer with a drag or A and D. W and S adjust speed. " +
            "Swipe up or press Space at the gold arrows to jump. Jump again to kick off a red wall. C changes the camera. L steadies the view.",
        "switch" => "Change lanes to slip past obstacles. Use the arrows or tap.",
        _ => throw new InvalidDataException("Unknown prototype controls.")
    }) + (Extras.Contains("rewind") ? " Use Z or tap Rewind once per round to go back up to three seconds." : "") +
        (Extras.Contains("highlights") ? " Press V or tap Highlight after a run to replay your best moment." : "");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 6,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static bool IsId(string? id) => id is { Length: 44 } && id.StartsWith("prototype-", StringComparison.Ordinal)
        && Guid.TryParseExact(id.AsSpan(10, 32), "N", out _) && id[42] == '-' && id[43] is >= '0' and <= '3';

    public static PrototypeGame Read(string json) =>
        (JsonSerializer.Deserialize<PrototypeGame>(json, Options) ?? throw new InvalidDataException("Missing prototype.")).Checked();

    public static JsonElement Create(string id, int seed, string json)
    {
        var design = JsonSerializer.Deserialize<PrototypeDesign>(json, Options)
            ?? throw new InvalidDataException("Missing game design.");
        if (design.Tuning is not null || design.VisualDetail is not null)
            throw new InvalidDataException("Only Studio can supply control tuning and renderer settings.");
        if (design.Complexity is not null)
            throw new InvalidDataException("Only Studio can set the approved complexity.");
        if (design.Power is null || design.Rules is null)
            throw new InvalidDataException("A fresh prototype needs an active power and interacting rules.");
        if (design.SaveMode is null)
            design = design with { SaveMode = design.Mechanic is "expedition" or "workshop" or "city" ? "continuous" : design.Target >= 8 ? "checkpoints" : "scores" };
        if (design.Mechanic == "expedition" && design.Activities?.Any(a => a is "sail" or "swim") == true)
            design = design with { Surface = "water" };
        if (design.Mechanic == "sail") design = design with { Surface = "water", Avatar = "ship" };
        return JsonSerializer.SerializeToElement(new PrototypeGame(1, id, seed, "2d", 0, design).Checked(), Options);
    }

    public string ToJson() => JsonSerializer.Serialize(Checked(), Options);

    private PrototypeGame Checked()
    {
        static bool Text(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
            value == value.Trim() && !value.Any(char.IsControl);
        var d = Design;
        GameOffers.Validate(d?.Monetization);
        GamePlatform.Validate(Platform);
        if (SchemaVersion != 1 || !IsId(GameId) || Seed < 0 || Dimension is not ("2d" or "3d") || Edition is < 0 or > 10000 ||
            d is null || d.Complexity is < 1 or > 5 || d.Tuning?.Supports(this) == false || !Text(d.Title, 36) || !Text(d.Genre, 36) || !Text(d.Pitch, 160) ||
            !Mechanics.Contains(d.Mechanic) || !Themes.Contains(d.Theme) || !Avatars.Contains(d.Avatar) ||
            !Twists.Contains(d.Twist) || d.Pace is < 1 or > 5 || d.Target is < 3 or > 10 ||
            (d.Power is null) != (d.Rules is null) || !Powers.Contains(PowerName) ||
            ActiveRules.Count is < 2 or > 12 || ActiveRules.Distinct().Count() != ActiveRules.Count ||
            ActiveRules.Any(rule => !Rules.Contains(rule)) ||
            d.VisualDetail is < 1 or > MaxVisualDetail || d.FieldStrength is < 70 or > 130 ||
            d.ScoreEffect is { } effect && !ScoreEffects.Contains(effect) ||
            Encounters.Count > EncounterTypes.Count || Encounters.Count > 0 && d.Mechanic != "expedition" ||
            Encounters.Distinct().Count() != Encounters.Count || Encounters.Any(kind => !EncounterTypes.Contains(kind)) ||
            !ArtStyles.Contains(ArtStyle) || !WeatherOptions.Contains(Weather) ||
            !Surfaces.Contains(Surface) || !Fields.Contains(Field) ||
            (d.Mechanic == "sail" && Surface != "water") ||
            Actions.Count > Activities.Count || Actions.Distinct().Count() != Actions.Count ||
            Actions.Any(action => !Activities.Contains(action)) ||
            (d.Mechanic == "expedition" ? Actions.Count < 3 || !Actions.Contains("run") ||
                (Actions.Any(a => a is "sail" or "swim") && Surface != "water") : Actions.Count != 0) ||
            !SaveModes.Contains(SaveMode) || Extras.Count > Features.Count || Extras.Distinct().Count() != Extras.Count ||
            Extras.Any(feature => feature switch
            {
                "ghost" => d.Mechanic != "race",
                "terrain" or "bank" or "rival" or "companion" => d.Mechanic != "expedition",
                "boss" => !Actions.Contains("fight"),
                "inventory" => d.Mechanic != "expedition" || !Actions.Contains("gather"),
                "tides" or "liquid" => d.Mechanic != "expedition" || !Actions.Any(a => a is "sail" or "swim"),
                "vehicles" => !Actions.Contains("sail"),
                "rewind" or "highlights" => false,
                _ => true
            }) ||
            Cues.Count > 6 || Cues.Any(cue => cue is null || !Text(cue.Name, 28) || !Species.Contains(cue.Species) ||
                !Behaviors.Contains(cue.Behavior) || cue.Count is < 6 or > 48 || cue.Cohesion is < 1 or > 10 ||
                cue.Separation is < 1 or > 10 || cue.Agility is < 1 or > 10) ||
            BonusRounds.Count > Challenges.Count || BonusRounds.Distinct().Count() != BonusRounds.Count ||
            BonusRounds.Any(challenge => !Challenges.Contains(challenge)) ||
            d.Accent is not { Length: 7 } || d.Accent[0] != '#' || !d.Accent.Skip(1).All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid prototype identity, presentation or game rules.");
        if (new[] { AnimationDetail, InterfaceDetail, PerformanceDetail, WorldDetail, AiDetail }.Any(i => i is < 0 or > 3) ||
            AiDetail != 0 && !HasRivals || Photorealistic && (!HasPerspective || ArtStyle != "natural" || VisualDetail < 4) ||
            StoryLines != null && (StoryLines.Length is < 1 or > 3 || StoryLines.Any(line => !Text(line, 160)) ||
                StoryLines.Distinct(StringComparer.OrdinalIgnoreCase).Count() != StoryLines.Length))
            throw new InvalidDataException("This production setting is unsupported for the selected game.");
        if (Soundtrack is { } music &&
            (music.Tracks is not { Length: >= 2 and <= 4 } || music.Tracks[0] != OpeningTrack ||
             music.Tracks.Distinct().Count() != music.Tracks.Length ||
             music.Tracks.Any(track => !PrototypeSoundtrack.Bank.Contains(track)) ||
             music.Depth is < 1 or > 3 || music.Clarity is < 1 or > 3))
            throw new InvalidDataException("A soundtrack needs distinct approved tracks, the original opening and valid effect levels.");
        if (PreviousCourses is not null)
        {
            if (CourseNoun is null || PreviousCourses.Length is 0 or > MaxPreviousCourses)
                throw new InvalidDataException("This game has an unsupported course list.");
            int prior = -1;
            foreach (var course in PreviousCourses)
            {
                if (course is null || course.Edition <= prior || course.Edition >= Edition || course.Seed < 0 ||
                    course.Pace is < 1 or > 5 || course.Target is < 3 or > 10 || !Twists.Contains(course.Twist) ||
                    !WeatherOptions.Contains(course.Weather) || !Fields.Contains(course.Physics) ||
                    !ArtStyles.Contains(course.ArtStyle) || !Themes.Contains(course.Theme) ||
                    course.Accent is not { Length: 7 } || course.Accent[0] != '#' || !course.Accent.Skip(1).All(char.IsAsciiHexDigit))
                    throw new InvalidDataException("A previous course contains invalid settings.");
                prior = course.Edition;
            }
        }
        if (Mesh is not null)
        {
            if (!CanSculpt) throw new InvalidDataException("This interaction does not use a custom 3D avatar.");
            Mesh.Validate();
        }
        return this;
    }
}
