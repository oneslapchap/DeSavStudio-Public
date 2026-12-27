using GameFactory.Resources;

namespace GameFactory.Web;

internal sealed class LocalResourceProbe(string dataDirectory, ILogger<LocalResourceProbe>? logger = null)
{
    internal ResourceDecision Check()
    {
        var policy = new ProductionResourcePolicy(TimeProvider.System, Read, new ResourceLimits(PauseOnBattery: false));
        return policy.Evaluate(new ResourceRunState());
    }

    private ResourceSnapshot Read()
    {
        try
        {
            return ReadSnapshot();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            logger?.LogWarning(error, "Unable to sample local disk or memory.");
            throw;
        }
    }

    private ResourceSnapshot ReadSnapshot()
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)) + Path.DirectorySeparatorChar;
        var disk = DriveInfo.GetDrives()
            .Where(drive => directory.StartsWith(Path.EndsInDirectorySeparator(drive.Name)
                ? drive.Name : drive.Name + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .OrderByDescending(drive => drive.Name.Length)
            .First();
        var availableMemory = OperatingSystem.IsMacOS() ? ReadMacMemory() : ReadManagedMemory();
        return new ResourceSnapshot(disk.AvailableFreeSpace, availableMemory, false, 0);
    }

    private static long ReadManagedMemory()
    {
        var memory = GC.GetGCMemoryInfo();
        return Math.Max(0, memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes);
    }

    private static long ReadMacMemory()
    {
        var output = RunProbe("/usr/bin/vm_stat");
        var pageSize = System.Text.RegularExpressions.Regex.Match(output, @"page size of (\d+) bytes");
        if (!pageSize.Success || !long.TryParse(pageSize.Groups[1].Value, out var bytesPerPage))
        {
            return -1;
        }
        long pages = 0;
        foreach (var label in new[] { "Pages free", "Pages inactive", "Pages speculative" })
        {
            var match = System.Text.RegularExpressions.Regex.Match(output, $@"(?m)^{label}:\s+(\d+)");
            if (!match.Success || !long.TryParse(match.Groups[1].Value, out var count))
            {
                return -1;
            }
            pages += count;
        }
        return pages * bytesPerPage;
    }

    private static string RunProbe(string executable, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Resource probe did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(2000))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            throw new IOException("Resource probe timed out.");
        }
        return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : throw new IOException("Resource probe failed.");
    }
}
