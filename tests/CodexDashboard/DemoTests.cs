using GameFactory.Core;
using GameFactory.Storage;
using GameFactory.Web;
using Microsoft.Extensions.Logging.Abstractions;

internal static class DemoTests
{
    internal static void Export(string directory)
    {
        if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
            throw new ArgumentException("Supply an empty directory for the demo catalog.");
        foreach (var demo in DemoGames.All)
        {
            using var file = new StreamWriter(new FileStream(Path.Combine(directory, demo.Key + ".json"),
                FileMode.CreateNew, FileAccess.Write));
            file.WriteLine(demo.Version().Manifest);
        }
    }

    internal static async Task CheckAsync(string root)
    {
        static void Require(bool result, string title)
        {
            if (!result) throw new InvalidOperationException("Demo check failed for " + title);
        }

        string fixture = File.ReadAllText(Path.Combine(root, "tests", "Integration", "fixtures", "tempest-reach.json"));
        Require(DemoGames.Find("voyage").Version().Manifest == PrototypeGame.Read(fixture).ToJson(), "capture matches the playable game");
        Require(DemoGames.All.Select(entry => entry.Game.GameId).Distinct().Count() == 4, "four game identities");
        var temp = Directory.CreateTempSubdirectory("desav-demo-tests-");
        try
        {
            string path = Path.Combine(temp.FullName, "library.sqlite3");
            var library = new SqliteGameLibrary(path);
            var studio = new Studio(library, root, temp.FullName, NullLogger<Studio>.Instance);
            await studio.InitializeAsync();
            var before = (await studio.ReadAsync()).Versions.Count;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                studio.PlayDemo("../voyage");
                throw new Exception("Invalid demo accepted");
            }
            catch (ArgumentException) { }
            try
            {
                await studio.KeepDemoAsync("lagoon", new CancellationToken(true));
                throw new Exception("Cancelled demo saved");
            }
            catch (OperationCanceledException) { }
            Require((await studio.ReadAsync()).Versions.Count == before, "cancel before playtest");
            foreach (var entry in DemoGames.All)
            {
                string key = entry.Key;
                Require(entry.Game.Dimension == "3d" && entry.Game.Controls.Length > 20, "controls for " + key);
                var requests = await Task.WhenAll(studio.KeepDemoAsync(key, timeout.Token), studio.KeepDemoAsync(key, timeout.Token));
                Require(requests.All(id => id == entry.VersionId), "repeat save " + key);
                var saved = (await studio.ReadAsync()).VisibleVersions.Single(v => v.GameId == entry.Game.GameId);
                Require(saved.ParentId == null && saved.Manifest == entry.Version().Manifest, "unchanged manifest for " + key);
                var report = await studio.LastPlaytestAsync(saved.Id, timeout.Token);
                Require(report?.Rounds.Length == 2 && report.Rounds.All(r => r.Status == "win"), "both rounds for " + key);
            }
            var restored = new Studio(new SqliteGameLibrary(path), root, temp.FullName, NullLogger<Studio>.Instance);
            var source = (await restored.ReadAsync()).VisibleVersions.Single(v => v.Id == DemoGames.Find("voyage").VersionId);
            var manifest = await GamePolish.BuildAsync(root, source, 88212, null, null, timeout.Token, workspace: temp.FullName);
            var upgrade = source with { Id = "demo-polish", ParentId = source.Id, Manifest = manifest, Created = DateTimeOffset.UtcNow };
            await library.SaveVersionAsync(upgrade);
            Require(await restored.KeepDemoAsync("voyage", timeout.Token) == source.Id &&
                (await studio.ReadAsync()).Versions.Count == before + 5, "upgrade history after restart");
            var voyage = DemoGames.Find("voyage");
            var snapshot = await restored.ReadAsync();
            Require(voyage.LibraryTarget(snapshot) == upgrade.Id, "open latest after restore");
            Require(voyage.LibraryTarget(snapshot with { Versions = [source with { GameId = "other" }, upgrade] }) == null,
                "same root ID from unrelated game");
            Require(voyage.LibraryTarget(snapshot with { Versions = [source with { Manifest = upgrade.Manifest }, upgrade] }) == null,
                "same ID with different content");
            await restored.SetPreferredVersionAsync(source.GameId, source.Id);
            Require(voyage.LibraryTarget(await studio.ReadAsync()) == source.Id, "open preferred version");
            await library.SetGameDeletedAsync(source.GameId, true);
            Require(voyage.LibraryTarget(await restored.ReadAsync()) == null, "no link for deleted game");
            try
            {
                await restored.KeepDemoAsync("voyage", timeout.Token);
                throw new Exception("Demo bypassed Trash");
            }
            catch (InvalidOperationException failure) when (failure.Message.Contains("Trash", StringComparison.Ordinal)) { }
            Require(!(await studio.ReadAsync()).VisibleVersions.Any(v => v.GameId == source.GameId), "hidden game stays hidden");
            Console.WriteLine("DEMO_CATALOG_PASS 4 games, 8 rounds, repeat save, restart, polish, Trash, cancel, invalid key");
        }
        finally { temp.Delete(true); }
    }
}
