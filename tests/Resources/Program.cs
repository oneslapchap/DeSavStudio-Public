using GameFactory.Resources;

var clock = new TestClock(new(2026, 12, 23, 21, 0, 0, TimeSpan.Zero));
var limits = new ResourceLimits(MinimumFreeDiskBytes: 500, MinimumFreeMemoryBytes: 100,
    MaximumHeartbeatGap: TimeSpan.FromMinutes(2));
var healthy = new ResourceSnapshot(500, 100, false, 0);
var sample = healthy;
var probeCount = 0;
var policy = new ProductionResourcePolicy(clock, () =>
{
    probeCount++;
    return sample;
}, limits);

Check(policy.Evaluate(new()).CanDispatch, "dispatch at exact reserves");
Check(policy.Evaluate(new(StopRequested: true)).Reason == ResourceReason.Stopped, "explicit stop");
Check(probeCount == 1, "stop does not sample resources");
Check(policy.Evaluate(new(OvernightDeadline: clock.Now)).Reason == ResourceReason.OvernightDeadline, "overnight deadline is inclusive");
Check(policy.Evaluate(new(OvernightDeadline: clock.Now.AddSeconds(1))).CanDispatch, "overnight window open");
Check(policy.Evaluate(new(Interrupted: true)).Reason == ResourceReason.Interrupted, "interrupted process");
var heartbeat = clock.Now;
clock.Now = clock.Now.AddMinutes(2);
Check(policy.Evaluate(new(LastHeartbeat: heartbeat)).CanDispatch, "heartbeat at grace boundary");
clock.Now = clock.Now.AddSeconds(1);
Check(policy.Evaluate(new(LastHeartbeat: heartbeat)).Reason == ResourceReason.Interrupted, "heartbeat after simulated sleep");
Check(policy.Evaluate(new(LastHeartbeat: clock.Now)).CanDispatch, "checked checkpoint can resume");
Check(policy.Evaluate(new(LastHeartbeat: clock.Now.AddSeconds(1))).Reason == ResourceReason.Interrupted, "clock moved behind checkpoint");
Check(policy.Evaluate(new(ConsecutiveErrors: 2)).CanDispatch, "progress possible below error limit");
Check(policy.Evaluate(new(ConsecutiveErrors: 3)).Reason == ResourceReason.ErrorCutoff, "repeated error cutoff");

sample = healthy with { FreeDiskBytes = 499 };
Check(policy.Evaluate(new()).Reason == ResourceReason.LowDisk, "low disk reserve");
sample = healthy with { FreeMemoryBytes = 99 };
Check(policy.Evaluate(new()).Reason == ResourceReason.LowMemory, "memory reserve");
sample = healthy with { OnBattery = true };
Check(policy.Evaluate(new()).Reason == ResourceReason.OnBattery, "battery pause");
Check(new ProductionResourcePolicy(clock, () => sample, limits with { PauseOnBattery = false }).Evaluate(new()).CanDispatch,
    "owner can disable battery pause");
sample = healthy with { ActiveJobs = 1 };
Check(policy.Evaluate(new()).Reason == ResourceReason.ConcurrencyLimit, "active job cap");
sample = healthy with { FreeDiskBytes = -1 };
Check(policy.Evaluate(new()).Reason == ResourceReason.ProbeUnavailable, "invalid sample blocks dispatch");
var unavailable = new ProductionResourcePolicy(clock, () => throw new IOException("private probe detail"), limits);
var probeDecision = unavailable.Evaluate(new());
Check(probeDecision.Reason == ResourceReason.ProbeUnavailable && !probeDecision.Detail.Contains("private", StringComparison.Ordinal),
    "resource failure blocks dispatch and redacts underlying text");

sample = healthy with { FreeDiskBytes = 499 };
var notices = new NotificationPreferences(NotificationEvent.ReadyGame | NotificationEvent.ProductionPaused, new(22, 0), new(7, 0));
Check(policy.Evaluate(new()).Notification is null, "notifications are opt-in");
Check(policy.Evaluate(new(), notices).Notification?.Event == NotificationEvent.ProductionPaused, "selected pause notification");
Check(policy.DecideNotification(NotificationEvent.ReadyGame, notices)?.Title == "DeSav Studio", "local completion notification");
Check(policy.DecideNotification(NotificationEvent.ProviderOutage, notices) is null, "events not selected are suppressed");
clock.Now = new(2026, 12, 23, 22, 0, 0, TimeSpan.Zero);
Check(policy.Evaluate(new(), notices).Notification is null, "quiet hours start is inclusive");
clock.Now = clock.Now.AddHours(8);
Check(policy.DecideNotification(NotificationEvent.ReadyGame, notices) is null, "quiet hours cross midnight");
clock.Now = clock.Now.AddHours(1);
Check(policy.DecideNotification(NotificationEvent.ReadyGame, notices) is not null, "quiet hours end is exclusive");
Check(policy.Evaluate(new(), notices).Reason == ResourceReason.LowDisk, "quiet hours do not change resource decisions");

Console.WriteLine("RESOURCES_TEST_PASS stop overnight interruption recovery disk memory battery concurrency errors notifications quiet_hours");

static void Check(bool success, string scenario)
{
    if (!success)
    {
        throw new Exception($"Resource policy failed: {scenario}");
    }
}

sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
