using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Library;
using GameFactory.Repositories;

namespace GameFactory.Web;

internal sealed record SavedMedia(string Directory, DateTimeOffset Created, GameMediaPush? GitHub);
internal sealed record MediaProgress(string VersionId, string Message, bool Running, bool Problem = false);

// No worker, timer or generation hook invokes this service. A user action
// creates one capture, or retries the last verified set without rendering it.
internal sealed class StoreMedia(IGameLibrary library, IGameRepositories repositories, string studioData,
    IStoreCapture capture, CancellationToken stopping = default)
{
    private sealed record Receipt(string Key, DateTimeOffset Created, string[] Hashes, GameMediaPush? GitHub);
    private static readonly string[] Files = ["trailer.mp4", .. Enumerable.Range(1, 5).Select(i => $"screenshot-{i:00}.png")];
    private readonly object sync = new();
    private CancellationTokenSource? active;
    internal MediaProgress? Status => Volatile.Read(ref status);
    private MediaProgress? status;
    internal event Action? Changed;
    internal bool Connected => repositories.Enabled;
    private static string Key(GameVersion v) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{v.GameId}\n{v.Id}\n{v.Manifest}")));
    private string Root(GameVersion v) => Path.Combine(studioData, "store-media", Key(v));

    internal static void SafeDirectory(string path)
    {
        if (new DirectoryInfo(path) is not { Exists: true, LinkTarget: null } dir ||
            dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new MediaException("A store media folder changed. Check the local workspace.");
    }

    private static string[] Digests(string path)
    {
        SafeDirectory(path);
        if (!Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .SequenceEqual(Files.Order(StringComparer.Ordinal)))
            throw new MediaException("The six media files changed. Generate a fresh set before uploading.");
        return Files.Select(name =>
        {
            var file = new FileInfo(Path.Combine(path, name));
            if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                file.Length < 1 || file.Length > (name == Files[0] ? 70L : 12L) * 1024 * 1024)
                throw new MediaException("One of the recorded files is missing or too large.");
            using var stream = file.OpenRead();
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }).ToArray();
    }

    // Only the checked GitHub URL and a path derived from the exact game
    // version may enter the UI. Never follow a directory from the receipt.
    private (SavedMedia Saved, Receipt Record)? Read(GameVersion version)
    {
        var root = Root(version);
        if (!Directory.Exists(root)) return null;
        SafeDirectory(Path.GetDirectoryName(root)!);
        SafeDirectory(root);
        foreach (var run in Directory.EnumerateDirectories(root).Where(d => Regex.IsMatch(Path.GetFileName(d),
            @"\A[0-9]{19}-[a-f0-9]{32}\z")).OrderDescending(StringComparer.Ordinal))
        {
            SafeDirectory(run);
            var file = new FileInfo(Path.Combine(run, "receipt.json"));
            if (!file.Exists || file.LinkTarget is not null || file.Length is < 1 or > 4096) continue;
            var record = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(file.FullName));
            if (record?.Key != Key(version) || record.Hashes?.Length != Files.Length) continue;
            if (record.GitHub is { } remote && (remote.Commit is not { Length: 40 } ||
                !remote.Commit.All(char.IsAsciiHexDigitLower) || remote.Url is null || !Regex.IsMatch(remote.Url,
                    @"\Ahttps://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9_.-]+/tree/" + remote.Commit + @"/[a-f0-9]{40}-[a-f0-9]{64}\z")))
                throw new MediaException("An invalid media link was ignored.");
            var folder = Path.Combine(run, "files");
            SafeDirectory(folder);
            return (new(folder, record.Created, record.GitHub), record);
        }
        return null;
    }

    internal SavedMedia? Last(GameVersion version)
    {
        try { return Read(version)?.Saved; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or MediaException) { return null; }
    }

    private static void Save(string run, Receipt receipt)
    {
        var tmp = Path.Combine(run, $"{Guid.NewGuid():N}.tmp");
        using (var stream = File.Open(tmp, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(stream, receipt);
        File.Move(tmp, Path.Combine(run, "receipt.json"), overwrite: true);
    }

    internal void Cancel(string version)
    {
        lock (sync) if (status?.VersionId == version) active?.Cancel();
    }

    private async Task EnsureVisible(GameVersion version)
    {
        var current = (await library.ReadAsync()).VisibleVersions.SingleOrDefault(x => x.Id == version.Id);
        if (current is null || Key(current) != Key(version))
            throw new MediaException("That version is no longer in the Library. No upload was started.");
    }

    internal async Task RunAsync(GameVersion version, bool retry)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        lock (sync)
        {
            if (active is not null) return;
            active = session;
            status = new(version.Id, "Checking the selected version.", true);
        }
        var token = session.Token;
        void Report(string message)
        {
            Volatile.Write(ref status, new(version.Id, message, true));
            Changed?.Invoke();
        }
        async Task<string> Work()
        {
            token.ThrowIfCancellationRequested();
            await EnsureVisible(version);
            if (!retry)
            {
                var parent = Path.Combine(studioData, "store-media");
                Directory.CreateDirectory(parent);
                SafeDirectory(parent);
                var root = Root(version);
                Directory.CreateDirectory(root);
                SafeDirectory(root);
                var now = DateTimeOffset.UtcNow;
                var run = Directory.CreateDirectory(Path.Combine(root, $"{now.UtcTicks:D19}-{Guid.NewGuid():N}"));
                var directory = Directory.CreateDirectory(Path.Combine(run.FullName, "files")).FullName;
                try
                {
                    await capture.RenderAsync(version, directory, Report, token);
                    token.ThrowIfCancellationRequested();
                    Save(run.FullName, new(Key(version), now, Digests(directory), null));
                }
                catch
                {
                    try { run.Delete(recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    throw;
                }
            }
            if (!Connected) return "Saved locally. GitHub sync is off. You can upload this set later.";
            var (saved, record) = Read(version) ?? throw new MediaException("Generate a local set before uploading.");
            if (record.GitHub is not null) return "This set is already on GitHub.";
            Report("Checking the six files and saving them to the private game repository.");
            if (!Digests(saved.Directory).SequenceEqual(record.Hashes))
                throw new MediaException("Local media changed. Generate a fresh set to upload.");
            await EnsureVisible(version);
            token.ThrowIfCancellationRequested();
            var remote = await repositories.PushMediaAsync(version.GameId, version.Id, saved.Directory, token);
            Save(Path.GetDirectoryName(saved.Directory)!, record with { GitHub = remote });
            return "Saved locally and on the game’s private studio-media branch.";
        }

        string message;
        bool problem = false;
        try
        {
            Changed?.Invoke();
            message = await Work();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            message = "Stopped. Completed media sets are still available.";
        }
        catch (Exception error)
        {
            problem = true;
            message = error switch
            {
                RepositoryException => "Local files are ready. " + error.Message,
                MediaException => error.Message,
                _ => "Could not finish store media. Check the game, available storage and local tools."
            };
        }
        lock (sync)
        {
            active = null;
            status = new(version.Id, message, false, problem);
        }
        Changed?.Invoke();
    }
}
