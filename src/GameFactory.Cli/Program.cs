using System.ComponentModel;
using System.Globalization;
using GameFactory.Core;

try
{
#if DEBUG
    if (args is ["console", ..])
    {
        return DevelopmentConsole.Run(args.Skip(1).ToArray());
    }
#endif
    if (args is ["components"])
    {
        foreach (var title in ArcadeSpecs.Titles)
        {
            Console.WriteLine($"{title} {string.Join(", ", ArcadeSpecs.Discover(title).Select(pin => $"{pin.Key}@{pin.Value}"))}");
        }
        return 0;
    }
    if (args is ["tidal-input", var version, var source])
    {
        var migrated = ArcadeSpecs.ChangeTidalInputVersion(await ReadManifest(source), version);
        var directory = Path.Combine(FindRoot(), "runs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var candidate = Path.Combine(directory, "game.json");
        await File.WriteAllTextAsync(candidate, migrated);
        Console.WriteLine(candidate);
        return 0;
    }
    var options = Parse(args);
    var root = FindRoot();
    string json = options.Source is null
        ? ArcadeSpecs.Generate(options.GameId, options.Seed)
        : await ReadManifest(options.Source);
    var validated = ArcadeSpecs.Validate(json, options.Repair);

    var output = Path.Combine(root, "runs", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(output);
    var manifest = Path.Combine(output, "game.json");
    await File.WriteAllTextAsync(manifest, validated.Json);
    Console.WriteLine(manifest);

    if (options.Launch is not null)
    {
        return await Launch(root, manifest, validated.GameId, options.Launch == "--self-test");
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Game session cancelled or headless test exceeded 30 seconds.");
    return 124;
}
catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException or Win32Exception or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static Options Parse(string[] args)
{
    const string usage = "Usage: generate [--game ID] [--seed INTEGER] [--play|--self-test] | replay FILE [--play|--self-test] | validate FILE [--repair]";
    if (args.Length == 0 || args[0] is not ("generate" or "replay" or "validate"))
    {
        throw new ArgumentException(usage);
    }

    var command = args[0];
    var remaining = new Queue<string>(args.Skip(1));
    string? source = command == "generate" ? null : remaining.Count > 0
        ? remaining.Dequeue()
        : throw new ArgumentException(usage);
    string? launch = null;
    int? seed = null;
    string? gameId = null;
    var repair = false;

    while (remaining.TryDequeue(out var flag))
    {
        switch (flag)
        {
            case "--game" when command == "generate" && gameId is null && remaining.TryDequeue(out var title):
                gameId = title;
                break;
            case "--seed" when command == "generate" && seed is null &&
                remaining.TryDequeue(out var value) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed):
                seed = parsed;
                break;
            case "--play" or "--self-test" when command != "validate" && launch is null:
                launch = flag;
                break;
            case "--repair" when command == "validate" && !repair:
                repair = true;
                break;
            default:
                throw new ArgumentException(usage);
        }
    }

    return new Options(source, gameId ?? "lantern-orchard", seed ?? 42, launch, repair);
}

static async Task<string> ReadManifest(string path)
{
    const int maxCharacters = 16_384;
    using var reader = File.OpenText(path);
    var buffer = new char[maxCharacters + 1];
    var length = await reader.ReadBlockAsync(buffer);
    if (length > maxCharacters)
    {
        throw new InvalidDataException("Game specification exceeds the 16 Ki-character limit.");
    }
    return new string(buffer, 0, length);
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

static async Task<int> Launch(string root, string manifest, string gameId, bool headless)
{
    using var cancellation = new CancellationTokenSource();
    if (headless)
    {
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
    }
    ConsoleCancelEventHandler cancel = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += cancel;
    try
    {
        using var process = GameLauncher.Start(root, manifest, gameId, headless);
        try
        {
            await process.WaitForExitAsync(cancellation.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
            await process.WaitForExitAsync();
            throw;
        }
    }
    finally
    {
        Console.CancelKeyPress -= cancel;
    }
}

record Options(string? Source, string GameId, int Seed, string? Launch, bool Repair);
