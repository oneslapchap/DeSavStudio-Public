using System.Text.Json.Nodes;
using GameFactory.Core;

string example = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "lantern-orchard.seed-42.json"));
string generated = GameSpecs.Generate(42);
Check(generated == GameSpecs.Generate(42), "repeat seed yields identical bytes");
Check(generated == GameSpecs.Validate(example), "seed 42 matches the shared fixture");
Check(generated == GameSpecs.Validate(generated), "generated manifest is canonical");

JsonNode next = JsonNode.Parse(GameSpecs.Generate(43))!;
Check(!JsonNode.DeepEquals(next["flowers"], JsonNode.Parse(generated)!["flowers"]), "different seed changes layout");
foreach (int seed in new[] { 0, 1, 41, 42, 43, 777, int.MaxValue })
{
    string result = GameSpecs.Generate(seed);
    Check(result == GameSpecs.Validate(result), $"seed {seed} produces valid canonical data");
}

Reject(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "invalid-path.json")), "arbitrary path");
Reject(Change(spec => spec["components"]!["script"] = "1.0.0"), "unknown component");
Reject(Change(spec => spec["components"]!["lifecycle"] = "2.0.0"), "incompatible component version");
Reject(Change(spec => spec["components"]!.AsObject().Remove("lifecycle")), "missing dependency");
Reject(Change(spec => spec["windInterval"] = 0), "invalid wind range");
Reject(Change(spec => spec["flowers"]![0] = 100), "invalid flower position");
Reject(Change(spec => spec["flowers"]![0] = "30 + 5"), "expression");
Reject(Change(spec => spec["flowers"] = null), "null flowers");
Reject(Change(spec => spec["seed"] = -1), "negative seed");
Reject(Change(spec => spec.AsObject().Remove("windInterval")), "missing property");
Reject(Change(spec => spec["additionalField"] = true), "undeclared property");
Reject(generated.Replace("\"seed\": 42", "\"seed\": 42, \"seed\": 42"), "duplicate root property");
Reject(generated.Replace("\"lifecycle\": \"1.0.0\"", "\"lifecycle\": \"1.0.0\", \"lifecycle\": \"1.0.0\""), "duplicate component pin");
Reject("[true]", "invalid root");
Reject("null", "null root");
Reject("{", "malformed JSON");
Reject(new string(' ', 16_385), "oversized JSON");

string low = Change(spec => spec["dangerLimit"] = 3);
string high = Change(spec => spec["dangerLimit"] = 8);
Reject(low, "unrepaired low danger limit");
Reject(high, "unrepaired high danger limit");
Check(GameSpecs.Validate(low, repair: true) == GameSpecs.Validate(Change(spec => spec["dangerLimit"] = 4)), "bounded low repair");
Check(GameSpecs.Validate(high, repair: true) == GameSpecs.Validate(Change(spec => spec["dangerLimit"] = 7)), "bounded high repair");
Reject(Change(spec => spec["dangerLimit"] = 9), "out-of-bounds repair", repair: true);
Reject(Change(spec => { spec["dangerLimit"] = 3; spec["assets"]![0] = "res://bad.gd"; }), "repair cannot bypass asset validation", repair: true);
var campaign = GameCampaign.Append(generated, GameSpecs.Generate(43));
Check(GameCampaign.Count(campaign) == 2 && ArcadeSpecs.Validate(campaign).Json == campaign, "campaign round trip");
Check(ArcadeSpecs.Validate(GameCampaign.Latest(campaign)).Json == GameSpecs.Generate(43), "current campaign level");
foreach (string invalid in new[]
{
    Change(spec => spec["previousLevels"] = new JsonArray()),
    Change(spec => spec["previousLevels"] = new JsonArray(JsonNode.Parse(campaign))),
    Change(spec => spec["previousLevels"] = new JsonArray(JsonNode.Parse(ArcadeSpecs.Generate("tidal-post", 42)))),
    Change(spec => spec["previousLevels"] = new JsonArray(JsonNode.Parse(Change(level => level["script"] = "run.gd")))),
    Change(spec => spec["previousLevels"] = new JsonArray(Enumerable.Range(0, GameCampaign.Limit).Select(_ => JsonNode.Parse(generated)).ToArray()))
})
{
    try { ArcadeSpecs.Validate(invalid); }
    catch (InvalidDataException) { continue; }
    throw new Exception("Invalid campaign data passed validation.");
}
Console.WriteLine("BACKEND_TEST_PASS");
return;

string Change(Action<JsonNode> edit)
{
    JsonNode spec = JsonNode.Parse(generated)!;
    edit(spec);
    return spec.ToJsonString();
}

static void Check(bool success, string scenario)
{
    if (!success)
        throw new Exception($"Failed: {scenario}");
}

static void Reject(string json, string scenario, bool repair = false)
{
    try
    {
        GameSpecs.Validate(json, repair);
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new Exception($"Accepted invalid specification: {scenario}");
}
