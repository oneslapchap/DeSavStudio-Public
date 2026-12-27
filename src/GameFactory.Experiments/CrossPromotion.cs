namespace GameFactory.Experiments;

public enum PromotionPlacement { MainMenu, RoundSummary, ActiveRound }

public sealed record PromotionSettings(bool GloballyEnabled = false, bool TitleEnabled = false, int MaximumPerSession = 1);
public sealed record PromotionCard(string TargetGameId, string Label);

public static class CrossPromotion
{
    public static PromotionCard? Decide(
        PromotionSettings settings, bool consent, PromotionPlacement placement,
        int alreadyShown, string currentGameId, string targetGameId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(settings.MaximumPerSession);
        ArgumentOutOfRangeException.ThrowIfNegative(alreadyShown);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentGameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetGameId);

        if (!settings.GloballyEnabled || !settings.TitleEnabled || !consent ||
            placement is not (PromotionPlacement.MainMenu or PromotionPlacement.RoundSummary) ||
            alreadyShown >= settings.MaximumPerSession || StringComparer.Ordinal.Equals(currentGameId, targetGameId))
            return null;

        return new PromotionCard(targetGameId, "More DeSav games");
    }
}
