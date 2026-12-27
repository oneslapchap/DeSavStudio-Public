using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;

internal static class OfferPackageTests
{
    internal static async Task RunAsync(string root, DirectoryInfo scratch, bool play, CancellationToken ct)
    {
        var archive = new GameArchive(new StandalonePackage(root));
        var prototype = new PrototypeGame(1, $"prototype-{Guid.NewGuid():N}-0", 42, "3d", 0,
            new("Harbour Sail", "Sailing", "Steer between the buoys.", "sail", "reef", "ship", "gusts", 2, 4,
                "#ffe178", "focus", ["combo", "battery"], Surface: "water"));
        var first = new GameVersion("first", prototype.GameId, prototype.Design.Title, prototype.ToJson(), null, DateTimeOffset.UtcNow);
        var games = ArcadeSpecs.Titles.Prepend($"original-{Guid.NewGuid():N}-0")
            .Select(id => SoundBankTests.Fixture(id, false)).Prepend(first);
        var count = 0;
        foreach (var game in games)
        foreach (var model in new[] { GameOffers.RemoveAds, GameOffers.Paid })
        {
            var version = game with { Manifest = GameOffers.Apply(game.Manifest, model) };
            var files = archive.Files(version, null);
            var exported = archive.PlaytestFiles(version);
            bool demo = PrototypeGame.IsId(game.GameId);
            bool adFree = model == GameOffers.RemoveAds;
            bool stageOffers = !demo && adFree;
            string Text(string name) => Encoding.UTF8.GetString(files[name]);
            void Check(bool success, string reason)
            {
                if (!success) throw new Exception($"Standalone offer failure for {game.GameId} {model} in {reason}.");
            }
            Check(GameOffers.Read(Text("game.json")) == model, "packaged model");
            Check(StandalonePackage.ValidAutoload(Text("project.godot"), files) &&
                Text("project.godot").EndsWith(stageOffers ? StandalonePackage.SoundAndOfferAutoload :
                    StandalonePackage.SoundAutoload, StringComparison.Ordinal), "autoload");
            Check(files.ContainsKey("shared/ad_free.gd") == adFree &&
                files.ContainsKey("shared/player_saves.gd") == (demo || adFree) &&
                files.ContainsKey("shared/stage_offers.gd") == stageOffers &&
                !files.Keys.Any(p => p.EndsWith(".dat", StringComparison.Ordinal)), "exact save and preview dependencies");
            using var pins = JsonDocument.Parse(files["components.lock.json"]);
            var hashes = pins.RootElement.GetProperty("sha256");
            foreach (var (name, bytes) in files.Where(p => p.Key.EndsWith(".gd", StringComparison.Ordinal)))
                Check(exported[name].AsSpan().SequenceEqual(bytes) &&
                    hashes.GetProperty(name).GetString() == Convert.ToHexStringLower(SHA256.HashData(bytes)), name);
            Check(Text("README.md").Contains(GameOffers.Summary(version.Manifest)) &&
                (adFree || !Text("README.md").Contains("continue playing for free")), "standalone instructions");
            if (adFree)
            {
                Check(Text(demo ? "shared/offer_preview.gd" : "shared/stage_offers.gd").Contains("res://shared/ad_free.gd") &&
                    Text("shared/ad_free.gd").Contains("res://shared/player_saves.gd"), "local Remove Ads simulation");
                exported.Remove("shared/player_saves.gd");
                Check(!StandalonePackage.ValidAutoload(Text("project.godot"), exported), "missing save dependency");
            }
            if (game.GameId == "lantern-orchard")
                Check(Text("orchard_spec.gd").Contains($"\"{model}\""), "Orchard schema");
            if (play)
            {
                var path = scratch.CreateSubdirectory($"offer-{count}").FullName;
                GameArchive.Write(path, files);
                await archive.VerifyAsync(path, version, ct);
            }
            count++;
        }
        Console.WriteLine($"OFFER_PACKAGES_PASS models=adfree,paid packages={count} autoload locks saves play={play}");
    }
}
