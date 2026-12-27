using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

// Trust a whole release of the standalone package, never individual scripts
// from different releases. Nothing in a game repository can extend this list.
internal sealed class HistoricalRuntime
{
    private enum Release { Initial, Race, Saves, Inventory, Touch, Workshop, Offers, Sculpted, City, Perspective, Arena, Sound, Flight, Reef, Courses, Aurora, Checkpoints, Art, Pricing, Platform, VisualPolish, Detail, MaximumDetail, DevelopmentEffects, ScopedDevelopment }

    // SHA-256 of the exact components.lock.json produced by StandalonePackage
    // at each reviewed Studio commit for CanonicalId. See tests/GameRepositories/
    // HISTORICAL-RUNTIMES.md before recording a new release.
    internal const string CanonicalId = "prototype-00000000000000000000000000000000-0";
    internal const string OriginalId = "original-00000000000000000000000000000000-0";
    private static readonly Dictionary<string, Release> Approved = new(StringComparer.Ordinal)
    {
        ["8518ae37830b3cecc0fc78230c7bb99e2e05925485d2997469d67a5a43af6363"] = Release.Initial, // 564c269
        ["4571db71f163ee9fcdf28d156f7f06a84a6e768d496ede1127ce63771a8ebfae"] = Release.Race, // 276da12
        ["feedc8effbe3d0f7dde0b99a4c2f49962cbbfa1901e729691a727fc9176fca3b"] = Release.Saves, // cd9b776
        ["fc7a587421b17dd33b2620433b2ec2c938953c5a3195c7ca26c4a4725735b1c4"] = Release.Inventory, // b5beaea
        ["e2cee4dcc51286e9b06c0899ebfb3ab3add3d7b06502b306ba7803eb765b00d0"] = Release.Touch, // ead804a
        ["d50270eeeda652de2551882fb6afde9eb5b223f8a12f342409c4168e650bd663"] = Release.Workshop, // 69c4722
        ["fc132c9a22e1bbf4a1a74d1ffce68cca23f1844dbfc7d8bf8a2797eac8622628"] = Release.Offers, // 06eecec
        ["769fe5abeea4ec88bd94087576be351524a9148bd39680b5321d84e165a6ffc8"] = Release.Sculpted, // 5de1f76
        ["e9fc7323b50649c6e437526fd2fa1cdaf0b2561bc45db0d0d5b220dfc36233a7"] = Release.City, // ce925b9
        ["37eece962a3aea84905c87b0fbc225376acc5b672489de882a855853d4dd7e67"] = Release.Perspective, // 014ebe0
        ["a6b7b3dd643143d885ebe01da9e943cc856dbae136db91efba06e32447176d21"] = Release.Arena, // e883c34
        ["a8044e4b0a566f14074fbbd47a20cc42b1e8aac7e148e2143b93c87e422e8c90"] = Release.Sound, // ca5448e
        ["0c1425701d7199b3f3f50826b6f6f89c67c9ebd14f7d0426225c069eb3976ae6"] = Release.Flight, // 30452d3
        ["c66b523c2e38af222cdd51967ba14610511b8c8b3d7c39043d548f5321f0c708"] = Release.Reef, // af7c139
        ["82ba9c06a604c2f1c5bff1fbfa314ead9345b8cc7910bfbb9ac57bde69b7f35a"] = Release.Courses, // 2277857
        ["5f758b730d6badcaaab436d4fd6baac0a0cc33abb44e552b8c2b612adda03177"] = Release.Aurora, // 988e108
        ["0fd4e1023ed727a5641df6c640baae8a471097246a3a48eb46a320165259ee1b"] = Release.Checkpoints, // bb84c58
        ["da7832e1d1e132029785fb81f58854d0fdcc47fe19813a589b0994a4a22556bb"] = Release.Art, // b6d7687
        ["94791fcd268f53046aff5bc6d966f9e121926a2f534ac8b3f2b340e9ed89a1cb"] = Release.Pricing, // 3cd551b
        ["b456eacdb0a47dca36f06c53cd30fd15470f31093d56d4d2ba338fe5825416f4"] = Release.Pricing, // 3cd551b adfree
        ["27c00d55ee972d1d3a8bbcb11c613b1dec64a02e3f5e2024943c0d017910e365"] = Release.Platform, // 8c93691
        ["0b7df99b047658c2439d27b3d8636e8ca645c3cf0d564e74802b0510edfd0333"] = Release.Platform, // 8c93691 adfree
        ["f9ed2118e7faf8f45aba504381d5e8505f1ecf9965031f1d7a48a9d553aa734f"] = Release.VisualPolish,
        ["5669ea1fea5ca70f8283c889eac14084feb6a3f6f4130b02f3f85a2b267417e7"] = Release.VisualPolish, // adfree
        ["a9746f389108d149d6111513b3bb42f34ca377fc3924b73bfbe1917e404e89a8"] = Release.Detail,
        ["0941030bad6601ae805f22cf776c224bee785f44516f68a42f1772fdfc4e33e4"] = Release.Detail, // adfree
        ["f1d1741747246ccb6b9531a557c4783984e763b91c4242f7431926529d2dffaf"] = Release.MaximumDetail,
        ["af996f18209c3eefe0b988155048a8756f00f5bb4efaf67dcddafe1c33dcfc21"] = Release.MaximumDetail, // adfree
        ["6bff5e5ffbadd6e7ce5a2ee64a770eb47ddf041b315b4e49341ecc8f8dfcb547"] = Release.DevelopmentEffects,
        ["e92e9c93512eae7d0992f86bf9712334b72a84e161a8132e641f5d3db00f2a07"] = Release.DevelopmentEffects, // adfree
        ["4a945ac8df98071896383add707e28b3eabce23bddbdc6770a3f0adac816176f"] = Release.ScopedDevelopment,
        ["61ba5184d5255c8f5778ce6083468daa0e46380dff24fd270e14dadce039f467"] = Release.ScopedDevelopment, // adfree
    };

