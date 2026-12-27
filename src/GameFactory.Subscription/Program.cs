using System.Globalization;
using System.Text.Json;
using GameFactory.Subscription;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
try
{
    if (args is not [("plan" or "generate"), var executable, var model, var seedText, var ideaFile, .. var approval]
        || approval.Length != (args[0] == "plan" ? 0 : 1)
        || !int.TryParse(seedText, CultureInfo.InvariantCulture, out var seed))
    {
        Console.Error.WriteLine("Usage: plan CODEX_PATH MODEL SEED SYNTHETIC_IDEA_FILE | generate CODEX_PATH MODEL SEED SYNTHETIC_IDEA_FILE APPROVAL_DIGEST");
        return 2;
    }

    if (new FileInfo(ideaFile).Length > 2048)
    {
        throw new ArgumentException("Use a synthetic idea file no larger than 2 KB.");
    }
    var idea = await File.ReadAllTextAsync(ideaFile);
    var adapter = new SubscriptionAdapter(executable);
    if (args[0] == "plan")
    {
        Console.WriteLine(JsonSerializer.Serialize(adapter.Plan(model, seed, idea), options));
        return 0;
    }

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, signal) =>
    {
        signal.Cancel = true;
        cancellation.Cancel();
    };
    var result = await adapter.GenerateAsync(model, seed, idea, approval[0], cancellation.Token);
    Console.Error.WriteLine(JsonSerializer.Serialize(new { result.RequestedModel, result.ReportedUsage }, options));
    Console.WriteLine(JsonSerializer.Serialize(result.Manifest, options));
    return 0;
}
catch (Exception error) when (error is SubscriptionCandidateRejectedException or JsonException or InvalidDataException or IOException or ArgumentException or
    InvalidOperationException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(error is JsonException ? "Codex returned invalid structured data." : error.Message);
    return 1;
}
