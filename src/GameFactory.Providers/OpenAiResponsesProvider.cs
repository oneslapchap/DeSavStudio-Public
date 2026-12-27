using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace GameFactory.Dispatch;

public sealed class OpenAiResponsesProvider : IGenerationProvider
{
    private static readonly Uri Endpoint = new("https://api.openai.com/v1/responses");
    private static readonly HttpClient DefaultTransport = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxResponseHeadersLength = 16
    });
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 32
    };
    private const int MaximumResponseBytes = 131_072;
    private const int MaximumOutputBytes = 16_384;
    private readonly Func<string?> _keySource;
    private readonly HttpClient _transport;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _timeout;

    public OpenAiResponsesProvider(Func<string?> keySource,
        HttpClient? transport = null, TimeSpan? timeout = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(keySource);
        _keySource = keySource;
        // An injected transport must come from the trusted composition root, not a game or model request.
        _transport = transport ?? DefaultTransport;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        _clock = clock ?? TimeProvider.System;
    }

    public string Id => "openai";

    public async Task<ProviderResult> SendAsync(ProviderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(request);

        var key = _keySource();
        if (key is null || key.Length is < 1 or > 2048 || !key.All(character => character is >= '!' and <= '~'))
        {
            return new(ProviderOutcome.Unauthorized);
        }

        using var content = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        content.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        content.Headers.Add("X-Client-Request-Id", request.AttemptId);
        content.Content = JsonContent.Create(new
        {
            model = request.ModelId,
            instructions = request.Instructions,
            input = request.ApprovedInput,
            max_output_tokens = request.MaxOutputTokens,
            store = false,
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = "game_spec",
                    strict = true,
                    schema = request.OutputSchema
                }
            }
        });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        string? requestId = null;
        try
        {
            using var response = await _transport.SendAsync(content, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.Headers.TryGetValues("x-request-id", out var requestIds))
            {
                requestId = SafeIdentifier(requestIds.FirstOrDefault());
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new(ProviderOutcome.Unauthorized, ProviderRequestId: requestId);
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                DateTimeOffset? retryAt = retry?.Delta is { } delay ? _clock.GetUtcNow() + delay : retry?.Date;
                return new(ProviderOutcome.RateLimited, ProviderRequestId: requestId, RetryAt: retryAt);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new(ProviderOutcome.Unknown, ProviderRequestId: requestId);
            }

            var responseBytes = await ReadLimitedAsync(response.Content, timeout.Token);
            return ParseResponse(responseBytes, requestId);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            // A response or charge may exist. The caller retains the reservation and reconciles.
            return new(ProviderOutcome.Unknown, ProviderRequestId: requestId);
        }
    }

    private static void ValidateRequest(ProviderRequest request)
    {
        if (SafeIdentifier(request.AttemptId) is null || SafeIdentifier(request.ModelId) is null ||
            request.Instructions is null || Encoding.UTF8.GetByteCount(request.Instructions) > 8192 ||
            request.ApprovedInput is null || Encoding.UTF8.GetByteCount(request.ApprovedInput) > 32768 ||
            request.OutputSchema.ValueKind != JsonValueKind.Object ||
            Encoding.UTF8.GetByteCount(request.OutputSchema.GetRawText()) > 8192 ||
            request.MaxOutputTokens is < 16 or > 4096)
        {
            throw new ArgumentException("The provider request contains missing or out-of-range fields.", nameof(request));
        }
    }

    private static async Task<ReadOnlyMemory<byte>> ReadLimitedAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > MaximumResponseBytes)
        {
            throw new IOException("Provider response exceeded its byte limit.");
        }

        var bytes = new byte[MaximumResponseBytes + 1];
        await using var stream = await content.ReadAsStreamAsync(token);
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token);
        if (length > MaximumResponseBytes)
        {
            throw new IOException("Provider response exceeded its byte limit.");
        }
        return bytes.AsMemory(0, length);
    }

    private static ProviderResult ParseResponse(ReadOnlyMemory<byte> responseBytes, string? requestId)
    {
        using var document = JsonDocument.Parse(responseBytes, JsonOptions);
        var root = document.RootElement;
        var model = SafeIdentifier(Text(root, "model"));
        var usage = Property(root, "usage");
        int? inputTokens = NonNegativeInt(usage, "input_tokens");
        int? outputTokens = NonNegativeInt(usage, "output_tokens");
        if (Text(root, "status") != "completed")
        {
            return new(ProviderOutcome.InvalidOutput, ReportedModel: model, ProviderRequestId: requestId,
                InputTokens: inputTokens, OutputTokens: outputTokens);
        }

        string? output = null;
        foreach (var item in Items(Property(root, "output")))
        {
            if (Text(item, "type") != "message" || Text(item, "role") != "assistant")
            {
                continue;
            }

            foreach (var part in Items(Property(item, "content")))
            {
                var type = Text(part, "type");
                if (type == "refusal")
                {
                    return new(ProviderOutcome.Refused, ReportedModel: model, ProviderRequestId: requestId,
                        InputTokens: inputTokens, OutputTokens: outputTokens);
                }
                if (type != "output_text")
                {
                    continue;
                }

                var candidate = Text(part, "text");
                if (output is not null || !IsJsonObject(candidate))
                {
                    return new(ProviderOutcome.InvalidOutput, ReportedModel: model, ProviderRequestId: requestId,
                        InputTokens: inputTokens, OutputTokens: outputTokens);
                }
                output = candidate;
            }
        }

        return new(output is null ? ProviderOutcome.InvalidOutput : ProviderOutcome.Completed,
            output, model, requestId, inputTokens, outputTokens);
    }

    private static bool IsJsonObject(string? candidate)
    {
        if (candidate is null || Encoding.UTF8.GetByteCount(candidate) > MaximumOutputBytes)
        {
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(candidate, JsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? Text(JsonElement element, string name)
    {
        var property = Property(element, name);
        return property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }

    private static int? NonNegativeInt(JsonElement element, string name)
    {
        var property = Property(element, name);
        return property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out int value) && value >= 0
            ? value
            : null;
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property)
            ? property
            : default;

    private static string? SafeIdentifier(string? value) =>
        value is { Length: > 0 and <= 200 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or ':' or '/')
            ? value
            : null;
}
