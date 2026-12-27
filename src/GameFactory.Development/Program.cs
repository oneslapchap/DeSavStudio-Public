using System.Reflection;
using System.Text.Json;
using GameFactory.Development;

try
{
    if (args is ["capture", var source, var revision, .. var paths] && paths.Length > 0)
    {
        var checkpoint = DevelopmentRunner.Capture(source, revision, paths);
        Console.WriteLine(await SaveArtifactAsync(checkpoint, "checkpoint.json"));
        return 0;
    }

    if (args is ["simulate", var checkpointFile, var model, var file, var expected])
    {
        DevelopmentRunner.ValidatePath(file);
        using var checkpointStream = File.OpenRead(checkpointFile);
        if (checkpointStream.Length > 7_000_000)
        {
            throw new InvalidDataException("Checkpoint exceeds the fixture size limit.");
        }

        var checkpoint = await JsonSerializer.DeserializeAsync<DevelopmentCheckpoint>(checkpointStream)
            ?? throw new InvalidDataException("Checkpoint is empty.");
        string self = Environment.ProcessPath ?? throw new IOException("Unable to identify the fixture host.");
        var runner = Path.GetFileNameWithoutExtension(self) == "dotnet"
            ? new DevelopmentRunner(self, Assembly.GetExecutingAssembly().Location, "fixture-worker")
            : new DevelopmentRunner(self, "fixture-worker");
        var result = await runner.RunAsync(checkpoint, model, await ReadInputAsync(), TimeSpan.FromSeconds(15),
            candidate => candidate.ApprovedFiles.TryGetValue(file, out string? value) && value == expected);
        var directory = Directory.CreateTempSubdirectory("desav-dev-evidence-");
        Console.WriteLine(await SaveArtifactAsync(result, "review.json", directory.FullName));
        Console.WriteLine(await SaveArtifactAsync(result.Checkpoint, "checkpoint.json", directory.FullName));
        return result.Accepted ? 0 : 1;
    }

    if (args is ["fixture-worker", "--model", _, "--project", var project, "--base", _] &&
        project == Directory.GetCurrentDirectory() && Path.GetFileName(project).StartsWith("desav-dev-", StringComparison.Ordinal))
    {
        var edit = JsonSerializer.Deserialize<FixtureEdit>(await ReadInputAsync())
            ?? throw new InvalidDataException("Fixture request is empty.");
        DevelopmentRunner.ValidatePath(edit.File);
        string target = project;
        foreach (string segment in edit.File.Split('/'))
        {
            target = Path.Combine(target, segment);
            if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Fixture targets cannot use symbolic links.");
            }
        }
        await File.WriteAllTextAsync(target, edit.Content);
        return 0;
    }

    Console.Error.WriteLine("Usage: capture SOURCE GIT_REVISION FILE... | simulate CHECKPOINT MODEL EXPECTED_FILE EXPECTED_CONTENT");
    return 2;
}
catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

static async Task<string> ReadInputAsync()
{
    char[] buffer = new char[DevelopmentRunner.MaximumCharacters + 1];
    int length = await Console.In.ReadBlockAsync(buffer);
    if (length > DevelopmentRunner.MaximumCharacters)
    {
        throw new InvalidDataException("Fixture input exceeds the configured limit.");
    }
    return new string(buffer, 0, length);
}

static async Task<string> SaveArtifactAsync<T>(T payload, string file, string? directory = null)
{
    var location = directory ?? Directory.CreateTempSubdirectory("desav-dev-evidence-").FullName;
    string path = Path.Combine(location, file);
    await using (var stream = new FileStream(path, FileMode.CreateNew))
    {
        await JsonSerializer.SerializeAsync(stream, payload, new JsonSerializerOptions { WriteIndented = true });
    }
    if (!OperatingSystem.IsWindows())
    {
        File.SetUnixFileMode(path, UnixFileMode.UserRead);
    }
    return path;
}

internal sealed record FixtureEdit(string File, string Content);
