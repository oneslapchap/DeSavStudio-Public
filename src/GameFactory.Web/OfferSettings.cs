using System.Text.RegularExpressions;
using GameFactory.Core;

namespace GameFactory.Web;

internal static class OfferSettings
{
    // Match clear single-model requests. Leave mixed or qualified directions to the approved model.
    internal static string Choose(bool? enabled, string instructions, string? prior = null, string? pricing = null)
    {
        if (enabled is null) return prior ?? GameOffers.Off;
        if (!enabled.Value) return GameOffers.Off;
        if (pricing is not (null or GameOffers.Automatic or GameOffers.Paid or GameOffers.RemoveAds))
            throw new ArgumentException("Choose a supported store model.");
        if (instructions.Length > 420 || instructions.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new ArgumentException("Keep the monetization direction to 420 characters.");
        if (pricing is GameOffers.Paid or GameOffers.RemoveAds) return pricing;
        if (string.IsNullOrWhiteSpace(instructions))
            return prior is not null and not GameOffers.Off && (pricing is null || GameOffers.AutomaticModels.Contains(prior))
                ? prior : GameOffers.Automatic;
        bool Match(string pattern) => Regex.IsMatch(instructions, @"\b(?:" + pattern + @")\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        List<string> choices = [];
        if (Match("reward(?:ed)?|video|watch(?:ing)?")) choices.Add("rewarded");
        if (Match("interstitials?|(?:after|between|each|every) (?:each |every )?(?:levels?|rounds?|wins?|stages?)")) choices.Add("interstitial");
        if (Match("skip(?:s|ping)?")) choices.Add("skip");
        if (Match("upgrades?|shields?|buy a boost")) choices.Add("upgrade");
        return choices.Count == 1 && !Match("no|never|avoid|without|except|don't") ? choices[0] : GameOffers.Automatic;
    }

    internal static string ForLocal(bool? enabled, string instructions, string gameId, string parent, string? pricing = null)
    {
        var choice = Choose(enabled, instructions, GameOffers.Read(parent), pricing);
        if (choice != GameOffers.Automatic) return choice;
        if (!string.IsNullOrWhiteSpace(instructions))
            throw new ArgumentException("Use Preview approval to let Codex interpret these monetization instructions, or name a rewarded clip, skip, interstitial or upgrade.");
        if (GameCampaign.Count(parent) > 1) return "skip";
        if (PrototypeGame.IsId(gameId) && PrototypeGame.Read(parent).Design.Mechanic == "workshop") return "interstitial";
        return "rewarded";
    }
}
