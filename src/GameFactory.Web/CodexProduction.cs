using System.Diagnostics;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Production;
using GameFactory.Resources;
using GameFactory.Subscription;

namespace GameFactory.Web;

internal sealed record CodexJobPlan(string Id, string GameId, int Seed, string Idea, SubscriptionPlan Initial, IReadOnlyList<SubscriptionPlan> Repairs,
    GameVersion? Source = null, int TargetLevels = 1, string Dimension = "2d", string Format = "puzzle",
    NewGameConcept? Concept = null, BugReport? Bug = null, int Complexity = GameComplexity.Default, string? PreviousPass = null)
{
    internal string? ParentId => PreviousPass is null ? Source?.Id : $"codex-{PreviousPass}";
    internal bool UsesComplexity => Bug is null && (Source is not null || Concept is not null);
    // Variants adjust existing settings. Keep them out of original board design estimates.
    internal string TimingFormat => Concept?.Directions switch
    {
        { DeepGraphics: true } => "graphics",
        { CoursesToAdd: > 1 } => "course",
        _ => Source is null && Concept is null ? "variant" : Format
    };
    internal string? Genre => Concept?.Genre;
    internal string? Goal => Concept?.Goal;
    internal IReadOnlyList<string>? Mechanics => Concept?.Mechanics;
    internal string Presentation => $"{Dimension.ToUpperInvariant()} · " + (Format switch
    {
        "prototype" => "Playable prototype",
        "polish" when Concept?.Directions?.CoursesToAdd == 1 => "Add one playable course",
        "polish" when Concept?.Directions?.CoursesToAdd is > 1 => $"Add {Concept.Directions.CoursesToAdd} playable courses",
        "polish" => "Polish this version",
        "bugfix" => "Proposed bug fix",
        "endless" => "Endless score chase",
        "campaign" => $"{TargetLevels}-level campaign",
        _ => "Single puzzle"
    });
    internal string Label => PreviousPass is not null ? $"Polish pass {Id[^1] - '0' + 1} of {PolishSeries.Passes}" :
        Bug is not null ? $"Fix for {Source!.Name}" : Source is not null ? $"Upgrade of {Source.Name}" : Concept is not null ? Genre ?? "New game" : GameId;
}
internal sealed record CodexBatchPlan(string Id, string Model, bool AutomaticIdeas, int RequestLimit, int Minutes,
    IReadOnlyList<CodexJobPlan> Jobs, bool AllowMature = false,
    string Offer = GameOffers.Off, string OfferBrief = "", string? Effort = null, PrototypeLocks Locks = default,
    string Platform = GamePlatform.Mobile, bool Refine = false, int ResearchMinutes = 0,
    IReadOnlyList<DevelopmentPass>? Development = null, DevelopmentAllocation? Allocation = null)
{
    internal bool FocusedDemo => Jobs[0] is { Format: "prototype", Complexity: 5 };
    internal bool DevelopFromSource => Development is not null && Jobs[0].Source is not null;
    internal bool AllowsLocalRecovery => AutomaticIdeas && string.IsNullOrWhiteSpace(OfferBrief) &&
        Jobs.Count > 0 && Jobs.All(j => j.Bug is null && j.Format is "prototype" or "polish" && PrototypeGame.IsId(j.GameId));
}
internal sealed record CodexBatchStatus(string Message, ProductionSnapshot? Queue = null, int Reserved = 0, int Cap = 0,
    string? BatchId = null, CodexBatchProgress? Progress = null)
{
    internal bool IsActive => Progress is { FinishedAt: null };
    internal bool CanStop => IsActive && (Queue is { Paused: false } || Progress?.Stage == BuildStage.Refining ||
        Progress?.DevelopmentDeadline is not null);
}

