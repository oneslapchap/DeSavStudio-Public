using System.Diagnostics;
using System.Text.Json.Nodes;
using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Subscription;

namespace GameFactory.Web;

public sealed class Studio(IGameLibrary library, string projectRoot, string dataDirectory, ILogger<Studio> logger) : IStudio
{
    internal const int OriginalSeed = 42;
    private readonly object launchLock = new();
    private readonly SemaphoreSlim savingDemo = new(1, 1);
    private Process? currentGame;

    public async Task InitializeAsync()
    {
        var existing = await library.ReadAsync();
        foreach (var title in ArcadeSpecs.Titles)
        {
            var id = $"initial-{title}";
            if (existing.Versions.Any(version => version.Id == id))
            {
                continue;
            }

            var manifest = ArcadeSpecs.Generate(title, OriginalSeed);
            await library.SaveVersionAsync(new GameVersion(id, title, DisplayName(title), manifest, null, DateTimeOffset.UtcNow));
        }
    }

    public Task<LibrarySnapshot> ReadAsync() => library.ReadAsync();

    public async Task LaunchAsync(string versionId, bool testingMode = false)
    {
        Launch(Find(await library.ReadAsync(), versionId), testingMode);
    }

    internal void PlayDemo(string key) => Launch(DemoGames.Find(key).Version(), false, demo: true);

    internal async Task<string> KeepDemoAsync(string key, CancellationToken ct)
    {
        var entry = DemoGames.Find(key);
        await savingDemo.WaitAsync(ct);
        try
        {
            var version = entry.Version();
            var snapshot = await library.ReadAsync();
            if (snapshot.DeletedGameIds.Contains(version.GameId))
                throw new InvalidOperationException("This demo is in Trash. Restore it from the Library to continue.");
            if (snapshot.Versions.Any(v => v.Id == version.Id || v.GameId == version.GameId))
            {
                if (snapshot.VisibleVersions.Any(v => v.Id == version.Id && v.GameId == version.GameId &&
                    v.Manifest == ArcadeSpecs.Validate(version.Manifest).Json)) return version.Id;
                throw new InvalidOperationException("A different saved game has this identity. Open the Library to review it.");
            }
            var report = await PlaytestHistory.TestAllAsync(projectRoot, dataDirectory, version, ct);
            if (report.Rounds.Any(round => round.Status != "win"))
                throw new InvalidOperationException("This demo did not finish its playtest. No version was saved.");
            ct.ThrowIfCancellationRequested();
            await library.SaveVersionAsync(version);
            return version.Id;
        }
        finally { savingDemo.Release(); }
    }

