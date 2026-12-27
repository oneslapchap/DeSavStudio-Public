using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GameFactory.Dispatch;

using var contract = JsonDocument.Parse("""
    {"type":"object","properties":{"variant":{"type":"integer"}},"required":["variant"],"additionalProperties":false}
    """);
var request = new ProviderRequest("attempt-ONE", "fixture/model", "Create one prototype.",
    "Approved example only.", contract.RootElement, 128);
const string dummyKey = "fixture-test-key";

var fake = new RecordingTransport(() => Response(HttpStatusCode.OK, Reply("output_text", "{\"variant\":2}")));
using var http = new HttpClient(fake);
var adapter = new OpenAiResponsesProvider(() => dummyKey, http);
var result = await adapter.SendAsync(request, default);
Check(result == new ProviderResult(ProviderOutcome.Completed, "{\"variant\":2}", "fixture/model-reported",
    "req_fixture", 22, 9), "completed response and measured usage");
Check(fake.Sends == 1 && fake.Method == HttpMethod.Post &&
    fake.Uri == new Uri("https://api.openai.com/v1/responses"), "exact transport destination and method");
Check(fake.Authorization == $"Bearer {dummyKey}" && fake.ClientRequestId == request.AttemptId,
    "transport authorization and trace ID");
Check(fake.ContentType == "application/json" && !fake.Body!.Contains(dummyKey, StringComparison.Ordinal),
    "isolated credential metadata");
using (var payload = JsonDocument.Parse(fake.Body!))
{
    var body = payload.RootElement;
    Check(body.GetProperty("model").GetString() == request.ModelId &&
        body.GetProperty("input").GetString() == request.ApprovedInput &&
        body.GetProperty("instructions").GetString() == request.Instructions &&
        body.GetProperty("max_output_tokens").GetInt32() == request.MaxOutputTokens &&
        !body.GetProperty("store").GetBoolean() && !body.TryGetProperty("tools", out _),
        "explicit model, approved data, cost ceiling and storage controls");
    var format = body.GetProperty("text").GetProperty("format");
    Check(format.GetProperty("type").GetString() == "json_schema" &&
        format.GetProperty("strict").GetBoolean() &&
        JsonElement.DeepEquals(format.GetProperty("schema"), request.OutputSchema), "strict wire schema");
}

Check((await InvokeAsync(HttpStatusCode.OK, Reply("refusal", "private refusal details"))).Outcome == ProviderOutcome.Refused,
    "redacted refusal");
foreach (var output in new[] { "plain text", "[]", "{\"variant\":2,\"variant\":1}", JsonSerializer.Serialize(new { value = new string('z', 17_000) }) })
{
    var rejected = await InvokeAsync(HttpStatusCode.OK, Reply("output_text", output));
    Check(rejected is { Outcome: ProviderOutcome.InvalidOutput, Output: null, InputTokens: 22 },
        "bounded, object-only output and usage retained");
}
Check((await InvokeAsync(HttpStatusCode.OK, Reply("output_text", "{}", status: "incomplete"))).Outcome ==
    ProviderOutcome.InvalidOutput, "incomplete response");
Check((await InvokeAsync(HttpStatusCode.OK, Reply("output_text", "{}", reportedModel: "provider model with whitespace"))).ReportedModel is null,
    "invalid reported model redacted");
Check((await InvokeAsync(HttpStatusCode.OK, "invalid response")).Outcome == ProviderOutcome.Unknown,
    "unreadable response requires reconciliation");
Check((await InvokeAsync(HttpStatusCode.OK, new string('z', 140_000))).Outcome == ProviderOutcome.Unknown,
    "oversized response requires reconciliation");
Check((await InvokeAsync(HttpStatusCode.Forbidden, "sensitive error")).Outcome == ProviderOutcome.Unauthorized,
    "redacted unauthorized failure");
Check((await InvokeAsync(HttpStatusCode.ServiceUnavailable, "sensitive error")).Outcome == ProviderOutcome.Unknown,
    "redacted service failure");

