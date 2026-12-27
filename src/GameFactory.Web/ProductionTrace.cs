using System.Diagnostics;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

// Keep concurrent requests and private attempts attributed to the right final version.
internal sealed class ProductionTrace : IDisposable
{
    private static readonly AsyncLocal<ProductionTrace?> Current = new();
    private readonly ProductionTrace? previous;
    private readonly ToolSpendLedger ledger;
    private readonly string game, version;

    internal ProductionTrace(ToolSpendLedger ledger, string game, string version)
    {
        (this.ledger, this.game, this.version) = (ledger, game, version);
        previous = Current.Value;
        Current.Value = this;
    }
    public void Dispose() => Current.Value = previous;

    internal static void Record(string tool, TimeSpan duration, string label, long units = 1)
    {
        if (Current.Value is not { } trace) return;
        try
        {
            trace.ledger.RecordLocal(Guid.NewGuid().ToString("N"), trace.game, trace.version,
                tool, duration, label, units);
        }
        catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
        {
            // Diagnostics must never cause a subscription job to be retried.
            Trace.TraceWarning("Local tool receipt unavailable for {0}.", tool);
        }
    }
}

internal record ProductionPlan(string Genre, string Art, string Target, string Tier, string Model, string[] Checks)
{
    internal static ProductionPlan For(GameVersion version)
    {
        var target = GamePlatform.Read(version.Manifest);
        var checks = new List<string> { "Gameplay replay", "Rendered interaction", "Sound bank and mix", "Frame comparison" };
        if (target == GamePlatform.Web) checks.Add("Chrome WebGL and input");
        if (PrototypeGame.IsId(version.GameId))
        {
            var game = PrototypeGame.Read(version.Manifest);
            var tier = game.Complexity >= 4 || game.VisualDetail >= 4 ? "Showcase" : game.Complexity <= 2 ? "Compact" : "Standard";
            if (game.HasPerspective) checks.Add("Scene contrast and motion");
            if (game.Cues.Count > 0) checks.Add("Encounter coverage");
            var model = game.CanSculpt ? $"Blender {game.Design.Avatar} · {game.ArtStyle} · detail {game.VisualDetail}" :
                game.Dimension == "2d" ? "Illustrated sprites" : "Shared sculpted scene";
            return new(game.Design.Genre, $"{game.ArtStyle} · {game.Design.Theme} · {game.Design.Accent} · {game.Weather}",
                target, $"{tier} · complexity {game.Complexity}/5", model, [..checks]);
        }
        if (GameCampaign.Count(version.Manifest) > 1) checks.Add("All levels");
        if (OriginalGame.IsId(version.GameId))
        {
            var board = OriginalGame.Read(version.Manifest);
            return new(board.Design.Goal, $"{board.View} · {board.Design.Hero}", target,
                board.Endless ? "Endless" : "Puzzle", "Reusable board pieces", [..checks]);
        }
        return new(version.GameId, "Shared arcade art", target, "Arcade", "Pinned scene", [..checks]);
    }
}
