namespace GameFactory.Production;

public enum ProductionMode { Manual, Assisted, SemiAutonomous, Autonomous, Overnight }

public enum ProductionJobStatus { Pending, Running, Completed, Failed }

public enum ProductionStepStatus { Completed, Retry, Failed, Paused, AwaitingApproval, AwaitingRating, Busy, Empty, Rejected }

// A generator with its own single-use dispatch receipts has already exhausted
// the approved repairs. This job is terminal, even when other jobs can run.
public sealed class DesignRejectedException(bool blocksFollowing)
    : Exception("No verified design after the approved attempts.")
{
    public bool BlocksFollowing { get; } = blocksFollowing;
}

public sealed record ProductionJob(string Id, string GameId, int Seed, bool Approved,
    ProductionJobStatus Status = ProductionJobStatus.Pending, int Attempts = 0, string? ArtifactPath = null,
    string? LastError = null, int? Rating = null);

public sealed record ProductionBatch(DateTimeOffset Deadline, int MaximumJobs, bool PauseOnBattery);

public sealed record ProductionSnapshot(ProductionMode Mode, bool Paused, IReadOnlyList<ProductionJob> Jobs,
    int ConsecutiveErrors, string? PauseReason, ProductionBatch? Batch = null);

public sealed record ProductionStepContext(DateTimeOffset? OvernightDeadline = null, int MaximumOvernightJobs = 3,
    string? PauseReason = null, TimeSpan? AttemptTimeout = null);

public sealed record ProductionStepResult(ProductionStepStatus Status, ProductionJob? Job, string Reason);

public interface IProductionGenerator
{
    Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken);
}