var now = new DateTimeOffset(2026, 12, 23, 19, 0, 0, TimeSpan.Zero);
var throttle = new RecordingTransport(() =>
{
    var response = Response(HttpStatusCode.TooManyRequests, "sensitive error");
    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(10));
    return response;
});
using var throttledHttp = new HttpClient(throttle);
var throttleAdapter = new OpenAiResponsesProvider(() => dummyKey, throttledHttp, clock: new FixedClock(now));
var limited = await throttleAdapter.SendAsync(request, default);
Check(limited == new ProviderResult(ProviderOutcome.RateLimited, ProviderRequestId: "req_fixture",
    RetryAt: now.AddSeconds(10)) && throttle.Sends == 1, "provider retry delay and no automatic resend");

var timeoutFake = new RecordingTransport(() => throw new InvalidOperationException("response should time out"),
    TimeSpan.FromSeconds(10));
using var timingHttp = new HttpClient(timeoutFake);
var timed = await new OpenAiResponsesProvider(() => dummyKey, timingHttp, TimeSpan.FromMilliseconds(50))
    .SendAsync(request, default);
Check(timed.Outcome == ProviderOutcome.Unknown && timeoutFake.Sends == 1, "timeout state and no duplicate send");

var rejectedFake = new RecordingTransport(() => throw new InvalidOperationException("unexpected send"));
using var rejectedHttp = new HttpClient(rejectedFake);
var missing = await new OpenAiResponsesProvider(() => null, rejectedHttp).SendAsync(request, default);
Check(missing.Outcome == ProviderOutcome.Unauthorized && rejectedFake.Sends == 0, "missing credential does not dispatch");
try
{
    await new OpenAiResponsesProvider(() => dummyKey, rejectedHttp).SendAsync(request with
    {
        ModelId = "fixture/model\r\nUnexpected: value"
    }, default);
    throw new Exception("Unapproved identifier reached the transport.");
}
catch (ArgumentException)
{
    Check(rejectedFake.Sends == 0, "invalid ID does not dispatch");
}
Console.WriteLine("PROVIDERS_TEST_PASS exact_outbound_model schema redaction bounded_output rate_limit timeout no_retry");

async Task<ProviderResult> InvokeAsync(HttpStatusCode status, string body)
{
    var handler = new RecordingTransport(() => Response(status, body));
    using var client = new HttpClient(handler);
    var actual = await new OpenAiResponsesProvider(() => dummyKey, client).SendAsync(request, default);
    Check(handler.Sends == 1, "one send per attempt");
    return actual;
}

static HttpResponseMessage Response(HttpStatusCode status, string body)
{
    var response = new HttpResponseMessage(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
    response.Headers.Add("x-request-id", "req_fixture");
    return response;
}

static string Reply(string type, string text, string status = "completed", string reportedModel = "fixture/model-reported")
{
    var part = type == "refusal"
        ? new Dictionary<string, string> { ["type"] = type, ["refusal"] = text }
        : new Dictionary<string, string> { ["type"] = type, ["text"] = text };
    return JsonSerializer.Serialize(new
    {
        status,
        model = reportedModel,
        output = new[] { new { type = "message", role = "assistant", content = new[] { part } } },
        usage = new { input_tokens = 22, output_tokens = 9 }
    });
}

static void Check(bool success, string detail)
{
    if (!success)
    {
        throw new Exception("Provider test failed: " + detail);
    }
}

sealed class RecordingTransport(Func<HttpResponseMessage> respond, TimeSpan? wait = null) : HttpMessageHandler
{
    public int Sends { get; private set; }
    public string? Body { get; private set; }
    public string? Authorization { get; private set; }
    public string? ClientRequestId { get; private set; }
    public string? ContentType { get; private set; }
    public Uri? Uri { get; private set; }
    public HttpMethod? Method { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sends++;
        Body = await request.Content!.ReadAsStringAsync(cancellationToken);
        Authorization = request.Headers.Authorization?.ToString();
        ClientRequestId = request.Headers.GetValues("X-Client-Request-Id").Single();
        ContentType = request.Content.Headers.ContentType?.MediaType;
        Uri = request.RequestUri;
        Method = request.Method;
        if (wait is { } pause)
        {
            await Task.Delay(pause, cancellationToken);
        }
        return respond();
    }
}

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
