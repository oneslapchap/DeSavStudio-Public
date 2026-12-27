using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using GameFactory.Development;

if (args is ["record", "--model", var receivedModel, "--project", var project, "--base", var receivedRevision])
{
    string input = await Console.In.ReadToEndAsync();
    var before = File.ReadAllText("src/feature.txt");
    var pending = File.ReadAllText("src/pending.txt");
    var request = JsonSerializer.Deserialize<JobInput>(input)!;
    if (request.Action == "wait")
    {
        await Task.Delay(TimeSpan.FromSeconds(30));
    }
    if (request.Action == "outside")
    {
        await File.WriteAllTextAsync("unexpected.txt", "out of scope");
    }
    await File.WriteAllTextAsync("src/feature.txt", request.Contents);
    Console.Write(JsonSerializer.Serialize(new Observation(args, Directory.GetCurrentDirectory(), before, pending, input)));
    return 0;
}

var fixture = Directory.CreateTempSubdirectory("desav-dev-tests-");
try
{
    string repository = Path.Combine(fixture.FullName, "sample \"owner\" project");
    Directory.CreateDirectory(Path.Combine(repository, "src"));
    File.WriteAllText(Path.Combine(repository, "src/feature.txt"), "committed baseline");
    File.WriteAllText(Path.Combine(repository, "src/pending.txt"), "committed before pending change");
    File.WriteAllText(Path.Combine(repository, "owner.txt"), "committed owner file");
    Git(repository, "init", "-q");
    Git(repository, "add", ".");
    Git(repository, "-c", "user.name=Development Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "Fixture base");
    string revision = Git(repository, "rev-parse", "HEAD").Trim();
    File.WriteAllText(Path.Combine(repository, "src/pending.txt"), "approved pending change");
    File.WriteAllText(Path.Combine(repository, "owner.txt"), "unrelated owner edit");
    string sourceStatus = Git(repository, "status", "--short");

    DevelopmentCheckpoint original = DevelopmentRunner.Capture(repository, revision, ["src/feature.txt", "src/pending.txt"]);
    string self = Environment.ProcessPath!;
    var runner = Path.GetFileNameWithoutExtension(self) == "dotnet"
        ? new DevelopmentRunner(self, Assembly.GetExecutingAssembly().Location, "record")
        : new DevelopmentRunner(self, "record");
    TimeSpan deadline = TimeSpan.FromSeconds(10);

    string modelA = "offline \"model A\"";
    string firstInput = JsonSerializer.Serialize(new JobInput("edit", "first accepted change", "literal \"quoted\" input"));
    var first = await runner.RunAsync(original, modelA, firstInput, deadline,
        candidate => candidate.ApprovedFiles["src/feature.txt"] == "first accepted change");
    Require(first.Accepted, "first edit passes independent verification");
    Require(first.Changes is [{ Path: "src/feature.txt", Before: "committed baseline", After: "first accepted change" }],
        "review artifact preserves before and after text");
    var firstRecorded = JsonSerializer.Deserialize<Observation>(first.WorkerOutput)!;
    Require(firstRecorded.Args.SequenceEqual(["record", "--model", modelA, "--project", firstRecorded.WorkingDirectory, "--base", revision])
        && firstRecorded.Input == firstInput && firstRecorded.WorkingDirectory != repository
        && Path.GetFileName(firstRecorded.WorkingDirectory).Contains(" 'scope' ", StringComparison.Ordinal),
        "R14 exact approved arguments, project path and stdin at the actual process boundary");
    Require(!Directory.Exists(firstRecorded.WorkingDirectory), "candidate directory removed after run");
    Console.WriteLine("R14 passed");

    string modelB = "offline/model B";
    var saved = JsonSerializer.Deserialize<DevelopmentCheckpoint>(JsonSerializer.Serialize(first.Checkpoint))!;
    var resumed = await runner.RunAsync(saved, modelB,
        JsonSerializer.Serialize(new JobInput("edit", "invalid second change", "resume fixture")),
        deadline, candidate => candidate.ApprovedFiles["src/feature.txt"] == "required result");
    var resumedRecorded = JsonSerializer.Deserialize<Observation>(resumed.WorkerOutput)!;
    Require(resumedRecorded.Args[2] == modelB && resumedRecorded.Args[^1] == revision &&
        resumedRecorded.Before == "first accepted change" && resumedRecorded.Pending == "approved pending change",
        "R10 switched model sees the same base, accepted change and saved pending patch after reload");
    Require(File.ReadAllText(Path.Combine(repository, "owner.txt")) == "unrelated owner edit" &&
        Git(repository, "rev-parse", "HEAD").Trim() == revision && Git(repository, "status", "--short") == sourceStatus,
        "R10 leaves the unrelated owner changes and branch intact");
    Console.WriteLine("R10 passed");

    Require(!resumed.Accepted && ReferenceEquals(resumed.Checkpoint, saved) &&
        resumed.Changes is [{ Before: "first accepted change", After: "invalid second change" }] &&
        File.ReadAllText(Path.Combine(repository, "src/feature.txt")) == "committed baseline",
        "R15 failed verification preserves last accepted checkpoint and leaves source intact");
    Console.WriteLine("R15 passed");

    var rejectedScope = await runner.RunAsync(saved, modelB,
        JsonSerializer.Serialize(new JobInput("outside", "invalid", "scope fixture")), deadline, _ => true);
    Require(!rejectedScope.Accepted && ReferenceEquals(rejectedScope.Checkpoint, saved), "rejects out-of-scope fixture changes");
    var timeout = await runner.RunAsync(saved, modelB,
        JsonSerializer.Serialize(new JobInput("wait", "invalid", "timeout fixture")), TimeSpan.FromMilliseconds(250), _ => true);
    Require(!timeout.Accepted && timeout.WorkerExitStatus == 124, "bounded fixture timeout");
    Console.WriteLine("DEVELOPMENT_TEST_PASS");
}
finally
{
    fixture.Delete(recursive: true);
}

return 0;

static string Git(string directory, params string[] arguments)
{
    var start = new ProcessStartInfo("/usr/bin/git")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (string argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }
    using var process = Process.Start(start)!;
    string output = process.StandardOutput.ReadToEnd();
    string error = process.StandardError.ReadToEnd();
    if (!process.WaitForExit(5_000) || process.ExitCode != 0)
    {
        throw new Exception($"Fixture git command failed: {error}");
    }
    return output;
}

static void Require(bool condition, string evidence)
{
    if (!condition)
    {
        throw new Exception(evidence);
    }
}

internal sealed record JobInput(string Action, string Contents, string Note);
internal sealed record Observation(string[] Args, string WorkingDirectory, string Before, string Pending, string Input);
