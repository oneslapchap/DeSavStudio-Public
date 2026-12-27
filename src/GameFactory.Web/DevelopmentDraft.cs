using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Production;

namespace GameFactory.Web;

internal sealed partial class CodexProduction
{
    // One private, replaceable draft per approval. Only its final state enters
    // the Library, where versions are immutable and can be synchronized.
    private sealed record DevelopmentDraft(GameVersion Version, IReadOnlyList<string> Summary);
    private const string DraftFile = "development.json";

    private static async Task<GameVersion> ReadPrototypeDraftAsync(ProductionJob job, ApprovedFormat spec)
    {
        var manifest = await ReadVerifiedAsync(job, spec);
        string title;
        if (PrototypeGame.IsId(job.GameId))
        {
            var game = PrototypeGame.Read(manifest);
            if (spec.Format != "prototype" || game.Edition != 0 || game.Dimension != spec.Dimension ||
                spec.Mechanics?.Contains(game.Design.Mechanic) != true)
                throw new InvalidDataException("The initial prototype differs from its approval.");
            title = game.Design.Title;
        }
        else
        {
            var game = OriginalGame.Read(manifest);
            if (game.Design.Goal != spec.Goal || (game.Dimension ?? "2d") != spec.Dimension ||
                game.Endless != (spec.Format == "endless") || GameCampaign.Count(manifest) != 1)
                throw new InvalidDataException("The initial game differs from its approval.");
            title = game.Design.Title;
        }
        return new($"codex-{job.Id}", job.GameId, title, manifest, null, DateTimeOffset.UtcNow);
    }

    private async Task CheckpointAsync(ActiveBatch batch, GameVersion version, GameVersion baseline, CancellationToken ct)
    {
        var first = batch.Plan.Jobs[0].Source is null;
        var changes = UpgradeSummary.Describe(baseline, version);
        var summary = first ? UpgradeSummary.Created(baseline).Concat(changes).Distinct().ToArray() : changes;
        var draft = new DevelopmentDraft(version, summary);
        var path = Path.Combine(Root, batch.Id, DraftFile);
        var temp = path + ".tmp";
        await control.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(draft), ct);
            File.Move(temp, path, overwrite: true);
            batch.Draft = draft;
        }
        finally
        {
            control.Release();
            File.Delete(temp);
        }
    }

    private async Task FinishDevelopmentAsync(ActiveBatch batch, string message)
    {
        await control.WaitAsync();
        try { await SaveDevelopmentAsync(batch, message); }
        finally { control.Release(); }
    }

    // Serialized with Stop and checkpoint replacement. Cancellation during an
    // unfinished design keeps the most recent verified work.
    private async Task SaveDevelopmentAsync(ActiveBatch batch, string message)
    {
        if (batch.Activity.Read().FinishedAt is not null) return;
        if (batch.Draft is not { } draft)
        {
            batch.Activity.Update($"{message} No new playable changes were verified.", finished: true);
            return;
        }
        var version = draft.Version;
        if (version.ParentId is null)
            await library.SaveVersionAsync(version);
        else if (!await library.TryAppendVersionAsync(version, CancellationToken.None))
        {
            batch.Activity.Update("The game changed elsewhere. Studio stopped before saving the upgrade.", finished: true);
            return;
        }
        batch.Activity.CompleteDevelopment(version.Id, message, draft.Summary);
    }

    internal IReadOnlyList<string>? SavedSummary(GameVersion version)
    {
        if (version.Id.Length != 40 || !version.Id.StartsWith("codex-", StringComparison.Ordinal) ||
            !version.Id.EndsWith("-0", StringComparison.Ordinal) || !Guid.TryParseExact(version.Id[6..^2], "N", out _))
            return null;
        var path = Path.Combine(Root, version.Id[6..^2], DraftFile);
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= 131072 }) return null;
            var draft = JsonSerializer.Deserialize<DevelopmentDraft>(File.ReadAllText(path));
            return draft?.Version == version ? draft.Summary : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not read the summary for version {Id}.", version.Id);
            return null;
        }
    }

    private async Task RecoverDraftAsync(string folder, JsonElement approval)
    {
        var item = approval.GetProperty("Jobs").EnumerateArray().Single();
        var id = approval.GetProperty("Id").GetString();
        if (!Guid.TryParseExact(id, "N", out _) || Path.GetFileName(folder) != id || item.GetProperty("Id").GetString() != $"{id}-0")
            throw new InvalidDataException("Invalid development approval.");
        var snapshot = await library.ReadAsync();
        if (snapshot.Versions.Any(version => version.Id == $"codex-{id}-0")) return;
        var file = new FileInfo(Path.Combine(folder, DraftFile));
        if (file.Length > 131072) throw new InvalidDataException("Oversized development draft.");
        var draft = JsonSerializer.Deserialize<DevelopmentDraft>(await File.ReadAllTextAsync(file.FullName));
        var parentId = approval.GetProperty("SourceVersionId").GetString();
        if (draft?.Version is not { } version || version.Id != $"codex-{id}-0" || version.ParentId != parentId ||
            version.GameId != item.GetProperty("GameId").GetString() || ArcadeSpecs.Validate(version.Manifest).GameId != version.GameId ||
            GamePlatform.Read(version.Manifest) != approval.GetProperty("Platform").GetString() ||
            !approval.GetProperty("AllowMature").GetBoolean() && GameAudience.RequiresOptIn(version.GameId, version.Manifest))
            throw new InvalidDataException("The saved draft differs from its development approval.");
        var parent = parentId is null ? null : snapshot.VisibleVersions.Single(v => v.Id == parentId && v.GameId == version.GameId);
        GameOffers.CheckApproval(version.Manifest, parent is null ? approval.GetProperty("Offer").GetString()! : GameOffers.Read(parent.Manifest));
        if (PrototypeGame.IsId(version.GameId))
        {
            var game = PrototypeGame.Read(version.Manifest);
            if (game.Dimension != item.GetProperty("Dimension").GetString() ||
                !item.GetProperty("Mechanics").EnumerateArray().Any(option => option.GetString() == game.Design.Mechanic))
                throw new InvalidDataException("The draft changed the approved interaction.");
            if (parent is not null)
            {
                var before = PrototypeGame.Read(parent.Manifest);
                approval.GetProperty("Locks").Deserialize<PrototypeLocks>().Check(before, game, game.Courses.Count > before.Courses.Count);
                if (game.Design.Title != before.Design.Title || game.Design.Avatar != before.Design.Avatar ||
                    !game.Courses.Take(before.Courses.Count).SequenceEqual(before.Courses) || game.VisualDetail < before.VisualDetail)
                    throw new InvalidDataException("The draft changed the saved game identity or history.");
            }
        }
        else if (OriginalGame.IsId(version.GameId) && parent is null &&
                 OriginalGame.Read(version.Manifest).Design.Goal != item.GetProperty("Goal").GetString())
            throw new InvalidDataException("The draft changed the approved goal.");
        await CodexCandidateTest.VerifyAsync(projectRoot, version.Manifest, version.GameId, CancellationToken.None, studioData);
        if (parent is null) await library.SaveVersionAsync(version);
        else await library.TryAppendVersionAsync(version, CancellationToken.None);
    }
}