    // Original and built-in games have separate locks for offers.
    // Tidal Post also supports two independently validated input versions.
    private static readonly Dictionary<string, Release> ApprovedStages = new(StringComparer.Ordinal)
    {
        // ca5448e
        ["b4f2f4b07917f2b2e744eae738c1da901bdb913883474ec8f0d0bbfa7146b830"] = Release.Sound, // Original
        ["a2d7e4c31016920a32a926a32d0aef0c50d44f0837cc5548c20e2ce8eb7f9e22"] = Release.Sound,
        ["c1cd40ea674de41c3fcec5be48797c4c8a568d3e4d047db710576fdc3d178514"] = Release.Sound, // Orchard
        ["cef9ae89b7ef24a6e7a5a468cf2b332bd7afeb430760567d7b81f06b6c38f215"] = Release.Sound,
        ["ebd00a5329f67135e80ef8acbe03a28a2de87d3a453ec5586fbf62a5a3a98ad0"] = Release.Sound, // Tidal Post
        ["f8a12985968dd00da6cde99dadbfdd7123f083899fe330af75158b2c6489f61d"] = Release.Sound,
        ["9c7f002f5b4ec3ee683837356f6f7956d90ba6f20b3064d5b7a1e583fcf5d19f"] = Release.Sound,
        ["e59c96e35192302b24820fb577d55e173aa5c6be1ca238f8bee3475dd804852c"] = Release.Sound,
        ["c0db217920d116c75143c0e33c7db5482871a326747376b0acaea6f7d3a694c5"] = Release.Sound, // Clockwork Rain
        ["a87a8d4d920b8500dd34e369fd246eb2bcfc26440504654b0fd571ae6e9fcf01"] = Release.Sound,
        ["ea5f7664d0c9cd3da4bdc0fb610a3640daf6e7ec10777a5d29e41c1b9e074746"] = Release.Sound, // Lantern Relay
        ["db4c8b355ffb7ab3da677442e0d44a116529d3555459b1cfeceef11bdaa77455"] = Release.Sound,
        // 30452d3
        ["3f6388e16d4beeaa323269f7c5d113dd9b38701334d08bbf3e3e462bad2d2585"] = Release.Flight, // Original
        ["751a62ea57a26dad41f9bd9bd786065ace35212d692d6e7c903f7f87c895a7d9"] = Release.Flight,
        ["95632568aa23362a574996394c1277abf578fd747d67b5f6af3fecb216a826d9"] = Release.Flight, // Orchard
        ["935a3c970b4548d29c170e20415a91da2f73625350592271fcbd1359b748d944"] = Release.Flight,
        ["29b582760842e099515ed377e49e8af95ed8f010d6041a464ca4ccd5ab7b6b01"] = Release.Flight, // Tidal Post
        ["95919b93319481c05c5b1c56efe7e79521ae69b3ac779ca987849071e119cb56"] = Release.Flight,
        ["e232223da0ab0685404da2cdb843dfdac216849182b4aac9863f2a9a3f519b60"] = Release.Flight,
        ["34ad8d138e1eceeee54760f5cb239e66f7bdb8c09fd9f068c9a023b670e77fdf"] = Release.Flight,
        ["3774b8be111be9adac380070e18e464f47e5d31da0f95fb235ebab95d524364a"] = Release.Flight, // Clockwork Rain
        ["d4a82b55a5dc7dde68b338d0d0b2fd8e873ba598144da074fa6bb2098f5fe330"] = Release.Flight,
        ["669ecfa80c54124dfe39d6e2a1b6894ea6a5e185b3162d1e8cdbcea26993fd8a"] = Release.Flight, // Lantern Relay
        ["fd3c9f76f8c22d65cfcad4824ca78504d77679a7784197ced6502fb314e09d11"] = Release.Flight,
        // af7c139
        ["a2201b2e7d7721b7c3d3ca9d9a8b0fe977cff160fd612fdcf97e2c869ee230a5"] = Release.Reef, // original offers=off
        ["927e9571c015bbac89dace024cdb88b2dff7138fed59a4dd88df7979e124f344"] = Release.Reef, // original offers=rewarded
        ["aebd8b8fbe6cd1fe20cc583c7048b11552d0cc50a5e2dd03955c420145cd0972"] = Release.Reef, // lantern-orchard offers=off
        ["a466643d49975743d4544d25e0b827eed9e533e242d53e297d18dd097258ce96"] = Release.Reef, // lantern-orchard offers=rewarded
        ["b4f282d9530ddc1577ebe97aaa3269b0076569faafc54bac07869e70566998ea"] = Release.Reef, // tidal-post offers=off input=1.0.0
        ["208587a309944b8de20a0cd977f140e1fe5a772b797eb785715488a01244fee9"] = Release.Reef, // tidal-post offers=off input=1.1.0
        ["ce006a184851252c6df8ea4e3b9f995db4c1977c800fe9666054753633655ee4"] = Release.Reef, // tidal-post offers=rewarded input=1.0.0
        ["5e7c08f40724283cbd889068aafefb2c361a9a425cdb925010aca2d222ce5897"] = Release.Reef, // tidal-post offers=rewarded input=1.1.0
        ["9db135f9802dab53b41f397ab9e065e7aa7dc42195ff81a5e4a35a7f2ecb9723"] = Release.Reef, // clockwork-rain offers=off input=1.0.0
        ["4dd0f18744679f6200f033d869d371d7738ec9618b54de4a5624ae7391f0a2b0"] = Release.Reef, // clockwork-rain offers=rewarded input=1.0.0
        ["cd2066506edee02392f746bac2f883782a433559fdd4ba5153bb179f5d8ad814"] = Release.Reef, // lantern-relay offers=off input=1.0.0
        ["3279c58bd10fd24540f31a8ca8c5a10f9d4e240c1cefba9123f88f51f73a13ff"] = Release.Reef, // lantern-relay offers=rewarded input=1.0.0
        // 3cd551b. Other paid stage games reuse the exact Reef offers=off locks.
        ["727f13d06fafcf8e8764ba4bc6b927b82816064509474c1cb8610c8c065bcfa5"] = Release.Pricing, // original offers=adfree
        ["47c53d690a69cc0eb3e6a4879f3679e074adac7cc80ff464dd7550f5765f3ad6"] = Release.Pricing, // lantern-orchard offers=adfree
        ["dbdef4cc11691180cdc0f3d210f7a53ce89cf35b2ed381f9df7407b9bd29638c"] = Release.Pricing, // lantern-orchard offers=paid
        ["a241986f1684c389684381103ab673ac69be4b3bd0a6958c77b5eeda2e31e7fb"] = Release.Pricing, // tidal-post input=1.0.0 offers=adfree
        ["e035d6a2e19f3e7dc3ee219eba9334bf68a26ae1fbe2d96b88e64b7728ae863e"] = Release.Pricing, // tidal-post input=1.1.0 offers=adfree
        ["8850244b26a2109252a3e9c642df79276b66efc2d245c0103539356282c3f2a0"] = Release.Pricing, // clockwork-rain offers=adfree
        ["320089cb2b938ac67f3f1f78c4adc2a58e16d72ee7f3045f9578d4f9715343e2"] = Release.Pricing, // lantern-relay offers=adfree
        ["a55a47a0a867d819069109569926a101e5e8fba02baf491f62c6beefc6908654"] = Release.Platform, // 8c93691 original offers=off
        ["e2282ee71cc3c275f9e35bd7b43268dd80c8218150d6930eb4d7af185a9a1332"] = Release.Platform, // original offers=adfree
        ["faef935629483a71cd73c190128e85b32b1a9f0bb4e0605d89bc4438cb8445c1"] = Release.Platform, // original offers=rewarded
    };

