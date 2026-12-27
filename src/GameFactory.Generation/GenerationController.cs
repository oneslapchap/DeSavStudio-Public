using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameFactory.Core;
using GameFactory.Dispatch;

namespace GameFactory.Generation;

public record ProviderPrice(decimal InputEurosPerMillion, decimal OutputEurosPerMillion, DateTimeOffset VerifiedUntil);
public record LiveGrant(string Provider, string ModelId, int TotalCents, int RequestCents,
    int InputTokenCeiling, int OutputTokenCeiling, string ApprovedInputDigest, ProviderPrice? Price);
public record GenerationDecision(bool Eligible, string Reason, int? MaximumCents, string? ModelId);
public record GenerationResult(GenerationDecision Decision, string? Manifest, ProviderOutcome? Outcome,
    string? ReportedModel, string? AttemptId = null, int? UsageBasedCents = null);

public sealed class GenerationController(IAttemptLedger ledger, IGenerationProvider provider, TimeProvider time,
    Func<string, string, Task>? saveCandidate = null)
{
    private const int MinimumOutputTokens = 64;
    private const int MaximumOutputTokens = 4096;
    private const string Instructions = "Design a winnable Lantern Orchard level from the approved brief. "
        + "Return three flower heights from 28 to 62, a wind interval from 4 to 8, "
        + "and a danger limit from 4 to 7, all integers. Use only the requested JSON properties.";
    private static readonly JsonElement Schema = JsonSerializer.Deserialize<JsonElement>("""
        {
          "type": "object",
          "properties": {
            "flowers": {"type":"array","items":{"type":"integer"},"minItems":3,"maxItems":3},
            "windInterval": {"type":"integer"},
            "dangerLimit": {"type":"integer"}
          },
          "required": ["flowers","windInterval","dangerLimit"],
          "additionalProperties": false
        }
        """);
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 4
    };

    public GenerationDecision Plan(string approvedInput, LiveGrant? grant)
    {
        if (grant is null || grant.TotalCents <= 0 || grant.RequestCents <= 0)
        {
            return Deny("Live access has no authorized spending allowance.");
        }
        if (!string.Equals(provider.Id, grant.Provider, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(grant.ModelId) || grant.ModelId.Length > 120)
        {
            return Deny("The authorized provider or model is unavailable.");
        }
        if (string.IsNullOrWhiteSpace(approvedInput) || approvedInput.Length > 2000 ||
            !string.Equals(InputDigest(approvedInput), grant.ApprovedInputDigest, StringComparison.OrdinalIgnoreCase))
        {
            return Deny("The input does not match the authorized task data.");
        }
        if (grant.Price is not { } price || price.VerifiedUntil <= time.GetUtcNow() ||
            price.InputEurosPerMillion is < 0 or > 10000 || price.OutputEurosPerMillion is < 0 or > 10000)
        {
            return Deny("A current bounded price is required.");
        }

        // Budget with a conservative byte-based bound plus protocol framing.
        var minimumInputBound = Encoding.UTF8.GetByteCount(approvedInput)
            + Encoding.UTF8.GetByteCount(Instructions) + Encoding.UTF8.GetByteCount(Schema.GetRawText()) + 1024;
        if (grant.InputTokenCeiling < minimumInputBound || grant.InputTokenCeiling > 16_384 ||
            grant.OutputTokenCeiling is < MinimumOutputTokens or > MaximumOutputTokens)
        {
            return Deny("The approved token ceilings do not cover the bounded request.");
        }
        var maximum = Math.Max(1, PriceCents(price, grant.InputTokenCeiling, grant.OutputTokenCeiling));
        if (maximum > grant.RequestCents || maximum > grant.TotalCents)
        {
            return Deny("The bounded request exceeds an authorized spending limit.");
        }
        return new GenerationDecision(true, "Provider, exact input, pricing and request cap are eligible.", maximum, grant.ModelId);
    }

    public async Task<GenerationResult> GenerateAsync(string jobId, string approvedInput, int seed,
        LiveGrant? grant, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        var decision = Plan(approvedInput, grant);
        if (!decision.Eligible || grant is null)
        {
            return new GenerationResult(decision, null, null, null);
        }

        var attemptId = Guid.NewGuid().ToString("N");
        var reservation = new AttemptReservation(attemptId, jobId, provider.Id, grant.ModelId,
            decision.MaximumCents!.Value, time.GetUtcNow(), InputDigest(approvedInput));
        if (!await ledger.TryReserveAsync(reservation, grant.TotalCents, cancellationToken))
        {
            return new GenerationResult(Deny("The attempt ledger held this job or denied the reservation."), null, null, null);
        }

        ProviderResult outcome;
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            outcome = await provider.SendAsync(new ProviderRequest(attemptId, grant.ModelId, Instructions,
                approvedInput, Schema, grant.OutputTokenCeiling), requestTimeout.Token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            outcome = new ProviderResult(ProviderOutcome.Unknown);
        }

        var manifest = outcome.Outcome == ProviderOutcome.Completed && outcome.Output is { } output
            ? ValidateCandidate(output, seed)
            : null;
        if (manifest is null && outcome.Outcome == ProviderOutcome.Completed)
        {
            outcome = outcome with { Outcome = ProviderOutcome.InvalidOutput, Output = null };
        }

        int? charge = null;
        if (outcome.Outcome != ProviderOutcome.Unknown &&
            outcome.InputTokens is int input && outcome.OutputTokens is int outputTokens &&
            input >= 0 && input <= grant.InputTokenCeiling && outputTokens >= 0 && outputTokens <= grant.OutputTokenCeiling)
        {
            charge = PriceCents(grant.Price!, input, outputTokens);
        }
        if (charge is not null && manifest is not null && saveCandidate is not null)
        {
            await saveCandidate(attemptId, manifest);
        }
        await ledger.FinishAsync(attemptId, outcome with { Output = null }, charge, CancellationToken.None);
        return new GenerationResult(decision, charge is null ? null : manifest, outcome.Outcome, outcome.ReportedModel,
            attemptId, charge);
    }

    public static string InputDigest(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static int PriceCents(ProviderPrice price, int input, int output) =>
        checked((int)Math.Ceiling((price.InputEurosPerMillion * input + price.OutputEurosPerMillion * output) / 10_000m));

    private static GenerationDecision Deny(string reason) => new(false, reason, null, null);

    private static string? ValidateCandidate(string output, int seed)
    {
        if (output.Length > 4096)
        {
            return null;
        }
        try
        {
            var level = JsonSerializer.Deserialize<Level>(output, OutputOptions);
            if (level?.Flowers is not { Length: 3 })
            {
                return null;
            }
            var template = System.Text.Json.Nodes.JsonNode.Parse(GameSpecs.Generate(seed))!.AsObject();
            template["flowers"] = JsonSerializer.SerializeToNode(level.Flowers);
            template["windInterval"] = level.WindInterval;
            template["dangerLimit"] = level.DangerLimit;
            return GameSpecs.Validate(template.ToJsonString());
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private sealed record Level(int[] Flowers, int WindInterval, int DangerLimit);
}
