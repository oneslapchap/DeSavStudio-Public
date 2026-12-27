using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Production;

if (args is ["crash-fixture", var fixture])
{
    var childQueue = new ProductionQueue(fixture, new ArtifactBeforeExit(fixture));
    await childQueue.StartBatchAsync(ProductionMode.Autonomous, DateTimeOffset.UtcNow.AddMinutes(2), 1, true);
    await childQueue.StepAsync(new ProductionStepContext(AttemptTimeout: TimeSpan.FromSeconds(30)), batchOnly: true);
    return 1;
}

var workspace = Directory.CreateTempSubdirectory("desav-production-tests-");
try
{
    var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    foreach (var mode in Enum.GetValues<ProductionMode>())
    {
        var clock = new TestClock(now);
        var queue = new ProductionQueue(DirectoryFor(mode.ToString()), clock: clock);
        await queue.EnqueueAsync("first", "lantern-orchard", 42);
        Check((await queue.StepAsync()).Status == ProductionStepStatus.Paused, $"{mode} begins paused");
        await queue.ResumeAsync(mode);
        var context = new ProductionStepContext(now.AddHours(1), MaximumOvernightJobs: 1);
        if (mode is ProductionMode.Manual or ProductionMode.Assisted)
        {
            Check((await queue.StepAsync(context)).Status == ProductionStepStatus.AwaitingApproval, $"{mode} requires selection");
            await queue.ApproveAsync("first");
        }
        var result = await queue.StepAsync(context);
        Check(result is { Status: ProductionStepStatus.Completed, Job.ArtifactPath: not null } &&
            ArcadeSpecs.Validate(File.ReadAllText(result.Job.ArtifactPath)).GameId == "lantern-orchard", $"{mode} local manifest");
        if (mode == ProductionMode.SemiAutonomous)
        {
            await queue.ResumeAsync(mode);
            Check((await queue.StepAsync(context)).Status == ProductionStepStatus.AwaitingRating, "semi-autonomous ratings gate");
            await queue.RecordRatingAsync("first", 8);
            Check(!(await queue.ResumeAsync(mode)).Paused, "semi-autonomous resumes after rating");
        }
        if (mode == ProductionMode.Overnight)
        {
            await queue.EnqueueAsync("second", "tidal-post", 43);
            Check((await queue.StepAsync(context)).Status == ProductionStepStatus.Paused, "overnight job limit");
            await queue.ResumeAsync(mode);
            clock.Now = now.AddHours(1);
            Check((await queue.StepAsync(context)).Status == ProductionStepStatus.Paused, "overnight deadline");
        }
    }

    var stoppedDirectory = DirectoryFor("stop");
    var slow = new DelayedProducer();
    var interruptedQueue = new ProductionQueue(stoppedDirectory, slow);
    await interruptedQueue.EnqueueAsync("interrupted", "clockwork-rain", 19);
    await interruptedQueue.StartBatchAsync(ProductionMode.Autonomous, DateTimeOffset.UtcNow.AddMinutes(2), 1, true);
    var interruptedStep = interruptedQueue.StepAsync(batchOnly: true);
    await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check((await new ProductionQueue(stoppedDirectory).StepAsync()).Status == ProductionStepStatus.Busy, "single step lease");
    await interruptedQueue.StopAsync();
    slow.Release.TrySetResult();
    Check((await interruptedStep).Status == ProductionStepStatus.Paused, "stop leaves in-flight artifact unpublished");
    var restarted = new ProductionQueue(stoppedDirectory);
    Check((await restarted.StepAsync()).Status == ProductionStepStatus.Paused && (await restarted.SnapshotAsync()).Jobs.Count == 1,
        "new process/session requires explicit resume with one record");
    await restarted.ResumeAsync(ProductionMode.Autonomous);
    Check((await restarted.StepAsync(batchOnly: true)).Status == ProductionStepStatus.Paused,
        "scheduler cannot dispatch after a manual resume");
    var resumed = await restarted.StepAsync();
    Check(resumed is { Status: ProductionStepStatus.Completed, Job.Attempts: 2 } &&
        Directory.GetFiles(Path.Combine(stoppedDirectory, "artifacts"), "*.json").Length == 1, "resumed work yields one artifact");
    await restarted.EnqueueAsync("interrupted", "clockwork-rain", 19);
    Check((await restarted.SnapshotAsync()).Jobs.Count == 1, "same id and input are idempotent");

    await restarted.RecordRatingAsync("interrupted", 9);
    var stoppedStatePath = Path.Combine(stoppedDirectory, "queue.json");
    const string portableArtifact = "artifacts/interrupted.json";
    var stored = JsonNode.Parse(await File.ReadAllTextAsync(stoppedStatePath))!;
    Check(stored["Jobs"]![0]!["ArtifactPath"]!.GetValue<string>() == portableArtifact,
        "new queue state stores a portable artifact path");
    stored["Jobs"]![0]!["ArtifactPath"] = resumed.Job!.ArtifactPath;
    await File.WriteAllTextAsync(stoppedStatePath, stored.ToJsonString());

    var relocatedDirectory = Path.Combine(workspace.FullName, "relocated");
    Directory.Move(stoppedDirectory, relocatedDirectory);
    var relocated = await new ProductionQueue(relocatedDirectory).SnapshotAsync();
    var relocatedArtifact = Path.Combine(relocatedDirectory, "artifacts", "interrupted.json");
    Check(relocated is { Paused: true } &&
        relocated.Jobs.Single() is { Status: ProductionJobStatus.Completed, Rating: 9 } relocatedJob &&
        relocatedJob.ArtifactPath == relocatedArtifact &&
        ArcadeSpecs.Validate(File.ReadAllText(relocatedArtifact)).GameId == "clockwork-rain",
        "a moved legacy queue loads artifact and rating from its new root without resuming");
    var migrated = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(relocatedDirectory, "queue.json")))!;
    Check(migrated["Jobs"]![0]!["ArtifactPath"]!.GetValue<string>() == portableArtifact,
        "reading a legacy queue durably migrates the artifact path");

    var crashDirectory = DirectoryFor("process-crash");
    var crashQueue = new ProductionQueue(crashDirectory);
    await crashQueue.EnqueueAsync("incomplete", "tidal-post", 77);
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
    {
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    }
    start.ArgumentList.Add("crash-fixture");
    start.ArgumentList.Add(crashDirectory);
    using (var child = Process.Start(start)!)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            while (!File.Exists(Path.Combine(crashDirectory, "published.fixture")) && !child.HasExited && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(20);
            }
            Check(!child.HasExited && File.Exists(Path.Combine(crashDirectory, "published.fixture")), "child reached post-artifact interruption point");
            child.Kill(entireProcessTree: true);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
            await child.WaitForExitAsync();
        }
        Check(child.ExitCode != 0, "fixture process terminated");
    }

    var crashRestart = new ProductionQueue(crashDirectory, new FailingProducer());
    var crashedBatch = await crashRestart.SnapshotAsync();
    Check(crashedBatch.Jobs.Single().Status == ProductionJobStatus.Running &&
        crashedBatch is { Paused: true, Batch: { MaximumJobs: 1, PauseOnBattery: true } }, "persisted interrupted batch remains paused");
    Check((await crashRestart.StepAsync(batchOnly: true)).Status == ProductionStepStatus.Paused,
        "crash recovery requires explicit authorization");
    await crashRestart.EnqueueAsync("next", "tidal-post", 78);
    await crashRestart.StartBatchAsync(ProductionMode.Autonomous, DateTimeOffset.UtcNow.AddMinutes(2), 1, false);
    var recovered = await crashRestart.StepAsync(batchOnly: true);
    Check(recovered is { Status: ProductionStepStatus.Completed, Job.Attempts: 1 } &&
        Directory.GetFiles(Path.Combine(crashDirectory, "artifacts"), "*.json").Length == 1, "existing artifact reconciled without a second attempt");
    Check((await crashRestart.StepAsync()).Status == ProductionStepStatus.Paused &&
        (await crashRestart.SnapshotAsync()).Jobs.Single(job => job.Id == "next").Attempts == 0,
        "recovered work counts toward cap and a manual step cannot overrun it");

    var batchClock = new TestClock(now);
    var batchQueue = new ProductionQueue(DirectoryFor("bounded"), clock: batchClock);
    var originalBatch = await batchQueue.StartBatchAsync(ProductionMode.Overnight, now.AddMinutes(1), 2, false);
    await batchQueue.EnqueueAsync("one", "lantern-orchard", 901);
    await batchQueue.EnqueueAsync("two", "lantern-orchard", 902);
    await batchQueue.EnqueueAsync("three", "lantern-orchard", 903);
    await CheckActiveBatchGuard(() => batchQueue.StartBatchAsync(ProductionMode.Overnight, now.AddMinutes(2), 2, true));
    await CheckActiveBatchGuard(() => batchQueue.ResumeAsync(ProductionMode.Manual));
    await batchQueue.StopAsync();
    var replacementBatch = await batchQueue.StartBatchAsync(ProductionMode.Overnight, now.AddMinutes(2), 2, true);
    Check((await batchQueue.StepAsync(new ProductionStepContext(PauseReason: "Stale resource check"), batchOnly: true,
        expectedBatch: originalBatch.Batch)).Status == ProductionStepStatus.Paused &&
        !(await batchQueue.SnapshotAsync()).Paused, "stale scheduler does not pause or dispatch a replacement batch");
    Check((await batchQueue.StepAsync(new ProductionStepContext(PauseReason: "Stale manual probe"), manualOnly: true))
        .Status == ProductionStepStatus.Paused && !(await batchQueue.SnapshotAsync()).Paused,
        "stale manual step does not pause or dispatch an active batch");
    Check((await batchQueue.StepAsync(batchOnly: true, expectedBatch: replacementBatch.Batch)).Status == ProductionStepStatus.Completed &&
        (await batchQueue.StepAsync()).Status == ProductionStepStatus.Completed, "scheduler and manual dispatch share one cap");
    Check((await batchQueue.SnapshotAsync()).Paused && (await batchQueue.StepAsync(batchOnly: true)).Status == ProductionStepStatus.Paused &&
        (await batchQueue.SnapshotAsync()).Jobs.Single(job => job.Id == "three").Attempts == 0,
        "second completion stops bounded batch");
    await batchQueue.StartBatchAsync(ProductionMode.Autonomous, now.AddMinutes(1), 1, false);
    batchClock.Now = now.AddMinutes(1);
    Check((await batchQueue.StepAsync(new ProductionStepContext(OvernightDeadline: now.AddHours(1)))).Status == ProductionStepStatus.Paused &&
        (await batchQueue.SnapshotAsync()).Jobs.Single(job => job.Id == "three").Attempts == 0,
        "persisted deadline cannot be replaced by a step");

    var expiringDirectory = DirectoryFor("expiring");
    var expiringClock = new TestClock(now);
    var expiringProducer = new DelayedProducer();
    var expiring = new ProductionQueue(expiringDirectory, expiringProducer, expiringClock);
    await expiring.EnqueueAsync("expires", "tidal-post", 123);
    await expiring.StartBatchAsync(ProductionMode.Autonomous, now.AddMinutes(1), 1, true);
    var expiringStep = expiring.StepAsync(batchOnly: true);
    await expiringProducer.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    expiringClock.Now = now.AddMinutes(1);
    expiringProducer.Release.TrySetResult();
    Check((await expiringStep).Status == ProductionStepStatus.Paused &&
        !Directory.Exists(Path.Combine(expiringDirectory, "artifacts")), "expired in-flight batch cannot publish");

    // Let the shorter batch timer interrupt a producer that never returns on its own.
    var deadlineClock = new TestClock(now);
    var blocked = new DelayedProducer();
    var deadlineDirectory = DirectoryFor("deadline-cancel");
    var deadlineQueue = new ProductionQueue(deadlineDirectory, blocked, deadlineClock);
    await deadlineQueue.EnqueueAsync("busy", "tidal-post", 124);
    await deadlineQueue.EnqueueAsync("waiting", "tidal-post", 125);
    var stopAt = now.AddMilliseconds(250);
    await deadlineQueue.StartBatchAsync(ProductionMode.Autonomous, stopAt, 2, false);
    var running = deadlineQueue.StepAsync(batchOnly: true);
    await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    deadlineClock.Now = stopAt;
    await blocked.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check((await running).Status == ProductionStepStatus.Paused &&
        (await deadlineQueue.StepAsync(batchOnly: true)).Status == ProductionStepStatus.Paused &&
        (await deadlineQueue.SnapshotAsync()).Jobs.Single(job => job.Id == "waiting").Attempts == 0 &&
        !Directory.Exists(Path.Combine(deadlineDirectory, "artifacts")),
        "the deadline cancels the running generator and prevents the next dispatch");

    var empty = new ProductionQueue(DirectoryFor("empty"));
    await empty.StartBatchAsync(ProductionMode.Autonomous, DateTimeOffset.UtcNow.AddMinutes(1), 1, true);
    Check((await empty.StepAsync(batchOnly: true)).Status == ProductionStepStatus.Empty &&
        (await empty.SnapshotAsync()).Paused, "completed queue does not remain authorized to dispatch later arrivals");

    var brokenDirectory = DirectoryFor("broken-recovery");
    var brokenRecovery = new ProductionQueue(brokenDirectory);
    await brokenRecovery.EnqueueAsync("broken", "tidal-post", 80);
    var brokenArtifacts = Path.Combine(brokenDirectory, "artifacts");
    Directory.CreateDirectory(brokenArtifacts);
    await File.WriteAllTextAsync(Path.Combine(brokenArtifacts, "broken.json"), ArcadeSpecs.Generate("clockwork-rain", 80));
    await brokenRecovery.ResumeAsync(ProductionMode.Autonomous);
    Check((await brokenRecovery.StepAsync()) is { Status: ProductionStepStatus.Failed, Job.ArtifactPath: null } &&
        (await brokenRecovery.SnapshotAsync()).Paused, "mismatched recovery artifact stops without promotion");

    var retry = new ProductionQueue(DirectoryFor("invalid"), new FailingProducer());
    await retry.EnqueueAsync("bad", "lantern-orchard", 90);
    await retry.ResumeAsync(ProductionMode.Autonomous);
    for (var index = 0; index < 3; index++)
    {
        Check((await retry.StepAsync()).Status == ProductionStepStatus.Retry, "invalid manifest is retriable");
    }
    Check((await retry.StepAsync()).Status == ProductionStepStatus.Paused, "consecutive error cutoff");
    await retry.ResumeAsync(ProductionMode.Autonomous);
    Check((await retry.StepAsync()).Status == ProductionStepStatus.Failed, "per-job attempt cutoff survives resume");
    Check(!Directory.Exists(Path.Combine(DirectoryFor("invalid"), "artifacts")), "failed outputs never publish");

    var guarded = new ProductionQueue(DirectoryFor("guard"));
    await guarded.EnqueueAsync("guarded", "lantern-orchard", 81);
    await guarded.ResumeAsync(ProductionMode.Autonomous);
    Check((await guarded.StepAsync(new ProductionStepContext(PauseReason: "Fixture low disk"))).Status == ProductionStepStatus.Paused &&
        (await guarded.SnapshotAsync()).Jobs.Single().Attempts == 0, "resource guard pauses before dispatch");

    var timeout = new ProductionQueue(DirectoryFor("timeout"), new DelayedProducer());
    await timeout.EnqueueAsync("timeout", "lantern-orchard", 81);
    await timeout.ResumeAsync(ProductionMode.Autonomous);
    Check((await timeout.StepAsync(new ProductionStepContext(AttemptTimeout: TimeSpan.FromMilliseconds(20)))).Status == ProductionStepStatus.Retry,
        "bounded local generation times out");

    Console.WriteLine("PRODUCTION_TEST_PASS all_five_modes durable_stop actual_process_interruption fixed_artifact approval_rating portable_artifact resource_pause retry_cutoff timeout batch_cap batch_deadline manual_fence stale_guard");
    return 0;
}
finally
{
    workspace.Delete(recursive: true);
}

