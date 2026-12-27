using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;

namespace GameFactory.Development;

public sealed record DevelopmentCheckpoint(string BaseRevision, ImmutableDictionary<string, string> ApprovedFiles);
public sealed record DevelopmentEdit(string Path, string Before, string After);
public sealed record DevelopmentRun(
    bool Accepted,
    string Reason,
    string RequestedModel,
    int WorkerExitStatus,
    DevelopmentCheckpoint Checkpoint,
    ImmutableArray<DevelopmentEdit> Changes,
    string WorkerOutput);

public sealed class DevelopmentRunner
{
    internal const int MaximumCharacters = 32_768;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string executable;
    private readonly string[] prefix;

    // This runner is deliberately restricted to approved, offline fixtures.
    // The executable and protocol prefix are trusted host configuration.
    public DevelopmentRunner(string approvedFixtureExecutable, params string[] fixtureArguments)
    {
        if (!Path.IsPathFullyQualified(approvedFixtureExecutable) || !File.Exists(approvedFixtureExecutable))
        {
            throw new ArgumentException("An absolute path to the approved fixture executable is required.");
        }

        executable = approvedFixtureExecutable;
        prefix = fixtureArguments.ToArray();
    }

    public static DevelopmentCheckpoint Capture(string sourceDirectory, string baseRevision, IEnumerable<string> approvedPaths)
    {
        ValidateRevision(baseRevision);
        string source = Path.GetFullPath(sourceDirectory);
        RejectLink(source);
        var files = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (string relative in approvedPaths)
        {
            ValidatePath(relative);
            if (files.Count == 32)
            {
                throw new ArgumentException("A fixture scope may contain at most 32 approved files.");
            }

            string path = source;
            foreach (string segment in relative.Split('/'))
            {
                path = Path.Combine(path, segment);
                RejectLink(path);
            }

            files.Add(relative, ReadScopedFile(path));
        }

        if (files.Count == 0)
        {
            throw new ArgumentException("At least one approved file is required.");
        }
        return new DevelopmentCheckpoint(baseRevision, files.ToImmutable());
    }

