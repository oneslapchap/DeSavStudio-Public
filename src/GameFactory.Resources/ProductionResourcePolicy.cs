namespace GameFactory.Resources;

public sealed record ResourceSnapshot(long FreeDiskBytes, long FreeMemoryBytes, bool OnBattery, int ActiveJobs);

public sealed record ResourceRunState(
    bool StopRequested = false,
    bool Interrupted = false,
    DateTimeOffset? LastHeartbeat = null,
    DateTimeOffset? OvernightDeadline = null,
    int ConsecutiveErrors = 0);

public sealed record ResourceLimits(
    long MinimumFreeDiskBytes = 20L * 1024 * 1024 * 1024,
    long MinimumFreeMemoryBytes = 2L * 1024 * 1024 * 1024,
    int MaximumActiveJobs = 1,
    bool PauseOnBattery = true,
    int MaximumConsecutiveErrors = 3,
    TimeSpan? MaximumHeartbeatGap = null);

public enum ResourceReason
{
    Available,
    Stopped,
    Interrupted,
    OvernightDeadline,
    ErrorCutoff,
    ProbeUnavailable,
    LowDisk,
    LowMemory,
    OnBattery,
    ConcurrencyLimit
}

[Flags]
public enum NotificationEvent
{
    None = 0,
    ReadyGame = 1,
    FinishedRevision = 2,
    ApprovalRequired = 4,
    BudgetWarning = 8,
    ProviderOutage = 16,
    FailedBackup = 32,
    ProductionPaused = 64
}

public sealed record NotificationPreferences(
    NotificationEvent EnabledEvents = NotificationEvent.None,
    TimeOnly? QuietStart = null,
    TimeOnly? QuietEnd = null);

public sealed record LocalNotification(NotificationEvent Event, string Title, string Message);

public sealed record ResourceDecision(
    ResourceReason Reason,
    string Detail,
    LocalNotification? Notification = null)
{
    public bool CanDispatch => Reason == ResourceReason.Available;
}

public sealed class ProductionResourcePolicy
{
    private static readonly TimeSpan DefaultHeartbeatGap = TimeSpan.FromMinutes(5);

    private readonly TimeProvider clock;
    private readonly Func<ResourceSnapshot> probe;
    private readonly ResourceLimits limits;
    private readonly TimeSpan heartbeatGap;

    public ProductionResourcePolicy(TimeProvider clock, Func<ResourceSnapshot> probe, ResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.MinimumFreeDiskBytes < 0 || limits.MinimumFreeMemoryBytes < 0 ||
            limits.MaximumActiveJobs <= 0 || limits.MaximumConsecutiveErrors <= 0 ||
            limits.MaximumHeartbeatGap <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Resource limits must have valid positive caps and nonnegative reserves.");
        }

        this.clock = clock;
        this.probe = probe;
        this.limits = limits;
        heartbeatGap = limits.MaximumHeartbeatGap ?? DefaultHeartbeatGap;
    }

    public ResourceDecision Evaluate(ResourceRunState state, NotificationPreferences? notifications = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentOutOfRangeException.ThrowIfNegative(state.ConsecutiveErrors);

        var now = clock.GetUtcNow();
        if (state.StopRequested)
        {
            return new(ResourceReason.Stopped, "Production is stopped until you explicitly resume it.");
        }

        if (state.OvernightDeadline is { } deadline && now >= deadline)
        {
            return Pause(ResourceReason.OvernightDeadline, "The overnight deadline has passed.", notifications);
        }

        if (state.Interrupted || state.LastHeartbeat is { } heartbeat &&
            (heartbeat > now || now - heartbeat > heartbeatGap))
        {
            return Pause(ResourceReason.Interrupted, "Production was interrupted. Check the checkpoint and explicitly resume.", notifications);
        }

        if (state.ConsecutiveErrors >= limits.MaximumConsecutiveErrors)
        {
            return Pause(ResourceReason.ErrorCutoff, "The consecutive error limit was reached.", notifications);
        }

        ResourceSnapshot? snapshot;
        try
        {
            snapshot = probe();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            snapshot = null;
        }

        if (snapshot is null || snapshot.FreeDiskBytes < 0 || snapshot.FreeMemoryBytes < 0 || snapshot.ActiveJobs < 0)
        {
            return Pause(ResourceReason.ProbeUnavailable, "A complete local resource sample is unavailable.", notifications);
        }
        if (snapshot.FreeDiskBytes < limits.MinimumFreeDiskBytes)
        {
            return Pause(ResourceReason.LowDisk, "Free storage is below the reserved minimum.", notifications);
        }
        if (snapshot.FreeMemoryBytes < limits.MinimumFreeMemoryBytes)
        {
            return Pause(ResourceReason.LowMemory, "Available memory is below the reserved minimum.", notifications);
        }
        if (snapshot.OnBattery && limits.PauseOnBattery)
        {
            return Pause(ResourceReason.OnBattery, "Production is paused while running on battery.", notifications);
        }
        if (snapshot.ActiveJobs >= limits.MaximumActiveJobs)
        {
            return new(ResourceReason.ConcurrencyLimit, "The active job limit has been reached.");
        }

        return new(ResourceReason.Available, "Resource limits allow one production step.");
    }

    public LocalNotification? DecideNotification(NotificationEvent kind, NotificationPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!Enum.IsDefined(kind) || kind == NotificationEvent.None)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Choose a single notification event.");
        }
        if (preferences.QuietStart.HasValue != preferences.QuietEnd.HasValue)
        {
            throw new ArgumentException("Quiet hours require both a start and an end.", nameof(preferences));
        }
        if ((preferences.EnabledEvents & kind) == 0 || IsQuietTime(preferences))
        {
            return null;
        }

        var message = kind switch
        {
            NotificationEvent.ReadyGame => "A game is ready for local review.",
            NotificationEvent.FinishedRevision => "A revision has finished.",
            NotificationEvent.ApprovalRequired => "A local production step needs your approval.",
            NotificationEvent.BudgetWarning => "A production budget limit needs attention.",
            NotificationEvent.ProviderOutage => "A provider is currently unavailable.",
            NotificationEvent.FailedBackup => "A backup did not complete.",
            NotificationEvent.ProductionPaused => "Production is paused. Open the dashboard for the reason.",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        return new(kind, "DeSav Studio", message);
    }

    private bool IsQuietTime(NotificationPreferences preferences)
    {
        if (preferences.QuietStart is not { } start || preferences.QuietEnd is not { } end || start == end)
        {
            return false;
        }

        var now = TimeOnly.FromDateTime(clock.GetLocalNow().DateTime);
        return start < end ? now >= start && now < end : now >= start || now < end;
    }

    private ResourceDecision Pause(ResourceReason reason, string detail, NotificationPreferences? preferences) =>
        new(reason, detail, preferences is null ? null : DecideNotification(NotificationEvent.ProductionPaused, preferences));
}
