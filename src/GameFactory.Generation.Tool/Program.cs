using System.Text.Json;
using System.Text.Json.Serialization;
using GameFactory.Attempts;
using GameFactory.Dispatch;
using GameFactory.Generation;

try
{
    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    if (args is ["digest", var inputPath])
    {
        Console.WriteLine(GenerationController.InputDigest(await ReadBoundedAsync(inputPath)));
        return 0;
    }
    var root = FindRoot();
    var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("DESAV_DATA_DIRECTORY")
        ?? "studio-data", root);
    var ledger = new SqliteAttemptLedger(Path.Combine(directory, "attempts.sqlite3"));

    if (args is ["history"])
    {
        Console.WriteLine(JsonSerializer.Serialize(await ledger.ReadAsync(default), options));
        return 0;
    }
    if (args is ["reconcile", var attempt, var centsText, var outcomeText, var receipt] &&
        int.TryParse(centsText, out var confirmedCents) && confirmedCents >= 0 &&
        Enum.TryParse<ProviderOutcome>(outcomeText, out var confirmedOutcome) &&
        Enum.IsDefined(confirmedOutcome) && confirmedOutcome != ProviderOutcome.Unknown &&
        receipt.Length is > 0 and <= 160)
    {
        await ledger.FinishAsync(attempt, new ProviderResult(confirmedOutcome, ProviderRequestId: receipt),
            confirmedCents, default);
        return 0;
    }
    if (args is not [("plan" or "send"), var path])
    {
        Console.Error.WriteLine("Usage: digest INPUT_FILE | plan EXACT_JOB_JSON | send EXACT_JOB_JSON | history | reconcile ATTEMPT CONFIRMED_CENTS CONFIRMED_OUTCOME RECEIPT_ID");
        return 2;
    }

    var request = JsonSerializer.Deserialize<ApprovedJob>(await ReadBoundedAsync(path), options)
        ?? throw new InvalidDataException("A job object is required.");
    var provider = new OpenAiResponsesProvider(() => Environment.GetEnvironmentVariable("DESAV_OPENAI_API_KEY"));
    var controller = new GenerationController(ledger, provider, TimeProvider.System, async (id, manifest) =>
    {
        var candidate = Path.Combine(directory, "candidates", id);
        Directory.CreateDirectory(candidate);
        var provisional = Path.Combine(candidate, "game.json.partial");
        await File.WriteAllTextAsync(provisional, manifest);
        File.Move(provisional, Path.Combine(candidate, "game.json"));
    });

    if (args[0] == "plan")
    {
        Console.WriteLine(JsonSerializer.Serialize(controller.Plan(request.ApprovedInput, request.Grant), options));
        return 0;
    }

    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DESAV_OPENAI_API_KEY")))
    {
        Console.Error.WriteLine("Live provider access is unavailable in this local session.");
        return 1;
    }

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, signal) =>
    {
        signal.Cancel = true;
        cancellation.Cancel();
    };
    var result = await controller.GenerateAsync(request.JobId, request.ApprovedInput, request.Seed, request.Grant,
        cancellation.Token);
    Console.WriteLine(JsonSerializer.Serialize(result with { Manifest = null }, options));
    if (result.Manifest is null)
    {
        return 1;
    }

    Console.WriteLine(Path.Combine(directory, "candidates", result.AttemptId!, "game.json"));
    return 0;
}
catch (Exception error) when (error is JsonException or InvalidDataException or IOException or ArgumentException or OperationCanceledException or KeyNotFoundException or InvalidOperationException)
{
    Console.Error.WriteLine("The requested generation task could not be completed. Check the job file and local attempt history.");
    return 1;
}

static async Task<string> ReadBoundedAsync(string path)
{
    using var reader = File.OpenText(path);
    var buffer = new char[16_385];
    var length = await reader.ReadBlockAsync(buffer);
    return length < buffer.Length
        ? new string(buffer, 0, length)
        : throw new InvalidDataException("Job input exceeds the allowed size.");
}

static string FindRoot()
{
    for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "DeSavStudio.slnx")))
        {
            return directory.FullName;
        }
    }
    throw new DirectoryNotFoundException("Cannot locate the DeSav Studio project.");
}

record ApprovedJob(string JobId, string ApprovedInput, int Seed, LiveGrant? Grant);
