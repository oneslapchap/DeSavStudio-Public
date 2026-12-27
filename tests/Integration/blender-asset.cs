#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../../src/GameFactory.Core/AvatarMesh.cs
#:include ../../src/GameFactory.Web/BlenderAssets.cs

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Web;

// Run from the Studio root. Only --real additionally launches the local Blender application.
if (args is not ([] or ["--real"])) throw new ArgumentException("Expected no arguments or --real.");
static void Check(bool success, string reason)
{
    if (!success) throw new Exception(reason);
}
static async Task Reject<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
static void Invalid(int[] vertices, int[] triangles)
{
    try { new AvatarMesh(vertices, triangles).Validate(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Invalid avatar accepted.");
}

int[] xyz = [-1000, 0, 0, 0, 1000, 0, 0, 0, 1000];
int[] face = [0, 1, 2];
var triangle = new AvatarMesh(xyz, face);
triangle.Validate();
Invalid([], []);
Invalid(xyz, [0, 1]);
Invalid(xyz, [-1, 1, 2]);
Invalid(xyz, [0, 1, 3]);
Invalid(xyz, [1, 1, 2]);
Invalid(xyz, [0, 1, 2, 1, 0, 2]);
Invalid([.. xyz, 0, 0, 0], face);
Invalid([0, 0, 0, 1, 1, 1, 2, 2, 2], face);
Invalid([-1001, .. xyz[1..]], face);
Invalid([.. xyz, 3], face);
var points = Enumerable.Range(0, 384).SelectMany(i => new[] { i, i == 0 ? 0 : 1, 0 }).ToArray();
var faces = Enumerable.Range(1, 382).SelectMany(i => new[] { 0, i, i + 1 })
    .Concat(Enumerable.Range(1, 130).SelectMany(i => new[] { 0, i, i + 2 })).ToArray();
new AvatarMesh(points, faces).Validate();
Invalid([.. points, 384, 1, 0], [.. faces[..^3], 0, 383, 384]);
Invalid(points, [.. faces, 0, 131, 133]);

// Verify actual Blender output without interpreting the runtime script.
var fixtures = File.ReadAllText("game/games/prototype/sculpted_meshes.gd");
static int[] Numbers(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries |
    StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
var shapes = new Dictionary<string, AvatarMesh>();
foreach (Match item in Regex.Matches(fixtures,
    @"""(ship|bird|bee|leaf|bot)"":\s*\[\[([\d,\s-]+)\],\s*\[([\d,\s-]+)\]\]",
    RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
{
    var mesh = new AvatarMesh(Numbers(item.Groups[2].Value), Numbers(item.Groups[3].Value));
    mesh.Validate();
    shapes.Add(item.Groups[1].Value, mesh);
}
Check(shapes.Count == 5, "Expected five Blender hero fixtures.");

if (!OperatingSystem.IsWindows())
{
    var previous = Environment.GetEnvironmentVariable("DESAV_BLENDER");
    var work = Directory.CreateTempSubdirectory("desav avatar fixture ");
    try
    {
        var art = work.CreateSubdirectory("scripts/art");
        var entry = Path.Combine(art.FullName, "bake_avatar.py");
        var helper = Path.Combine(art.FullName, "sculpt.py");
        var input = Path.Combine(art.FullName, "fixture.json");
        var fake = Path.Combine(work.FullName, "Mock Blender");
        File.WriteAllText(entry, "# Placeholder. No Python runs in this test.");
        File.WriteAllText(helper, "# Local helper");
        File.WriteAllText(fake, """
            #!/bin/sh
            set -e
            test "$#" -eq 13
            test "$1 $2 $3 $4 $5 $6 $7" = "--background --factory-startup --disable-autoexec --offline-mode --python-exit-code 1 --python"
            shift 7
            test "$2" = "--"
            case "$1" in /*/scripts/art/bake_avatar.py) ;; *) exit 10 ;; esac
            art=$(dirname "$1")
            test -f "$art/sculpt.py"
            test -z "$DESAV_BLENDER$DESAV_PROBE_SENTINEL"
            test "$(cd "$HOME" && pwd -P)" = "$(pwd -P)/home"
            test "$(cd "$TMPDIR" && pwd -P)" = "$(pwd -P)/tmp"
            test "$BLENDER_USER_RESOURCES" = "$HOME/resources"
            test "$(cd "$(dirname "$6")" && pwd -P)" = "$(pwd -P)"
            test ! -e "$6"
            echo "$3 $4 $5" > "$art/argv"
            pwd -P > "$art/cwd"
            case "$4" in
                10) echo 'private fixture diagnostics' >&2; exit 1 ;;
                11) ln -s "$art/fixture.json" "$6" ;;
                12) sleep 30 & echo "$!" > "$art/child"; wait ;;
                13) exit 0 ;;
                *) cp "$art/fixture.json" "$6" ;;
            esac
            """);
        File.SetUnixFileMode(fake, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Task<AvatarMesh?> Bake(int seed = 42, string kind = "ship", string style = "natural", CancellationToken ct = default)
            => BlenderAssets.BakeAsync(work.FullName, kind, seed, style, ct);
        Environment.SetEnvironmentVariable("DESAV_PROBE_SENTINEL", "not-for-child-processes");
        Environment.SetEnvironmentVariable("DESAV_BLENDER", Path.Combine(work.FullName, "missing"));
        Check(BlenderAssets.Executable is null && await Bake() is null, "Missing executable fallback");
        Environment.SetEnvironmentVariable("DESAV_BLENDER", fake);
        await Reject<ArgumentException>(() => Bake(-1));
        await Reject<ArgumentException>(() => Bake(kind: "--python"));
        await Reject<ArgumentException>(() => Bake(style: "natural --help"));
        Check(!File.Exists(Path.Combine(art.FullName, "argv")), "Invalid arguments must never start Blender.");

        foreach (var (name, mesh) in shapes)
        {
            File.WriteAllText(input, JsonSerializer.Serialize(mesh));
            var actual = await Bake(int.MaxValue, name);
            Check(actual != null && actual.Vertices.SequenceEqual(mesh.Vertices) &&
                actual.Indices.SequenceEqual(mesh.Indices), "Mesh data or winding changed.");
            Check(File.ReadAllText(Path.Combine(art.FullName, "argv")).Trim() == $"{name} {int.MaxValue} natural",
                "Arguments changed.");
            Check(!Directory.Exists(File.ReadAllText(Path.Combine(art.FullName, "cwd")).Trim()), "Scratch directory leaked.");
        }
        var json = JsonSerializer.Serialize(triangle);
        foreach (var bad in new[] { "{}", "null", json + json, json.PadRight(8193),
            json.Replace("1000", "1.5"), json.Replace("-1000", "null"),
            json.Replace("vertices", "Vertices"), json.Replace("[0,1,2]", "[0,2,9]"),
            json[..^1] + ",\"indices\":[2,1,0]}", json[..^1] + ",\"script\":\"never\"}" })
        {
            File.WriteAllText(input, bad);
            await Reject<InvalidDataException>(() => Bake());
        }
        File.WriteAllText(input, json);
        await Reject<IOException>(() => Bake(10));
        await Reject<InvalidDataException>(() => Bake(11));
        await Reject<InvalidDataException>(() => Bake(13));
        File.Delete(helper);
        File.CreateSymbolicLink(helper, entry);
        await Reject<IOException>(() => Bake());
        File.Delete(helper);
        File.WriteAllText(helper, "# Local helper");
        File.Delete(entry);
        File.CreateSymbolicLink(entry, helper);
        await Reject<IOException>(() => Bake());
        File.Delete(entry);
        File.WriteAllText(entry, "# Placeholder");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var pending = Bake(12, ct: limit.Token);
        var child = Path.Combine(art.FullName, "child");
        while (!File.Exists(child) || new FileInfo(child).Length == 0) await Task.Delay(20, limit.Token);
        using var sleeper = Process.GetProcessById(int.Parse(File.ReadAllText(child)));
        limit.Cancel();
        await Reject<OperationCanceledException>(() => pending);
        await sleeper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        Check(!Directory.Exists(File.ReadAllText(Path.Combine(art.FullName, "cwd")).Trim()), "Cancelled work leaked.");
    }
    finally
    {
        Environment.SetEnvironmentVariable("DESAV_BLENDER", previous);
        Environment.SetEnvironmentVariable("DESAV_PROBE_SENTINEL", null);
        work.Delete(recursive: true);
    }
}
Console.WriteLine("BLENDER_ASSET_PASS");
if (args is ["--real"])
{
    var mesh = await BlenderAssets.BakeAsync(Environment.CurrentDirectory, "ship", 42, "graphic", CancellationToken.None)
        ?? throw new Exception("No Blender executable was found.");
    foreach (var kind in shapes.Keys)
    {
        var triangles = shapes[kind].Indices.Length / 3;
        for (var level = 1; level <= 4; level++)
        {
            var refined = await BlenderAssets.BakeAsync(Environment.CurrentDirectory, kind, 42, "graphic",
                CancellationToken.None, detail: 1, previousTriangles: triangles, maximumDetail: level);
            Check(refined is not null && refined.Indices.Length / 3 > triangles, $"Expected denser {kind} level {level}.");
            triangles = refined!.Indices.Length / 3;
        }
        Console.WriteLine($"BLENDER_REFINEMENT_PASS {kind} reaches {triangles} triangles");
    }
    Console.WriteLine($"BLENDER_BAKE_PASS {mesh.Vertices.Length / 3} points {mesh.Indices.Length / 3} triangles");
}