string DirectoryFor(string name) => Path.Combine(workspace.FullName, name);

static void Check(bool success, string detail)
{
    if (!success)
    {
        throw new Exception($"Production assertion failed: {detail}");
    }
}

static async Task CheckActiveBatchGuard(Func<Task<ProductionSnapshot>> action)
{
    try
    {
        await action();
    }
    catch (InvalidOperationException exception)
    {
        Check(exception.Message.Contains("Stop the active local batch", StringComparison.Ordinal), "active batch guard");
        return;
    }
    throw new Exception("Production assertion failed: replacing an active batch requires explicit stop.");
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class DelayedProducer : IProductionGenerator
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken)
    {
        Started.TrySetResult();
        try { await Release.Task.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Cancelled.TrySetResult();
            throw;
        }
        return ArcadeSpecs.Generate(job.GameId, job.Seed);
    }
}

sealed class FailingProducer : IProductionGenerator
{
    public Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken) => Task.FromResult("{}");
}

sealed class ArtifactBeforeExit(string directory) : IProductionGenerator
{
    public async Task<string> GenerateAsync(ProductionJob job, CancellationToken cancellationToken)
    {
        var artifactDirectory = Path.Combine(directory, "artifacts");
        Directory.CreateDirectory(artifactDirectory);
        await File.WriteAllTextAsync(Path.Combine(artifactDirectory, job.Id + ".json"),
            ArcadeSpecs.Generate(job.GameId, job.Seed), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(directory, "published.fixture"), "", cancellationToken);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return "";
    }
}
