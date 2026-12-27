using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using GameFactory.Core;

namespace GameFactory.Web;

internal sealed record TouchTrial(PrototypeGame Game, int Seed, string Profile)
{
    internal static readonly ImmutableArray<string> Profiles = ["precise", "careful", "casual", "delayed"];
}
internal sealed record TouchResult(bool Won, int Score, int Target, double Seconds, int Damage, bool Stalled,
    double LongestGap, double FirstGoal, int Decisions, double MeanDecisionMs, int Hits, int Powers);
internal sealed record VisibilityResult(int Samples, double MinContrast, double TypicalContrast, double MaxBrightnessJump,
    int RiskySamples, int TargetSamples, double MinTargetContrast, string Suggestion, string Caveat);

internal readonly record struct RenderScenario(int Start, int Lens, bool Wide, bool LowDetail)
{
    internal static readonly RenderScenario Opening = new(0, 0, false, false);
}

internal interface IPrototypeLab : IDisposable
{
    Task<TouchResult[]> TestAsync(IReadOnlyList<TouchTrial> trials, CancellationToken ct);
    Task<VisibilityResult> InspectAsync(PrototypeGame game, CancellationToken ct, RenderScenario scenario = default);
}

// An isolated project per session, with only Studio's known scripts and bounded
// numeric input. Reuse the project between tests, never the active game profile.
internal sealed class GodotLab : IPrototypeLab
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 12, RespectRequiredConstructorParameters = true
    };
    private readonly DirectoryInfo scratch;
    private readonly string target;

    internal GodotLab(string projectRoot)
    {
        scratch = Directory.CreateTempSubdirectory("desav-lab-");
        target = Path.Combine(scratch.FullName, "game");
        try
        {
            var game = Path.Combine(projectRoot, "game");
            foreach (var path in PrototypeGame.RuntimeFiles.Select(p => "games/prototype/" + p).Concat(new[] {
                "project.godot", "shared/arcade.gd", "shared/mobile_fit.gd", "shared/player_saves.gd", "shared/offer_preview.gd" }))
                CodexCandidateTest.CopyFixture(game, target, path);
            foreach (var name in new[] { "feel_test.gd", "readability.gd" })
                CodexCandidateTest.CopyFixture(Path.Combine(projectRoot, "scripts", "quality"), target, name);
            File.WriteAllText(Path.Combine(target, "override.cfg"), """
                [application]
                boot_splash/show_image=false
                boot_splash/bg_color=Color(0,0,0,0)
                [display]
                window/size/mode=1
                window/size/viewport_width=32
                window/size/viewport_height=32
                window/size/window_width_override=32
                window/size/window_height_override=32
                window/size/borderless=true
                window/size/no_focus=true
                window/per_pixel_transparency/allowed=true
                window/size/transparent=true
                """);
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        try { scratch.Delete(recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async Task<TouchResult[]> TestAsync(IReadOnlyList<TouchTrial> trials, CancellationToken ct)
    {
        if (trials.Count is < 1 or > 64 || trials.Any(t => !TouchTrial.Profiles.Contains(t.Profile) || t.Seed < 0))
            throw new ArgumentException("Choose 1–64 supported control trials.");
        var payload = JsonSerializer.Serialize(new
        {
            trials = trials.Select(t => new { spec = JsonSerializer.Deserialize<JsonElement>((t.Game with { Mesh = null, PreviousCourses = null }).ToJson()), t.Seed, t.Profile })
        }, Options);
        using var run = await RunAsync(payload, false, ct);
        if (!run.RootElement.TryGetProperty("trials", out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() != trials.Count) throw new IOException("Incomplete control simulation.");
        var results = array.Deserialize<TouchResult[]>(Options)!;
        for (int i = 0; i < results.Length; i++)
        {
            var r = results[i];
            if (r is null || r.Target != trials[i].Game.Design.Target || r.Score < 0 || r.Score > r.Target ||
                r.Won && (r.Stalled || r.Score != r.Target) || r.Seconds is < 0 or > 260 ||
                r.Damage < 0 || r.LongestGap < 0 || r.LongestGap > r.Seconds + 1 || r.Decisions < 0 ||
                r.MeanDecisionMs < 0 || r.Hits < 0 || r.Powers < 0 || r.FirstGoal < -1 || r.FirstGoal > r.Seconds + 1)
                throw new IOException("Inconsistent control metrics.");
        }
        return results;
    }

    public async Task<VisibilityResult> InspectAsync(PrototypeGame game, CancellationToken ct, RenderScenario scenario = default)
    {
        if (!game.HasPerspective || scenario.Start is < 0 or > 120 || scenario.Lens is < 0 or > 2)
            throw new ArgumentException("Choose a supported 3D view.");
        var payload = JsonSerializer.Serialize(new
        {
            spec = JsonSerializer.Deserialize<JsonElement>(game.ToJson()), scenario
        }, Options);
        using var run = await RunAsync(payload, true, ct);
        var r = run.Deserialize<VisibilityResult>(Options);
        if (r is null || r.Samples is < 1 or > 512 || r.RiskySamples < 0 || r.RiskySamples > r.Samples ||
            r.MinContrast is < 0 or > 21.01 || r.TypicalContrast is < 0 or > 21.01 ||
            r.MaxBrightnessJump is < 0 or > 1 || r.TargetSamples < 0 || r.TargetSamples > r.Samples || r.MinTargetContrast is < 0 or > 21.01 ||
            r.Caveat is not { Length: <= 512 } || r.Suggestion is not { Length: <= 512 })
            throw new IOException("Incomplete viewport measurements.");
        return r;
    }

    private async Task<JsonDocument> RunAsync(string input, bool graphics, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = scratch.FullName;
        var path = Path.Combine(directory, "input.json");
        var log = Path.Combine(directory, "run.log");
        await File.WriteAllTextAsync(path, input, ct);
        await File.WriteAllTextAsync(log, "", ct);
        var start = new ProcessStartInfo(GameLauncher.Executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "USER", "LANG", "LC_ALL", "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        foreach (var name in new[] { "HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "TMPDIR" })
            start.Environment[name] = Directory.CreateDirectory(Path.Combine(directory, name)).FullName;
        if (!graphics) start.ArgumentList.Add("--headless");
        foreach (var arg in new[] { "--audio-driver", "Dummy", "--rendering-method", "gl_compatibility", "--path", target,
                     "--log-file", log, "--script", graphics ? "res://readability.gd" : "res://feel_test.gd", "--", "--input", path })
            start.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(90));
        using var proc = Process.Start(start) ?? throw new IOException("Godot did not start.");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        try { await proc.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The local quality check exceeded its time limit.", error);
        }
        finally
        {
            if (!proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (proc.HasExited) { }
                await proc.WaitForExitAsync();
            }
        }
        await Task.WhenAll(stdout, stderr);
        var prefix = graphics ? "READABILITY " : "FEEL_TEST ";
        var output = await stdout;
        if (proc.ExitCode != 0 || output.Length > 256 * 1024 || (await stderr).Contains("SCRIPT ERROR:"))
            throw new IOException("Godot did not complete the quality checks.");
        var lines = output.Split('\n').Where(s => s.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (lines.Length != 1) throw new IOException("No single verified quality result.");
        return JsonDocument.Parse(lines[0][prefix.Length..], new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
    }
}
