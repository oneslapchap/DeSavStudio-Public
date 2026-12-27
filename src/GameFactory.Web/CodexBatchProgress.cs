namespace GameFactory.Web;

internal enum BuildStage { Queued, Preparing, SignIn, Generating, Validating, Modeling, Testing, Saving, Refining, Developing }

internal sealed record DevelopmentChange(string Area, IReadOnlyList<string> Changes);

internal sealed record CodexBatchProgress(string Activity, DateTimeOffset StartedAt, int Jobs,
    DateTimeOffset StageStartedAt, BuildStage Stage = BuildStage.Queued, int Saved = 0, int Floor = 0,
    DateTimeOffset? FinishedAt = null, bool Succeeded = false,
    int DesignSeconds = 180, int? DesignPercent = null, DateTimeOffset? ReportedAt = null,
    string? Recovery = null, int Rejected = 0, bool Refine = false,
    IReadOnlyList<QualityReport>? Reports = null, DateTimeOffset? DevelopmentDeadline = null,
    int DevelopmentEdits = 0, string? LatestCheckpoint = null,
    IReadOnlyList<DevelopmentChange>? Changes = null, IReadOnlyList<string>? Summary = null)
{
    internal TimeSpan Elapsed => (FinishedAt ?? DateTimeOffset.UtcNow) - StartedAt;

    internal bool UsingAiEstimate(DateTimeOffset now) => Stage == BuildStage.Generating &&
        ReportedAt is { } reported && now - reported <= TimeSpan.FromSeconds(90);

    // Design estimates cover just the design phase. Tests and saving must actually run.
    // Time alone cannot finish a step, and an approved repair must never wind the bar backwards.
    internal int Estimate(DateTimeOffset now)
    {
        if (Succeeded) return 100;
        if (DevelopmentDeadline is { } deadline)
            return Math.Clamp((int)(100 * ((FinishedAt ?? now) - StartedAt) / (deadline - StartedAt)), 1, 99);
        if (FinishedAt is not null || Stage == BuildStage.Refining) return Floor;
        var (start, ceiling, seconds) = Stage switch
        {
            BuildStage.Preparing => (4, 7, 15),
            BuildStage.SignIn => (8, 11, 5),
            BuildStage.Generating => (12, 73, DesignSeconds),
            BuildStage.Validating => (74, 76, 8),
            BuildStage.Modeling => (77, 80, 12),
            BuildStage.Testing => (81, 93, 30),
            BuildStage.Saving => (94, 99, 10),
            _ => (1, 3, 10)
        };
        var elapsed = Math.Max(0, Math.Floor((now - StageStartedAt).TotalSeconds / 15) * 15);
        var withinJob = start + (ceiling - start) * elapsed / (elapsed + seconds);
        if (DesignPercent is { } percent && Stage == BuildStage.Generating)
        {
            var reported = start + (ceiling - start) * percent / 100.0;
            withinJob = UsingAiEstimate(now) ? reported : Math.Max(reported, withinJob);
        }
        var value = (int)Math.Floor(((Saved + Rejected) * 100 + withinJob) / Jobs);
        if (Refine) value /= 4;
        return Math.Clamp(Math.Max(Floor, value), 1, 99);
    }

    internal static string Duration(TimeSpan value) => value <= TimeSpan.Zero ? "00:00:00" :
        (value.Days > 0 ? $"{value.Days}d " : "") + value.ToString(@"hh\:mm\:ss");
}

// A single dispatch gate serializes observations. Keep only timings from this
// Studio session, separated by the kind of work and insensitive to outliers.
internal sealed class DesignTimes
{
    private readonly Dictionary<string, Queue<int>> history = [];

    internal int Typical(string format) => history.TryGetValue(format, out var times) && times.Count >= 3
        ? times.Order().ElementAt(times.Count / 2) : 180;

    internal void Observe(string format, TimeSpan duration)
    {
        if (!history.TryGetValue(format, out var times)) history.Add(format, times = new());
        times.Enqueue(Math.Clamp((int)duration.TotalSeconds, 15, 7 * 86400));
        if (times.Count > 9) times.Dequeue();
    }
}

internal sealed class CodexBatchActivity(DateTimeOffset startedAt, int jobs, Action changed, TimeProvider? clock = null,
    bool refine = false, DateTimeOffset? developmentDeadline = null)
{
    private readonly object gate = new();
    private CodexBatchProgress state = new("Waiting for the scheduler to pick up the approved jobs.", startedAt, jobs, startedAt,
        Refine: refine, DevelopmentDeadline: developmentDeadline);
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    internal CodexBatchProgress Read() => Volatile.Read(ref state);

    internal void RecordDevelopment(string area, IReadOnlyList<string> changes)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null) return;
            Volatile.Write(ref state, state with
            {
                DevelopmentEdits = state.DevelopmentEdits + 1,
                Recovery = null,
                Changes = [new DevelopmentChange(area, changes), .. (state.Changes ?? []).Take(9)]
            });
        }
        changed();
    }

    internal void CompleteDevelopment(string versionId, string message, IReadOnlyList<string> summary)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null) return;
            Volatile.Write(ref state, state with
            {
                Activity = message, FinishedAt = time.GetUtcNow(), Saved = 1, Succeeded = true,
                LatestCheckpoint = versionId, Summary = summary, Recovery = null
            });
        }
        changed();
    }

    internal void SetDeadline(DateTimeOffset deadline)
    {
        lock (gate)
        {
            if (state.FinishedAt is null) Volatile.Write(ref state, state with { DevelopmentDeadline = deadline });
        }
        changed();
    }

    internal void ReportDesign(int percent, string activity)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null || state.Stage != BuildStage.Generating ||
                percent is < 1 or > 99 || percent <= state.DesignPercent) return;
            var now = time.GetUtcNow();
            Volatile.Write(ref state, state with
            {
                Activity = activity, DesignPercent = percent, ReportedAt = now, Floor = state.Estimate(now)
            });
        }
        changed();
    }

    internal void Refining(int percent, string activity, QualityReport? result = null)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null || state.Stage != BuildStage.Refining) return;
            Volatile.Write(ref state, state with
            {
                Activity = activity, Floor = Math.Max(state.Floor, 25 + Math.Clamp(percent, 0, 100) * 74 / 100),
                Reports = result is null ? state.Reports : [.. state.Reports ?? [], result]
            });
        }
        changed();
    }

    internal void NoteRecovery(string message)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null) return;
            Volatile.Write(ref state, state with { Recovery = message });
        }
        changed();
    }

    internal void Update(string activity, BuildStage? stage = null, bool finished = false, bool saved = false,
        int designSeconds = 180, bool rejected = false)
    {
        lock (gate)
        {
            if (state.FinishedAt is not null) return;
            var now = time.GetUtcNow();
            var next = stage ?? state.Stage;
            var completed = state.Saved + (saved ? 1 : 0);
            Volatile.Write(ref state, state with
            {
                Activity = activity,
                Stage = next,
                DesignSeconds = Math.Max(1, designSeconds),
                DesignPercent = null,
                ReportedAt = null,
                StageStartedAt = next == state.Stage && !saved && !rejected ? state.StageStartedAt : now,
                Saved = completed,
                Rejected = state.Rejected + (rejected ? 1 : 0),
                Floor = state.Estimate(now),
                FinishedAt = finished ? now : null,
                Succeeded = finished && completed == state.Jobs
            });
        }
        changed();
    }
}
