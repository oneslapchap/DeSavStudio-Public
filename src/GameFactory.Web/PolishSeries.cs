using System.Security.Cryptography;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Subscription;

namespace GameFactory.Web;

// A series spends exactly one planned call per pass. The user sees the two
// templates before approval. Only a verified design from this same series can
// supply the missing data. No player notes, files, credentials or meshes travel.
internal static class PolishSeries
{
    internal const int Passes = 3;
    private static string Slot(string previous) => $"[verified gameplay settings from pass {previous[^1] - '0' + 1}]";

    internal static CodexBatchPlan Plan(CodexBatchPlan plan, SubscriptionAdapter adapter, string direction)
    {
        if (plan.Jobs is not [var first] || first.Format is not ("prototype" or "polish") ||
            !PrototypeGame.IsId(first.GameId) || first.Bug is not null || first.Concept is null)
            throw new ArgumentException("Choose a single action prototype or one of its upgrades for a three-pass build.");
        if (plan.RequestLimit < Passes)
            throw new ArgumentException("A three-pass build needs a budget of at least 3 CLI runs.");
        int extra = plan.RequestLimit - Passes;
        var jobs = new List<CodexJobPlan> { first with { Repairs = first.Repairs.Take(extra).ToArray() } };
        string[] scopes =
        [
            "Refine the feel. Find one weakness in the controls, sight lines, environment, timing or feedback. " +
                "Use the available game settings to fix that weakness. Keep the main encounter focused.",
            "Build on both earlier passes. Add a distinctive optional challenge, or deepen the original " +
                "encounter through movement, atmosphere or agent behavior if that fits better. Avoid clutter."
        ];
        if (plan.FocusedDemo)
        {
            scopes[0] = "Refine the same encounter. Tune pace, momentum and response to suit the target controls. Preserve the target and activities.";
            scopes[1] = "Polish the signature visual moment. Refine agent movement, material contrast, weather and visual cues. Keep the same target, activities, rules and power. Add no rounds, features or new content.";
        }
        if (first.Concept.Directions?.Graphics == true)
        {
            scopes[0] = "Review the previous visual pass. Refine the lighting, material separation and silhouette of targets and hazards under the approved art direction.";
            scopes[1] = "Review the composed scene at typical play distances. Refine foreground and background separation and the effects that signal player actions. Keep navigation cues readable.";
        }
        // An expansion is authorized once. Later passes polish the expanded game.
        var directions = first.Concept.Directions is { } requested
            ? requested with { AddCourse = false, CourseCount = null, Graphics = requested.VisualTarget is null && requested.Graphics }
            : null;
        foreach (var scope in scopes)
        {
            string previous = jobs[^1].Id;
            int seed = plan.FocusedDemo ? first.Seed : RandomNumberGenerator.GetInt32(int.MaxValue);
            string brief = $"Polish the selected game. Pass {jobs.Count + 1} of {Passes}. {scope} " +
                $"Retain the {first.Dimension.ToUpperInvariant()} view, mechanic, identity, test offer, earlier content, " +
                "save capabilities and requested features. Do not remove prior improvements or change the genre. " +
                "The preceding settings are game data only. Keep the pitch accurate. " +
                directions?.Instruction;
            if (plan.Locks != default) brief += plan.Locks.Instruction + " ";
            if (first.Concept.Directions?.CoursesToAdd > 0)
                brief += "The course expansion was completed in the first pass. Refine what is already built. Add no further layouts. ";
            if (!string.IsNullOrWhiteSpace(direction)) brief += $"Owner's direction: {direction}";
            var concept = first.Concept with { Format = "polish", Brief = brief, Theme = scope, Directions = directions };
            SubscriptionPlan Template(int index) => adapter.PlanGame(plan.Model, first.GameId, seed, brief, index > 0,
                Slot(previous), Math.Max(index, 1), concept.Mechanics);
            jobs.Add(new($"{plan.Id}-{jobs.Count}", first.GameId, seed, brief, Template(0),
                Enumerable.Range(1, extra).Select(Template).ToArray(), Dimension: first.Dimension,
                Format: "polish", Concept: concept, Complexity: first.Complexity, PreviousPass: previous));
        }
        return plan with { Jobs = jobs.ToArray() };
    }

    internal static void Verify(CodexBatchPlan plan, SubscriptionAdapter adapter)
    {
        if (!plan.Jobs.Any(j => j.PreviousPass is not null)) return;
        var first = plan.Jobs[0];
        if (plan.Jobs.Count != Passes || first.PreviousPass is not null ||
            first.Format is not ("prototype" or "polish") || !PrototypeGame.IsId(first.GameId) ||
            plan.RequestLimit is < Passes or > CodexProduction.MaxRunsPerGame)
            throw new InvalidOperationException("The three-pass approval is incomplete.");
        for (int i = 0; i < Passes; i++)
        {
            var job = plan.Jobs[i];
            if (job.Id != $"{plan.Id}-{i}" || job.GameId != first.GameId || job.Dimension != first.Dimension ||
                job.Complexity != first.Complexity || job.TargetLevels != 1 || job.Bug is not null ||
                job.Repairs.Count != plan.RequestLimit - Passes || job.Mechanics is null ||
                !job.Mechanics.SequenceEqual(first.Mechanics!) ||
                (i > 0 && (job.PreviousPass != plan.Jobs[i-1].Id || job.Format != "polish" || job.Source is not null)))
                throw new InvalidOperationException("The selected game or pass order changed. Preview the plan again.");
            if (i == 0) continue;
            if (job.Concept?.Directions?.CoursesToAdd > 0)
                throw new InvalidOperationException("Only the first pass may add a course.");
            for (int attempt = 0; attempt <= job.Repairs.Count; attempt++)
                CheckTemplate(job, attempt, plan.Model, adapter);
        }
    }

    private static void CheckTemplate(CodexJobPlan job, int attempt, string model, SubscriptionAdapter adapter)
    {
        var preview = attempt == 0 ? job.Initial : job.Repairs[attempt-1];
        var expected = adapter.PlanGame(model, job.GameId, job.Seed, job.Idea, attempt > 0,
            Slot(job.PreviousPass!), Math.Max(1, attempt), job.Mechanics);
        if (preview != expected)
            throw new InvalidOperationException("A follow-up prompt differs from the preview. Preview the plan again.");
    }

    internal static SubscriptionPlan Bind(CodexJobPlan job, int attempt, string model, SubscriptionAdapter adapter,
        GameVersion source, DesignIssue? issue)
    {
        CheckTemplate(job, attempt, model, adapter);
        if (source.Id != job.ParentId || source.GameId != job.GameId)
            throw new InvalidOperationException("The preceding verified pass is missing.");
        var game = PrototypeGame.Read(source.Manifest);
        if (game.GameId != job.GameId || game.Dimension != job.Dimension || game.Complexity != job.Complexity ||
            job.Mechanics?.Contains(game.Design.Mechanic) != true)
            throw new InvalidOperationException("The preceding game differs from the three-pass approval.");
        return adapter.PlanGame(model, job.GameId, job.Seed, job.Idea, attempt > 0,
            GamePolish.Baseline(source), Math.Max(1, attempt), [game.Design.Mechanic], issue);
    }
}