    public async Task<DevelopmentRun> RunAsync(DevelopmentCheckpoint checkpoint, string requestedModel, string approvedInput,
        TimeSpan timeout, Func<DevelopmentCheckpoint, bool> verify, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verify);
        ValidateRevision(checkpoint.BaseRevision);
        if (checkpoint.ApprovedFiles.Count is < 1 or > 32 ||
            string.IsNullOrWhiteSpace(requestedModel) || requestedModel.Length > 256 ||
            approvedInput.Length > MaximumCharacters || timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentException("The approved scope, model, input or timeout is outside fixture limits.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var workingCopy = Directory.CreateTempSubdirectory("desav-dev-fixture 'scope' ");
        try
        {
            foreach ((string relative, string contents) in checkpoint.ApprovedFiles)
            {
                ValidatePath(relative);
                if (StrictUtf8.GetByteCount(contents) > MaximumCharacters)
                {
                    throw new InvalidDataException("A checkpoint file exceeds the fixture size limit.");
                }
                string path = Path.Combine(workingCopy.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, contents, StrictUtf8, cancellationToken);
            }

            (int status, string output) = await DispatchAsync(ResolveDirectory(workingCopy.FullName), checkpoint.BaseRevision,
                requestedModel, approvedInput, timeout, cancellationToken);
            if (status != 0)
            {
                return new DevelopmentRun(false, "Fixture exited unsuccessfully or exceeded its time limit.",
                    requestedModel, status, checkpoint, [], output);
            }

            DevelopmentCheckpoint candidate;
            try
            {
                var files = ReadCandidate(workingCopy.FullName, checkpoint.ApprovedFiles);
                candidate = checkpoint with { ApprovedFiles = files };
            }
            catch (Exception error) when (error is IOException or InvalidDataException or DecoderFallbackException)
            {
                return new DevelopmentRun(false, "Fixture made an invalid or out-of-scope edit.",
                    requestedModel, status, checkpoint, [], output);
            }

            var changes = candidate.ApprovedFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Where(pair => pair.Value != checkpoint.ApprovedFiles[pair.Key])
                .Select(pair => new DevelopmentEdit(pair.Key, checkpoint.ApprovedFiles[pair.Key], pair.Value))
                .ToImmutableArray();

            return verify(candidate)
                ? new DevelopmentRun(true, "Independent fixture verification passed.", requestedModel, status, candidate, changes, output)
                : new DevelopmentRun(false, "Independent fixture verification failed.", requestedModel, status, checkpoint, changes, output);
        }
        finally
        {
            workingCopy.Delete(recursive: true);
        }
    }

    private async Task<(int ExitCode, string Output)> DispatchAsync(string project, string revision, string model,
        string input, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = project,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        foreach (string argument in prefix.Concat(["--model", model, "--project", project, "--base", revision]))
        {
            start.ArgumentList.Add(argument);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start the approved fixture.");
        try
        {
            Task<string> output = ReadBoundedAsync(process.StandardOutput, limit.Token);
            Task<string> error = ReadBoundedAsync(process.StandardError, limit.Token);
            await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token);
            await error;
            return (process.ExitCode, await output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (124, "");
        }
        catch (InvalidDataException)
        {
            return (125, "");
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        char[] contents = new char[MaximumCharacters + 1];
        int length = await reader.ReadBlockAsync(contents.AsMemory(), cancellationToken);
        if (length > MaximumCharacters)
        {
            throw new InvalidDataException("The fixture output exceeds the configured limit.");
        }
        return new string(contents, 0, length);
    }

    private static ImmutableDictionary<string, string> ReadCandidate(string root,
        ImmutableDictionary<string, string> approved)
    {
        var candidate = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.TryPop(out string? folder))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                FileAttributes attributes = RejectLink(entry);
                string relative = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/');
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!approved.Keys.Any(path => path.StartsWith(relative + "/", StringComparison.Ordinal)))
                    {
                        throw new InvalidDataException("Fixture created a directory outside the approved scope.");
                    }
                    folders.Push(entry);
                }
                else
                {
                    if (!approved.ContainsKey(relative))
                    {
                        throw new InvalidDataException("Fixture created a file outside the approved scope.");
                    }
                    candidate.Add(relative, ReadScopedFile(entry));
                }
            }
        }

        if (candidate.Count != approved.Count)
        {
            throw new InvalidDataException("Fixture removed an approved file.");
        }
        return candidate.ToImmutable();
    }

    private static string ResolveDirectory(string path)
    {
        string directory = Path.GetPathRoot(path)!;
        foreach (string part in path[directory.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Combine(directory, part));
            directory = next.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next.FullName;
        }
        return directory;
    }

    private static FileAttributes RejectLink(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Fixture paths cannot use symbolic links.");
        }
        return attributes;
    }

    private static string ReadScopedFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaximumCharacters)
        {
            throw new InvalidDataException("A checkpoint file exceeds the fixture size limit.");
        }

        using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: false);
        var contents = new char[MaximumCharacters + 1];
        int count = reader.ReadBlock(contents);
        if (count > MaximumCharacters || Array.IndexOf(contents, '\0', 0, count) >= 0)
        {
            throw new InvalidDataException("Checkpoint files must be bounded UTF-8 text.");
        }
        return new string(contents, 0, count);
    }

    internal static void ValidatePath(string relative)
    {
        if (relative.Length is < 1 or > 256 || relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(segment => segment.Length == 0 || segment.StartsWith('.') || segment.Any(char.IsControl)))
        {
            throw new ArgumentException("Use an explicitly approved non-hidden relative file path.");
        }
    }

    private static void ValidateRevision(string revision)
    {
        if (revision.Length is not (40 or 64) || !revision.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("A full Git base revision is required.");
        }
    }
}
