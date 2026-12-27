using System.Text.Json;
using GameFactory.Core;
using GameFactory.Subscription;

internal static class PrototypeRepairTests
{
    internal static void Run()
    {
        const string id = "prototype-1234567890abcdef1234567890abcdef-0";
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Prototype repair failed for " + name);
        }
        static string Encode(PrototypeDesign design) => JsonSerializer.Serialize(design, JsonSerializerOptions.Web);

        static PrototypeGame Fix(PrototypeDesign design, DesignIssue expected, bool mature = false)
        {
            var json = Encode(design);
            try
            {
                PrototypeGame.Create(id, 17, json);
                throw new InvalidOperationException("The original validator accepted the repair fixture.");
            }
            catch (InvalidDataException) { }
            var output = PrototypeRepair.TryRepair(json, mature, out var issue);
            Check(output is not null && issue == expected, $"expected {expected}, got {issue}");
            Check(output == PrototypeRepair.TryRepair(json, mature, out _), "deterministic repair");
            var manifest = PrototypeGame.Create(id, 17, output!);
            Check(!GameAudience.RequiresOptIn(id, manifest.GetRawText()) || mature, "audience preserved");
            var game = PrototypeGame.Read(manifest.GetRawText());
            Check(game.Design.Mechanic == design.Mechanic && game.Seed == 17 && game.Design.Complexity == null &&
                game.Design.Monetization == null && game.SaveMode == design.SaveMode, "same design and approvals");
            Check(PrototypeRepair.TryRepair(output!, mature, out _) == null, "one pass suffices");
            return game;
        }

        static void Reject(string json, DesignIssue expected, bool mature = false)
        {
            var output = PrototypeRepair.TryRepair(json, mature, out var issue);
            Check(output is null && issue == expected, $"expected rejection {expected}, got {issue}");
        }

        var cue = new PrototypeCue("Lead the way", "birds", "guide", 14, 8, 6, 8);
        var design = new PrototypeDesign("Wind Song", "Adventure", "Follow the gulls to the quiet island.",
            "expedition", "reef", "bot", "drift", 3, 5, "#aaff77", "guard", ["combo", "battery"], "rain", "dry",
            "wind", [], ["run", "rescue", "dash"], [cue, cue with { Name = "Take cover", Behavior = "shelter" }],
            ["rewind"], "continuous", "natural");
        var supplied = Fix(design with { Features = ["inventory", "liquid", "vehicles", "tides", "rewind"] }, DesignIssue.Features);
        Check(supplied.Actions.SequenceEqual(["run", "rescue", "dash", "gather", "sail"]) &&
            supplied.Surface == "water" && supplied.Extras.Count == 5, "feature prerequisites");
        var swim = Fix(design with { Features = ["tides", "liquid"] }, DesignIssue.Features);
        Check(swim.Actions.Contains("swim") && swim.Surface == "water", "one water activity for both");
        var shortList = Fix(design with { Activities = ["fly", "fly"] }, DesignIssue.Activities);
        Check(shortList.Actions.SequenceEqual(["run", "fly", "gather"]), "minimal expedition");
        var car = Fix(design with { Mechanic = "race", Features = ["terrain", "ghost", "ghost", "rewind"] }, DesignIssue.Features);
        Check(car.Actions.Count == 0 && car.Extras.SequenceEqual(["ghost", "rewind"]), "race abilities");
        var boat = Fix(design with { Mechanic = "sail", Activities = ["sail"] }, DesignIssue.Activities);
        Check(boat.Actions.Count == 0 && boat.Design.Avatar == "ship" && boat.Surface == "water", "sail controls");
        var duplicate = Fix(design with { Rules = ["battery", "battery"], Challenges = ["storm", "storm"] }, DesignIssue.Rules);
        Check(duplicate.ActiveRules.SequenceEqual(["battery", "combo"]) && duplicate.BonusRounds.SequenceEqual(["storm"]),
            "duplicate settings");
        var pitch = string.Concat(Enumerable.Repeat("Sail into the breeze. ", 8)).Trim();
        var copy = Fix(design with { Title = " Wind \n Song ", Pitch = pitch }, DesignIssue.Text);
        Check(copy.Design.Title == "Wind Song" && copy.Design.Pitch.Length <= 160 && copy.Design.Pitch.EndsWith('.') &&
            pitch.StartsWith(copy.Design.Pitch, StringComparison.Ordinal), "display text retained");
        var names = Fix(design with { Cues = [cue with { Name = "Early rays over the northern islands" }] }, DesignIssue.Cues);
        Check(names.Cues.Single().Name == "Early rays over the northern", "shorten cue on word boundary");
        Check(Fix(design with { Accent = " #Af3 " }, DesignIssue.Accent).Design.Accent == "#AAff33", "short color");

