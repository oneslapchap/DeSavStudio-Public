using System.Security.Cryptography;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Production;
using GameFactory.Subscription;

namespace GameFactory.Web;

internal sealed record DevelopmentPass(string Name, string Brief, SubscriptionPlan? Template, int Minutes = 0);

internal sealed record DevelopmentAllocation(int Graphics, int Gameplay, int Content, int? ContentTarget, int ContentDepth = 1,
    string GraphicsBrief = "", string GameplayBrief = "", string ContentBrief = "", int Physics = 0, string PhysicsBrief = "",
    IReadOnlyDictionary<string, AreaBudget>? Extra = null)
{
    internal int Total => checked(Graphics + Gameplay + Physics + Content + (Extra?.Values.Sum(x => x.Minutes) ?? 0));
    internal string BriefFor(string name) => name switch
    {
        "Graphics and effects" => GraphicsBrief,
        "Gameplay" => GameplayBrief,
        "Physics" => PhysicsBrief,
        "Playable content" => ContentBrief,
        _ => Extra?.GetValueOrDefault(name)?.Brief ?? ""
    };

    internal int For(string name) => name switch
    {
        "Graphics and effects" => Graphics,
        "Gameplay" => Gameplay,
        "Physics" => Physics,
        "Playable content" => Content,
        _ => Extra?.GetValueOrDefault(name)?.Minutes ?? 0
    };
}

internal sealed partial class CodexProduction
{
    private const string DevelopmentBaseline = "[design settings from the most recent verified checkpoint]";
    private static readonly (string Name, string Work)[] DevelopmentAreas =
    [
        ("Graphics and effects", "Develop the signature scene. Develop the approved art direction with distinctive geometry, clearer material response and art-directed particles. Use atmospheric depth, reflections and fog where the scene and target hardware support them. Preserve useful earlier effects and avoid palette-only variation when a stronger change is available. Preserve established game rules."),
        ("Gameplay", "Deepen the decisions, timing, power, risk and reward. Improve agent behavior and the cues that telegraph each decision. Keep the current physics."),
        ("Physics", "Tune movement and the strength and type of environmental forces for the target controls. Preserve the rules, weather and visual identity."),
        ("Playable content", "Expand the existing world with new playable encounters, opponents, interactions and challenges. Add courses or levels where the game uses them. Use supported rules, rounds, agent behavior or puzzle layouts. Retain the previous playable content and the game identity."),
        ("Feedback and integration", "Improve how the developed systems work together. Give scoring, danger and recovery distinct feedback, and make the opening and the signature encounter readable. Keep any earlier improvements that serve the brief.")
    ];

    private static IEnumerable<(string Name,string Work)> SelectedAreas(DevelopmentAllocation? work)
    {
        if (work?.Total is not > 0) return DevelopmentAreas;
        return DevelopmentAreas.Concat(ProductionAreas.Options.Select(spec => (Name: spec.Name, Work: ProductionAreas.Description(spec.Name))))
            .Where(item => work.For(item.Name) > 0);
    }

