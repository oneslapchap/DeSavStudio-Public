#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../src/GameFactory.Repositories/GameFactory.Repositories.csproj
#:include ../../src/GameFactory.Web/VisualMetrics.cs
#:include ../../src/GameFactory.Web/VisualInspection.cs
#:include ../../src/GameFactory.Web/StoreMedia.cs
#:include ../../src/GameFactory.Web/StoreCapture.cs
#:include ../../src/GameFactory.Web/CodexCandidateTest.cs
#:include ../../src/GameFactory.Web/ProductionTrace.cs
#:include ../../src/GameFactory.Web/ToolSpendLedger.cs
#:include ../../src/GameFactory.Web/PlaytestHistory.cs

using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Web;

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var frames = new byte[VisualMetrics.FrameBytes * VisualMetrics.Frames];
Require(VisualMetrics.Measure(frames, null) is { BlankFrames: 3, Changed: null, Motion: 0 }, "blank frames detected");
for (int i = 0; i < frames.Length; i++)
    frames[i] = (byte)(((i / 3 + i / VisualMetrics.FrameBytes) % 2) * 255);
var changes = VisualMetrics.Measure(frames, frames);
Require(changes is { BlankFrames: 0, Changed: 0, Motion: 100 } && changes.Contrast > 0.49, "movement and equality");
var brighter = frames.Select(x => (byte)(255 - x)).ToArray();
Require(VisualMetrics.Measure(brighter, frames).Changed == 100, "before vs after");
Console.WriteLine("VISUAL_METRICS_PASS");
if (args.Length == 0) return;
if (args is not ["--native"]) throw new ArgumentException("Expected --native.");
var root = Environment.CurrentDirectory;
var data = Directory.CreateTempSubdirectory("desav-visual-test-");
try
{
    var model = PrototypeGame.Read(await File.ReadAllTextAsync("tests/Integration/fixtures/tempest-reach.json"));
    var first = new GameVersion("draft", model.GameId, "Before", model.ToJson(), null, DateTimeOffset.UtcNow);
    var upgrade = model with { Design = model.Design with { VisualDetail = 6, Weather = "aurora", Accent = "#88eeff" } };
    var next = first with { Name = "After", Manifest = upgrade.ToJson() };
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    var report = await VisualInspection.InspectAsync(root, data.FullName, next, first, timeout.Token);
    var previous = VisualInspection.Last(data.FullName, first)!;
    Require(previous.Passed && report.Passed && previous.Directory != report.Directory, "distinct builds under a shared draft ID");
    Require(report.ChangedPercent > 0 && report.MotionPercent > 0, "observed visual difference and animation");
    Require(report.Screenshots.Length == 3 && report.Screenshots.All(File.Exists) && File.Exists(report.Recording), "render evidence");
    Require(VisualInspection.Last(data.FullName, next)?.Summary == report.Summary, "saved comparison");
    Require(report.Runs.All(run => run.CostEur == 0) && report.Runs.Count(run => run.Tool.StartsWith("Godot")) == 2, "recorded tools");
    Console.WriteLine(report.Summary);
    foreach (var run in report.Runs) Console.WriteLine($"{run.Tool} ({run.Milliseconds}ms): {run.Output}");
    if (report.Runs.Any(run => run.Tool == "FFmpeg"))
        Require(report.PeakVolumeDb > -60 && report.MeanVolumeDb > -70, "captured game audio");
    File.AppendAllText(report.Screenshots[0], "changed");
    Require(VisualInspection.Last(data.FullName, next) == null, "incomplete capture hidden");
    var puzzle = new OriginalGame(1, $"original-{Guid.NewGuid():N}-0", 42,
        new GameDesign("Open the gate", "grove", "fox", "walk", "escape", 12, ["@...E", ".#...", "...X.", "....."]));
    foreach (var id in ArcadeSpecs.Titles.Append(puzzle.GameId))
    {
        var json = id == puzzle.GameId ? puzzle.ToJson() : ArcadeSpecs.Generate(id, 42);
        var game = new GameVersion("draft", id, "Game", json, null, DateTimeOffset.UtcNow);
        var result = await VisualInspection.InspectAsync(root, data.FullName, game, null, timeout.Token);
        Require(result.Passed && result.ChangedPercent is null && result.MotionPercent > 0, $"active play in {id}");
        Console.WriteLine($"{id} · {result.Summary}");
    }
    Console.WriteLine("VISUAL_INSPECTION_PASS");
}
finally { data.Delete(recursive: true); }
