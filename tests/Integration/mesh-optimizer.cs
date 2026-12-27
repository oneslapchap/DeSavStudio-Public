#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../src/GameFactory.Core/GameFactory.Core.csproj
#:include ../../src/GameFactory.Web/ToolRegistry.cs
#:include ../../src/GameFactory.Web/BlenderAssets.cs
#:include ../../src/GameFactory.Web/MeshOptimizer.cs

using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Web;

static void Require(bool ok, string why)
{
    if (!ok) throw new Exception(why);
}

static string[] Faces(AvatarMesh mesh)
{
    // Match Godot's three ordered points, including the anchor for the face normal.
    return mesh.Indices.Chunk(3).Select(face => string.Join(',',
        face.SelectMany(index => mesh.Vertices.AsSpan(index * 3, 3).ToArray()))).Order().ToArray();
}

var root = Environment.CurrentDirectory;
var sample = new AvatarMesh([0,0,0, 0,1,0, 1,0,0, 1,1,0], [1,3,2, 0,1,2]);
sample.Validate();
int[] identity = [0,1,2,3];
var better = MeshOptimizer.Apply(sample, [0,1,2, 1,3,2], identity);
Require(better != sample && Faces(better).SequenceEqual(Faces(sample)), "valid stride improvement");
Require(MeshOptimizer.Apply(better, sample.Indices, identity) == better, "worse stride");
Require(MeshOptimizer.Apply(better, better.Indices, identity) == better, "no improvement");
Require(MeshOptimizer.Apply(sample, [0,1,2, 1,2,3], identity) == sample, "reversed winding");
Require(MeshOptimizer.Apply(sample, [0,1,2, 2,1,3], identity) == sample, "changed normal anchor");
Require(MeshOptimizer.Apply(sample, [0,1,2, 0,1,2], identity) == sample, "duplicate face");
Require(MeshOptimizer.Apply(sample, [0,1,2, 1,3,2], [0,1,1,3]) == sample, "non-bijective mapping");
Require(MeshOptimizer.Apply(sample, [0,1,2, 1,3,2], [0,1,2,-1]) == sample, "missing point");
Require(MeshOptimizer.Apply(sample, [0,1,2], identity) == sample, "lost triangle");
Require(MeshOptimizer.Apply(sample, [0,1,2, 1,3,2], [0,2,1,3]) == sample, "changed positions");
Require(MeshOptimizer.Misses([1, 2, 1, 3, 1, 2], 2) == 4, "LRU cache model");

var previous = Environment.GetEnvironmentVariable("DESAV_NODE");
try
{
    Environment.SetEnvironmentVariable("DESAV_NODE", Path.Combine(root, "no-node-fixture"));
    Require(await MeshOptimizer.OptimizeAsync(root, sample, default) == sample, "missing tool fallback");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try { await MeshOptimizer.OptimizeAsync(root, sample, cancelled.Token); throw new Exception("cancel ignored"); }
    catch (OperationCanceledException) { }
    Require(ProductionTrace.Calls.Count == 0, "claimed unused tool");
}
finally { Environment.SetEnvironmentVariable("DESAV_NODE", previous); }
Console.WriteLine("MESH_OPTIMIZER_CHECKS_PASS");
if (args.Length == 0) return;
if (args is not ["--native"]) throw new ArgumentException("Expected --native.");

var fixtures = File.ReadAllText("game/games/prototype/sculpted_meshes.gd");
static int[] Numbers(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries |
    StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
int optimized = 0;
foreach (Match item in Regex.Matches(fixtures,
    @"""(ship|bird|bee|leaf|bot)"":\s*\[\[([\d,\s-]+)\],\s*\[([\d,\s-]+)\]\]",
    RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
{
    var kind = item.Groups[1].Value;
    var mesh = new AvatarMesh(Numbers(item.Groups[2].Value), Numbers(item.Groups[3].Value));
    var json = JsonSerializer.Serialize(mesh);
    var result = await MeshOptimizer.OptimizeAsync(root, mesh, default);
    result.Validate();
    Require(json == JsonSerializer.Serialize(mesh), "input mutated");
    Require(Faces(mesh).SequenceEqual(Faces(result)), "changed face orientation or position");
    Require(JsonSerializer.Serialize(result).Length <= json.Length, "larger game payload");
    int before = MeshOptimizer.Misses(mesh.Indices, 16), after = MeshOptimizer.Misses(result.Indices, 16);
    Require(after <= before && MeshOptimizer.Misses(result.Indices, 32) <= MeshOptimizer.Misses(mesh.Indices, 32),
        "worse vertex reuse");
    if (after < before) optimized++;
    Require(ProductionTrace.Calls.Last() == (result == mesh ? "Kept original mesh" : "Optimized mesh",
        result.Indices.Length / 3), "trace must match accepted output");
    Console.WriteLine($"{kind} · {result.Indices.Length / 3} triangles · LRU16 misses {before} to {after}");
}
Require(ProductionTrace.Calls.Count == 5 && optimized > 0, "real local optimization required");
Require(ProductionTrace.Calls.Any(run => run.Label == "Kept original mesh"), "unproductive output preserved");
Console.WriteLine("MESH_OPTIMIZER_PASS");

namespace GameFactory.Web
{
    internal static class ProductionTrace
    {
        internal static readonly List<(string Label, long Units)> Calls = [];
        internal static void Record(string tool, TimeSpan elapsed, string label, long units)
        {
            if (tool != "meshoptimizer" || elapsed < TimeSpan.Zero) throw new Exception("invalid tool receipt");
            Calls.Add((label, units));
        }
    }
}