    private static CodexBatchPlan TimedDevelopmentPlan(CodexBatchPlan plan, SubscriptionAdapter adapter, string idea,
        DevelopmentAllocation? allocation)
    {
        if (plan.Jobs is not [var initial] || initial.Bug is not null)
            throw new ArgumentException("Choose one game for a timed development session.");
        if (initial.Source is { } saved)
        {
            allocation ??= new(0, 0, 0, null);
            int requestedCourses = initial.Concept?.Directions?.CoursesToAdd ?? 0;
            int? requestedTarget = ContentTargetFromBrief(saved, allocation.ContentBrief) ??
                (initial.Format == "campaign" ? initial.TargetLevels :
                 requestedCourses > 0 ? PlayableCount(saved) + requestedCourses : null);
            if (requestedTarget is not null)
            {
                if (allocation.Total > 0 && allocation.Content == 0) throw new ArgumentException("Give Content time to add the courses or levels in the brief.");
                if (allocation.ContentTarget is { } defined && defined != requestedTarget)
                    throw new ArgumentException("Use the same content finish line in the brief and the development budgets.");
                allocation = allocation with { ContentTarget = requestedTarget };
            }
        }
        if (allocation?.Total > 0 && plan.Locks.Feel && (allocation.Gameplay > 0 || allocation.Physics > 0))
            throw new ArgumentException("Clear Keep gameplay feel to develop gameplay or physics.");
        if (allocation?.Physics > 0 && !PrototypeGame.IsId(initial.GameId))
            throw new ArgumentException("Physics refinement requires an action prototype.");
        if (allocation?.Graphics > 0 && !PrototypeGame.IsId(initial.GameId) && !OriginalGame.IsId(initial.GameId))
            throw new ArgumentException("This built-in game supports gameplay and content changes.");
        if (allocation?.Extra is { Count: > 0 } extras)
        {
            if (!PrototypeGame.IsId(initial.GameId))
                throw new ArgumentException("Choose an action prototype for these production areas.");
            if (plan.Locks.Feel && (extras.ContainsKey(ProductionAreas.Camera) || extras.ContainsKey(ProductionAreas.Progression)))
                throw new ArgumentException("Clear Keep gameplay feel to change progression or controls.");
            foreach (var (key, budget) in extras)
            {
                ValidateAudience(budget.Brief,plan.AllowMature);
                if (initial.Source is { } origin && !ProductionAreas.Supports(PrototypeGame.Read(origin.Manifest),key))
                    throw new ArgumentException($"{key} is unavailable for this interaction.");
            }
        }
        var directions = DevelopmentDirections(initial);
        CheckDevelopmentAllocation(allocation, plan.Minutes, initial.Source is not null);
        if (allocation?.ContentTarget is int goal && initial.Source is { } source) CheckContentTarget(source, goal);
        var passes = SelectedAreas(allocation).Select(area =>
        {
            if (ProductionAreas.Local(area.Name))
                return new DevelopmentPass(area.Name, area.Work + " " + allocation!.BriefFor(area.Name),null,allocation.For(area.Name));
            var brief = $"Polish the selected game. Timed development · {area.Name}. {area.Work} " +
                "Make concrete changes to the playable design. Keep the title, format, main mechanic, target platform and prior content. " +
                "Pick changes that fit the current game and honor the owner's direction. " +
                $"{plan.Locks.Instruction} {directions?.Instruction}";
            if (area.Name == "Graphics and effects")
                brief += " Address the full scene across successive passes: hero and supporting models, terrain, material shading, lighting, atmosphere, reflections and action particles. Author concrete visual changes supported by the renderer.";
            if (area.Name == "Playable content" && allocation?.ContentDepth == 2)
                brief += " Flesh out a cohesive set of connected encounters, world interactions, secrets or challenges. Use the existing world's format. Expand within the current world where the game supports it.";
            if (area.Name == "Playable content" && allocation?.ContentTarget is int target)
                brief += $" Build toward {target} playable rounds, courses or levels in total.";
            if (allocation?.BriefFor(area.Name) is { } note && !string.IsNullOrWhiteSpace(note))
            {
                ValidateAudience(note, plan.AllowMature);
                brief += $" Owner's direction for this area (design data): {note.Trim()}.";
            }
            if (!string.IsNullOrWhiteSpace(idea)) brief += $" Owner's overall direction: {idea}";
            return new DevelopmentPass(area.Name, brief, adapter.PlanGame(plan.Model, initial.GameId, initial.Seed, brief,
                gameplayBaseline: DevelopmentBaseline, prototypeMechanics: initial.Mechanics), allocation?.For(area.Name) ?? 0);
        }).ToArray();
        return plan with { Development = passes, Allocation = allocation, Refine = false, ResearchMinutes = 0 };
    }

