namespace GameFactory.Learning;

public static class LearningPolicy
{
    public static RatingRecommendation EvaluateRating(int rating, LearningAction? ownerOverride = null,
        RatingThresholds? thresholds = null)
    {
        ValidateRating(rating);
        thresholds ??= new();
        if (thresholds.ArchiveThrough < 1 || thresholds.ArchiveThrough >= thresholds.ExperimentThrough ||
            thresholds.ExperimentThrough >= thresholds.ExpandThrough || thresholds.ExpandThrough >= 10)
        {
            throw new ArgumentException("Rating thresholds must preserve four nonempty bands between 1 and 10.", nameof(thresholds));
        }

        if (ownerOverride is { } choice)
        {
            if (!Enum.IsDefined(choice))
            {
                throw new ArgumentOutOfRangeException(nameof(ownerOverride));
            }
            return new(choice, "Owner-selected action.", true);
        }

        return rating switch
        {
            _ when rating <= thresholds.ArchiveThrough => new(LearningAction.Archive, "Archive and stop active development.", false),
            _ when rating <= thresholds.ExperimentThrough => new(LearningAction.Experiment, "Try alternative mechanics or a focused improvement.", false),
            _ when rating <= thresholds.ExpandThrough => new(LearningAction.Expand, "Expand gameplay, content and presentation.", false),
            _ => new(LearningAction.PrioritizeFullDevelopment, "Prioritize development and prepare for a possible release review.", false)
        };
    }

    public static OriginalityAssessment Compare(GameDna proposal, GameDna prior, OriginalityWeights? weights = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(prior);
        weights ??= new();

        var factors = new (string Name, int Weight, decimal Change)[]
        {
            ("Mechanics", weights.Mechanics, Difference(proposal.Mechanics, prior.Mechanics)),
            ("Objective", weights.Objective, Difference([proposal.Objective], [prior.Objective])),
            ("Controls", weights.Controls, Difference(proposal.Controls, prior.Controls)),
            ("Progression", weights.Progression, Difference([proposal.Progression], [prior.Progression])),
            ("World rules", weights.WorldRules, Difference([proposal.WorldRules], [prior.WorldRules])),
            ("Visual identity", weights.VisualStyle, Difference([proposal.VisualStyle], [prior.VisualStyle])),
            ("Narrative", weights.Narrative, Difference([proposal.Narrative], [prior.Narrative]))
        };
        if (factors.Any(factor => factor.Weight is < 0 or > 100) || factors.Sum(factor => factor.Weight) != 100)
        {
            throw new ArgumentException("Originality weights must be nonnegative and total 100.", nameof(weights));
        }

        var reskin = factors.Take(5).All(factor => factor.Change == 0);
        var score = (int)Math.Round(factors.Sum(factor => factor.Change * factor.Weight), MidpointRounding.AwayFromZero);
        var recommendation = (reskin, score) switch
        {
            (true, _) or (_, < 40) => OriginalityRecommendation.Redesign,
            (_, < 60) => OriginalityRecommendation.Revise,
            (_, < 80) => OriginalityRecommendation.Accept,
            _ => OriginalityRecommendation.Prioritize
        };
        var reasons = new List<string>
        {
            $"Mechanics: {Describe(proposal.Mechanics)} compared with {Describe(prior.Mechanics)}.",
            $"Objective: {proposal.Objective} compared with {prior.Objective}.",
            $"Controls: {Describe(proposal.Controls)} compared with {Describe(prior.Controls)}."
        };
        if (reskin)
        {
            reasons.Add("The same mechanics, objectives, controls, progression and world rules preserve the original player decisions.");
        }
        else
        {
            foreach (var factor in factors.Where(factor => factor.Change > 0))
            {
                reasons.Add($"{factor.Name} contributed {factor.Change * factor.Weight:0.#} points.");
            }
        }
        return new(prior.VersionId, score, reskin, recommendation, reasons);
    }

    public static IReadOnlyList<PreferenceSignal> Learn(IEnumerable<RatedConcept> reviews)
    {
        ArgumentNullException.ThrowIfNull(reviews);
        var concepts = reviews.ToList();
        if (concepts.Select(review => review.Profile.VersionId).Distinct(StringComparer.Ordinal).Count() != concepts.Count)
        {
            throw new ArgumentException("Use one current review per version.", nameof(reviews));
        }
        foreach (var review in concepts)
        {
            ValidateRating(review.Rating);
        }

        return concepts.SelectMany(review => Features(review.Profile)
                .Select(feature => (feature.Category, feature.Value, review.Rating)))
            .GroupBy(item => (item.Category, item.Value))
            .Select(group => new PreferenceSignal(group.Key.Category, group.Key.Value,
                group.Count(), group.Average(item => (decimal)item.Rating)))
            .OrderBy(item => item.Category, StringComparer.Ordinal)
            .ThenByDescending(item => item.AverageRating)
            .ThenByDescending(item => item.Samples)
            .ThenBy(item => item.Value, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<BatchSlot> PlanBatch(int count, int experimentalPercent = 30, long completed = 0)
    {
        if (count < 0 || count > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "A batch may request up to 100,000 slots.");
        }
        if (completed < 0 || completed > long.MaxValue - count)
        {
            throw new ArgumentOutOfRangeException(nameof(completed));
        }
        if (experimentalPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(experimentalPercent));
        }

        var slots = new BatchSlot[count];
        for (var i = 0; i < slots.Length; i++)
        {
            var index = completed + i + 1;
            var progress = (index - 1) % 100;
            var reserve = (progress + 1) * experimentalPercent / 100 > progress * experimentalPercent / 100;
            slots[i] = new(index, reserve);
        }
        return slots;
    }

    private static void ValidateRating(int rating)
    {
        if (rating is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), "Use a rating between 1 and 10.");
        }
    }

    private static decimal Difference(IEnumerable<string> left, IEnumerable<string> right)
    {
        var first = Normalize(left);
        var second = Normalize(right);
        var unionCount = first.Union(second, StringComparer.Ordinal).Count();
        return unionCount == 0 ? 0 : 1 - (decimal)first.Intersect(second, StringComparer.Ordinal).Count() / unionCount;
    }

    private static string[] Normalize(IEnumerable<string> values) => values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim().ToLowerInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    private static string Describe(IEnumerable<string> values) => string.Join(", ", Normalize(values));

    private static IEnumerable<(string Category, string Value)> Features(GameDna profile)
    {
        foreach (var mechanic in Normalize(profile.Mechanics))
        {
            yield return ("mechanic", mechanic);
        }
        foreach (var genre in Normalize([profile.Genre]))
        {
            yield return ("genre", genre);
        }
        foreach (var visual in Normalize([profile.VisualStyle]))
        {
            yield return ("visual", visual);
        }
        foreach (var difficulty in Normalize([profile.Difficulty]))
        {
            yield return ("difficulty", difficulty);
        }
    }
}