    private string PlayDirectory(string versionId, string sessionId)
    {
        if (!Guid.TryParseExact(sessionId, "N", out _))
            throw new ArgumentException("Invalid replay identifier.");
        return Path.GetFullPath(Path.Combine(dataDirectory, "plays",
            Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(versionId)), sessionId));
    }

    public async Task<PlaytestReport?> LastPlaytestAsync(string versionId, CancellationToken ct) =>
        await PlaytestHistory.ReadAsync(dataDirectory, Find(await library.ReadAsync(), versionId).Manifest, ct);

    public async Task<PlaytestReport> RunPlaytestAsync(string versionId, CancellationToken ct)
    {
        var version = Find(await library.ReadAsync(), versionId);
        return await PlaytestHistory.TestAllAsync(projectRoot, dataDirectory, version, ct);
    }

    public async Task<string> ExportPlaytestAsync(string versionId, CancellationToken ct, PlaytestPlatform platform = PlaytestPlatform.MacOS)
    {
        var version = Find(await library.ReadAsync(), versionId);
        return platform switch
        {
            PlaytestPlatform.Web or PlaytestPlatform.Windows or PlaytestPlatform.Linux =>
                await new PortablePlaytestExporter(projectRoot, dataDirectory)
                    .ExportAsync(version, platform.ToString().ToLowerInvariant(), ct),
            PlaytestPlatform.MacOS => await new PlaytestExporter(projectRoot, dataDirectory).ExportAsync(version, ct),
            PlaytestPlatform.Android or PlaytestPlatform.AndroidBundle or PlaytestPlatform.IPhone =>
                await new MobilePlaytestExporter(projectRoot, dataDirectory)
                    .ExportAsync(version, platform == PlaytestPlatform.IPhone, ct, platform == PlaytestPlatform.AndroidBundle),
            _ => throw new ArgumentOutOfRangeException(nameof(platform))
        };
    }

    public async Task<string> RecordReplayAsync(string versionId)
    {
        var session = NewId();
        Launch(Find(await library.ReadAsync(), versionId), false, session);
        return session;
    }

    private string ReplayPath(string sourceId, string replayId)
    {
        var file = new FileInfo(Path.Combine(PlayDirectory(sourceId, replayId), "replay.json"));
        if (!file.Exists || file.LinkTarget is not null || file.Length is < 1 or > 131072)
            throw new InvalidOperationException("No recording was found on this computer. Record some actions or use written steps.");
        return file.FullName;
    }

    public async Task PlayReplayAsync(string reportId, string versionId)
    {
        var snapshot = await library.ReadAsync();
        var report = snapshot.BugReports.SingleOrDefault(r => r.Id == reportId);
        if (report?.ReplayId is not { } recording ||
            (report.SourceVersionId != versionId && report.CandidateVersionId != versionId))
            throw new InvalidOperationException("Choose the original or candidate version for this recording.");
        Launch(Find(snapshot, versionId), false, playReplay: ReplayPath(report.SourceVersionId, recording));
    }

    private void Launch(GameVersion game, bool testingMode, string? recording = null, string? playReplay = null, bool demo = false)
    {
        var validated = ArcadeSpecs.Validate(game.Manifest);
        // Keep previews out of plays/, which the legacy game migration can import.
        var directory = demo ? Path.Combine(dataDirectory, "local", "demos", game.Id, NewId()) :
            PlayDirectory(game.Id, recording ?? NewId());
        lock (launchLock)
        {
            if (currentGame is { } previous)
            {
                if (!previous.HasExited)
                {
                    throw new InvalidOperationException("Close the current game before launching another.");
                }
                ReportExit(previous);
            }
            Directory.CreateDirectory(directory);
            var manifestPath = Path.Combine(directory, "game.json");
            File.WriteAllText(manifestPath, validated.Json);
            currentGame = GameLauncher.Start(projectRoot, manifestPath, validated.GameId, testingMode: testingMode,
                recordReplay: recording is null ? null : Path.Combine(directory, "replay.json"), playReplay: playReplay);
            currentGame.EnableRaisingEvents = true;
            currentGame.Exited += GameExited;
            if (currentGame.HasExited)
            {
                ReportExit(currentGame);
            }
        }
    }

    public async Task RateAsync(string versionId, int rating, string feedback)
    {
        _ = Find(await library.ReadAsync(), versionId);
        if (rating is < 1 or > 10 || feedback.Length > 2_000)
        {
            throw new ArgumentException("Choose a rating from 1 to 10 and enter up to 2,000 characters.");
        }
        await library.SaveReviewAsync(new GameReview(versionId, rating, feedback.Trim()));
    }

    public Task CreateDraftAsync(string idea)
    {
        idea = idea.Trim();
        if (idea.Length is < 1 or > 2_000)
        {
            throw new ArgumentException("Enter a game idea between 1 and 2,000 characters.");
        }
        return library.SaveDraftAsync(new StudioDraft(NewId(), idea, "Draft for review · local placeholder", DateTimeOffset.UtcNow));
    }

    public Task SaveSettingsAsync(StudioSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.StudioName) || settings.StudioName.Length > 100 ||
            string.IsNullOrWhiteSpace(settings.Publisher) || settings.Publisher.Length > 100 ||
            settings.Autonomy is not ("Manual" or "Assisted") ||
            settings.ModelPreference is not ("Balanced" or "Economy" or "Maximum quality" or "Manual"))
        {
            throw new ArgumentException("Studio settings contain an unsupported value.");
        }
        return library.SaveSettingsAsync(settings);
    }

    public Task SetGameAdsDisabledAsync(string gameId, bool disabled)
    {
        _ = ArcadeSpecs.Discover(gameId);
        return library.SetGameAdsDisabledAsync(gameId, disabled);
    }

    public Task SetPreferredVersionAsync(string gameId, string? versionId) =>
        library.SetPreferredVersionAsync(gameId, versionId);

    public Task<BugReport> ReportBugAsync(string sourceVersionId, string actual, string expected, string steps, string? replayId = null)
    {
        if (replayId is not null)
        {
            lock (launchLock)
            {
                if (currentGame is { HasExited: false })
                    throw new InvalidOperationException("Close the game window before attaching your replay.");
            }
            _ = ReplayPath(sourceVersionId, replayId);
        }
        return library.ReportBugAsync(sourceVersionId, actual, expected, steps, replayId);
    }

    public Task RetestBugAsync(string reportId, string candidateVersionId, bool fixedIt) =>
        library.RetestBugAsync(reportId, candidateVersionId, fixedIt);

    public Task SetGameDeletedAsync(string gameId, bool deleted) => library.SetGameDeletedAsync(gameId, deleted);

    public async Task<GameVersion> PolishAsync(string parentId, Action<UpgradeProgress>? progress = null,
        CancellationToken cancellationToken = default, bool allowMature = false,
        bool? monetization = null, string offerBrief = "", int complexity = GameComplexity.Default, bool addCourse = false,
        PrototypeLocks locks = default, string? pricing = null, string idea = "", int? graphicsBoost = null,
        int developmentMinutes = 0)
    {
        var parent = Find(await library.ReadAsync(), parentId);
        if (!allowMature && GameAudience.RequiresOptIn(parent.GameId, parent.Manifest))
            throw new InvalidOperationException("This version contains combat or mature material. Allow mature content before polishing it.");
        PrototypeDirections? directions = null;
        if (PrototypeGame.IsId(parent.GameId))
        {
            var prototype = PrototypeGame.Read(parent.Manifest);
            var requested = NewGamePlanner.Directions(idea, prototype.Design.Mechanic).WithGraphicsBoost(prototype, graphicsBoost);
            if (locks.Look && (requested.ArtStyle is { } style && style != prototype.ArtStyle ||
                requested.Weather is { } weather && weather != prototype.Weather))
                throw new ArgumentException("Clear Keep visual direction to change the weather or art style.");
            var courses = Math.Max(addCourse ? 1 : 0, CourseUpgrade.RequestedCount(idea, prototype));
            directions = requested with { Include = [], Avoid = [], AddCourse = courses > 0, CourseCount = courses };
        }
        else if (graphicsBoost is not null)
            throw new ArgumentException("The graphics slider applies to a prototype upgrade.");
        else if (GameUpgrade.RequestedTotal(parent, idea) is not null)
            throw new ArgumentException("Use Preview approval to build the requested campaign levels with Codex.");
        CodexProduction.DevelopmentTime(developmentMinutes, false, complexity, null,
            directions is null ? 0 : 1, SubscriptionAdapter.MaximumBatchMinutes);
        string versionId = NewId();
        using var trace = new ProductionTrace(new ToolSpendLedger(dataDirectory), parent.GameId, versionId);
        var manifest = await GamePolish.BuildAsync(projectRoot, parent, Random.Shared.Next(int.MaxValue), null,
            progress, cancellationToken, workspace: dataDirectory, localOffer:
                OfferSettings.ForLocal(monetization, offerBrief, parent.GameId, parent.Manifest, pricing), complexity: complexity,
            addCourse: addCourse, locks: locks, directions: directions);
        if (developmentMinutes > 0)
        {
            var start = DateTimeOffset.UtcNow;
            var duration = TimeSpan.FromMinutes(developmentMinutes);
            var pilot = PrototypeGame.Read(manifest);
            using var lab = new GodotLab(projectRoot);
            void Update(QualityUpdate step) => progress?.Invoke(new(
                85 + (int)(8 * Math.Clamp((DateTimeOffset.UtcNow - start) / duration, 0, 1)), step.Message));
            var developed = await new PrototypeTuner(lab, Update).DevelopAsync(pilot, start + duration,
                locks.Feel, Update, cancellationToken);
            if (developed.Game.Design.Tuning != pilot.Design.Tuning)
            {
                var candidate = developed.Game.ToJson();
                var previous = await PlaytestHistory.ReadAsync(dataDirectory, manifest, cancellationToken)
                    ?? await CodexCandidateTest.VerifyAsync(projectRoot, manifest, parent.GameId, cancellationToken, dataDirectory);
                var verified = await CodexCandidateTest.VerifyAsync(projectRoot, candidate, parent.GameId, cancellationToken, dataDirectory);
                if (CodexProduction.KeepsClearedRounds(previous, verified)) manifest = candidate;
            }
        }
        var current = await library.ReadAsync();
        _ = Find(current, parentId);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Invoke(new(94, "Saving the verified version to the Library."));
        var version = GamePolish.Version(parent, versionId, manifest, current.Versions);
        await library.SaveVersionAsync(version);
        return version;
    }

    public async Task<GameVersion> RepairMovementAsync(string parentId, Action<string> progress, CancellationToken cancellationToken)
    {
        var parent = Find(await library.ReadAsync(), parentId);
        var manifest = await GameUpgrade.RepairMovementAsync(projectRoot, parent, progress, cancellationToken);
        return await StoreUpgrade(parent, manifest, cancellationToken);
    }

    private async Task<GameVersion> StoreUpgrade(GameVersion parent, string manifest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var version = GameUpgrade.Version(parent, NewId(), manifest);
        await library.SaveVersionAsync(version);
        return version;
    }

    public async Task<GameVersion> ForkAsync(string parentId, int levelValue)
    {
        var parent = Find(await library.ReadAsync(), parentId);
        var document = JsonNode.Parse(parent.Manifest)!.AsObject();
        document[parent.GameId == "lantern-orchard" ? "dangerLimit" : "variant"] = levelValue;
        return await StoreVersionAsync(parent, $"{DisplayName(parent.GameId)} variant", document.ToJsonString());
    }

    public async Task<GameVersion> RestoreAsync(string currentId, string originalId)
    {
        var snapshot = await library.ReadAsync();
        var current = Find(snapshot, currentId);
        var original = Find(snapshot, originalId);
        if (original.GameId != current.GameId)
        {
            throw new ArgumentException("Select a version of the same game to restore.");
        }
        return await StoreVersionAsync(current, $"{DisplayName(current.GameId)} restored", original.Manifest);
    }

    public async Task<string> BackupAsync()
    {
        var directory = Path.Combine(dataDirectory, "backups");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"library-{NewId()}.sqlite3");
        await library.BackupAsync(file);
        return Path.GetFileName(file);
    }

    public Task<StoragePreview> PreviewStorageAsync() => library.PreviewStorageAsync();

    public IReadOnlyDictionary<string, string> Components(string gameId) => ArcadeSpecs.Discover(gameId);

    private async Task<GameVersion> StoreVersionAsync(GameVersion parent, string name, string json)
    {
        var validated = ArcadeSpecs.Validate(json);
        var next = new GameVersion(NewId(), parent.GameId, name, validated.Json, parent.Id, DateTimeOffset.UtcNow);
        await library.SaveVersionAsync(next);
        return next;
    }

    private void GameExited(object? sender, EventArgs args)
    {
        lock (launchLock)
        {
            if (sender is Process game && ReferenceEquals(game, currentGame))
            {
                ReportExit(game);
            }
        }
    }

    private void ReportExit(Process game)
    {
        logger.LogInformation("Local game exited with status {ExitCode}.", game.ExitCode);
        currentGame = null;
        game.Dispose();
    }

    private static GameVersion Find(LibrarySnapshot snapshot, string id) =>
        snapshot.VisibleVersions.FirstOrDefault(version => version.Id == id)
        ?? throw new ArgumentException("Saved game version was not found.");

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static string DisplayName(string id) =>
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('-', ' '));
}