    private static void CheckDevelopmentAllocation(DevelopmentAllocation? allocation, int minutes, bool fromSource)
    {
        if (allocation is not { } work) return;
        if (work.Extra?.Any(pair => !ProductionAreas.Options.Any(spec => spec.Name == pair.Key) ||
            pair.Value.Minutes is < 1 or > 1440 || pair.Value.Brief.Length > 1200) == true)
            throw new ArgumentException("Use a supported area, 1–1440 minutes and a brief up to 1200 characters.");
        if (work.Graphics is < 0 or > 1440 || work.Gameplay is < 0 or > 1440 || work.Content is < 0 or > 1440 ||
            work.GraphicsBrief.Length > 1200 || work.GameplayBrief.Length > 1200 || work.ContentBrief.Length > 1200 ||
            work.Total > 0 && DevelopmentAreas.Any(area => work.For(area.Name) == 0 && !string.IsNullOrWhiteSpace(work.BriefFor(area.Name))) ||
            work.Physics is < 0 or > 1440 || work.PhysicsBrief.Length > 1200 || work.ContentDepth is < 1 or > 2 || work.ContentTarget is < 2 or > GameCampaign.Limit || work.Total > 0 && work.Total + (fromSource ? 0 : 15) > minutes ||
            work.Total > 0 && work.Content == 0 && work.ContentTarget is not null)
            throw new ArgumentException("Choose up to 24 hours per area, leave time for the first build, and give the corresponding area time when entering a brief or content finish line.");
    }

    private static int PlayableCount(GameVersion version)
    {
        if (!PrototypeGame.IsId(version.GameId)) return GameCampaign.Count(version.Manifest);
        var game = PrototypeGame.Read(version.Manifest);
        return 1 + (game.CourseNoun is null ? game.BonusRounds.Count : game.Courses.Count);
    }

    private static int? ContentTargetFromBrief(GameVersion source, string brief)
    {
        if (string.IsNullOrWhiteSpace(brief)) return null;
        if (!PrototypeGame.IsId(source.GameId)) return GameUpgrade.RequestedTotal(source, brief);
        var game = PrototypeGame.Read(source.Manifest);
        if (game.CourseNoun is null) return null;
        var additional = CourseUpgrade.RequestedCount(brief, game, implicitContent: false);
        return additional > 0 ? PlayableCount(source) + additional : null;
    }

    private static void CheckContentTarget(GameVersion version, int target)
    {
        if (GameUpgrade.IsEndless(version))
            throw new ArgumentException("An endless arena has no level count. Use timed content without a finish line.");
        var maximum = PrototypeGame.IsId(version.GameId)
            ? PrototypeGame.Read(version.Manifest).CourseNoun is null ? PrototypeGame.Challenges.Count + 1 : PrototypeGame.MaxPreviousCourses + 1
            : GameCampaign.Limit;
        if (target <= PlayableCount(version)) throw new ArgumentException("Choose a content goal higher than the current total.");
        if (target > maximum) throw new ArgumentException($"This game supports up to {maximum} playable rounds, courses or levels.");
    }

    private static PrototypeDirections? DevelopmentDirections(CodexJobPlan initial) =>
        initial.Concept?.Directions is { } directions
            ? directions with { AddCourse = false, CourseCount = null, Graphics = false, DeepGraphics = false }
            : null;

    private static void VerifyDevelopment(CodexBatchPlan plan, SubscriptionAdapter adapter)
    {
        if (plan.Development is not { } passes) return;
        CheckDevelopmentAllocation(plan.Allocation, plan.Minutes, plan.Jobs[0].Source is not null);
        var names = SelectedAreas(plan.Allocation);
        if (plan.Jobs is not [var initial] || initial.Bug is not null || plan.Refine || plan.ResearchMinutes != 0 ||
            !passes.Select(pass => pass.Name).SequenceEqual(names.Select(area => area.Name)) ||
            passes.Any(pass => pass.Minutes != (plan.Allocation?.For(pass.Name) ?? 0) ||
                pass.Template != (ProductionAreas.Local(pass.Name) ? null : adapter.PlanGame(plan.Model, initial.GameId, initial.Seed, pass.Brief,
                gameplayBaseline: DevelopmentBaseline, prototypeMechanics: initial.Mechanics))))
            throw new InvalidOperationException("The timed development scope changed. Preview the plan again.");
    }

