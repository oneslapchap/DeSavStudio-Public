using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Core;
using GameFactory.Assets;
using GameFactory.Library;

namespace GameFactory.Web;

internal sealed record ProductionReport(string Key, DateTimeOffset Created, ProductionPlan Plan, string[] Assets,
    PlaytestRound[] Rounds, string[] Improvements, string[] Weaknesses, string[] Outstanding,
    string? VisualSummary, string? SoundManifest, bool Complete)
{
    internal string Status => !Complete ? "Inspection incomplete" : Weaknesses.Length != 0 ? "Needs refinement" : "Ready for human review";
    // A playable draft is never commercial evidence. Asset rights and device QA require separate review.
    internal bool CommerciallyReady => Complete && Weaknesses.Length == 0 && Outstanding.Length == 0 &&
        Rounds.Length > 0 && Rounds.All(r => r.Status is "win" or "pass") && VisualSummary != null && SoundManifest != null;
}

internal sealed class ProductionReview(string root, string data, ToolRegistry registry, ToolSpendLedger ledger,
    ILogger<ProductionReview> log)
{
    private readonly SemaphoreSlim gate = new(1,1);
    internal ToolSpendLedger Ledger => ledger;
    internal string Reports { get; } = Path.Combine(data, "production-reports");
    private static string Key(GameVersion v) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{v.GameId}\n{v.Id}\n{ArcadeSpecs.Validate(v.Manifest).Json}")));
    private string PathFor(GameVersion version, string extension) => Path.Combine(Reports, Key(version) + extension);

    internal static void Write<T>(string path, T value)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (folder.LinkTarget != null) throw new IOException("Choose a local reports folder without links.");
        var temp = Path.Combine(folder.FullName, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value);
                file.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal ProductionReport? Last(GameVersion version)
    {
        try
        {
            var file = new FileInfo(PathFor(version, ".json"));
            if (file is not { Exists:true, LinkTarget:null, Length: <= 1048576 }) return null;
            var report = JsonSerializer.Deserialize<ProductionReport>(File.ReadAllText(file.FullName));
            return report?.Key == Key(version) ? report : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    internal VisualReport? Visuals(GameVersion v) => VisualInspection.Last(data, v);

    internal async Task<VisualReport> Render(GameVersion v, GameVersion? baseline, CancellationToken ct)
    {
        var rendered = await VisualInspection.InspectAsync(root, data, v, baseline, ct);
        foreach (var run in rendered.Runs)
        {
            var tool = run.Tool.Split(' ')[0];
            var action = tool switch { "Godot" => "120 gameplay frames and three screenshots", "ImageMagick" => "Playfield RGB samples",
                _ => "Gameplay recording and audio levels" };
            ProductionTrace.Record(tool, TimeSpan.FromMilliseconds(run.Milliseconds),
                run.Tool.Contains("baseline") ? "Baseline " + action : action);
        }
        return rendered;
    }

    private sealed record Comparison(string Summary, string Artifact, DateTimeOffset Created);
    private string TrialFile(GameVersion v) => PathFor(v,".comparison");

    internal async Task<(bool Keep,string Feedback)> Compare(GameVersion before, GameVersion after, CancellationToken ct)
    {
        var old = await PlaytestHistory.ReadAsync(data,before.Manifest,ct);
        var next = await PlaytestHistory.ReadAsync(data,after.Manifest,ct);
        if (PrototypeGame.IsId(before.GameId) && old != null && next != null && !CodexProduction.KeepsClearedRounds(old,next))
            return (false," A previously cleared round now fails. Prioritize readable goals and control timing.");
        try
        {
            var current = await Render(after,before,ct);
            var prior = Visuals(before);
            var feedback = $" Last rendered trial had {current.ActiveFrames} active frames, " +
                $"{current.Contrast:P0} contrast, {current.MotionPercent:0.#}% motion. " + string.Join(" ",current.Warnings);
            if (next != null) feedback += string.Join(" ",next.Rounds.Where(r => r.Status is not ("pass" or "win"))
                .Select(r => $" {r.Mode} ended in {r.Status} at {r.Score}/{r.Target}."));
            var regression = prior is { Passed: true } && (current.Contrast < prior.Contrast * 0.6 ||
                prior.MotionPercent >= 0.1 && current.MotionPercent < 0.02 ||
                prior.MeanVolumeDb is double x && current.MeanVolumeDb is double y && y < x - 12);
            var clipping = prior?.PeakVolumeDb is < -0.1 && current.PeakVolumeDb is >= -0.1;
            var keep = current.Passed && !regression && !clipping;
            if (keep && prior != null)
            {
                var summary = $"Accepted trial · {current.ChangedPercent:0.##}% of samples changed. " +
                    $"Contrast {prior.Contrast:P1} → {current.Contrast:P1}. Motion {prior.MotionPercent:0.#}% → {current.MotionPercent:0.#}%. " +
                    $"Audio {prior.MeanVolumeDb:0.0} → {current.MeanVolumeDb:0.0} dBFS.";
                Write(TrialFile(after),new Comparison(summary,Key(after),current.Created));
            }
            return (keep,feedback);
        }
        catch (Exception e) when (Recoverable(e))
        {
            log.LogWarning("Draft rendering unavailable ({Type}).", e.GetType().Name);
            // Do not turn missing local dependencies into paid model retries.
            return (true," Rendered comparison unavailable. Keep earlier working assets and controls.");
        }
    }

    private async Task<string> Sounds(List<string> assets, List<string> weaknesses, CancellationToken ct)
    {
        if (registry.Find("python3") is not { } python)
            throw new IOException("Install Python and local production tools.");
        var cache = Path.Combine(data,"asset-cache");
        var cmd = registry.Command(python, "-I", "-B", Path.Combine(root,"scripts/toolchain/assets.py"),
            "--studio-sounds","--output", cache, "--retries","1");
        var watch = Stopwatch.StartNew();
        var output = await ToolRegistry.Run(cmd, 90, ct);
        using var doc = JsonDocument.Parse(output);
        var result = doc.RootElement;
        int count = result.GetProperty("assets").GetInt32(), hits = result.GetProperty("cached").GetInt32();
        var manifest = result.GetProperty("versionId").GetString()!;
        if (!result.GetProperty("ok").GetBoolean() || count <= 0 ||
            !System.Text.RegularExpressions.Regex.IsMatch(manifest, @"\Astudio-sounds-[0-9a-f]{20}\z") ||
            !File.Exists(Path.Combine(cache, "versions", manifest+".json")))
            throw new InvalidDataException("Sound cache was not verified.");
        ProductionTrace.Record("Python", watch.Elapsed, "Verified sound pins and asset cache", count);
        foreach (var group in result.GetProperty("runs").EnumerateArray().GroupBy(r => r.GetProperty("tool").GetString()!))
            ProductionTrace.Record(group.Key == "ffmpeg" ? "FFmpeg" : group.Key == "sox" ? "SoX" : group.Key, TimeSpan.FromMilliseconds(group.Sum(r => r.GetProperty("elapsedMs").GetInt64())),
                "Sound analysis operations", group.Count());
        assets.Add($"{count} approved Ogg clips verified · {hits} cache hits · {manifest}");
        weaknesses.AddRange(result.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!));
        return manifest;
    }

    private AssetReleaseCheck PinAssets(GameVersion version, string manifest)
    {
        var path = Path.Combine(data,"asset-cache","versions",manifest+".json");
        if (new FileInfo(path) is not { Exists:true, LinkTarget:null, Length: < 16777216 })
            throw new InvalidDataException("Invalid asset snapshot.");
        var catalog = new AssetCatalog(Path.Combine(data,"production-assets"));
        var snapshot = JsonSerializer.Deserialize<AssetSnapshot>(File.ReadAllText(path),JsonSerializerOptions.Web)!;
        var ids = new List<string>();
        foreach (var clip in snapshot.Assets)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(clip.Id, @"\A[a-z0-9_-]+\.ogg\z"))
                throw new InvalidDataException("Unexpected bank filename.");
            var file = new FileInfo(Path.Combine(root,"game/shared/sounds",clip.Id));
            if (file is not { Exists:true,LinkTarget:null,Length: > 0 and <= 4194304 })
                throw new InvalidDataException("Missing pinned source.");
            using var audio = file.OpenRead();
            var id = manifest + "-" + clip.Id;
            var entry = catalog.Ingest(id,audio,clip.Provenance);
            if (!entry.Digest.Equals(clip.Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Changed sound pin.");
            ids.Add(id);
        }
        if (PrototypeGame.IsId(version.GameId) && PrototypeGame.Read(version.Manifest).Mesh is { } mesh)
        {
            using var bytes = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(mesh));
            var id = "mesh-" + Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray()));
            catalog.Ingest(id,bytes,new AssetProvenance("scripts/art/bake_avatar.py","DeSav Studio","Studio-generated geometry, review required"));
            ids.Add(id);
        }
        catalog.SetVersionReferences(Key(version),ids);
        return catalog.CheckRelease(Key(version));
    }

    internal async Task<ProductionReport> Inspect(GameVersion v, GameVersion? parent, CancellationToken ct, bool force = false)
    {
        await gate.WaitAsync(ct);
        try
        {
            using var trace = new ProductionTrace(ledger,v.GameId,v.Id);
            var plan = ProductionPlan.For(v);
            var changes = (parent is null ? UpgradeSummary.Created(v) : UpgradeSummary.Describe(parent,v)).ToList();
            if (new FileInfo(TrialFile(v)) is { Exists:true, LinkTarget:null, Length:<4096 } comparison)
            {
                try
                {
                    if (JsonSerializer.Deserialize<Comparison>(File.ReadAllText(comparison.FullName)) is { } trial && trial.Artifact == Key(v))
                        changes.Add(trial.Summary);
                }
                catch (JsonException) { }
            }
            List<string> assets = [plan.Art], issues = [];
            string? sound = null;
            bool failed = false;
            void Incomplete(Exception error, string help)
            {
                failed = true;
                issues.Add(help);
                log.LogWarning("Production inspection of {Version} stopped at {Step} ({Type}).",v.Id,help,error.GetType().Name);
            }
            if (PrototypeGame.IsId(v.GameId))
            {
                var game = PrototypeGame.Read(v.Manifest);
                assets.Add(game.Artwork);
                if (game.Mesh is { } mesh)
                {
                    mesh.Validate();
                    assets.Add($"Studio mesh · {mesh.Vertices.Length / 3} vertices · {mesh.Indices.Length / 3} faces · SHA-256 " +
                        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(mesh))));
                }
                else if (game.CanSculpt && game.Complexity >= 4)
                    issues.Add("Shared hero mesh. Check Blender availability and review the silhouette.");
                if (game.Cues.Count < 2) issues.Add("The encounter needs more than one agent behavior.");
                if (parent != null && PrototypeGame.Read(parent.Manifest) is { } old &&
                    (old.ArtStyle != game.ArtStyle || old.Design.Theme != game.Design.Theme))
                    issues.Add("The visual direction changed. Check art consistency across scenes.");
            }
            PlaytestReport? play = null;
            try
            {
                play = !force && GameCampaign.Count(v.Manifest) == 1 ? await PlaytestHistory.ReadAsync(data,v.Manifest,ct) : null;
                play ??= await PlaytestHistory.TestAllAsync(root,data,v,ct);
                if (play.Rounds.Length == 0) issues.Add("Missing gameplay evidence.");
                foreach (var round in play.Rounds.Where(r => r.Status is not ("pass" or "win")))
                    issues.Add($"{round.Mode} ended in {round.Status} · {round.Score}/{round.Target}. Review controls and encounter timing.");
                if (parent != null && await PlaytestHistory.ReadAsync(data,parent.Manifest,ct) is { } before)
                {
                    int Wins(PlaytestReport r) => r.Rounds.Count(x => x.Status is "pass" or "win");
                    changes.Add($"Rounds cleared · {Wins(before)}/{before.Rounds.Length} → {Wins(play)}/{play.Rounds.Length}.");
                }
            }
            catch (Exception e) when (Recoverable(e)) { Incomplete(e, "Check the Godot 4.8 runtime and retry the gameplay test."); }
            var rights = false;
            try
            {
                sound = await Sounds(assets, issues, ct);
                var license = PinAssets(v,sound);
                rights = license.Eligible;
                assets.Add($"Locked sources · {license.Issues.Count} outstanding rights checks.");
            }
            catch (Exception e) when (Recoverable(e)) { Incomplete(e, "Check Python, SoX, FFmpeg and sound pins with setup-mac.sh --check --production."); }
            VisualReport? visual = null;
            try
            {
                visual = await Render(v,parent,ct);
                issues.AddRange(visual.Warnings);
                if (!visual.Passed) issues.Add("Missing active gameplay or blank frames. Check the opening.");
                if (visual.SoundCues == 0) issues.Add("No action sound observed. Check the first interaction.");
                if (parent != null && Visuals(parent) is { } old)
                {
                    changes.Add($"Playfield contrast · {old.Contrast:P1} → {visual.Contrast:P1}. Motion · {old.MotionPercent:0.##}% → {visual.MotionPercent:0.##}%.");
                    if (old.MeanVolumeDb is double x && visual.MeanVolumeDb is double y)
                        changes.Add($"Mean audio level · {x:0.0} → {y:0.0} dBFS.");
                }
            }
            catch (Exception e) when (Recoverable(e)) { Incomplete(e,"Check Godot display access, disk space and FFmpeg, then retry capture."); }
            if (plan.Target == GamePlatform.Web)
            {
                try
                {
                    await WebInteraction.Check(root,registry,v,ct);
                    changes.Add("Chrome launched the Web export. The game canvas changed after pointer and keyboard input.");
                }
                catch (Exception e) when (Recoverable(e) || e is GameFactory.Repositories.RepositoryException)
                {
                    Incomplete(e,"Check Chrome, Playwright, WebGL and the Godot Web template, then rerun the browser test.");
                }
            }
            if (!ledger.List(v.GameId,1000,v.Id).Any(x => x.Tool == "Godot"))
                Incomplete(new IOException(),"Missing tool receipts. Check ledger access and run a local inspection.");
            var report = new ProductionReport(Key(v), DateTimeOffset.UtcNow, plan, [..assets], play?.Rounds ?? [],
                [..changes], [..issues], ["Human art, audio and gameplay review", ..rights ? Array.Empty<string>() : new[] {"Asset licensing and commercial rights evidence"},
                "Target device performance and accessibility", "Privacy, signing and owner release approval"],
                visual?.Summary, sound, !failed);
            Write(PathFor(v,".json"),report);
            return report;
        }
        finally { gate.Release(); }
    }

    internal static bool Recoverable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or KeyNotFoundException;

    // Write intent before a save. Only a matching immutable, visible Library row can launch the job.
    internal bool Pending(GameVersion v) => File.Exists(PathFor(v,".pending"));

    internal void Queue(GameVersion v)
    {
        if (!v.Id.StartsWith("initial-", StringComparison.Ordinal))
            Write(PathFor(v,".pending"), 0);
    }

    internal async Task Drain(IGameLibrary library, CancellationToken ct)
    {
        if (!Directory.Exists(Reports)) return;
        var pending = Directory.GetFiles(Reports,"*.pending").ToHashSet(StringComparer.Ordinal);
        if (pending.Count == 0) return;
        var snapshot = await library.ReadAsync();
        foreach (var v in snapshot.VisibleVersions.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            var ticket = PathFor(v,".pending");
            if (!pending.Contains(ticket) || new FileInfo(ticket).LinkTarget != null) continue;
            var attempts = File.ReadAllText(ticket) == "1" ? 1 : 0;
            try
            {
                var parent = snapshot.VisibleVersions.FirstOrDefault(x => x.Id == v.ParentId && x.GameId == v.GameId);
                if (Last(v) is not { Complete:true })
                {
                    var result = await Inspect(v,parent,ct);
                    if (!result.Complete && attempts == 0) { Write(ticket,1); continue; }
                }
                File.Delete(ticket);
            }
            catch (Exception e) when (Recoverable(e))
            {
                if (attempts == 0) Write(ticket,1);
                else File.Move(ticket,PathFor(v,".failed"),true);
                log.LogWarning("Could not save report for {Version}. Check local tools and permissions.",v.Id);
            }
        }
    }
}

internal sealed class ProductionReviewWorker(ProductionReview review, IGameLibrary library, ILogger<ProductionReviewWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            try { await review.Drain(library,ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogWarning("Production review unavailable ({Type}). Check local report storage.",e.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