    private readonly Release release;
    private readonly Dictionary<string, byte[]> sources = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, byte[]> Sources => sources;
    internal bool SinglePin => release < Release.Inventory;
    internal bool HasSound => release >= Release.Sound;
    internal string GameId { get; }

    private HistoricalRuntime(Release release, string gameId) => (this.release, GameId) = (release, gameId);

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static RepositoryException Untrusted() =>
        new("The game tree differs from the trusted package. Check the Studio revision and remote changes.");

    internal static async Task<HistoricalRuntime> ReadAsync(GameVersion game, string lockText,
        IReadOnlyDictionary<string, byte[]> current, Func<string, Task<string>> readBlob, HistoricalRuntime? prior = null)
    {
        if (lockText.Length > 32_768) throw Untrusted();
        // The name is the only project setting that varies by game. Require
        // the actual project digest and the exact name before normalizing it.
        var project = await readBlob("project.godot");
        var name = $"config/name=\"DeSav {game.GameId}\"";
        if (!project.Contains(name, StringComparison.Ordinal)) throw Untrusted();
        var prototype = PrototypeGame.IsId(game.GameId);
        var canonicalId = prototype ? CanonicalId : OriginalGame.IsId(game.GameId) ? OriginalId : game.GameId;
        var canonical = project.Replace(name, $"config/name=\"DeSav {canonicalId}\"", StringComparison.Ordinal);
        var projectBytes = Encoding.UTF8.GetBytes(project);
        var pin = $"\"project.godot\": \"{Digest(projectBytes)}\"";
        if (!lockText.Contains(pin, StringComparison.Ordinal)) throw Untrusted();
        var fixedLock = lockText.Replace(pin,
            $"\"project.godot\": \"{Digest(Encoding.UTF8.GetBytes(canonical))}\"", StringComparison.Ordinal);
        var catalog = prototype ? Approved : ApprovedStages;
        if (!catalog.TryGetValue(Digest(Encoding.UTF8.GetBytes(fixedLock)), out var release)) throw Untrusted();

        // Only a pinned document can supply source names. The Git tree (including
        // modes, metadata and docs) still has to match before any script runs.
        var runtime = new HistoricalRuntime(release, game.GameId);
        if (prototype) runtime.RequireSupported(PrototypeGame.Read(game.Manifest));
        else if (release <= Release.Pricing && StandalonePackage.HasOriginalPlatform(game)) throw Untrusted();
        runtime.sources.Add("project.godot", projectBytes);
        using var document = JsonDocument.Parse(lockText);
        var hashes = document.RootElement.GetProperty("sha256");
        runtime.RequireOfferLayout(prototype, GameOffers.Read(game.Manifest), hashes);
        foreach (var entry in hashes.EnumerateObject())
        {
            var path = entry.Name;
            if (path == "project.godot") continue;
            var clip = SoundBank.IsClip(path);
            var sound = runtime.HasSound && (clip || path is SoundBank.Script or SoundBank.Manifest);
            var source = prototype
                ? path is "games/prototype/main.tscn" or "shared/player_saves.gd" or "shared/offer_preview.gd" or "shared/ad_free.gd" ||
                    Regex.IsMatch(path, @"\Agames/prototype/[a-z_0-9]+\.gd\z", RegexOptions.CultureInvariant)
                : current.ContainsKey(path) && (path.EndsWith(".gd", StringComparison.Ordinal) ||
                    path.EndsWith(".tscn", StringComparison.Ordinal));
            if (!source && !sound)
                throw Untrusted();
            var hash = entry.Value.GetString();
            if (!current.TryGetValue(path, out var bytes) || Digest(bytes) != hash)
            {
                // Only trusted local media can satisfy a binary pin. Git's
                // bounded text channel is reserved for authenticated sources.
                if (clip) throw Untrusted();
                if (prior is null || !prior.Sources.TryGetValue(path, out bytes) || Digest(bytes) != hash)
                {
                    bytes = Encoding.UTF8.GetBytes(await readBlob(path));
                    if (bytes.Length > 1024 * 1024 || Digest(bytes) != hash) throw Untrusted();
                }
            }
            runtime.sources.Add(path, bytes);
        }
        return runtime;
    }

