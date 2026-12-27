using System.Text.Json;

namespace GameFactory.Dispatch;

public enum ProviderOutcome { Completed, Refused, InvalidOutput, RateLimited, Unauthorized, Unknown }
public record ProviderRequest(string AttemptId, string ModelId, string Instructions, string ApprovedInput,
    JsonElement OutputSchema, int MaxOutputTokens);
public record ProviderResult(ProviderOutcome Outcome, string? Output = null, string? ReportedModel = null,
    string? ProviderRequestId = null, int? InputTokens = null, int? OutputTokens = null, DateTimeOffset? RetryAt = null);

public interface IGenerationProvider
{
    string Id { get; }
    Task<ProviderResult> SendAsync(ProviderRequest request, CancellationToken cancellationToken);
}

public enum AttemptState { Reserved, Settled, PendingReconciliation }
public record AttemptReservation(string AttemptId, string JobId, string Provider, string RequestedModel,
    int MaximumCents, DateTimeOffset Created, string ApprovedInputDigest);
public record AttemptEntry(AttemptReservation Reservation, AttemptState State, int? SettledCents,
    ProviderOutcome? Outcome, string? ReportedModel, string? ProviderRequestId, int? InputTokens = null,
    int? OutputTokens = null, DateTimeOffset? RetryAt = null);

public interface IAttemptLedger
{
    Task<bool> TryReserveAsync(AttemptReservation reservation, int authorizedTotalCents, CancellationToken cancellationToken);
    Task FinishAsync(string attemptId, ProviderResult result, int? actualCents, CancellationToken cancellationToken);
    Task<IReadOnlyList<AttemptEntry>> ReadAsync(CancellationToken cancellationToken);
}
