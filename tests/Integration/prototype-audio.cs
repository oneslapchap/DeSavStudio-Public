#:project ../../src/GameFactory.Web/GameFactory.Web.csproj
#:property AssemblyName=CodexDashboard
#:property PublishAot=false

using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Web;

var fixture = File.ReadAllText("tests/Integration/fixtures/tempest-reach.json");
var original = PrototypeGame.Read(fixture);
var saved = original.ToJson();
var games = new List<PrototypeGame> { original };
Check(original.MusicTracks.SequenceEqual(["tide"]) && !saved.Contains("soundtrack"), "unchanged legacy manifest");
foreach (var direction in new[] { "deeper impacts and distinct effects", "circuit", "more tracks" })
{
    var parent = games[^1];
    Check(!MusicDevelopment.Complete(parent), "another track available");
    var next = MusicDevelopment.Improve(parent, direction);
    Check((next with { Soundtrack = null }).ToJson() == saved && next.MusicTracks.Count == games.Count + 1 &&
        next.MusicTracks.Take(games.Count).SequenceEqual(parent.MusicTracks), "append one track and preserve gameplay");
    Check(ArcadeSpecs.Validate(next.ToJson()).Json == next.ToJson(), "manifest validation roundtrip");
    var changes = UpgradeSummary.Describe(Version(parent), Version(next));
    Check(changes.Any(s => s.Contains("crossfade") && s.Contains(next.MusicTracks[^1], StringComparison.OrdinalIgnoreCase)),
        "version summary describes the new recording");
    games.Add(PrototypeGame.Read(next.ToJson()));
}
var full = games[^1];
Check(original.ToJson() == saved && games[1].Soundtrack is { Depth: 2, Clarity: 2 } &&
    full.MusicTracks.SequenceEqual(["tide", "temple", "circuit", "craft"]) &&
    full.Soundtrack is { Depth: 3, Clarity: 3 } && MusicDevelopment.Complete(full), "cumulative, bounded audio pass");
Check(UpgradeSummary.Created(Version(full)).Any(s => s.Contains("4 tracks")), "creation summary");
Check(MusicDevelopment.Improve(original, "circuit").MusicTracks[^1] == "circuit", "named track");
Reject(() => MusicDevelopment.Improve(full, ""));
foreach (string[] invalid in new string[][] { ["tide"], ["tide", "tide"], ["tide", "../secret"], ["craft", "temple"] })
    Reject(() => (full with { Soundtrack = new(invalid, 2, 2) }).ToJson());
Reject(() => (full with { Soundtrack = full.Soundtrack! with { Depth = 4 } }).ToJson());
Reject(() => (full with { Soundtrack = full.Soundtrack! with { Clarity = 0 } }).ToJson());
var polished = full with { Edition = 1, Design = full.Design with { Pace = 2 } };
GamePolish.Check(Version(full), polished.ToJson(), polished.Seed);
Reject(() => GamePolish.Check(Version(full), (polished with { Soundtrack = null }).ToJson(), polished.Seed));

foreach (var mechanic in PrototypeGame.Mechanics)
foreach (var dimension in new[] { "2d", "3d" })
{
    var game = original with { Dimension = dimension, Design = original.Design with
        { Mechanic = mechanic, Activities = mechanic == "expedition" ? ["run", "sail", "swim"] : [] } };
    var opening = game.MusicTracks[0];
    for (int i = 0; i < 3; i++)
        game = PrototypeGame.Read(MusicDevelopment.Improve(game, "").ToJson());
    Check(game.MusicTracks[0] == opening && game.MusicTracks.ToHashSet().SetEquals(PrototypeSoundtrack.Bank),
        $"{dimension} {mechanic} preserves the original and uses every recording");
}
Console.WriteLine("PROTOTYPE_MUSIC_PASS tracks=4 mechanics=14 dimensions=2 preservation validation summaries direction");

static GameVersion Version(PrototypeGame game) => new("fixture", game.GameId, game.Design.Title, game.ToJson(), null, DateTimeOffset.UnixEpoch);
static void Check(bool success, string message)
{
    if (!success) throw new Exception($"Music check failed. {message}");
}
static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Invalid music change was accepted.");
}