    private void RequireOfferLayout(bool prototype, string model, JsonElement hashes)
    {
        if (hashes.TryGetProperty("shared/ad_free.gd", out _) != (model == GameOffers.RemoveAds))
            throw Untrusted();
        if (prototype)
        {
            if (release < Release.Pricing && model == GameOffers.Paid) throw Untrusted();
            return;
        }

        if (hashes.TryGetProperty("shared/stage_offers.gd", out _) != (model is not (GameOffers.Off or GameOffers.Paid)))
            throw Untrusted();
        // The only new stage locks are Remove Ads and the paid Orchard schema.
        // Other paid stages use the exact same sources as Reef without offers.
        if (release == Release.Pricing && model is not (GameOffers.RemoveAds or GameOffers.Paid) ||
            model == GameOffers.Paid && release < Release.Pricing && (release != Release.Reef || GameId == "lantern-orchard"))
            throw Untrusted();
    }

    private void RequireSupported(PrototypeGame game)
    {
        var d = game.Design;
        if (game.Soundtrack != null || game.Photorealistic || game.StoryLines != null ||
            game.AnimationDetail + game.PerformanceDetail + game.InterfaceDetail + game.AiDetail + game.WorldDetail > 0 ||
            release < Release.ScopedDevelopment && d.Encounters is not null ||
            release < Release.DevelopmentEffects && (d.ScoreEffect is not null || d.FieldStrength is not null) ||
            release < Release.VisualPolish && d.VisualDetail is not null ||
            release <= Release.Pricing && (d.Tuning is not null || game.Platform is not null) ||
            release < Release.Courses && game.PreviousCourses is not null ||
            release < Release.City && (d.Mechanic == "city" || d.Complexity is not null) ||
            release < Release.Sculpted && game.Mesh is not null ||
            release < Release.Offers && d.Monetization is not null ||
            release < Release.Workshop && (d.Mechanic is "workshop" or "duel" || d.ArtStyle is not null) ||
            release < Release.Inventory && game.Extras.Any(x => x is "inventory" or "liquid") ||
            release < Release.Saves && (d.SaveMode is not null || game.Extras.Any(x => x is not ("ghost" or "terrain"))) ||
            release < Release.Race && (d.Mechanic == "race" || d.Features is not null || game.Actions.Contains("swim")))
            throw Untrusted();
    }