internal sealed partial class CodexProduction(string projectRoot, string studioData, IGameLibrary library,
    LocalResourceProbe resources, ILogger<CodexProduction> logger, string? modelCachePath = null,
    Func<IPrototypeLab>? labFactory = null, ProductionReview? review = null) : BackgroundService
{
    private static readonly string[] GameTypes = ["lantern-orchard", "clockwork-rain", "lantern-relay", "tidal-post"];
    internal const int MaxRunsPerGame = 20;
    private static readonly TimeSpan StepTime = TimeSpan.FromMinutes(SubscriptionAdapter.MaximumBatchMinutes);
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task NextChange => Volatile.Read(ref changed).Task;
    private void NotifyChanged() => Interlocked.Exchange(ref changed,
        new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    private readonly SemaphoreSlim control = new(1, 1);
    private string Root => Path.Combine(studioData, "codex-production");
    private ActiveBatch? active;

    internal static void Register(IServiceCollection services, string projectRoot, string studioData, string? modelCachePath = null)
    {
        services.AddSingleton(provider => new CodexProduction(projectRoot, studioData,
            provider.GetRequiredService<IGameLibrary>(), provider.GetRequiredService<LocalResourceProbe>(),
            provider.GetRequiredService<ILogger<CodexProduction>>(), modelCachePath, provider.GetService<Func<IPrototypeLab>>(),
            provider.GetService<ProductionReview>()));
        services.AddHostedService(provider => provider.GetRequiredService<CodexProduction>());
    }

    internal async Task<IReadOnlyList<SubscriptionModel>> ListModelsAsync(SubscriptionAdapter? adapter = null)
    {
        try
        {
            return await (adapter ?? CreateAdapter()).ListModelsAsync(modelCachePath);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException or
            InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
        {
            logger.LogWarning("Could not load the Codex model catalog: {ErrorType}.", error.GetType().Name);
            return [];
        }
    }

    private async Task CheckModelAsync(SubscriptionAdapter adapter, string model, string? effort)
    {
        var current = (await ListModelsAsync(adapter)).SingleOrDefault(item => item.Id == model);
        if (current is null)
            throw new InvalidOperationException("The selected model is unavailable. Reload the page and preview a new plan.");
        if (effort is not null && !current.ReasoningLevels.Any(level => level.Effort == effort))
            throw new InvalidOperationException("The selected reasoning effort is unavailable for this model. Reload the page and preview a new plan.");
    }

    private readonly NewGamePlanner newGames = new();
    private readonly DesignTimes designTimes = new();
    private readonly GenerationTimings timings = new(studioData);

    // The catalog's model IDs cannot contain a colon. GenerationTimings hashes the whole key.
    // Keeping the bare model for default effort preserves the existing local history.
    private static string TimingModel(string model, string? effort) => effort is null ? model : $"{model}:{effort}";

    internal GenerationEstimate Estimate(string model, int complexity, string dimension, string format, int passes = 1,
        string? effort = null) => timings.Estimate(TimingModel(model, effort), complexity, dimension, format, passes);

    private static string VariantIdea(string game) => game switch
    {
        "lantern-orchard" => "Create a new rhythm with contrasting flower heights and a wind interval that rewards careful timing.",
        "clockwork-rain" => "Design a new gate arrangement with enough spill reserve for one mistake while learning the route.",
        "lantern-relay" => "Give the lamps a different alignment and leave enough turns for a player to recover after waiting.",
        "tidal-post" => "Choose a different tide chart that rewards planning the delivery order.",
        _ => throw new ArgumentException("Choose a supported game.")
    };

    private static void ValidateLimits(int jobs, int requestLimit, int minutes)
    {
        if (jobs is < 1 or > 4 || requestLimit < jobs || requestLimit > jobs * MaxRunsPerGame || minutes is < 2 or > SubscriptionAdapter.MaximumBatchMinutes)
            throw new ArgumentException($"Choose 1–4 games, 1–{MaxRunsPerGame} CLI runs per game in aggregate, and 2–{SubscriptionAdapter.MaximumBatchMinutes} minutes.");
    }

    private static IReadOnlyList<SubscriptionPlan> RepairPlans(SubscriptionAdapter adapter, string model,
        string game, int seed, string idea, string? baseline, int extra, IReadOnlyList<string>? mechanics = null) =>
        Enumerable.Range(1, Math.Min(MaxRunsPerGame - 1, extra)).Select(index =>
            adapter.PlanGame(model, game, seed, idea, true, baseline, index, mechanics)).ToArray();

    internal async Task<CodexBatchPlan> PlanAsync(string model, string idea, int jobs, int requestLimit, int minutes,
        string? firstGame = null, string? dimension = null, bool allowMature = false,
        bool monetization = false, string offerBrief = "", int complexity = GameComplexity.Default, string? effort = null,
        bool continuePolishing = false, string? pricing = null, string platform = GamePlatform.Mobile,
        bool refine = true, bool sustained = false, int? graphicsLevel = null, int? developmentMinutes = null,
        bool timedDevelopment = false, DevelopmentAllocation? allocation = null)
    {
        platform = GamePlatform.Validate(platform);
        if (firstGame is not null && platform != GamePlatform.Mobile)
            throw new ArgumentException("Legacy variants keep their original mobile controls.");
        ValidateLimits(jobs, requestLimit, minutes);
        if (graphicsLevel is < 0 or > PrototypeGame.MaxVisualDetail)
            throw new ArgumentException("Choose a supported graphics level.");
        GameComplexity.Validate(complexity);
        ValidateAudience(idea, allowMature);
        dimension ??= firstGame is null ? "3d" : "2d";
        if (dimension is not ("2d" or "3d"))
            throw new ArgumentException("Choose 2D or 3D.");

        var firstIndex = Array.IndexOf(GameTypes, firstGame);
        if (firstGame is not null && (firstIndex < 0 || dimension != "2d"))
            throw new ArgumentException("Choose a supported first game.");
        if (firstGame is not null) complexity = GameComplexity.Default;

        var offer = OfferSettings.Choose(monetization, offerBrief, pricing: pricing);
        if (!monetization || offer == GameOffers.Paid) offerBrief = "";
        ValidateAudience(offerBrief, allowMature);
        var adapter = CreateAdapter(minutes, allowMature, offer, offerBrief, firstGame is null ? complexity : null, effort, platform);
        if (effort is not null) await CheckModelAsync(adapter, model, effort);
        var id = Guid.NewGuid().ToString("N");
        var automatic = string.IsNullOrWhiteSpace(idea);
        var snapshot = await library.ReadAsync();
        var designIdea = idea;
        if (automatic && timedDevelopment && allocation != null)
        {
            if (allocation.Extra?.ContainsKey(ProductionAreas.Ai) == true ||
                allocation.Content > 0 && System.Text.RegularExpressions.Regex.IsMatch(allocation.ContentBrief,
                    @"\b(enemies|rivals|opponents)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                designIdea = "Expedition game with treasure rivals";
            else if (allocation.Extra?.ContainsKey(ProductionAreas.Camera) == true)
                designIdea = "Racing game with analog steering";
        }
        var concepts = firstGame is null ? newGames.Plan(designIdea, dimension, jobs, snapshot.Versions, allowMature, complexity) : null;
        var prototypes = concepts?.Count(concept => concept.Format == "prototype") ?? 0;
        if (graphicsLevel.HasValue && prototypes == 0)
            throw new ArgumentException("Graphics levels apply to action prototypes. Choose an action prototype brief or select Automatic graphics.");
        var work = timedDevelopment ? 0 : DevelopmentTime(developmentMinutes, sustained && refine, complexity, graphicsLevel, prototypes, minutes);
        var planned = Enumerable.Range(0, jobs).Select(index =>
        {
            var concept = concepts?[index];
            if (concept?.Format == "prototype" && graphicsLevel is int detail)
            {
                var directions = (concept.Directions ?? new([], [])) with { VisualTarget = detail };
                concept = concept with { Directions = directions, Brief = concept.Brief + " " + directions.GraphicsInstruction };
            }
            var game = firstGame is not null ? GameTypes[(firstIndex + index) % GameTypes.Length]
                : concept?.Format == "prototype" ? $"prototype-{id}-{index}" : $"original-{id}-{index}";
            if (snapshot.DeletedGameIds.Contains(game)) throw new ArgumentException("Restore this game from Trash before creating a variant.");
            var seed = System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue);
            var baseline = firstGame is null ? null : CodexGameplay.Brief(game, CodexGameplay.Original(game));
            var brief = concept?.Brief ?? (automatic ? VariantIdea(game) : idea);
            return new CodexJobPlan($"{id}-{index}", game, seed, brief,
                adapter.PlanGame(model, game, seed, brief, gameplayBaseline: baseline, prototypeMechanics: concept?.Mechanics),
                RepairPlans(adapter, model, game, seed, brief, baseline, requestLimit - jobs, concept?.Mechanics),
                null, 1, dimension, concept?.Format ?? "puzzle", concept, Complexity: complexity);
        }).ToArray();
        var tune = work > 0 || !developmentMinutes.HasValue && refine && prototypes > 0 && complexity == 5;
        var plan = new CodexBatchPlan(id, model, automatic, requestLimit, minutes, planned, allowMature, offer, offerBrief, effort,
            Platform: platform, Refine: tune, ResearchMinutes: work);
        if (timedDevelopment) return TimedDevelopmentPlan(plan, adapter, idea, allocation);
        return continuePolishing ? PolishSeries.Plan(plan, adapter, idea) : plan;
    }

    private static void ValidateAudience(string idea, bool allowMature, GameVersion? source = null)
    {
        if (!allowMature && (GameAudience.NeedsPermission(idea) ||
            source is not null && GameAudience.RequiresOptIn(source.GameId, source.Manifest)))
            throw new ArgumentException("Family-friendly mode excludes fighting and mature themes. Change the brief or explicitly allow mature content for this request.");
    }

    internal async Task<CodexBatchPlan> PlanUpgradeAsync(string model, string idea, string sourceId, int requestLimit,
        int minutes, string? bugId = null, bool allowMature = false,
        bool? monetization = null, string offerBrief = "", int complexity = GameComplexity.Default, string? effort = null,
        bool continuePolishing = false, bool addCourse = false, PrototypeLocks locks = default, string? pricing = null,
        int? graphicsBoost = null, bool sustained = false, int? developmentMinutes = null, bool timedDevelopment = false,
        DevelopmentAllocation? allocation = null)
    {
        ValidateLimits(1, requestLimit, minutes);
        GameComplexity.Validate(complexity);
        var snapshot = await library.ReadAsync();
        var source = snapshot.VisibleVersions.SingleOrDefault(version => version.Id == sourceId)
            ?? throw new ArgumentException("Select a saved version to polish.");
        if (timedDevelopment && snapshot.Versions.Any(version =>
            version.GameId == source.GameId && (version.ParentId == source.Id || version.Created > source.Created)))
            throw new ArgumentException("Choose the latest saved version for timed development.");
        var id = Guid.NewGuid().ToString("N");
        ValidateAudience(idea, allowMature, source);
        var bug = bugId is null ? null : snapshot.BugReports.SingleOrDefault(r => r.Id == bugId &&
            r.SourceVersionId == source.Id && r.Status is "Open" or "Still happening")
            ?? throw new ArgumentException("Choose an open report for this version.");
        var prototype = PrototypeGame.IsId(source.GameId) ? PrototypeGame.Read(source.Manifest) : null;
        var expand = bug is null && prototype is null ? GameUpgrade.RequestedTotal(source, idea) : null;
        var format = bug is not null ? "bugfix" : expand.HasValue ? "campaign" : "polish";
        using var saved = JsonDocument.Parse(source.Manifest);
        var seed = bug is null ? System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue)
            : saved.RootElement.GetProperty("seed").GetInt32();
        var automatic = bug is null && string.IsNullOrWhiteSpace(idea);
        var platform = GamePlatform.Read(source.Manifest);
        complexity = bug is not null ? prototype?.Complexity ?? GameComplexity.Default :
            Math.Max(complexity, prototype?.Complexity ?? 1);
        var puzzle = OriginalGame.IsId(source.GameId) ? OriginalGame.Read(source.Manifest) : null;
        var brief = bug is not null ? GamePolish.FixBrief(bug)
            : expand is int total ? $"Extend this game to {total} levels. Design the new final level. Preserve its identity, movement, hero and goal. {idea}"
            : GamePolish.Brief(source, idea);
        var directions = prototype is null || bug is not null ? null :
            NewGamePlanner.Directions(idea, prototype.Design.Mechanic).WithGraphicsBoost(prototype, graphicsBoost);
        if (directions is null && graphicsBoost is not null)
            throw new ArgumentException("The graphics slider applies to a prototype upgrade.");
        if (locks != default && directions is null)
            throw new ArgumentException("Only a prototype upgrade can keep these settings locked.");
        if (locks.Look && (directions?.Weather is { } sky && sky != prototype!.Weather ||
            directions?.ArtStyle is { } style && style != prototype!.ArtStyle))
            throw new ArgumentException("Clear Keep visual direction to change the weather or art style.");
        if (locks.Feel && prototype!.Surface != "water" && directions!.Include.Any(a => a is "swim" or "sail" or "liquid" or "tides" or "vehicles"))
            throw new ArgumentException("Clear Keep gameplay feel to add water activities to a dry surface.");
        if (locks != default) brief += " " + locks.Instruction;
        var courseCount = prototype is not null && bug is null ? CourseUpgrade.RequestedCount(idea, prototype, implicitContent: !timedDevelopment) : 0;
        if (addCourse || courseCount > 0)
        {
            if (bug is not null) throw new ArgumentException("Fix a bug separately from adding a course.");
            courseCount = Math.Max(1, courseCount);
            CourseUpgrade.RequireSpace(prototype, courseCount);
            directions = directions! with { AddCourse = true, CourseCount = courseCount };
            brief = brief.Replace("No extra levels.", "Retain the earlier playable layouts.", StringComparison.Ordinal);
        }
        if (directions is not null)
        {
            if (directions.Avoid.Intersect(prototype!.Actions.Concat(prototype.Extras)).Any())
                throw new ArgumentException("An upgrade keeps existing activities. Choose an earlier version without the unwanted feature.");
            brief += " " + directions.Instruction;
        }
        var offer = OfferSettings.Choose(bug is null ? monetization : null, offerBrief, GameOffers.Read(source.Manifest), pricing);
        if (bug is not null || monetization != true || offer == GameOffers.Paid) offerBrief = "";
        ValidateAudience(offerBrief, allowMature);
        var adapter = CreateAdapter(minutes, allowMature, offer, offerBrief, bug is null ? complexity : null, effort, platform);
        if (effort is not null) await CheckModelAsync(adapter, model, effort);
        var baseline = GamePolish.Baseline(source);
        var concept = prototype is null ? null : new NewGameConcept(prototype.Design.Genre, null, format, brief,
            brief, [prototype.Design.Mechanic], directions);
        var job = new CodexJobPlan($"{id}-0", source.GameId, seed, brief,
            adapter.PlanGame(model, source.GameId, seed, brief, gameplayBaseline: baseline, prototypeMechanics: concept?.Mechanics),
            RepairPlans(adapter, model, source.GameId, seed, brief, baseline, requestLimit - 1, concept?.Mechanics),
            source, expand ?? GameCampaign.Count(source.Manifest), prototype?.Dimension ?? puzzle?.Dimension ?? "2d", format, concept, bug, complexity);
        var work = timedDevelopment ? 0 : DevelopmentTime(developmentMinutes, sustained, complexity, directions?.VisualTarget,
            directions is null ? 0 : 1, minutes);
        var plan = new CodexBatchPlan(id, model, automatic, requestLimit, minutes, [job], allowMature, offer, offerBrief, effort,
            locks, platform, Refine: work > 0, ResearchMinutes: work);
        if (timedDevelopment) return TimedDevelopmentPlan(plan, adapter, idea, allocation);
        return continuePolishing ? PolishSeries.Plan(plan, adapter, idea) : plan;
    }

    internal async Task StartAsync(CodexBatchPlan plan)
    {
        await control.WaitAsync();
        try
        {
            if (active is { } current && current.Activity.Read().FinishedAt is null)
            {
                throw new InvalidOperationException("Stop the current Codex batch before approving another.");
            }

            var source = plan.Jobs[0].Source;
            var snapshot = await library.ReadAsync();
            if (plan.Jobs.Any(job => snapshot.DeletedGameIds.Contains(job.GameId)))
                throw new InvalidOperationException("Restore this game from Trash before starting a batch.");
            if (plan.Jobs[0].Bug is { } report && !snapshot.BugReports.Contains(report))
                throw new InvalidOperationException("The bug report has changed. Preview the fix again.");
            if (source is not null && !snapshot.VisibleVersions.Any(version =>
                version.Id == source.Id && version.GameId == source.GameId && version.Manifest == source.Manifest))
                throw new InvalidOperationException("The selected game version has changed. Preview the upgrade again.");
            if (plan.DevelopFromSource && snapshot.Versions.Any(version => version.GameId == source!.GameId &&
                (version.ParentId == source.Id || version.Created > source.Created)))
                throw new InvalidOperationException("A newer saved version is available. Preview timed development from that version.");
            var first = plan.Jobs[0];
            var prototypeCount = plan.Jobs.Where(j => PrototypeGame.IsId(j.GameId)).Select(j => j.GameId).Distinct().Count();
            if (plan.Refine && (plan.Jobs.Any(j => j.Bug is not null || j.Complexity != first.Complexity) || prototypeCount == 0 ||
                (plan.ResearchMinutes == 0 && (first.Complexity != 5 || source is not null))) ||
                plan.ResearchMinutes != 0 && (!plan.Refine || plan.ResearchMinutes is < 1 or > MaximumDevelopmentMinutes ||
                    plan.ResearchMinutes * prototypeCount + 2 > plan.Minutes))
                throw new InvalidOperationException("Extended tuning requires a new Ambitious prototype or a high-complexity research session. Preview the plan again.");
            if (plan.Jobs.SelectMany(job => job.Repairs.Prepend(job.Initial))
                .Any(call => call.Platform != plan.Platform))
                throw new InvalidOperationException("The selected platform changed. Preview the plan again.");
            if (plan.Jobs.SelectMany(job => job.Repairs.Prepend(job.Initial))
                .Any(call => call.Model != plan.Model || call.Effort != plan.Effort))
                throw new InvalidOperationException("The selected model or reasoning effort changed. Preview the plan again.");
            var adapter = new SubscriptionAdapter(first.Initial.Executable, plan.Minutes, plan.AllowMature, plan.Offer, plan.OfferBrief,
                first.UsesComplexity ? first.Complexity : null, plan.Effort, plan.Platform);
            PolishSeries.Verify(plan, adapter);
            VerifyDevelopment(plan, adapter);
            // Recheck local availability before creating an approval or reserving any CLI run.
            await CheckModelAsync(adapter, plan.Model, plan.Effort);
            var approvedAt = DateTimeOffset.UtcNow;
            var directory = Path.Combine(Root, plan.Id);
            Directory.CreateDirectory(directory);
            // Creating this marker once makes an old dashboard confirmation single use.
            await using (var approval = new FileStream(Path.Combine(directory, "approved.json"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                // Keep approval metadata only. The exact prompt remains in the approved in-memory plan.
                await JsonSerializer.SerializeAsync(approval, new
                {
                    plan.Id, plan.Model, plan.Effort, plan.RequestLimit, plan.Minutes, plan.AllowMature, plan.Offer, ApprovedAt = approvedAt,
                    SourceVersionId = source?.Id, SingleVersion = plan.Development is not null, plan.AllowsLocalRecovery, plan.Locks, plan.Platform, plan.Refine, plan.ResearchMinutes,
                    Allocation = plan.Allocation is { } area ? new { area.Graphics, area.Gameplay, area.Physics, area.Content, area.ContentTarget, area.ContentDepth, Extra = area.Extra?.ToDictionary(k => k.Key, k => k.Value.Minutes) } : null, Development = plan.Development?.Select(pass => new { pass.Name, pass.Minutes, ApprovalDigest = pass.Template?.ApprovalDigest }),
                    Jobs = plan.Jobs.Select(job => new { job.Id, job.GameId, job.Seed, job.PreviousPass,
                        job.TargetLevels, job.Dimension, job.Format, job.Complexity, job.Goal, job.Mechanics, Directions = job.Concept?.Directions,
                        BugId = job.Bug?.Id, PreviousCandidateId = job.Bug?.CandidateVersionId,
                        Genre = job.Goal is null ? null : job.Genre,
                        InitialDigest = job.Initial.ApprovalDigest, RepairDigests = job.Repairs.Select(repair => repair.ApprovalDigest) })
                });
            }

            var deadline = approvedAt.AddMinutes(plan.Minutes);
            var firstBuildDeadline = plan.Development is not null && plan.Allocation?.Total > 0 && source is null
                ? approvedAt.AddMinutes(15) : deadline;
            var activity = new CodexBatchActivity(approvedAt, plan.Jobs.Count, NotifyChanged, refine: plan.Refine,
                developmentDeadline: plan.Development is null ? null : deadline);
            var generator = new ApprovedGenerator(adapter, plan, directory, projectRoot, studioData, activity, designTimes, timings, library, logger, review);
            var queue = new ProductionQueue(directory, generator, maximumAttemptTimeout: StepTime);
            foreach (var job in plan.DevelopFromSource ? [] : plan.Jobs)
            {
                await queue.EnqueueAsync(job.Id, job.GameId, job.Seed, approved: true);
            }
            await queue.StartBatchAsync(ProductionMode.Autonomous, firstBuildDeadline,
                plan.Jobs.Count, pauseOnBattery: false);
            Volatile.Write(ref active, new ActiveBatch(plan.Id, queue, generator, new CancellationTokenSource(), plan.RequestLimit, activity, plan));
            NotifyChanged();
            logger.LogInformation("Approved Codex batch {BatchId} with {Jobs} jobs and {Budget} CLI runs using {Model}.",
                plan.Id, plan.Jobs.Count, plan.RequestLimit, plan.Model);
        }
        finally
        {
            control.Release();
        }
    }

    internal async Task<bool> StopBatchAsync(string batchId)
    {
        await control.WaitAsync();
        try
        {
            if (active is not { } batch || batch.Id != batchId || batch.Activity.Read().FinishedAt is not null ||
                (await batch.Queue.SnapshotAsync()).Paused && batch.Activity.Read().Stage != BuildStage.Refining &&
                batch.Plan.Development is null)
            {
                return false;
            }

            batch.Cancellation.Cancel();
            if (batch.Plan.Development is not null)
            {
                await batch.Queue.StopAsync();
                await SaveDevelopmentAsync(batch, "Development stopped by the owner.");
            }
            else if (batch.Activity.Read().Stage == BuildStage.Refining)
                batch.Activity.Update("Local tuning stopped. Your verified games are still playable.", finished: true);
            else
            {
                await batch.Queue.StopAsync();
                batch.Activity.Update("Stopped by the owner.", finished: true);
            }
            logger.LogInformation("Stopped Codex batch {BatchId} by request.", batch.Id);
            return true;
        }
        finally
        {
            control.Release();
        }
    }

    internal async Task<CodexBatchStatus> ReadAsync(string? observedId = null)
    {
        var batch = Volatile.Read(ref active);
        if (batch is null || (batch.Id != observedId && batch.Activity.Read().FinishedAt is not null))
        {
            return new("No Codex batch is active. The server requires fresh approval after restart.");
        }

        var snapshot = await batch.Queue.SnapshotAsync();
        var progress = batch.Activity.Read();
        return new(progress.Activity, snapshot, batch.Generator.Reserved, batch.Cap, batch.Id, progress);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Codex production scheduler started.");
        // Restore library publication only. Startup never resends Codex work.
        await RecoverPublishedAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (Volatile.Read(ref active) is not { } batch || batch.Activity.Read().FinishedAt is not null)
                {
                    continue;
                }

                try
                {
                    var snapshot = await batch.Queue.SnapshotAsync();
                    if (snapshot.Paused || snapshot.Batch is not { } limits)
                    {
                        continue;
                    }
                    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, batch.Cancellation.Token);
                    if (batch.Plan.DevelopFromSource)
                    {
                        batch.Activity.Update("Developing the selected saved version.", BuildStage.Developing);
                        await DevelopUntilDeadlineAsync(batch, batch.Plan.Jobs[0].Source!, limits.Deadline, cancellation.Token);
                        await batch.Queue.StopAsync();
                        continue;
                    }
                    batch.Activity.Update("Checking local storage and memory.", BuildStage.Preparing);
                    var resource = resources.Check();
                    var result = await batch.Queue.StepAsync(
                        new ProductionStepContext(PauseReason: resource.CanDispatch ? null : resource.Detail, AttemptTimeout: StepTime),
                        cancellation.Token, batchOnly: true, expectedBatch: limits);

                    if (batch.Cancellation.IsCancellationRequested && result.Status != ProductionStepStatus.Completed)
                    {
                        continue;
                    }

                    if (result.Status == ProductionStepStatus.Rejected)
                    {
                        var updated = await batch.Queue.SnapshotAsync();
                        var message = batch.Generator.Failure ?? result.Reason;
                        if (!updated.Paused) message += " Continuing with the next independent game.";
                        batch.Activity.NoteRecovery(message);
                        await FinishStepAsync(batch, updated, limits.Deadline, message, rejected: true, cancellation.Token);
                        logger.LogInformation("Codex job {JobId} rejected after verification. {Message}", result.Job?.Id, message);
                    }
                    else if (result.Status is ProductionStepStatus.Retry or ProductionStepStatus.Failed)
                    {
                        await batch.Queue.StopAsync();
                        batch.Activity.Update(batch.Generator.Failure ?? result.Reason, finished: true);
                        logger.LogWarning("Codex batch {BatchId} stopped after a failed job: {Reason}", batch.Id, batch.Activity.Read().Activity);
                    }
                    else if (result is { Status: ProductionStepStatus.Completed, Job: { } job })
                    {
                        if (batch.Plan.Development is not null)
                        {
                            var draft = await ReadPrototypeDraftAsync(job, batch.Generator.SpecFor(job));
                            await DevelopUntilDeadlineAsync(batch, draft, batch.Activity.Read().DevelopmentDeadline!.Value, cancellation.Token);
                            batch.Generator.RecordSaved(job);
                            continue;
                        }
                        var sourceId = batch.Generator.ParentFor(job);
                        batch.Activity.Update(sourceId is null ?
                            "Saving the verified game to the Library." : "Saving a new version to the Library.", BuildStage.Saving);
                        if (await PublishAsync(job, sourceId, batch.Generator.SpecFor(job)) &&
                            !cancellation.IsCancellationRequested)
                            batch.Generator.RecordSaved(job);
                        logger.LogInformation("Published Codex job {JobId} to the Library.", job.Id);
                        var updated = await batch.Queue.SnapshotAsync();
                        var summary = batch.Activity.Read().Rejected > 0
                            ? "Finished the remaining games. Verified versions are available in the Library."
                            : "Batch complete.";
                        await FinishStepAsync(batch, updated, limits.Deadline, updated.Paused ? summary : "Waiting for the next job.",
                            rejected: false, cancellation.Token);
                    }
                    else if (result.Status is ProductionStepStatus.Paused or ProductionStepStatus.Empty)
                    {
                        var reason = ResourceMessage(resource) ?? (DateTimeOffset.UtcNow >= limits.Deadline
                            ? "Deadline reached. Unfinished work stopped. Saved games are in the Library. Approve a longer batch to try again."
                            : result.Reason);
                        batch.Activity.Update(reason, finished: true);
                        logger.LogInformation("Codex batch {BatchId} paused: {Reason}", batch.Id, reason);
                    }
                    else
                    {
                        batch.Activity.Update(result.Reason);
                    }
                }
                catch (OperationCanceledException) when (batch.Cancellation.IsCancellationRequested || stoppingToken.IsCancellationRequested)
                {
                }
                catch (Exception error)
                {
                    logger.LogError(error, "Codex batch {BatchId} stopped during {Activity}", batch.Id, batch.Activity.Read().Activity);
                    batch.Cancellation.Cancel();
                    try { await batch.Queue.StopAsync(); }
                    catch (Exception stopError) { logger.LogError(stopError, "Could not persist the stop for Codex batch {BatchId}.", batch.Id); }
                    if (batch.Plan.Development is not null && batch.Draft is not null)
                    {
                        try
                        {
                            await FinishDevelopmentAsync(batch, "Development interrupted by an error.");
                            continue;
                        }
                        catch (Exception saveError) { logger.LogError(saveError, "Could not save the verified draft."); }
                    }
                    batch.Activity.Update("Batch stopped. Check the studio terminal for the error before approving more work.", finished: true);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private static string? ResourceMessage(ResourceDecision resource) => resource.Reason switch
    {
        ResourceReason.LowDisk => "Paused because free storage is low. Free at least 20 GB before approving a new batch.",
        ResourceReason.LowMemory => "Paused because available memory is low. Close other apps before approving a new batch.",
        ResourceReason.ProbeUnavailable => "Paused because the server could not check local resources. Check the studio terminal and restart the server.",
        _ => null
    };

    private async Task RecoverPublishedAsync()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        var drafts = new List<(string Folder, JsonElement Approval)>();
        var upgrades = new List<(ProductionJob Job, string Parent, ApprovedFormat Format)>();
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            var approval = new FileInfo(Path.Combine(directory, "approved.json"));
            var queueFile = new FileInfo(Path.Combine(directory, "queue.json"));
            if (!approval.Exists || !queueFile.Exists)
            {
                continue;
            }

            try
            {
                var snapshot = await new ProductionQueue(directory).SnapshotAsync();
                using var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(approval.FullName));
                if (metadata.RootElement.TryGetProperty("SingleVersion", out var single) && single.GetBoolean() &&
                    File.Exists(Path.Combine(directory, DraftFile)))
                {
                    drafts.Add((directory, metadata.RootElement.Clone()));
                    continue;
                }
                var parent = metadata.RootElement.TryGetProperty("SourceVersionId", out var source) ? source.GetString() : null;
                foreach (var job in snapshot.Jobs.Where(job => job.Status == ProductionJobStatus.Completed))
                {
                    try
                    {
                        var spec = ApprovedFormat.Read(metadata.RootElement, job);
                        var sourceId = spec.PreviousPass is null ? parent : $"codex-{spec.PreviousPass}";
                        if (sourceId is null) await PublishAsync(job, null, spec);
                        else upgrades.Add((job, sourceId, spec));
                    }
                    catch (Exception error)
                    {
                        logger.LogWarning(error, "Could not recover saved Codex job {JobId}.", job.Id);
                    }
                }
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Could not recover saved Codex batch {BatchId}.", Path.GetFileName(directory));
            }
        }
        // A restored library may need several generations of parents, in arbitrary directory order.
        while (upgrades.Count > 0 || drafts.Count > 0)
        {
            var saved = (await library.ReadAsync()).Versions.Select(version => version.Id).ToHashSet();
            var ready = upgrades.Where(item => saved.Contains(item.Parent)).ToArray();
            var readyDrafts = drafts.Where(item => item.Approval.GetProperty("SourceVersionId").GetString() is not { } parent ||
                saved.Contains(parent)).ToArray();
            foreach (var draft in readyDrafts)
            {
                try { await RecoverDraftAsync(draft.Folder, draft.Approval); }
                catch (Exception error) { logger.LogWarning(error, "Could not restore a saved development draft."); }
                drafts.Remove(draft);
            }
            if (ready.Length == 0 && readyDrafts.Length == 0)
            {
                logger.LogWarning("Cannot restore {Count} upgrades until their parent versions are restored.", upgrades.Count);
                break;
            }
            foreach (var item in ready)
            {
                try { await PublishAsync(item.Job, item.Parent, item.Format, recovering: true); }
                catch (Exception error) { logger.LogWarning(error, "Could not restore upgrade {Id}.", item.Job.Id); }
                upgrades.Remove(item);
            }
        }
    }

    private sealed record ApprovedFormat(int? TargetLevels, string? Dimension, string? Format, string? Goal, IReadOnlyList<string>? Mechanics,
        string? BugId = null, string? PreviousCandidateId = null, PrototypeDirections? Directions = null, bool? AllowMature = null,
        string Offer = GameOffers.Off, int? Complexity = null, string? PreviousPass = null, PrototypeLocks Locks = default,
        string Platform = GamePlatform.Mobile)
    {
        public static ApprovedFormat Read(JsonElement batch, ProductionJob job)
        {
            // Previous releases stored one format at the batch level.
            var spec = batch;
            if (batch.TryGetProperty("Jobs", out var jobs))
            {
                var item = jobs.EnumerateArray().Single(entry => entry.GetProperty("Id").GetString() == job.Id &&
                    entry.GetProperty("GameId").GetString() == job.GameId && entry.GetProperty("Seed").GetInt32() == job.Seed);
                if (item.TryGetProperty("Format", out _)) spec = item;
            }
            var prior = spec.TryGetProperty("PreviousPass", out var pass) ? pass.GetString() : null;
            if (prior is not null && (job.Id.Length < 3 || job.Id[^1] is not ('1' or '2') ||
                prior != job.Id[..^1] + (job.Id[^1] - '1') || !PrototypeGame.IsId(job.GameId) ||
                spec.GetProperty("Format").GetString() != "polish"))
                throw new InvalidDataException("A saved pass must follow its own earlier job.");
            return new(spec.TryGetProperty("TargetLevels", out var length) ? length.GetInt32() : null,
                spec.TryGetProperty("Dimension", out var dimension) ? dimension.GetString() : null,
                spec.TryGetProperty("Format", out var format) ? format.GetString() : null,
                spec.TryGetProperty("Goal", out var goal) ? goal.GetString() : null,
                spec.TryGetProperty("Mechanics", out var choices) ? choices.Deserialize<string[]>() : null,
                spec.TryGetProperty("BugId", out var bugId) ? bugId.GetString() : null,
                spec.TryGetProperty("PreviousCandidateId", out var previous) ? previous.GetString() : null,
                spec.TryGetProperty("Directions", out var directions) ? directions.Deserialize<PrototypeDirections>() : null,
                batch.TryGetProperty("AllowMature", out var mature) ? mature.GetBoolean() : null,
                batch.TryGetProperty("Offer", out var offer) ? offer.GetString() ?? GameOffers.Off : GameOffers.Off,
                spec.TryGetProperty("Complexity", out var level) ? GameComplexity.Validate(level.GetInt32()) : null, prior,
                batch.TryGetProperty("Locks", out var locks) ? locks.Deserialize<PrototypeLocks>() : default,
                batch.TryGetProperty("Platform", out var platform) ? GamePlatform.Validate(platform.GetString()) : GamePlatform.Mobile);
        }
    }

    private static async Task<string> ReadVerifiedAsync(ProductionJob job, ApprovedFormat spec)
    {
        if (job.ArtifactPath is null || new FileInfo(job.ArtifactPath).Length > 16_384)
        {
            throw new InvalidDataException("A verified Codex artifact is missing or oversized.");
        }

        var result = ArcadeSpecs.Validate(await File.ReadAllTextAsync(job.ArtifactPath));
        using var document = JsonDocument.Parse(result.Json);
        // Historic approvals predate the switch. New approvals always persist its explicit value.
        GameOffers.CheckApproval(result.Json, spec.Offer);
        if (GamePlatform.Read(result.Json) != spec.Platform)
            throw new InvalidDataException("This build differs from the approved target platform.");
        if (spec.AllowMature == false && GameAudience.RequiresOptIn(job.GameId, result.Json))
            throw new InvalidDataException("The verified game conflicts with the approved family-friendly setting.");
        if (PrototypeGame.IsId(job.GameId))
        {
            var verified = PrototypeGame.Read(result.Json);
            spec.Directions?.Check(verified);
            // Legacy approvals have no complexity. A focused fix can retain an unmarked legacy design.
            if (spec.Format == "bugfix" ? verified.Complexity != (spec.Complexity ?? GameComplexity.Default)
                : verified.Design.Complexity != spec.Complexity)
                throw new InvalidDataException("This prototype differs from its approved complexity.");
        }
        if (result.GameId != job.GameId || document.RootElement.GetProperty("seed").GetInt32() != job.Seed)
        {
            throw new InvalidDataException("The saved game variant does not match the approved job.");
        }
        return result.Json;
    }

    private async Task<bool> PublishAsync(ProductionJob job, string? sourceId, ApprovedFormat spec, bool recovering = false)
    {
        var id = $"codex-{job.Id}";
        var snapshot = await library.ReadAsync();
        var versions = snapshot.Versions;
        if (versions.Any(version => version.Id == id))
        {
            return false;
        }
        var result = ArcadeSpecs.Validate(await ReadVerifiedAsync(job, spec));
        using var document = JsonDocument.Parse(result.Json);
        if (spec.Format is "polish" or "bugfix")
        {
            var parent = versions.Single(version => version.Id == sourceId && version.GameId == job.GameId);
            bool fix = spec.Format == "bugfix";
            GamePolish.Check(parent, result.Json, job.Seed, fix, spec.Directions?.AddCourse == true, spec.Locks,
                spec.Directions?.Graphics == true, spec.Directions?.CoursesToAdd);
            if (fix)
            {
                if (spec.BugId is null) throw new InvalidDataException("A bug fix must match a saved report.");
                var candidate = new GameVersion(id, job.GameId, $"{GameUpgrade.Title(parent)} · Fix candidate", result.Json,
                    parent.Id, DateTimeOffset.UtcNow);
                // A backup may predate the local report. Preserve the verified child without inventing a report or result.
                if (recovering && !snapshot.BugReports.Any(report => report.Id == spec.BugId))
                    await library.SaveVersionAsync(candidate);
                else await library.SaveBugFixAsync(spec.BugId, candidate, spec.PreviousCandidateId);
            }
            else await library.SaveVersionAsync(GamePolish.Version(parent, id, result.Json, versions));
            return true;
        }
        if (PrototypeGame.IsId(job.GameId))
        {
            var game = PrototypeGame.Read(result.Json);
            if (sourceId is not null || spec.Format != "prototype" || game.Edition != 0 ||
                spec.Dimension != game.Dimension || spec.Mechanics?.Contains(game.Design.Mechanic) != true)
                throw new InvalidDataException("This prototype differs from its approval.");
            await library.SaveVersionAsync(new GameVersion(id, job.GameId, game.Design.Title, result.Json, null, DateTimeOffset.UtcNow));
            return true;
        }
        var original = OriginalGame.IsId(job.GameId) ? OriginalGame.Read(result.Json) : null;
        var count = GameCampaign.Count(result.Json);
        if (original is not null)
        {
            if (spec.Goal is not null && (original.Design.Goal != spec.Goal || (count > 1 &&
                document.RootElement.GetProperty("previousLevels").EnumerateArray().Any(stage =>
                    stage.GetProperty("design").GetProperty("goal").GetString() != spec.Goal))))
                throw new InvalidDataException("A saved objective differs from the approved genre.");
            var actualFormat = original.Endless ? "endless" : count > 1 ? "campaign" : "puzzle";
            if ((original.Dimension ?? "2d") != (spec.Dimension ?? "2d") ||
                actualFormat != (spec.Format ?? (sourceId is null ? "puzzle" : "campaign")))
                throw new InvalidDataException("The saved game view or format differs from the approved choice.");
        }
        if (sourceId is not null)
        {
            var source = versions.Single(version => version.Id == sourceId && version.GameId == job.GameId);
            if (!GameUpgrade.Matches(source, result.Json, spec.TargetLevels ?? GameCampaign.Count(source.Manifest) + 1, job.Seed))
                throw new InvalidDataException("This upgrade does not extend the approved version.");
            await library.SaveVersionAsync(GameUpgrade.Version(source, id, result.Json));
            return true;
        }
        if (count != (spec.TargetLevels ?? 1) || (original is null && count > 1))
            throw new InvalidDataException("The generated game length differs from the approved format.");
        await library.SaveVersionAsync(new GameVersion(id, job.GameId, original?.Design.Title ?? $"Codex · seed {job.Seed}",
            result.Json, original is null ? $"initial-{job.GameId}" : null, DateTimeOffset.UtcNow));
        return true;
    }

    private static SubscriptionAdapter CreateAdapter(int? minutes = null, bool allowMature = false,
        string offer = GameOffers.Off, string offerBrief = "", int? complexity = null, string? effort = null,
        string platform = GamePlatform.Mobile)
    {
        var configured = Environment.GetEnvironmentVariable("DESAV_CODEX");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Path.IsPathFullyQualified(configured) || !IsExecutable(configured))
            {
                throw new InvalidOperationException("Set DESAV_CODEX to the absolute path of an executable Codex CLI, then restart the studio.");
            }
            return new(configured, minutes, allowMature, offer, offerBrief, complexity, effort, platform);
        }

        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "codex");
        if (IsExecutable(defaultPath)) return new(defaultPath, minutes, allowMature, offer, offerBrief, complexity, effort, platform);

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "codex.exe" : "codex");
            if (IsExecutable(candidate)) return new(candidate, minutes, allowMature, offer, offerBrief, complexity, effort, platform);
        }

        throw new InvalidOperationException("Codex CLI was not found. Install it or set DESAV_CODEX to the absolute executable path, then restart the studio.");
    }

    private static bool IsExecutable(string path) => File.Exists(path) &&
        (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) &
            (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);

    private sealed record ActiveBatch(string Id, ProductionQueue Queue, ApprovedGenerator Generator,
        CancellationTokenSource Cancellation, int Cap, CodexBatchActivity Activity, CodexBatchPlan Plan)
    {
        public DevelopmentDraft? Draft { get; set; }
    }

    private sealed class ApprovedGenerator(SubscriptionAdapter adapter, CodexBatchPlan plan, string directory,
        string projectRoot, string workspace, CodexBatchActivity activity, DesignTimes designTimes,
        GenerationTimings timings, IGameLibrary library, ILogger<CodexProduction> logger, ProductionReview? review) : IProductionGenerator
    {
        internal static readonly SemaphoreSlim DispatchGate = new(1, 1);
        private int reserved;
        public int Reserved => Volatile.Read(ref reserved);
        private ProductionJob? savedPass;
        public string? ParentFor(ProductionJob job) => ApprovalFor(job).ParentId;
        private CodexJobPlan ApprovalFor(ProductionJob job) =>
            plan.Jobs.Single(item => item.Id == job.Id && item.GameId == job.GameId && item.Seed == job.Seed);
        public ApprovedFormat SpecFor(ProductionJob job)
        {
            var item = ApprovalFor(job);
            return new(item.TargetLevels, item.Dimension, item.Format, item.Goal, item.Mechanics,
                item.Bug?.Id, item.Bug?.CandidateVersionId, item.Concept?.Directions, plan.AllowMature, plan.Offer,
                item.Complexity, item.PreviousPass, plan.Locks, plan.Platform);
        }
        public string? Failure { get; private set; }

        // The scheduler publishes each verified pass before dispatching another. Rejections, failed
        // saves, cancellations and recovered files never contribute observations.
        private (string Job, string Key, Stopwatch Timer, TimeSpan Design)? observation;

        public void RecordSaved(ProductionJob job)
        {
            savedPass = job;
            if (observation is not { } sample || sample.Job != job.Id) return;
            observation = null;
            var approval = ApprovalFor(job);
            designTimes.Observe(sample.Key, sample.Design);
            timings.Record(job.Id, TimingModel(plan.Model, plan.Effort), approval.Complexity, approval.Dimension, approval.TimingFormat,
                sample.Timer.Elapsed, sample.Design);
        }

        public async Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken)
        {
            using var trace = review is null ? null : new ProductionTrace(review.Ledger, job.GameId, $"codex-{job.Id}");
            Failure = null;
            observation = null;
            var approval = ApprovalFor(job);
            if (approval.PreviousPass is not null)
            {
                if (savedPass is not { ArtifactPath: { } path } previous || previous.Id != approval.PreviousPass ||
                    previous.GameId != job.GameId || new FileInfo(path).Length > 16_384)
                    throw new InvalidOperationException("The preceding pass was not verified and saved.");
                var snapshot = await library.ReadAsync();
                var source = snapshot.VisibleVersions.SingleOrDefault(v => v.Id == approval.ParentId && v.GameId == job.GameId);
                if (source is null || source.Manifest != ArcadeSpecs.Validate(await File.ReadAllTextAsync(path, cancellationToken)).Json)
                    throw new InvalidOperationException("The preceding pass changed or was moved to Trash.");
                approval = approval with { Source = source };
            }
            var original = OriginalGame.IsId(job.GameId) || PrototypeGame.IsId(job.GameId) ? null
                : approval.Source?.Manifest ?? CodexGameplay.Original(job.GameId);
            var baseline = approval.Source is not null ? GamePolish.Baseline(approval.Source)
                : original is null ? null : CodexGameplay.Brief(job.GameId, original);
            activity.Update($"Waiting for the Codex CLI to be available for {approval.Label}.", BuildStage.Preparing);
            await DispatchGate.WaitAsync(cancellationToken);
            try
            {
                DesignIssue? rejection = null;
                // Each later game retains one initial dispatch even if this game needs multiple repairs.
                var following = plan.Jobs.SkipWhile(item => item.Id != job.Id).Skip(1).Count();
                for (int attempt = 0; ; attempt++)
                {
                    bool repair = attempt > 0;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Reserved >= plan.RequestLimit - following || attempt > approval.Repairs.Count)
                    {
                        if (rejection is null)
                            throw new InvalidOperationException("The job does not have an approved initial call.");
                        if (await TryLocalAsync(job, approval, rejection.Value, cancellationToken) is { } local)
                            return local;
                        Failure = $"{rejection.Value.Summary()} No valid version after {attempt} approved {(attempt == 1 ? "call" : "calls")}.";
                        throw new DesignRejectedException(plan.Jobs.Any(j => j.PreviousPass == job.Id));
                    }

                    var preview = repair ? approval.Repairs[attempt - 1] : approval.Initial;
                    var mechanics = approval.PreviousPass is null ? approval.Mechanics :
                        [PrototypeGame.Read(approval.Source!.Manifest).Design.Mechanic];
                    var next = approval.PreviousPass is not null
                        ? PolishSeries.Bind(approval, attempt, plan.Model, adapter, approval.Source!, rejection)
                        : BindAttempt(approval, attempt, preview, baseline, rejection);
                    if (rejection is { } cause)
                        activity.NoteRecovery($"{cause.Summary()} Automatic repair {attempt} uses an approved CLI call.");
                    // Every approved attempt has its own single-use receipt. Never replay a launch after interruption.
                    string suffix = attempt switch { 0 => "initial", 1 => "repair", _ => $"repair-{attempt}" };
                    var receiptPath = Path.Combine(directory, $"{job.Id}.{suffix}.dispatch.json");
                    await using (var receipt = new FileStream(receiptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        4096, FileOptions.WriteThrough))
                    {
                        await JsonSerializer.SerializeAsync(receipt, new { job.Id, plan.Model, plan.Effort, next.ApprovalDigest,
                            PreviewDigest = preview.ApprovalDigest, approval.PreviousPass, RepairIssue = rejection?.ToString(),
                            Utc = DateTimeOffset.UtcNow },
                            cancellationToken: cancellationToken);
                        receipt.Flush(flushToDisk: true);
                    }
                    Interlocked.Increment(ref reserved);
                    var candidateReceived = false;
                    try
                    {
                        activity.Update($"Checking ChatGPT sign-in for {approval.Label}.", BuildStage.SignIn);
                        var timer = new Stopwatch();
                        var timingModel = TimingModel(plan.Model, plan.Effort);
                        var timingKey = $"{timingModel}/{approval.Complexity}/{approval.Dimension}/{approval.TimingFormat}";
                        var estimate = timings.Estimate(timingModel, approval.Complexity, approval.Dimension, approval.TimingFormat, 1);
                        var seconds = estimate.Calibrated ? estimate.DesignSeconds : designTimes.Typical(timingKey);
                        var candidate = await adapter.GenerateGameAsync(plan.Model, job.GameId, job.Seed, approval.Idea,
                            next.ApprovalDigest, repair, cancellationToken, onDispatch: () =>
                            {
                                timer.Start();
                                activity.Update(repair ? $"Revising the design with Codex · repair {attempt} of {approval.Repairs.Count}." :
                                    approval.Format switch
                                    {
                                        "prototype" => "Brainstorming the game and designing its mechanics with Codex.",
                                        "polish" => "Designing improvements for the selected version with Codex.",
                                        "bugfix" => "Preparing a fix for the reported behavior with Codex.",
                                        "campaign" => "Designing the requested new content with Codex.",
                                        _ => $"Generating {approval.Label} with Codex."
                                    }, BuildStage.Generating, designSeconds: seconds);
                                logger.LogInformation("Dispatching Codex job {JobId} (repair: {Repair}, reserved {Reserved}/{Cap}).",
                                    job.Id, repair, Reserved, plan.RequestLimit);
                            }, gameplayBaseline: baseline, repairIndex: Math.Max(1, attempt), prototypeMechanics: mechanics,
                            onProgress: activity.ReportDesign, repairIssue: rejection);
                        ProductionTrace.Record("Codex",timer.Elapsed,"Subscription design response");
                        observation = (job.Id, timingKey, timer, timer.Elapsed);
                        activity.Update("Checking the design against the approved request.", BuildStage.Validating);
                        await SaveUsageAsync(receiptPath, candidate.ReportedUsage);
                        candidateReceived = true;
                        if (candidate.Corrected is { } correction)
                        {
                            await RecordOutcomeAsync(receiptPath, correction, "Corrected");
                            activity.NoteRecovery($"{correction.Summary()} Corrected locally without another CLI call.");
                        }
                        return await CheckAsync(job, approval, original, candidate.Manifest.GetRawText(), cancellationToken);
                    }
                    catch (SubscriptionCandidateRejectedException error)
                    {
                        await SaveUsageAsync(receiptPath, error.ReportedUsage);
                        rejection = error.Issue;
                    }
                    catch (InvalidDataException error) when (candidateReceived)
                    {
                        // Only the local checks after a confirmed turn are repairable.
                        rejection = Classify(error, approval);
                    }
                    observation = null;
                    await RecordOutcomeAsync(receiptPath, rejection.Value, "Rejected");
                }
            }
            catch (DesignRejectedException) { throw; }
            catch (OperationCanceledException)
            {
                Failure = "Codex was interrupted or timed out. No retry or API fallback was sent.";
                throw;
            }
            catch (TimeoutException error)
            {
                Failure = "Codex timed out during sign-in or generation. Check your login or approve a longer batch deadline. No retry or fallback was sent.";
                throw new IOException(Failure, error);
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                Failure = "The studio could not launch Codex. Check the executable shown in the approval and set DESAV_CODEX if needed.";
                logger.LogWarning(error, "Could not launch the CLI for Codex job {JobId}.", job.Id);
                throw new IOException(Failure, error);
            }
            catch (InvalidOperationException error)
            {
                Failure ??= error.Message;
                throw;
            }
            catch
            {
                Failure ??= "Codex or the automatic playtest failed. Check sign-in, model availability, allowance and local Godot. No blind retry or API fallback was sent.";
                throw;
            }
            finally
            {
                DispatchGate.Release();
            }
        }

        private SubscriptionPlan BindAttempt(CodexJobPlan job, int attempt, SubscriptionPlan preview,
            string? baseline, DesignIssue? issue)
        {
            SubscriptionPlan Bind(DesignIssue? hint) => adapter.PlanGame(plan.Model, job.GameId, job.Seed, job.Idea,
                attempt > 0, baseline, Math.Max(1, attempt), job.Mechanics, hint);
            if (preview != Bind(null))
                throw new InvalidOperationException("The selected prompt changed. Preview the plan again.");
            return issue is null ? preview : Bind(issue);
        }

        private static Task RecordOutcomeAsync(string receiptPath, DesignIssue issue, string outcome) =>
            File.WriteAllTextAsync(receiptPath + "." + outcome.ToLowerInvariant() + ".json",
                JsonSerializer.Serialize(new { Outcome = outcome, Issue = issue.ToString(), Utc = DateTimeOffset.UtcNow }));

        private static DesignIssue Classify(InvalidDataException error, CodexJobPlan job)
        {
            var message = error.Message;
            if (message.Contains("already")) return DesignIssue.Duplicate;
            if (message.Contains("agent behavior")) return DesignIssue.Cues;
            if (message.Contains("playtest") || message.Contains("gameplay check")) return DesignIssue.Playtest;
            if (message.Contains("course")) return DesignIssue.Course;
            if (message.Contains("kept the original") || message.Contains("No focused")) return DesignIssue.Unchanged;
            return job.Format is "campaign" or "endless" or "puzzle" ? DesignIssue.Puzzle : DesignIssue.Direction;
        }

        private async Task<string?> TryLocalAsync(ProductionJob job, CodexJobPlan approval,
            DesignIssue issue, CancellationToken ct)
        {
            // A custom brief, bug report or placement cannot be replaced with a guess.
            if (!plan.AllowsLocalRecovery || issue is DesignIssue.Audience or DesignIssue.Offer) return null;
            ct.ThrowIfCancellationRequested();
            var snapshot = await library.ReadAsync();
            if (snapshot.DeletedGameIds.Contains(job.GameId))
                throw new InvalidOperationException("The selected game was moved to Trash.");
            var offer = PrototypeRecovery.Offer(plan, approval);
            activity.Update("Building and testing this pass locally.", BuildStage.Validating);
            activity.NoteRecovery($"{issue.Summary()} Using Studio's local tools within the approved budget.");
            try
            {
                string result;
                if (approval.Source is { } source)
                {
                    if (!snapshot.VisibleVersions.Any(v => v.Id == source.Id && v.Manifest == source.Manifest))
                        throw new InvalidOperationException("The verified starting version is unavailable.");
                    result = await GamePolish.BuildAsync(projectRoot, source, job.Seed, null,
                        step => activity.Update(step.Message, step.Percent < 50 ? BuildStage.Modeling : BuildStage.Testing),
                        ct, workspace: workspace, localOffer: offer, complexity: approval.Complexity,
                        addCourse: approval.Concept?.Directions?.AddCourse == true, locks: plan.Locks,
                        refineOnly: plan.FocusedDemo && approval.PreviousPass is not null,
                        directions: approval.Concept?.Directions, automatic: plan.AutomaticIdeas);
                }
                else
                {
                    var game = PrototypeRecovery.Create(approval, snapshot.Versions, offer);
                    if (game is null) return null;
                    result = await CheckAsync(job, approval, null, game.ToJson(), ct);
                }
                ct.ThrowIfCancellationRequested();
                GameOffers.CheckApproval(result, plan.Offer);
                if (!plan.AllowMature && GameAudience.RequiresOptIn(job.GameId, result)) return null;
                await RecordOutcomeAsync(Path.Combine(directory, job.Id), issue, "Local");
                activity.NoteRecovery($"{issue.Summary()} Studio finished the pass locally and verified it in Godot.");
                return result;
            }
            catch (InvalidDataException) { return null; }
        }

        private async Task<string> CheckAsync(ProductionJob job, CodexJobPlan approval, string? original,
            string manifest, CancellationToken cancellationToken)
        {
            if (approval.Source is not null)
            {
                if (approval.PreviousPass is not null)
                {
                    if (PrototypeGame.Read(manifest).Design.Mechanic != PrototypeGame.Read(approval.Source.Manifest).Design.Mechanic)
                        throw new InvalidDataException("A polish pass must keep the original controls.");
                    manifest = GameOffers.Apply(manifest, GameOffers.Read(approval.Source.Manifest));
                }
                if ((await library.ReadAsync()).DeletedGameIds.Contains(job.GameId))
                    throw new InvalidOperationException("The selected game was moved to Trash.");
                if (approval.Format == "campaign")
                    return await GameUpgrade.AddLevelsAsync(projectRoot, approval.Source, approval.TargetLevels,
                        manifest, text => activity.Update(text, BuildStage.Testing), cancellationToken);
                var proposed = await GamePolish.BuildAsync(projectRoot, approval.Source, job.Seed, manifest,
                    step => activity.Update(step.Message, step.Percent < 30 ? BuildStage.Validating : step.Percent < 50 ? BuildStage.Modeling : BuildStage.Testing),
                    cancellationToken, approval.Bug is not null, workspace, complexity: approval.Complexity,
                    addCourse: approval.Concept?.Directions?.AddCourse == true, locks: plan.Locks,
                    refineOnly: plan.FocusedDemo && approval.PreviousPass is not null,
                    directions: approval.Concept?.Directions, automatic: plan.AutomaticIdeas);
                if (approval.Bug is { } report)
                {
                    var latest = await library.ReadAsync();
                    if (!latest.BugReports.Contains(report))
                        throw new InvalidOperationException("The selected report changed while this fix was being prepared.");
                    if (latest.Versions.Any(v => v.ParentId == report.SourceVersionId && v.Manifest == proposed))
                        throw new InvalidDataException("This fix was already tried. The report remains open.");
                }
                return proposed;
            }
            if (PrototypeGame.IsId(job.GameId))
            {
                var game = PrototypeGame.Read(manifest);
                var framed = approval.Concept?.Directions?.Frame(game.Design) ?? game.Design;
                game = game with { Dimension = approval.Dimension, Platform = GamePlatform.Field(plan.Platform), Design = framed with
                {
                    Complexity = approval.Complexity,
                    VisualDetail = approval.Concept?.Directions?.VisualTarget is > 0 and var detail ? detail : null,
                    ScoreEffect = framed.ScoreEffect ?? (approval.Concept?.Directions?.VisualTarget is >= 5
                        ? game.Design.Mechanic switch { "sail" or "harvest" => "ripples", "stack" or "echo" => "shards", _ => "sparks" } : null),
                    Challenges = game.BonusRounds.Count > 0 ? [] : game.Design.Challenges
                }};
                approval.Concept?.Directions?.Check(game);
                if (game.Cues.Count < 2)
                    throw new InvalidDataException("A fresh demo needs at least two stages of interacting agent behavior.");
                if (approval.Mechanics?.Contains(game.Design.Mechanic) != true)
                    throw new InvalidDataException("This interaction was outside the approved brainstorm.");
                var prior = (await library.ReadAsync()).Versions.Where(v => PrototypeGame.IsId(v.GameId))
                    .Select(v => PrototypeGame.Read(v.Manifest));
                if (prior.Any(other => other.Design.Title.Equals(game.Design.Title, StringComparison.OrdinalIgnoreCase) ||
                    other.GameplayKey == game.GameplayKey))
                    throw new InvalidDataException("This title or gameplay combination has already been tried. Preview a fresh concept.");
                game = await PrototypeArtwork.AttachAsync(game, projectRoot,
                    text => activity.Update(text, BuildStage.Modeling), cancellationToken);
                var prototype = game.ToJson();
                activity.Update("Trying the main game and bonus rounds in Godot.", BuildStage.Testing);
                await CodexCandidateTest.VerifyAsync(projectRoot, prototype, job.GameId, cancellationToken, workspace);
                return prototype;
            }
            if (original is null)
            {
                var game = OriginalGame.Read(manifest) with
                {
                    Dimension = approval.Dimension,
                    Platform = GamePlatform.Field(plan.Platform),
                    Mode = approval.Format == "endless" ? "endless" : "puzzle"
                };
                if (approval.Goal is not null && game.Design.Goal != approval.Goal)
                    throw new InvalidDataException($"The generated objective does not match the approved genre ({approval.Genre}).");
                var libraryGames = (await library.ReadAsync()).Versions.Where(version => OriginalGame.IsId(version.GameId));
                var existing = libraryGames.Select(version => OriginalGame.Read(version.Manifest)).ToArray();
                bool Duplicate(OriginalGame candidate) => existing.Any(other =>
                    other.Endless == candidate.Endless && other.View == candidate.View &&
                    other.Design.Goal == candidate.Design.Goal && other.Design.Movement == candidate.Design.Movement &&
                    other.Design.Board.SequenceEqual(candidate.Design.Board));
                if (Duplicate(game)) throw new InvalidDataException("This puzzle is already in the Library.");
                var first = await GameUpgrade.VerifyPuzzleAsync(projectRoot, game, null, 1, approval.TargetLevels,
                    text => activity.Update(text, BuildStage.Testing), cancellationToken);
                if (Duplicate(OriginalGame.Read(first))) throw new InvalidDataException("This puzzle is already in the Library.");
                return first;
            }
            if (CodexGameplay.Changes(job.GameId, original, manifest).Count == 0)
            {
                logger.LogInformation("Codex job {JobId} kept the original gameplay settings.", job.Id);
                throw new InvalidDataException("The candidate kept the original gameplay settings.");
            }
            activity.Update($"Playtesting {approval.Label} in Godot.", BuildStage.Testing);
            await CodexCandidateTest.VerifyAsync(projectRoot, manifest, job.GameId, cancellationToken, workspace);
            return manifest;
        }

        internal static Task SaveUsageAsync(string receiptPath, SubscriptionUsage? usage) =>
            File.WriteAllTextAsync(receiptPath + ".usage.json", JsonSerializer.Serialize(usage));
    }
}
