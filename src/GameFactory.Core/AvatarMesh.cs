using System.Text.Json.Serialization;

namespace GameFactory.Core;

// Godot uses clockwise triangles. Coordinates represent thousandths of a unit.
// No paths, executable data, materials or tool-specific metadata enter a game.
public sealed record AvatarMesh(
    [property: JsonPropertyName("vertices")] int[] Vertices,
    [property: JsonPropertyName("indices")] int[] Indices)
{
    public const int MaxVertices = 384;
    public const int MaxTriangles = 512;

    public void Validate()
    {
        if (Vertices is not { Length: >= 9 and <= MaxVertices * 3 } || Vertices.Length % 3 != 0 ||
            Indices is not { Length: >= 3 and <= MaxTriangles * 3 } || Indices.Length % 3 != 0 ||
            Vertices.Any(n => n is < -1000 or > 1000))
            throw new InvalidDataException("Avatar mesh coordinates or counts are outside the allowed bounds.");

        var count = Vertices.Length / 3;
        var points = new HashSet<(int, int, int)>();
        for (var i = 0; i < Vertices.Length; i += 3)
            if (!points.Add((Vertices[i], Vertices[i + 1], Vertices[i + 2])))
                throw new InvalidDataException("Avatar mesh contains duplicate points.");

        var used = new bool[count];
        var faces = new HashSet<(int, int, int)>();
        for (var i = 0; i < Indices.Length; i += 3)
        {
            var (a, b, c) = (Indices[i], Indices[i + 1], Indices[i + 2]);
            if ((uint)a >= count || (uint)b >= count || (uint)c >= count)
                throw new InvalidDataException("Avatar mesh references a missing point.");
            used[a] = used[b] = used[c] = true;

            // Compare faces independent of winding without modifying their stored order.
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            if (!faces.Add((a, b, c)) || Collinear(a * 3, b * 3, c * 3))
                throw new InvalidDataException("Avatar mesh contains a duplicate or degenerate triangle.");
        }
        if (used.Contains(false))
            throw new InvalidDataException("Avatar mesh contains unused points.");
    }

    private bool Collinear(int a, int b, int c)
    {
        // With bounded integer coordinates, every product is exact and at most 4,000,000.
        var ux = Vertices[b] - Vertices[a];
        var uy = Vertices[b + 1] - Vertices[a + 1];
        var uz = Vertices[b + 2] - Vertices[a + 2];
        var vx = Vertices[c] - Vertices[a];
        var vy = Vertices[c + 1] - Vertices[a + 1];
        var vz = Vertices[c + 2] - Vertices[a + 2];
        return uy * vz == uz * vy && uz * vx == ux * vz && ux * vy == uy * vx;
    }
}