        var combat = design with { Features = ["boss"] };
        Reject(Encode(combat), DesignIssue.Audience);
        var boss = Fix(combat, DesignIssue.Features, true);
        Check(boss.Actions.Contains("fight") && boss.Extras.Contains("boss"), "authorized combat retained");
        var stray = design with { Mechanic = "race", Activities = ["fight"] };
        Reject(Encode(stray), DesignIssue.Audience);
        Reject(Encode(stray), DesignIssue.Activities, true);
        Reject(Encode(design with { Mechanic = "duel" }), DesignIssue.Audience);
        Reject(Encode(design with { Pitch = pitch + " No combat." }), DesignIssue.Audience);
        Reject(Encode(design with { Pitch = pitch + " Combat." }), DesignIssue.Text, true);
        Reject(Encode(design with { Title = "Sails over the bright blue islands of horror" }), DesignIssue.Audience);
        Reject(Encode(design with { Cues = [cue with { Name = "Following the first flight of ｂｌｏｏｄ" }] }), DesignIssue.Audience);
        Reject(Encode(design with { Title = "No violence", Activities = [] }), DesignIssue.Audience);
        Reject(Encode(design with { Accent = "ultraviolet" }), DesignIssue.Accent);
        Reject(Encode(design with { Activities = ["unknown"] }), DesignIssue.Activities);
        Reject(Encode(design with { Features = ["unknown"] }), DesignIssue.Features);
        Reject(Encode(design with { Rules = ["combo", "unknown"] }), DesignIssue.Rules);
        Reject(Encode(design with { Cues = [cue with { Count = 49 }] }), DesignIssue.Cues);
        Reject(Encode(design with { Pace = 0, Features = ["inventory"] }), DesignIssue.Invalid);

        var valid = Encode(design with { Activities = ["swim"] });
        foreach (var prefix in new[] { "\"unknown\":false,", "\"script\":\"unsafe\",", "\"complexity\":null,", "\"pitch\":\"duplicate\"," })
            Reject(valid.Insert(1, prefix), DesignIssue.Format);
        Reject(valid.Replace("\"species\"", "\"url\":null,\"species\""), DesignIssue.Format);
        Reject(valid.Replace("\"mechanic\":\"expedition\",", ""), DesignIssue.Format);
        Reject(valid.Replace("[\"swim\"]", "[null]"), DesignIssue.Activities);
        Reject(valid.Insert(1, "\"monetization\":\"skip\","), DesignIssue.Offer);
        foreach (var bad in new[] { "https://example.invalid", "www.example.invalid", "res://asset", "<script>",
                     "eval(1)", "API key: sample", "javascript:alert(1)", "https：／／example.invalid",
                     "bash -c 'echo demo'", "192.0.2.1:8080" })
            Reject(Encode(design with { Pitch = pitch + bad }), DesignIssue.Text, true);
        Reject("{", DesignIssue.Format);
        Reject("null", DesignIssue.Format);
        Reject("", DesignIssue.Missing);
        Reject(new string('界', 2800), DesignIssue.OutputSize);
        Console.WriteLine("PROTOTYPE_REPAIR_PASS deterministic settings, prerequisites, text, safety and refusal cases");
    }
}
