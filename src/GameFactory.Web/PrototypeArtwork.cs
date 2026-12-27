using GameFactory.Core;

namespace GameFactory.Web;

internal static class PrototypeArtwork
{
    // Geometry belongs to the saved version, separate from the model-supplied design.
    // Preserve the artist's previous mesh through balance passes and fixes.
    internal static async Task<PrototypeGame> AttachAsync(PrototypeGame game, string root, Action<string> announce,
        CancellationToken ct, PrototypeGame? parent = null, bool improveGeometry = false)
    {
        if (game.HasPerspective && game.VisualDetail >= 4 && game.ArtStyle == "natural")
            game = game with { Photorealistic = true };
        else if (game.Photorealistic) game = game with { Photorealistic = false };
        if (!game.CanSculpt || BlenderAssets.Executable is null) return game;
        var detail = game.VisualDetail >= 6 ? 2 : game.VisualDetail >= 5 ? 1 : 0;
        var previousTriangles = parent?.Mesh?.Indices.Length / 3 ?? 0;
        if (improveGeometry) detail = Math.Max(1, detail);
        var maximum = game.Platform switch { GamePlatform.Web => 2, GamePlatform.Desktop => 4, _ => 3 };
        if (previousTriangles > 0 && parent!.ArtStyle == game.ArtStyle &&
            game.VisualDetail <= parent.VisualDetail && !improveGeometry) return game;
        announce($"Modeling the {game.Design.Avatar} in Blender and checking its mesh.");
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var mesh = await BlenderAssets.BakeAsync(root, game.Design.Avatar, game.Seed, game.ArtStyle, ct,
                detail, improveGeometry ? previousTriangles : Math.Max(0, previousTriangles - 1), maximum);
            ProductionTrace.Record("Blender", clock.Elapsed, "Baked avatar triangles", mesh?.Indices.Length / 3 ?? 0);
            if (mesh is null || mesh.Indices.Length / 3 < previousTriangles ||
                mesh.Indices.Length / 3 == previousTriangles && parent?.ArtStyle == game.ArtStyle) return game;
            mesh = await MeshOptimizer.OptimizeAsync(root, mesh, ct);
            var result = game with { Mesh = mesh };
            if (System.Text.Encoding.UTF8.GetByteCount(result.ToJson()) > 16384)
                throw new InvalidDataException("The generated mesh exceeds the game data budget.");
            return result;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // A local tool error never spends an extra subscription attempt.
            announce(game.Mesh is null ? "Using the verified shared Blender model." : "Keeping the existing 3D model.");
            return game;
        }
    }
}
