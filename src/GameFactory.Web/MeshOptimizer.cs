using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using GameFactory.Core;

namespace GameFactory.Web;

internal static class MeshOptimizer
{
    internal static async Task<AvatarMesh> OptimizeAsync(string root, AvatarMesh mesh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        mesh.Validate();
        var result = mesh;
        Stopwatch? clock = null;
        try
        {
            var tools = new ToolRegistry(root);
            if (tools.Find("node") is not { } node || Script(root) is not { } script) return mesh;
            var input = JsonSerializer.Serialize(mesh.Indices);
            var command = tools.Command(node, script, input);
            clock = Stopwatch.StartNew();
            var output = await ToolRegistry.Run(command, 5, ct);
            ct.ThrowIfCancellationRequested();
            if (output.Length <= 8192 && JsonSerializer.Deserialize<int[][]>(output) is [{ } indices, { } remap])
                result = Apply(mesh, indices, remap);
        }
        catch (Win32Exception) { clock = null; } // Node did not start.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // Optional layout work must never discard a successful Blender bake.
        }
        finally
        {
            if (clock is not null)
                ProductionTrace.Record("meshoptimizer", clock.Elapsed,
                    ReferenceEquals(result, mesh) ? "Kept original mesh" : "Optimized mesh", mesh.Indices.Length / 3);
        }
        ct.ThrowIfCancellationRequested();
        return result;
    }

    private static string? Script(string root)
    {
        var tools = Path.Combine(Path.GetFullPath(root), "scripts", "toolchain");
        var package = Path.Combine(tools, "node_modules", "meshoptimizer");
        var script = Path.Combine(tools, "mesh.mjs");
        foreach (var path in new[] { root, Path.Combine(root, "scripts"), tools, script,
            Path.Combine(tools, "node_modules"), package, Path.Combine(package, "package.json"),
            Path.Combine(package, "meshopt_encoder.js") })
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        return script;
    }

    internal static AvatarMesh Apply(AvatarMesh mesh, int[] indices, int[] remap)
    {
        if (indices.Length != mesh.Indices.Length || remap.Length != mesh.Vertices.Length / 3 ||
            remap.Any(i => (uint)i >= remap.Length) || remap.Distinct().Count() != remap.Length) return mesh;

        // Preserve the first corner as well as winding. Godot expands each face
        // into a,b,c with the flat normal (c-a) cross (b-a). There are no other
        // vertex streams or face-indexed materials on sculpted avatars.
        var faces = new HashSet<(int, int, int)>();
        var original = mesh.Indices;
        for (int i = 0; i < original.Length; i += 3)
            faces.Add((remap[original[i]], remap[original[i + 1]], remap[original[i + 2]]));
        for (int i = 0; i < indices.Length; i += 3)
            if (!faces.Remove((indices[i], indices[i + 1], indices[i + 2]))) return mesh;

        // Reordering must improve locality without making either cache model,
        // sequential vertex access or the serialized payload worse.
        var stride = Stride(indices) - Stride(original);
        var small = Misses(indices, 16) - Misses(original, 16);
        var large = Misses(indices, 32) - Misses(original, 32);
        if (stride > 0 || small > 0 || large > 0 || stride + small + large == 0 ||
            JsonSerializer.Serialize(indices).Length > JsonSerializer.Serialize(original).Length) return mesh;

        var vertices = new int[mesh.Vertices.Length];
        for (int i = 0; i < remap.Length; i++)
            Array.Copy(mesh.Vertices, i * 3, vertices, remap[i] * 3, 3);
        var optimized = new AvatarMesh(vertices, indices);
        optimized.Validate();
        return optimized;
    }

    private static int Stride(int[] indices) => indices.Zip(indices.Skip(1), (a, b) => Math.Abs(a - b)).Sum();

    internal static int Misses(int[] indices, int capacity)
    {
        var recent = new List<int>(capacity);
        int misses = 0;
        foreach (var index in indices)
        {
            if (!recent.Remove(index))
            {
                misses++;
                if (recent.Count == capacity) recent.RemoveAt(recent.Count - 1);
            }
            recent.Insert(0, index);
        }
        return misses;
    }
}
