using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameFactory.Core;

// Data-only interface rehearsals. No prices, entitlement keys, account identifiers or provider configuration.
public static class GameOffers
{
    public const string Off = "off";
    public const string Automatic = "auto";
    public const string Paid = "paid";
    public const string RemoveAds = "adfree";
    // Changing how players buy the game always requires an explicit owner choice.
    public static IReadOnlyList<string> AutomaticModels { get; } = ["rewarded", "upgrade", "skip", "interstitial"];
    public static IReadOnlyList<string> Models { get; } = [.. AutomaticModels, RemoveAds, Paid];

    public static void Validate(string? model)
    {
        if (model is not null && !Models.Contains(model))
            throw new InvalidDataException("This monetization model is unavailable for test play.");
    }

    public static string Read(string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        if (root.TryGetProperty("gameId", out var id) && PrototypeGame.IsId(id.GetString()))
            root = root.GetProperty("design");
        if (!root.TryGetProperty("monetization", out var value)) return Off;
        var model = value.GetString();
        Validate(model);
        return model ?? Off;
    }

    public static string Apply(string manifest, string model)
    {
        if (model != Off) Validate(model);
        var root = JsonNode.Parse(manifest)!.AsObject();
        var target = PrototypeGame.IsId(root["gameId"]!.GetValue<string>()) ? root["design"]!.AsObject() : root;
        if (model == Off) target.Remove("monetization");
        else target["monetization"] = model;
        return ArcadeSpecs.Validate(root.ToJsonString()).Json;
    }

    public static void CheckApproval(string manifest, string decision)
    {
        var actual = Read(manifest);
        if (decision == Automatic ? !AutomaticModels.Contains(actual) : actual != decision)
            throw new InvalidDataException("This game's monetization differs from the preview.");
    }

    public static string Summary(string manifest)
    {
        var model = Read(manifest);
        if (model == Off) return "Off. No ads or purchases.";
        if (model == Paid) return "Paid download. Set the upfront price in each store. No in-game advertising or purchases. Test builds are free.";
        using var document = JsonDocument.Parse(manifest);
        var root = document.RootElement;
        var gameId = root.GetProperty("gameId").GetString()!;
        bool demo = PrototypeGame.IsId(gameId);
        bool endless = !demo && root.TryGetProperty("mode", out var mode) && mode.GetString() == "endless";
        var benefit = gameId switch
        {
            "lantern-orchard" => "a flower boost",
            "tidal-post" => "extra time before the tide",
            "clockwork-rain" => "an extra drop",
            "lantern-relay" => "an extra relay charge",
            _ when endless => "extra time",
            _ => "extra moves"
        };
        var placement = demo ? "after a round" : endless ? "after a run" : "after a loss";
        var details = model switch
        {
            RemoveAds => $"Free download. Dismissible test ad {(endless ? "after a run" : "after a win")} with one-time Remove Ads and Restore purchases. Simulated ownership stays on this device.",
            "interstitial" => $"A dismissible interstitial {(endless ? "after a run" : "after a win")}.",
            "skip" when demo => "After a loss, skip to the next available challenge or start a retry with two extra energy.",
            "skip" when GameCampaign.Count(manifest) > 1 => "After a loss, try the next level in practice. The last level offers a bonus retry.",
            "skip" => $"After a loss, a bonus retry with {benefit}. There is no next level to skip to.",
            "upgrade" => $"An optional upgrade {placement} gives {(demo ? "a starting shield" : benefit)} on a fresh retry.",
            _ => $"An optional rewarded clip {placement} gives {(demo ? "one extra energy" : benefit)} on a fresh retry."
        };
        return $"Free test only. {details} No billing or live ads.";
    }
}
