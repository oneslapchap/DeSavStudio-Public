namespace GameFactory.Monetization;

public enum AdMode { Off, Test, Live }
public enum AdOutcome { Completed, NoFill, Interrupted }
public enum AdPlacement { Rewarded, Interstitial }
public record AdSettings(AdMode Mode = AdMode.Off, bool GlobalAllowed = false, bool GameAllowed = false,
    bool TestContext = false, bool Consent = false, bool FirstSession = true,
    bool HasNoAds = false, bool RemoteDisabled = false);
public record AdPolicy(int SessionCap = 2, TimeSpan? Cooldown = null, int Reward = 1);
public record AdResult(bool Granted, int Amount, string Reason);
public record AdReport(AdOutcome Outcome, Guid ImpressionId);

public interface IAdSimulator
{
    Task<AdReport> ShowAsync(Guid impressionId, AdPlacement placement, CancellationToken cancellationToken);
}

public sealed class AdSession
{
    private readonly object gate = new();
    private readonly IAdSimulator simulator;
    private readonly TimeProvider time;
    private readonly AdPolicy policy;
    private readonly bool development;
    private readonly TimeSpan cooldown;
    private AdSettings current = new();
    private int shown;
    private DateTimeOffset? previous;
    private CancellationTokenSource? active;
    private int revision;

    public AdSession(IAdSimulator simulator, TimeProvider time, bool development, AdPolicy? policy = null)
    {
        this.simulator = simulator;
        this.time = time;
        this.development = development;
        this.policy = policy ?? new AdPolicy();
        cooldown = this.policy.Cooldown ?? TimeSpan.FromSeconds(180);
        if (this.policy.SessionCap is < 0 or > 20 || this.policy.Reward is < 0 or > 10000 || cooldown < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(policy));
        }
    }

    public AdMode EffectiveMode
    {
        get { lock (gate) return IsEligible() ? AdMode.Test : AdMode.Off; }
    }

    public void Update(AdSettings settings)
    {
        lock (gate)
        {
            if (settings == current)
            {
                return;
            }
            current = settings;
            revision++;
            if (!IsEligible())
            {
                active?.Cancel();
            }
        }
    }

    public async Task<AdResult> ShowAsync(AdPlacement placement, bool naturalBreak, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource pending;
        int ticket;
        var impression = Guid.NewGuid();
        lock (gate)
        {
            if (!Enum.IsDefined(placement) || !naturalBreak || !IsEligible())
            {
                return Denied("Placement is unavailable.");
            }
            if (active is not null || shown >= policy.SessionCap || previous is { } last && time.GetUtcNow() - last < cooldown)
            {
                return Denied("Session cap, cooldown or active placement applies.");
            }
            shown++;
            previous = time.GetUtcNow();
            ticket = revision;
            pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            active = pending;
        }

        try
        {
            var report = await simulator.ShowAsync(impression, placement, pending.Token).WaitAsync(pending.Token);
            lock (gate)
            {
                if (ticket != revision || !IsEligible() || active != pending || pending.IsCancellationRequested)
                {
                    return Denied("The placement was disabled or interrupted.");
                }
                if (report.ImpressionId != impression || report.Outcome != AdOutcome.Completed)
                {
                    return Denied("No verified completion for this impression.");
                }
                return placement == AdPlacement.Rewarded
                    ? new AdResult(true, policy.Reward, "Simulated reward granted.")
                    : Denied("Simulated interstitial completed.");
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            return Denied("The placement was disabled or interrupted.");
        }
        finally
        {
            lock (gate)
            {
                active = null;
                pending.Dispose();
            }
        }
    }

    private bool IsEligible() => development && current.TestContext && current.Mode == AdMode.Test &&
        current.GlobalAllowed && current.GameAllowed && current.Consent && !current.FirstSession &&
        !current.HasNoAds && !current.RemoteDisabled;

    private static AdResult Denied(string reason) => new(false, 0, reason);
}
