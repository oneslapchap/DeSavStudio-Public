namespace GameFactory.Routing;

public sealed class OfflineRouter
{
    private const int QualityFailuresBeforeEscalation = 2;
    private const int MaximumAttempts = 4;
    private readonly MockModel[] models;
    private readonly Dictionary<string, IMockTransport> transports;
    private readonly Dictionary<string, DateTimeOffset?> cooldowns = new(StringComparer.Ordinal);

    public OfflineRouter(IEnumerable<MockModel> models, IEnumerable<IMockTransport> transports)
    {
        this.models = models.ToArray();
        if (this.models.Select(model => model.Id).Distinct(StringComparer.Ordinal).Count() != this.models.Length)
        {
            throw new ArgumentException("Mock model IDs must be unique.", nameof(models));
        }
        this.transports = transports.ToDictionary(transport => transport.Provider, StringComparer.Ordinal);
    }

    public RoutePlan Plan(RouteTask task, DateTimeOffset now) =>
        Select(task, now, task.MinimumTier, new HashSet<string>(StringComparer.Ordinal));

    public RouteResult Run(RouteTask task, DateTimeOffset now, Func<string, bool> validate)
    {
        if (task.Mode == RouteMode.Local)
        {
            return new(RouteStatus.Local, "Direct local operation", null, []);
        }

        var attempts = new List<RouteAttempt>();
        var rateLimitedProviders = new HashSet<string>(StringComparer.Ordinal);
        int minimumTier = task.MinimumTier;
        int qualityFailures = 0;
        while (attempts.Count < MaximumAttempts)
        {
            RoutePlan plan = Select(task, now, minimumTier, rateLimitedProviders);
            if (plan.Model is not { } model)
            {
                return new(RouteStatus.Paused, plan.Reason, null, attempts.AsReadOnly());
            }

            var request = new MockRequest(task.JobId, model.Id, task.ApprovedInput,
                task.ApprovedCheckpoint, attempts.Count + 1);
            MockReply reply = transports[model.Provider].Send(request);
            string? output = reply.Output;
            bool accepted = reply.Kind == MockReplyKind.Output && output is not null && validate(output);
            attempts.Add(new RouteAttempt(plan, reply.Kind, reply.ReportedModelId, accepted));
            if (accepted)
            {
                return new(RouteStatus.Accepted, "Mock output passed validation", output, attempts.AsReadOnly());
            }

            if (reply.Kind == MockReplyKind.RateLimited)
            {
                rateLimitedProviders.Add(model.Provider);
                cooldowns[model.Provider] = reply.RetryAt;
                continue;
            }

            qualityFailures++;
            if (qualityFailures == QualityFailuresBeforeEscalation)
            {
                minimumTier = Math.Max(minimumTier, model.Tier + 1);
            }
        }

        return new(RouteStatus.Rejected, "Mock attempt limit reached", null, attempts.AsReadOnly());
    }

    private RoutePlan Select(RouteTask task, DateTimeOffset now, int minimumTier, HashSet<string> rateLimitedProviders)
    {
        if (task.Mode == RouteMode.Local)
        {
            return new(null, "Direct local operation", []);
        }
        if (task.Mode == RouteMode.LiveOnly)
        {
            return new(null, "Live providers are unavailable in offline routing", []);
        }

        var exclusions = new List<RouteExclusion>();
        var candidates = new List<MockModel>();
        foreach (MockModel model in models)
        {
            string? reason = ExplainExclusion(model, task, now, minimumTier, rateLimitedProviders);
            if (reason is null)
            {
                candidates.Add(model);
            }
            else
            {
                exclusions.Add(new RouteExclusion(model.Id, reason));
            }
        }

        ModelPreference? pin = task.TaskPreference ?? task.GamePreference ?? task.GlobalPreference;
        if (pin is not null)
        {
            MockModel? pinned = candidates.Find(model => model.Id == pin.ModelId);
            if (pinned is not null)
            {
                return new(pinned, "Eligible model preference", exclusions.AsReadOnly());
            }
            if (!pin.AllowFallback)
            {
                return new(null, $"Strict model preference unavailable ({pin.ModelId})", exclusions.AsReadOnly());
            }
        }

        MockModel? chosen = candidates.OrderByDescending(model => task.PreferHigherTier ? model.Tier : 0)
            .ThenBy(model => model.SimulatedCostRank)
            .ThenBy(model => model.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        string reasonForSelection = chosen is null ? "No eligible mock model"
            : task.PreferHigherTier ? "Highest eligible mock tier" : "Least expensive suitable mock";
        return new(chosen, reasonForSelection, exclusions.AsReadOnly());
    }

    private string? ExplainExclusion(MockModel model, RouteTask task, DateTimeOffset now, int minimumTier,
        HashSet<string> rateLimitedProviders)
    {
        if (!model.Enabled || !transports.ContainsKey(model.Provider))
        {
            return "Provider or model disabled";
        }
        if (task.AllowedProviders is not null && !task.AllowedProviders.Contains(model.Provider))
        {
            return "Provider excluded by task policy";
        }
        if (rateLimitedProviders.Contains(model.Provider) ||
            cooldowns.TryGetValue(model.Provider, out var retryAt) && (retryAt is null || retryAt > now))
        {
            return "Provider cooling down";
        }
        if ((model.Capabilities & task.Capability) != task.Capability)
        {
            return "Missing required capability";
        }
        if (model.ContextLimit < task.ContextRequired)
        {
            return "Insufficient context";
        }
        if (model.Tier < minimumTier)
        {
            return "Below required tier";
        }
        return null;
    }
}