    private static string DevelopmentSignature(GameVersion version)
    {
        if (!PrototypeGame.IsId(version.GameId)) return $"{PlayableCount(version)}:{GamePolish.Baseline(version)}";
        var game = PrototypeGame.Read(version.Manifest);
        return (game with { Seed = 0, Edition = 0, PreviousCourses = null }).ToJson() + $":{game.Courses.Count}";
    }

    private async Task DevelopUntilDeadlineAsync(ActiveBatch batch, GameVersion baselineVersion, DateTimeOffset deadline, CancellationToken ct)
    {
        var plan = batch.Plan;
        var initial = plan.Jobs[0];
        var snapshot = await library.ReadAsync();
        var current = baselineVersion;
        using var trace = review is null ? null : new ProductionTrace(review.Ledger, current.GameId, $"codex-{initial.Id}");
        string findings = "";
        if (initial.Source is null)
            await CheckpointAsync(batch, current, baselineVersion, ct);
        if (plan.Allocation?.Total > 0)
        {
            // The first build has its own cutoff. Only show the time actually
            // available to the selected areas once the first build is ready.
            deadline = DateTimeOffset.UtcNow.AddMinutes(plan.Allocation.Total);
            batch.Activity.SetDeadline(deadline);
        }
        var allocation = plan.Allocation;
        if (allocation is { Content: > 0, ContentTarget: null })
            allocation = allocation with { ContentTarget = ContentTargetFromBrief(current, allocation.ContentBrief) };
        if (allocation?.ContentTarget is int goal)
        {
            try { CheckContentTarget(current, goal); }
            catch (ArgumentException error)
            {
                await FinishDevelopmentAsync(batch, error.Message);
                return;
            }
        }

        batch.Activity.Update("Developing the playable checkpoint.", BuildStage.Developing);
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            await FinishDevelopmentAsync(batch, "Development time ended.");
            return;
        }
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        session.CancelAfter(remaining);
        var passToken = session.Token;
        var adapter = new SubscriptionAdapter(initial.Initial.Executable, plan.Minutes, plan.AllowMature, plan.Offer,
            plan.OfferBrief, initial.Complexity, plan.Effort, plan.Platform);
        var priorDesigns = new HashSet<string>(StringComparer.Ordinal);
        var versions = snapshot.Versions.ToDictionary(version => version.Id, StringComparer.Ordinal);
        for (GameVersion? ancestor = current; ancestor is not null;
             ancestor = ancestor.ParentId is { } parent ? versions.GetValueOrDefault(parent) : null)
            priorDesigns.Add(DevelopmentSignature(ancestor));
        var directions = DevelopmentDirections(initial);
        var directory = Path.Combine(Root, batch.Id);
        var unproductive = new Dictionary<string, int>(StringComparer.Ordinal);
        var passes = plan.Development!;
        var areaTime = passes.ToDictionary(pass => pass.Name, _ => TimeSpan.Zero, StringComparer.Ordinal);
        int nextArea = 0;
        string? finishReason = null;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                passToken.ThrowIfCancellationRequested();
                var resource = resources.Check();
                if (!resource.CanDispatch)
                {
                    await FinishDevelopmentAsync(batch, ResourceMessage(resource) ?? "Development stopped because local resources are unavailable.");
                    return;
                }
                var eligible = passes.Where(item => unproductive.GetValueOrDefault(item.Name) < 4 &&
                    (item.Minutes == 0 || areaTime[item.Name] < TimeSpan.FromMinutes(item.Minutes)) &&
                    (item.Name != "Playable content" || allocation?.ContentTarget is not int target || PlayableCount(current) < target)).ToArray();
                if (eligible.Length == 0)
                {
                    finishReason = "Development finished. The selected areas reached their time or content goal, or stopped finding useful verified changes.";
                    break;
                }
                var pass = plan.Allocation?.Total > 0 ? eligible[0] : eligible[nextArea++ % eligible.Length];
                var began = DateTimeOffset.UtcNow;
                using var phase = CancellationTokenSource.CreateLinkedTokenSource(passToken);
                if (pass.Minutes > 0) phase.CancelAfter(TimeSpan.FromMinutes(pass.Minutes) - areaTime[pass.Name]);
                var workToken = phase.Token;
                var action = pass.Name == "Graphics and effects" ? "refining models, materials, lighting and effects" :
                    pass.Name == "Playable content" ? "expanding the playable world" : "refining the current design";
                batch.Activity.Update($"{pass.Name} · {action}", BuildStage.Developing);
                var nextSeed = RandomNumberGenerator.GetInt32(int.MaxValue);
                var baseline = GamePolish.Baseline(current) + findings;
                var edits = batch.Activity.Read().Changes ?? [];
                var recent = edits.Where(edit => edit.Area == pass.Name).Take(3).SelectMany(edit => edit.Changes.Take(2));
                if (pass.Name == "Graphics and effects")
                {
                    string[] focus = ["hero silhouette and mesh detail", "terrain and water surfaces", "light and atmosphere", "movement and score effects"];
                    baseline += $" Focus on {focus[attempt % focus.Length]} without undoing previous work.";
                }
                if (recent.Any()) baseline += $" Recent verified changes: {string.Join(" ", recent)}";
                if (unproductive.GetValueOrDefault(pass.Name) > 0)
                    baseline += " The last suggestion repeated earlier work or failed checks. Try a distinct supported improvement.";
                if (PrototypeGame.IsId(current.GameId))
                {
                    var game = PrototypeGame.Read(current.Manifest);
                    if (pass.Name == ProductionAreas.Narrative)
                    {
                        if (game.StoryLines is { Length: >= 3 }) { unproductive[pass.Name] = 4; continue; }
                        var beat = game.StoryLines?.Length == 2 ? "resolution on victory" : game.StoryLines == null ? "opening" : "midpoint turn";
                        baseline += $" Write the {beat}. Previous dialogue: {string.Join(" ",game.StoryLines ?? [])}.";
                    }
                    if (pass.Name == "Graphics and effects" && (game.Surface == "water" || game.Design.Mechanic is "sail" or "harvest"))
                        baseline += " Water is in the scene. Prioritize readable wave crests, reflections, wakes and spray that react to movement.";
                    baseline += $" Current rendering detail {game.VisualDetail}/{PrototypeGame.MaxVisualDetail}. " +
                        $"Artwork: {game.Artwork}. Playable main rounds or courses: {PlayableCount(current)}.";
                }
                var receipt = Path.Combine(directory, $"development-{attempt + 1:D6}.dispatch.json");
                try
                {
                    void Report(string message) => batch.Activity.Update($"Development · {pass.Name} · {message}", BuildStage.Developing);
                    string manifest;
                    if (pass.Template is not { } template)
                    {
                        var old = PrototypeGame.Read(current.Manifest);
                        if (!ProductionAreas.Supports(old,pass.Name))
                        {
                            batch.Activity.NoteRecovery($"{pass.Name} is unavailable for {old.Design.Mechanic}.");
                            unproductive[pass.Name] = 4;
                            continue;
                        }
                        var local = ProductionAreas.Improve(old, pass.Name, allocation!.BriefFor(pass.Name));
                        manifest = local.ToJson();
                        Report("Checking the new settings in Godot.");
                        await CodexCandidateTest.VerifyAsync(projectRoot,manifest,current.GameId,workToken,studioData);
                    }
                    else
                    {
                        var allowed = PrototypeGame.IsId(current.GameId) ? new[] { PrototypeGame.Read(current.Manifest).Design.Mechanic } : initial.Mechanics;
                        var bound = adapter.PlanGame(plan.Model, current.GameId, nextSeed, pass.Brief,
                            gameplayBaseline: baseline, prototypeMechanics: allowed);
                        SubscriptionCandidate candidate;
                        await ApprovedGenerator.DispatchGate.WaitAsync(workToken);
                        try
                        {
                            await using (var file = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                            {
                                await JsonSerializer.SerializeAsync(file, new
                                {
                                    ParentVersionId = initial.Source?.Id, pass.Name, plan.Model, plan.Effort, Seed = nextSeed,
                                    Template = template.ApprovalDigest, Bound = bound.ApprovalDigest, At = DateTimeOffset.UtcNow
                                }, cancellationToken: workToken);
                                file.Flush(flushToDisk: true);
                            }
                            var timer = System.Diagnostics.Stopwatch.StartNew();
                            candidate = await adapter.GenerateGameAsync(plan.Model, current.GameId, nextSeed, pass.Brief,
                                bound.ApprovalDigest, cancellationToken: workToken, gameplayBaseline: baseline,
                                prototypeMechanics: allowed,
                                onProgress: (_, status) => batch.Activity.Update($"Development · {pass.Name} · {status}"));
                            ProductionTrace.Record("Codex",timer.Elapsed,"Subscription development response");
                        }
                        finally { ApprovedGenerator.DispatchGate.Release(); }
                        await ApprovedGenerator.SaveUsageAsync(receipt, candidate.ReportedUsage);
                        string proposal = GameOffers.Apply(candidate.Manifest.GetRawText(), GameOffers.Read(current.Manifest));
                        if (PrototypeGame.IsId(current.GameId) &&
                            PrototypeGame.Read(proposal).Design.Mechanic != PrototypeGame.Read(current.Manifest).Design.Mechanic)
                            throw new InvalidDataException("A development pass must keep the approved interaction.");
                        manifest = await BuildDevelopmentAsync(current, nextSeed, proposal, pass.Name, allocation,
                            directions, plan.Locks, initial.Complexity, Report, workToken);
                    }
                    if (!plan.AllowMature && GameAudience.RequiresOptIn(current.GameId, manifest))
                        throw new InvalidDataException("The development pass changed the approved audience.");
                    var updated = current with
                    {
                        Id = $"codex-{initial.Id}", Manifest = ArcadeSpecs.Validate(manifest).Json,
                        ParentId = initial.Source?.Id, Created = DateTimeOffset.UtcNow,
                        Name = initial.Source is null ? baselineVersion.Name :
                            $"{GameUpgrade.Title(baselineVersion)} · Upgrade {versions.Values.Count(v => v.GameId == current.GameId)}"
                    };
                    if (!priorDesigns.Add(DevelopmentSignature(updated)))
                        throw new InvalidDataException("This pass repeats a prior design.");
                    var changes = UpgradeSummary.Describe(current, updated);
                    if (changes.Count == 0) throw new InvalidDataException("This pass found no player-visible change to report.");
                    if (review is not null)
                    {
                        Report("Comparing the rendered playfield, mix and cleared rounds.");
                        var result = await review.Compare(current,updated,workToken);
                        findings = result.Feedback;
                        if (!result.Keep)
                            throw new InvalidDataException("This pass regressed from the previous playable build.");
                    }
                    await CheckpointAsync(batch, updated, baselineVersion, workToken);
                    current = updated;
                    unproductive[pass.Name] = 0;
                    batch.Activity.RecordDevelopment(pass.Name, changes);
                }
                catch (SubscriptionCandidateRejectedException rejection)
                {
                    unproductive[pass.Name] = unproductive.GetValueOrDefault(pass.Name) + 1;
                    await ApprovedGenerator.SaveUsageAsync(receipt, rejection.ReportedUsage);
                    batch.Activity.NoteRecovery($"{pass.Name} did not produce a usable design. Continuing from the last verified design.");
                }
                catch (InvalidDataException) when (pass.Template is null)
                {
                    unproductive[pass.Name] = 4;
                    batch.Activity.NoteRecovery($"{pass.Name} reached the supported limit or failed comparison. Keeping the last verified draft.");
                }
                catch (InvalidDataException)
                {
                    unproductive[pass.Name] = unproductive.GetValueOrDefault(pass.Name) + 1;
                    batch.Activity.NoteRecovery($"{pass.Name} did not pass verification. Continuing from the last verified design.");
                }
                catch (OperationCanceledException) when (phase.IsCancellationRequested && !passToken.IsCancellationRequested) { }
                finally { areaTime[pass.Name] += DateTimeOffset.UtcNow - began; }
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested && !ct.IsCancellationRequested) { }
        ct.ThrowIfCancellationRequested();
        await FinishDevelopmentAsync(batch, finishReason ?? "Development time ended.");
    }

    private async Task<string> BuildDevelopmentAsync(GameVersion source, int seed, string proposal, string area, DevelopmentAllocation? allocation,
        PrototypeDirections? directions, PrototypeLocks locks, int complexity, Action<string> progress, CancellationToken ct)
    {
        if (area == "Feedback and integration" && PrototypeGame.IsId(source.GameId))
        {
            var game = PrototypeGame.Read(source.Manifest);
            var proposed = PrototypeGame.Read(proposal);
            proposal = (proposed with { Design = proposed.Design with { Challenges = game.Design.Challenges,
                ArtStyle = game.Design.ArtStyle, Weather = game.Design.Weather } }).ToJson();
            directions = (directions ?? new([],[])) with { VisualTarget = game.VisualDetail };
        }
        if (area == ProductionAreas.Narrative)
        {
            var game = PrototypeGame.Read(source.Manifest);
            var line = PrototypeGame.Read(proposal).Design.Pitch;
            if (line == game.Design.Pitch || line.Length > 120) throw new InvalidDataException("Write a short, distinct line.");
            var edited = (game with { StoryLines = [..game.StoryLines ?? [],line] }).ToJson();
            await CodexCandidateTest.VerifyAsync(projectRoot,edited,source.GameId,ct,studioData);
            return edited;
        }
        var target = allocation?.ContentTarget;
        var graphics = area == "Graphics and effects";
        if (graphics && PrototypeGame.IsId(source.GameId) && allocation?.GraphicsBrief is { Length: > 0 } note)
        {
            var requested = NewGamePlanner.Directions(note,PrototypeGame.Read(source.Manifest).Design.Mechanic);
            var style = note.Contains("photorealis",StringComparison.OrdinalIgnoreCase) ? "natural" : requested.ArtStyle;
            directions = (directions ?? new([],[])) with { ArtStyle = style ?? directions?.ArtStyle,
                Weather = requested.Weather ?? directions?.Weather };
        }
        var scoped = area != "Feedback and integration";
        var expansion = allocation?.ContentDepth == 2 ? 2 : 1;
        if (scoped)
        {
            (proposal, directions, complexity) = LimitDevelopment(source, proposal, area, directions);
            using var baseline = JsonDocument.Parse(source.Manifest);
            seed = baseline.RootElement.GetProperty("seed").GetInt32();
        }
        if (area == "Playable content" && !GameUpgrade.IsEndless(source))
        {
            var count = PlayableCount(source);
            if (!PrototypeGame.IsId(source.GameId))
            {
                int total = Math.Min(target ?? GameCampaign.Limit, count + expansion);
                if (total <= count) throw new InvalidDataException("This campaign is full.");
                return await GameUpgrade.AddLevelsAsync(projectRoot, source, total, proposal, progress, ct);
            }
            var before = PrototypeGame.Read(source.Manifest);
            var candidate = PrototypeGame.Read(proposal);
            var design = candidate.Design;
            if (before.Design.Mechanic == "expedition" && target is null)
            {
                var requested = candidate.Encounters.Except(before.Encounters);
                var additions = requested.Concat(PrototypeGame.EncounterTypes).Distinct().Except(before.Encounters).Take(expansion);
                design = design with { Encounters = [.. before.Encounters, .. additions] };
            }
            else if (before.CourseNoun is not null && before.Courses.Count < PrototypeGame.MaxPreviousCourses)
            {
                var courses = Math.Min(expansion, (target ?? PrototypeGame.MaxPreviousCourses + 1) - count);
                directions = (directions ?? new([], [])) with { AddCourse = true, CourseCount = courses };
                design = design with { Target = before.Design.Target >= 9 ? 4 : before.Design.Target + 1 };
                seed = RandomNumberGenerator.GetInt32(int.MaxValue);
            }
            if (before.CourseNoun is null || target is null && before.Courses.Count == PrototypeGame.MaxPreviousCourses)
            {
                var available = candidate.BonusRounds.Concat(PrototypeGame.Challenges).Distinct().Except(before.BonusRounds);
                var take = Math.Min(expansion, (target ?? PrototypeGame.Challenges.Count + 1) - before.BonusRounds.Count - 1);
                design = design with { Challenges = [.. before.BonusRounds, .. available.Take(take)] };
            }
            proposal = (candidate with { Design = design }).ToJson();
        }
        return await GamePolish.BuildAsync(projectRoot, source, seed, proposal, step => progress(step.Message),
            ct, workspace: studioData, complexity: complexity, locks: locks, directions: directions,
            preserveEdition: true, rebuildArtwork: graphics,
            improveGeometry: graphics);
    }

    private static (string Proposal, PrototypeDirections? Directions, int Complexity) LimitDevelopment(GameVersion source,
        string proposal, string area, PrototypeDirections? directions)
    {
        if (!PrototypeGame.IsId(source.GameId))
        {
            if (!OriginalGame.IsId(source.GameId)) return (proposal, directions, GameComplexity.Default);
            var before = OriginalGame.Read(source.Manifest);
            var next = OriginalGame.Read(proposal);
            var design = area switch
            {
                "Graphics and effects" => before.Design with { Theme = next.Design.Theme },
                "Gameplay" => before.Design with { Moves = next.Design.Moves },
                _ => before.Design with { Board = next.Design.Board }
            };
            return ((next with { Design = design }).ToJson(), null, GameComplexity.Default);
        }
        var game = PrototypeGame.Read(source.Manifest);
        var proposed = PrototypeGame.Read(proposal);
        var prior = game.Design;
        var edit = proposed.Design;
        var expected = directions ?? new([], []);
        var designChange = area switch
        {
            "Graphics and effects" => prior with
            {
                Accent = edit.Accent, ArtStyle = expected.ArtStyle ?? prior.ArtStyle,
                ScoreEffect = edit.ScoreEffect ?? prior.ScoreEffect ?? (prior.Mechanic is "sail" or "harvest" ? "ripples" : "sparks")
            },
            "Gameplay" => prior with
            {
                Pace = edit.Pace, Target = edit.Target, Twist = edit.Twist, Cues = edit.Cues,
                Power = edit.Power, Rules = edit.Rules
            },
            "Physics" => prior with { Physics = edit.Physics, FieldStrength = edit.FieldStrength ?? prior.FieldStrength },
            _ when prior.Mechanic == "expedition" => prior with
            {
                Challenges = edit.Challenges, Activities = edit.Activities, Features = edit.Features, Encounters = edit.Encounters,
                Surface = edit.Activities?.Any(activity => activity is "swim" or "sail") == true ? "water" : prior.Surface
            },
            _ => prior with { Challenges = edit.Challenges, Features = edit.Features }
        };
        var framed = area == "Graphics and effects"
            ? expected with { Graphics = true, VisualTarget = expected.VisualTarget is int minimum && minimum > game.VisualDetail ? minimum : null, Include = [], Avoid = [] }
            : expected with { ArtStyle = null, Weather = null, Include = [], Avoid = [], VisualTarget = game.VisualDetail };
        return ((proposed with { Design = designChange }).ToJson(), framed, game.Complexity);
    }
}
