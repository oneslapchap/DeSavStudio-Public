using System.Text;
using System.Text.RegularExpressions;

namespace GameFactory.Core;

public static class GameAudience
{
    private const string MatureTerms =
        @"blood(?:y|shed|bath|stained|splatter)?|gore|gory|gruesome|violence|violent|brutal(?:ity)?|horror|terrifying|scary|" +
        @"duel(?:s|ling)?|swords?|aerial combos?|fight(?:s|er|ing)?|combat|brawl(?:er|ing)?|boss(?:es)?|kill(?:er|ing|s)?|murder(?:er|ing|s)?|slaughter(?:ing)?|" +
        @"decapitat\w*|dismember\w*|tortur\w*|gun(?:s|fire|fight)?|stabb?ing|weapon(?:s)?|corpse(?:s)?|" +
        @"nud(?:e|ity)|sex(?:y|ual|ually)?|erotic\w*|porn\w*|explicit (?:scene|content|language)s?|nsfw|profanity|" +
        @"fuck\w*|shit\w*|bitch\w*|asshole\w*";

    private static readonly Regex Restricted = new(@"\b(?:" + MatureTerms + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Negative = new(@"\b(?:no|never|avoid|exclude|skip|remove|without|not|don't add)\s+(?:any\s+)?(?:" +
        MatureTerms + @")\b(?:\s*(?:,|and|or)\s*(?:" + MatureTerms + @")\b)*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool NeedsPermission(string idea) =>
        Restricted.IsMatch(Negative.Replace(idea.Normalize(NormalizationForm.FormKC), ""));

    public static bool RequiresOptIn(string gameId, string json)
    {
        if (PrototypeGame.IsId(gameId))
        {
            var game = PrototypeGame.Read(json);
            return game.Design.Mechanic == "duel" || game.Actions.Contains("fight") || game.Extras.Contains("boss") ||
                new[] { game.Design.Title, game.Design.Genre, game.Design.Pitch }.Concat(game.Cues.Select(c => c.Name))
                    .Any(text => Restricted.IsMatch(text.Normalize(NormalizationForm.FormKC)));
        }
        return OriginalGame.IsId(gameId) && Restricted.IsMatch(OriginalGame.Read(json).Design.Title.Normalize(NormalizationForm.FormKC));
    }
}
