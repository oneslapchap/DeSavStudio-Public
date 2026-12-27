using System.Security.Cryptography;
using System.Text;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

public static class LegacyGames
{
    // Only the explicit migration command scans historical CLI outputs and
    // play directories. Replaying a game does not normally create a version.
    public static async Task<int> ImportAsync(IGameLibrary library, string projectRoot, string dataDirectory, CancellationToken ct)
    {
        var existing = (await library.ReadAsync()).Versions;
        var seen = existing.Select(v => ArcadeSpecs.Validate(v.Manifest).Json).ToHashSet(StringComparer.Ordinal);
        var count = 0;
        var archive = new GameArchive(new StandalonePackage(projectRoot));
        var runs = Manifests(Path.Combine(projectRoot, "runs"), 1);
        var plays = Manifests(Path.Combine(dataDirectory, "plays"), 2);
        foreach (var file in runs.Concat(plays).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (new FileInfo(file).Length > 65536)
                throw new RepositoryException("An oversized legacy game needs manual review.");
            var (gameId, json) = ArcadeSpecs.Validate(await File.ReadAllTextAsync(file, ct));
            if (!seen.Add(json)) continue;
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            var first = existing.FirstOrDefault(v => v.GameId == gameId && v.ParentId is null);
            var title = PrototypeGame.IsId(gameId) ? PrototypeGame.Read(json).Design.Title :
                OriginalGame.IsId(gameId) ? OriginalGame.Read(json).Design.Title : gameId;
            var candidate = new GameVersion("legacy-" + digest, gameId, title + " · legacy " + digest[..8], json,
                first?.Id, new DateTimeOffset(File.GetLastWriteTimeUtc(file)));
            var scratch = Directory.CreateTempSubdirectory("desav-legacy-");
            try
            {
                GameArchive.Write(scratch.FullName, archive.Files(candidate, null));
                await archive.VerifyAsync(scratch.FullName, candidate, ct);
                await library.SaveVersionAsync(candidate);
                count++;
            }
            finally { scratch.Delete(true); }
        }
        return count;
    }

    private static IEnumerable<string> Manifests(string path, int depth)
    {
        if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) yield break;
        if (depth == 0)
        {
            var file = Path.Combine(path, "game.json");
            if (File.Exists(file) && !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) yield return file;
            yield break;
        }
        foreach (var dir in Directory.EnumerateDirectories(path))
            foreach (var file in Manifests(dir, depth - 1)) yield return file;
    }
}
