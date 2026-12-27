using System.Text.Json;
using System.Text.Json.Serialization;
using GameFactory.Core;

namespace GameFactory.Production;

public sealed class ProductionQueue
{
    private const int AttemptLimit = 4;
    private const int ConsecutiveErrorLimit = 3;
    private const int MaximumJobs = 512;
    private const int MaximumManifestBytes = 16_384;
    private const int MaximumBatchJobs = 10;
    private static readonly TimeSpan DefaultBatchDuration = TimeSpan.FromHours(8);
    private static readonly TimeSpan MaximumAttemptDuration = TimeSpan.FromDays(7);
    private readonly string _directory;
    private readonly string _statePath;
    private readonly TimeProvider _clock;
    private readonly IProductionGenerator _generator;
    private readonly TimeSpan _maximumAttemptTimeout;
    private Guid _session;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public ProductionQueue(string directory, IProductionGenerator? generator = null, TimeProvider? clock = null,
        TimeSpan? maximumAttemptTimeout = null)
    {
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
        _statePath = Path.Combine(_directory, "queue.json");
        _generator = generator ?? new LocalGenerator();
        _clock = clock ?? TimeProvider.System;
        _maximumAttemptTimeout = maximumAttemptTimeout ?? TimeSpan.FromSeconds(30);
        if (_maximumAttemptTimeout <= TimeSpan.Zero || _maximumAttemptTimeout > MaximumAttemptDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumAttemptTimeout));
        }
    }

    public Task<ProductionJob> EnqueueAsync(string id, string gameId, int seed, bool approved = false)
    {
        ValidateId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        if (!ArcadeSpecs.Titles.Contains(gameId, StringComparer.Ordinal) &&
            !((OriginalGame.IsId(gameId) || PrototypeGame.IsId(gameId)) && _generator is not LocalGenerator))
        {
            throw new ArgumentException("Select a trusted game template.", nameof(gameId));
        }

        return ChangeAsync(state =>
        {
            var existing = state.Jobs.FirstOrDefault(job => job.Id == id);
            if (existing is not null)
            {
                if (existing.GameId != gameId || existing.Seed != seed)
                {
                    throw new InvalidOperationException("The job ID already identifies different input.");
                }
                return (state, existing);
            }
            if (state.Jobs.Count >= MaximumJobs)
            {
                throw new InvalidOperationException("The local queue has reached its record limit.");
            }
            var job = new ProductionJob(id, gameId, seed, approved);
            return (state with { Jobs = [.. state.Jobs, job] }, job);
        });
    }

    public Task<ProductionJob> ApproveAsync(string id) => ChangeAsync(state =>
    {
        var job = Find(state, id);
        return Replace(state, job with { Approved = true });
    });

    public Task<ProductionJob> RecordRatingAsync(string id, int rating)
    {
        if (rating is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(rating));
        }

        return ChangeAsync(state =>
        {
            var job = Find(state, id);
            if (job.Status != ProductionJobStatus.Completed)
            {
                throw new InvalidOperationException("Complete the game before rating it.");
            }
            return Replace(state, job with { Rating = rating });
        });
    }

    public Task<ProductionSnapshot> StopAsync() => ChangeAsync(state =>
    {
        var stopped = Pause(state, "Stopped by the owner.");
        return (stopped, Snapshot(stopped));
    });

    public Task<ProductionSnapshot> ResumeAsync(ProductionMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return ChangeAsync(state =>
        {
            EnsureNoActiveBatch(state);
            if (mode == ProductionMode.SemiAutonomous && NeedsRating(state))
            {
                var paused = Pause(state, "Rate the completed prototype before resuming.");
                return (paused, Snapshot(paused));
            }

            var resumed = Resume(state, mode, batch: null);
            return (resumed, Snapshot(resumed));
        });
    }

    public Task<ProductionSnapshot> StartBatchAsync(ProductionMode mode, DateTimeOffset deadline, int maximumJobs,
        bool pauseOnBattery)
    {
        if (mode is not (ProductionMode.Autonomous or ProductionMode.Overnight))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Choose Autonomous or Overnight for a local batch.");
        }
        if (maximumJobs is < 1 or > MaximumBatchJobs)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumJobs), "Choose between 1 and 10 local jobs.");
        }

        return ChangeAsync(state =>
        {
            EnsureNoActiveBatch(state);
            var duration = deadline - _clock.GetUtcNow();
            // Only a generator explicitly configured for long attempts may use a longer batch.
            var maximum = _maximumAttemptTimeout > DefaultBatchDuration ? _maximumAttemptTimeout : DefaultBatchDuration;
            if (duration <= TimeSpan.Zero || duration > maximum)
            {
                throw new ArgumentOutOfRangeException(nameof(deadline), $"Choose an unexpired deadline within {maximum.TotalHours:0.##} hours.");
            }

            var resumed = Resume(state, mode, new ProductionBatch(deadline, maximumJobs, pauseOnBattery));
            return (resumed, Snapshot(resumed));
        });
    }

    public Task<ProductionSnapshot> SnapshotAsync() => ChangeAsync(state => (state, Snapshot(state)));

    public async Task<ProductionStepResult> StepAsync(ProductionStepContext? context = null, CancellationToken ct = default,
        bool batchOnly = false, ProductionBatch? expectedBatch = null, bool manualOnly = false)
    {
        context ??= new ProductionStepContext();
        var timeout = context.AttemptTimeout ?? TimeSpan.FromSeconds(15);
        if (timeout <= TimeSpan.Zero || timeout > _maximumAttemptTimeout || context.MaximumOvernightJobs is < 1 or > 10)
        {
            throw new ArgumentException("The step limits are outside the allowed range.", nameof(context));
        }

        using var stepGate = TryLock(Path.Combine(_directory, "step.lock"));
        if (stepGate is null)
        {
            return Result(ProductionStepStatus.Busy, "Another local step is running.");
        }

        var prepared = await ChangeAsync(state => Prepare(state, context, batchOnly, expectedBatch, manualOnly), ct);
        if (prepared.Result is not null)
        {
            return prepared.Result;
        }

        var job = prepared.Job!;
        string? candidate = null;
        string? error = null;
        DesignRejectedException? rejected = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (prepared.Deadline is { } deadline)
        {
            var remaining = deadline - _clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return await ChangeAsync(state => Finish(state, prepared, context, null, null, interrupted: false));
            }
            timeout = remaining < timeout ? remaining : timeout;
        }
        limit.CancelAfter(timeout);
        try
        {
            candidate = await _generator.GenerateAsync(job, limit.Token).WaitAsync(limit.Token);
            candidate = ValidateCandidate(job, candidate);
        }
        catch (DesignRejectedException rejection)
        {
            rejected = rejection;
            error = rejection.Message;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            error = ct.IsCancellationRequested ? "Local generation was interrupted." : "Local generation timed out.";
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
        {
            error = "Local generation failed or produced an invalid manifest.";
        }

        return await ChangeAsync(state => Finish(state, prepared, context, candidate, error,
            ct.IsCancellationRequested || (rejected is not null && limit.IsCancellationRequested), rejected));
    }

    private (QueueState, PreparedStep) Prepare(QueueState state, ProductionStepContext context, bool batchOnly,
        ProductionBatch? expectedBatch, bool manualOnly)
    {
        if (!IsResumed(state))
        {
            var status = state.Mode == ProductionMode.SemiAutonomous && NeedsRating(state)
                ? ProductionStepStatus.AwaitingRating : ProductionStepStatus.Paused;
            return (state, new(Result(status, state.PauseReason ?? "Resume this local session first.")));
        }
        if (manualOnly && state.Batch is not null)
        {
            return (state, new(Result(ProductionStepStatus.Paused, "A local batch is already active.")));
        }
        if ((batchOnly && state.Batch is null) || (expectedBatch is not null && state.Batch != expectedBatch))
        {
            return (state, new(Result(ProductionStepStatus.Paused, "This local batch is no longer active.")));
        }
        if (LimitReason(state, context) is { } reason)
        {
            return (Pause(state, reason), new(Result(ProductionStepStatus.Paused, reason)));
        }

        var pending = state.Jobs.FirstOrDefault(job => job.Status == ProductionJobStatus.Running)
            ?? state.Jobs.FirstOrDefault(job => job.Status == ProductionJobStatus.Pending && IsEligible(state.Mode, job));
        if (pending is null)
        {
            if (state.Batch is not null)
            {
                const string emptyReason = "The local batch has no remaining jobs.";
                return (Pause(state, emptyReason), new(Result(ProductionStepStatus.Empty, emptyReason)));
            }
            return state.Jobs.Any(job => job.Status == ProductionJobStatus.Pending)
                ? (state, new(Result(ProductionStepStatus.AwaitingApproval, "Approve a queued job first.")))
                : (state, new(Result(ProductionStepStatus.Empty, "No local jobs are queued.")));
        }

        var artifact = ArtifactPath(pending);
        if (File.Exists(artifact))
        {
            try
            {
                _ = ValidateCandidate(pending, ReadArtifact(artifact));
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                const string recoveryError = "The existing recovery artifact failed validation and needs review.";
                var invalid = pending with { Status = ProductionJobStatus.Failed, LastError = recoveryError };
                return (Pause(Replace(state, invalid).State, recoveryError),
                    new(Result(ProductionStepStatus.Failed, recoveryError, invalid)));
            }
            var completed = Complete(state, pending, artifact);
            return (completed.State, new(Result(ProductionStepStatus.Completed, "Recovered the existing artifact.", completed.Job)));
        }
        if (!IsEligible(state.Mode, pending))
        {
            return (state, new(Result(ProductionStepStatus.AwaitingApproval, "Approve the interrupted job before retrying it.", pending)));
        }
        if (pending.Attempts >= AttemptLimit)
        {
            var failed = Fail(state, pending, "Interrupted at the retry limit.");
            return (Pause(failed.State, failed.Job.LastError!), new(Result(ProductionStepStatus.Failed, failed.Job.LastError!, failed.Job)));
        }

        var running = pending with { Status = ProductionJobStatus.Running, Attempts = pending.Attempts + 1 };
        return (Replace(state, running).State, new(null, running, state.Session, Deadline(state, context)));
    }

    private (QueueState, ProductionStepResult) Finish(QueueState state, PreparedStep prepared, ProductionStepContext context,
        string? manifest, string? error, bool interrupted, DesignRejectedException? rejected = null)
    {
        var job = Find(state, prepared.Job!.Id);
        var policyReason = LimitReason(state, context);
        if (interrupted || !IsResumed(state) || state.Session != prepared.Session || policyReason is not null)
        {
            var pending = job with { Status = ProductionJobStatus.Pending, LastError = interrupted ? error : job.LastError };
            var updated = Replace(state, pending).State;
            var reason = state.PauseReason ?? policyReason ?? "The active step ended before publication.";
            if (interrupted || state.Session == prepared.Session || !IsResumed(state))
            {
                updated = Pause(updated, reason);
            }
            return (updated, Result(ProductionStepStatus.Paused, reason, pending));
        }

        if (rejected is not null)
        {
            var terminal = job with { Status = ProductionJobStatus.Failed, LastError = error };
            var updated = Replace(state, terminal).State with { SessionCompletions = state.SessionCompletions + 1 };
            var next = rejected.BlocksFollowing ? Pause(updated, "A later pass needs the missing verified version.")
                : PauseAtBatchLimit(updated);
            return (next, Result(ProductionStepStatus.Rejected, rejected.Message, terminal));
        }

        if (manifest is null || error is not null)
        {
            var failed = Fail(state, job, error ?? "Local generation did not return a manifest.");
            var next = failed.State.ConsecutiveErrors >= ConsecutiveErrorLimit
                ? Pause(failed.State, "Repeated errors stopped the queue.") : PauseAtBatchLimit(failed.State);
            var status = failed.Job.Status == ProductionJobStatus.Failed ? ProductionStepStatus.Failed : ProductionStepStatus.Retry;
            return (next, Result(status, failed.Job.LastError!, failed.Job));
        }

        string artifact = ArtifactPath(job);
        Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
        AtomicWrite(artifact, manifest, overwrite: false);
        var completed = Complete(state, job, artifact);
        return (completed.State, Result(ProductionStepStatus.Completed, "Local mock artifact verified.", completed.Job));
    }

    private string? LimitReason(QueueState state, ProductionStepContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.PauseReason))
        {
            return context.PauseReason;
        }
        if (state.Batch is { } batch)
        {
            if (_clock.GetUtcNow() >= batch.Deadline)
            {
                return "The local batch deadline was reached.";
            }
            return state.SessionCompletions >= batch.MaximumJobs ? "The local batch job limit was reached." : null;
        }
        if (state.Mode != ProductionMode.Overnight)
        {
            return null;
        }
        if (context.OvernightDeadline is not { } deadline || _clock.GetUtcNow() >= deadline)
        {
            return "The overnight mode requires an unexpired deadline.";
        }
        return state.SessionCompletions >= context.MaximumOvernightJobs ? "The overnight job limit was reached." : null;
    }

    private static (QueueState State, ProductionJob Job) Complete(QueueState state, ProductionJob job, string artifact)
    {
        var completed = job with { Status = ProductionJobStatus.Completed, ArtifactPath = artifact, LastError = null };
        var updated = Replace(state, completed).State with { ConsecutiveErrors = 0, SessionCompletions = state.SessionCompletions + 1 };
        return (state.Mode == ProductionMode.SemiAutonomous
            ? Pause(updated with { AwaitingRatingJob = completed.Id }, "Rate the completed prototype.") : PauseAtBatchLimit(updated), completed);
    }

    private static (QueueState State, ProductionJob Job) Fail(QueueState state, ProductionJob job, string error)
    {
        var failed = job with { Status = job.Attempts >= AttemptLimit ? ProductionJobStatus.Failed : ProductionJobStatus.Pending, LastError = error };
        return (Replace(state, failed).State with
        {
            ConsecutiveErrors = state.ConsecutiveErrors + 1,
            SessionCompletions = state.SessionCompletions +
                (state.Batch is not null && failed.Status == ProductionJobStatus.Failed ? 1 : 0)
        }, failed);
    }

    private static DateTimeOffset? Deadline(QueueState state, ProductionStepContext context) =>
        state.Batch?.Deadline ?? (state.Mode == ProductionMode.Overnight ? context.OvernightDeadline : null);

    private static QueueState PauseAtBatchLimit(QueueState state) =>
        state.Batch is { } batch && state.SessionCompletions >= batch.MaximumJobs
            ? Pause(state, "The local batch job limit was reached.")
            : state;

    private QueueState Resume(QueueState state, ProductionMode mode, ProductionBatch? batch)
    {
        _session = Guid.NewGuid();
        return state with
        {
            Mode = mode, Paused = false, Session = _session, ConsecutiveErrors = 0,
            SessionCompletions = 0, PauseReason = null, Batch = batch
        };
    }

    private void EnsureNoActiveBatch(QueueState state)
    {
        if (state.Batch is not null && IsResumed(state))
        {
            throw new InvalidOperationException("Stop the active local batch before starting another production session.");
        }
    }

    private async Task<T> ChangeAsync<T>(Func<QueueState, (QueueState State, T Output)> operation, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        FileStream? gate;
        while ((gate = TryLock(Path.Combine(_directory, "state.lock"))) is null)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
        using (gate)
        {
            ct.ThrowIfCancellationRequested();
            var stored = File.Exists(_statePath)
                ? JsonSerializer.Deserialize<QueueState>(File.ReadAllText(_statePath), JsonOptions)
                    ?? throw new InvalidDataException("The production queue could not be read.")
                : new QueueState();
            var needsMigration = stored.Jobs.Any(job =>
                job.ArtifactPath is not null && job.ArtifactPath != RelativeArtifactPath(job));
            var state = MapArtifactPaths(stored, ArtifactPath);
            var changed = operation(state);
            if (needsMigration || !ReferenceEquals(changed.State, state))
            {
                var portable = MapArtifactPaths(changed.State, RelativeArtifactPath);
                AtomicWrite(_statePath, JsonSerializer.Serialize(portable, JsonOptions), overwrite: true);
            }
            return changed.Output;
        }
    }

    private static FileStream? TryLock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void AtomicWrite(string path, string value, bool overwrite)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream, leaveOpen: true);
                writer.Write(value);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string ReadArtifact(string path)
    {
        if (new FileInfo(path).Length > MaximumManifestBytes)
        {
            throw new InvalidDataException("A recovery artifact exceeds the manifest limit.");
        }
        return File.ReadAllText(path);
    }

    private static string ValidateCandidate(ProductionJob job, string candidate)
    {
        var verified = ArcadeSpecs.Validate(candidate);
        using var document = JsonDocument.Parse(verified.Json);
        if (verified.GameId != job.GameId || document.RootElement.GetProperty("seed").GetInt32() != job.Seed)
        {
            throw new InvalidDataException("The candidate does not match the queued game and seed.");
        }
        return verified.Json;
    }

    private static QueueState MapArtifactPaths(QueueState state, Func<ProductionJob, string> pathForJob) =>
        state with
        {
            Jobs = state.Jobs.Select(job => job.ArtifactPath is null
                ? job : job with { ArtifactPath = pathForJob(job) }).ToList()
        };

    private string ArtifactPath(ProductionJob job) => Path.GetFullPath(RelativeArtifactPath(job), _directory);

    private static string RelativeArtifactPath(ProductionJob job)
    {
        ValidateId(job.Id);
        return $"artifacts/{job.Id}.json";
    }

    private static void ValidateId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 80 || id.Any(character =>
            character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
        {
            throw new ArgumentException("Use a lowercase local job identifier.", nameof(id));
        }
    }

    private static ProductionJob Find(QueueState state, string id) =>
        state.Jobs.FirstOrDefault(job => job.Id == id) ?? throw new KeyNotFoundException("The local job was not found.");

    private static (QueueState State, ProductionJob Job) Replace(QueueState state, ProductionJob job) =>
        (state with { Jobs = state.Jobs.Select(existing => existing.Id == job.Id ? job : existing).ToList() }, job);

    private bool IsResumed(QueueState state) => !state.Paused && _session != Guid.Empty && state.Session == _session;

    private ProductionSnapshot Snapshot(QueueState state) =>
        new(state.Mode, !IsResumed(state), state.Jobs.ToArray(), state.ConsecutiveErrors,
            state.PauseReason ?? (IsResumed(state) ? null : "Resume this local session first."), state.Batch);

    private static QueueState Pause(QueueState state, string reason) =>
        state with { Paused = true, PauseReason = reason };

    private static bool NeedsRating(QueueState state) =>
        state.AwaitingRatingJob is { } id && Find(state, id).Rating is null;

    private static bool IsEligible(ProductionMode mode, ProductionJob job) =>
        mode is not (ProductionMode.Manual or ProductionMode.Assisted) || job.Approved;

    private static ProductionStepResult Result(ProductionStepStatus status, string reason, ProductionJob? job = null) =>
        new(status, job, reason);

    private sealed record QueueState
    {
        public ProductionMode Mode { get; init; }
        public bool Paused { get; init; } = true;
        public Guid Session { get; init; }
        public int ConsecutiveErrors { get; init; }
        public int SessionCompletions { get; init; }
        public string? PauseReason { get; init; }
        public string? AwaitingRatingJob { get; init; }
        public ProductionBatch? Batch { get; init; }
        public List<ProductionJob> Jobs { get; init; } = [];
    }

    private sealed record PreparedStep(ProductionStepResult? Result, ProductionJob? Job = null, Guid Session = default,
        DateTimeOffset? Deadline = null);

    private sealed class LocalGenerator : IProductionGenerator
    {
        public Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(ArcadeSpecs.Generate(job.GameId, job.Seed));
        }
    }
}
