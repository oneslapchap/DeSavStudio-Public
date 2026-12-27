using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Only an observed Godot result can populate the local report. These files are never part of a game.
internal static class PlaytestHistory
{
    internal static PlaytestReport FromLog(string manifest, string gameId, string[] lines)
    {
        if (!PrototypeGame.IsId(gameId))
            return new(DateTimeOffset.UtcNow, [new(GameCampaign.Count(manifest) > 1 ? "Campaign controls" : "Gameplay", "pass")]);

        var game = PrototypeGame.Read(manifest);
        string[] expected = ["main", .. Enumerable.Range(1, game.Courses.Count).Select(i => $"course{i}"),
            .. game.BonusRounds, "starlight"];
        var runs = lines.Where(s => s.StartsWith("ROUND_TEST ", StringComparison.Ordinal)).ToArray();
        if (runs.Length != expected.Length) throw new IOException("Godot did not report every playable round.");
        List<PlaytestRound> rounds = [];
        for (int i = 0; i < expected.Length; i++)
        {
            var result = JsonSerializer.Deserialize<PlaytestRound>(runs[i][11..], JsonSerializerOptions.Web);
            if (result is null || result.Mode != expected[i] || result.Status is not ("win" or "loss" or "timeout" or "stalled") ||
                result.Target is < 3 or > 10 || result.Score < 0 || result.Score > result.Target ||
                result.Status == "win" && result.Score != result.Target || !double.IsFinite(result.Seconds) || result.Seconds is < 0 or > 121)
                throw new IOException("Godot returned inconsistent playtest results.");
            rounds.Add(result);
        }
        // Losing a run is useful evidence for a human retest, never permission to spend another CLI call.
        return new(DateTimeOffset.UtcNow, [.. rounds]);
    }

    internal static async Task<PlaytestReport> TestAllAsync(string root, string workspace, GameVersion version, CancellationToken ct)
    {
        var (manifest, id) = (version.Manifest, version.GameId);
        var report = await CodexCandidateTest.VerifyAsync(root, manifest, id, ct);
        if (GameCampaign.Count(manifest) > 1)
        {
            using var doc = JsonDocument.Parse(manifest);
            var levels = doc.RootElement.GetProperty("previousLevels").EnumerateArray().Select(e => e.GetRawText())
                .Append(GameCampaign.Latest(manifest));
            List<PlaytestRound> results = [.. report.Rounds];
            foreach (var level in levels)
            {
                ct.ThrowIfCancellationRequested();
                await CodexCandidateTest.VerifyAsync(root, level, id, ct);
                results.Add(new($"Level {results.Count}", "pass"));
            }
            report = new(DateTimeOffset.UtcNow, [.. results]);
        }
        await SaveAsync(workspace, manifest, report, ct);
        return report;
    }

    private static string FileName(string workspace, string manifest)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ArcadeSpecs.Validate(manifest).Json)));
        return Path.Combine(workspace, "playtest-reports", digest + ".json");
    }

    internal static async Task<PlaytestReport?> ReadAsync(string workspace, string manifest, CancellationToken ct)
    {
        var path = FileName(workspace, manifest);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 16384 || file.LinkTarget is not null || file.Directory?.LinkTarget is not null) return null;
            var report = JsonSerializer.Deserialize<PlaytestReport>(await File.ReadAllTextAsync(path, ct));
            return report is { Rounds.Length: > 0 and <= GameCampaign.Limit + 1 } &&
                report.Rounds.All(r => r is { Mode.Length: > 0 and <= 32, Status: "pass" or "win" or "timeout" or "loss" or "stalled" })
                ? report : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static async Task SaveAsync(string workspace, string manifest, PlaytestReport report, CancellationToken ct)
    {
        var path = FileName(workspace, manifest);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            if (Directory.CreateDirectory(Path.GetDirectoryName(path)!).LinkTarget is not null) return;
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(report), ct);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A reporting failure must not discard a verified game or trigger another paid attempt.
        }
    }
}