    // Historical README only. Keep the actual game, dimension, mesh and
    // playtest unchanged. 014ebe0 introduced camera controls for two games.
    internal string Controls(PrototypeGame game)
    {
        if (release >= Release.Platform) return game.Controls;
        if (release == Release.Initial && game.Design.Mechanic == "expedition")
            return "Move with the arrows or drag. Space uses an action. Press F for flight if available.";
        var shared = (game with { Dimension = "2d" }).Controls;
        if (release < Release.Perspective || game.Dimension != "3d") return shared;
        return game.Design.Mechanic switch
        {
            "sail" => shared.Replace(
                "Turn with the arrows and hold Up or Space to trim the sail. Or hold a point to steer toward it. Round the buoys.",
                "Hold W, Up or Space to sail. Use A and D or the arrows to turn, S to ease off. " +
                "On touch, hold to sail, drag sideways to steer and pull down to slow. Pass between the lit buoys. " +
                "Press C or tap the camera to change view. Use L or Reduce motion in the pause menu to steady the camera and disable lightning.",
                StringComparison.Ordinal),
            "race" => shared.Replace("Take the lead by the final checkpoint.",
                "Take the lead by the final checkpoint. Press C or tap the camera to change view. L reduces camera motion.",
                StringComparison.Ordinal),
            "duel" when release >= Release.Arena => shared.Replace("Move with A and D.",
                "Move with A and D. Press C or tap the camera to change view. N reduces camera motion.",
                StringComparison.Ordinal),
            "expedition" when release >= Release.Flight => shared.Replace("Use Space or the action button.",
                "Use Space or the action button. Press C or tap the camera to survey the islands. L reduces camera motion.",
                StringComparison.Ordinal),
            "glide" when release >= Release.Flight => shared.Replace(
                "Tap or press Space to rise. Time your flight through the gaps.",
                "Drag or use WASD and the arrows to bank and climb. Dive to build speed. " +
                "Ride rising air, dodge red spires and aim through the center of the gold rings. C changes the camera. L steadies the view.",
                StringComparison.Ordinal),
            "harvest" when release >= Release.Reef => shared.Replace(
                "Steer with the arrows or pointer to gather treasures and avoid hazards.",
                "Swim through the reef with WASD, arrows or a drag. Follow the glowing fish to the pearls. " +
                "Tap Pulse or use Space near pearls and jellyfish. C changes the camera. L steadies the view.",
                StringComparison.Ordinal),
            "switch" when release >= Release.Reef => shared.Replace(
                "Change lanes to slip past obstacles. Use the arrows or tap.",
                "Run across rooftops. Steer with a drag or A and D. W and S adjust speed. " +
                "Swipe up or press Space at the gold arrows to jump. Jump again to kick off a red wall. C changes the camera. L steadies the view.",
                StringComparison.Ordinal),
            _ => shared
        };
    }

    internal string SaveDescription(PrototypeGame game) =>
        release < Release.Saves ? "Scores and discoveries stay on your device." : game.SaveDescription;
}
