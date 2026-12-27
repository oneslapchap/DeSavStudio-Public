using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Web;

internal sealed record VisualRun(string Tool, long Milliseconds, string Output)
{
    public decimal CostEur => 0;
}

internal sealed record VisualReport(DateTimeOffset Created, string Directory, string[] Screenshots, string Summary,
    double? ChangedPercent, string[] Warnings, bool Passed, VisualRun[] Runs, string? Recording,
    double? MeanVolumeDb, double? PeakVolumeDb, double MotionPercent, double Contrast, int ActiveFrames, int SoundCues);

internal static class VisualInspection
{
    private sealed record Receipt(string Key, string? BaselineKey, string Folder, string[] Hashes, VisualReport Report);
    private static readonly SemaphoreSlim Renderer = new(1, 1);
    private static readonly string[] Stills = ["screenshot-01.png", "screenshot-02.png", "screenshot-03.png"];

    private static string Key(GameVersion version)
    {
        var (id, json) = ArcadeSpecs.Validate(version.Manifest);
        if (version.GameId != id) throw new InvalidDataException("The selected game and render settings differ.");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}\n{version.Id}\n{json}")));
    }

    private static string? Tool(string name)
    {
        var path = Environment.GetEnvironmentVariable($"DESAV_{name.ToUpperInvariant()}");
        if (!string.IsNullOrWhiteSpace(path))
            return Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
        return new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" }
            .Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
    }

    private static string Digest(string path)
    {
        Span<byte> header = stackalloc byte[24];
        using var file = File.OpenRead(path);
        file.ReadExactly(header);
        var valid = Path.GetExtension(path) switch
        {
            ".png" => header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                header[12..16].SequenceEqual("IHDR"u8) && BinaryPrimitives.ReadInt32BigEndian(header[16..]) == 960 &&
                BinaryPrimitives.ReadInt32BigEndian(header[20..]) == 540,
            ".mp4" => header[4..8].SequenceEqual("ftyp"u8),
            ".avi" => header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("AVI "u8),
            ".rgb" => file.Length == VisualMetrics.FrameBytes * VisualMetrics.Frames,
            _ => false
        };
        if (!valid) throw new InvalidDataException("A gameplay recording has an unexpected format.");
        file.Position = 0;
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    private static void CheckFile(string path, long maximum)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            file.Length <= 0 || file.Length > maximum)
            throw new InvalidDataException("A visual inspection file is incomplete.");
    }

    internal static VisualReport? Last(string studioData, GameVersion version)
    {
        try { return Read(studioData, Key(version))?.Report; }
        catch (InvalidDataException) { return null; }
    }

    private static Receipt? Read(string studioData, string key)
    {
        try
        {
            var root = Path.Combine(studioData, "visual-review");
            var directory = Path.Combine(root, key);
            var path = Path.Combine(directory, "report.json");
            if (!File.Exists(path)) return null;
            StoreMedia.SafeDirectory(root);
            StoreMedia.SafeDirectory(directory);
            CheckFile(path, 32768);
            var item = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(path));
            if (item?.Key != key || !Guid.TryParseExact(item.Folder, "N", out _) ||
                item.Report is not { Warnings: not null, Runs: not null, Summary: not null } report) return null;
            // Bind every media path to this version even if a receipt is edited.
            string folder = Path.Combine(directory, item.Folder);
            StoreMedia.SafeDirectory(folder);
            var screenshots = Stills.Select(name => Path.Combine(folder, name)).ToArray();
            foreach (var shot in screenshots) CheckFile(shot, 3_000_000);
            string recording = Path.Combine(folder, File.Exists(Path.Combine(folder, "review.mp4")) ? "review.mp4" : "review.avi");
            CheckFile(recording, 100_000_000);
            string samples = Path.Combine(folder, "samples.rgb");
            CheckFile(samples, VisualMetrics.FrameBytes * VisualMetrics.Frames);
            if (item.Hashes is not { Length: 5 } ||
                !item.Hashes.SequenceEqual(screenshots.Append(recording).Append(samples).Select(Digest))) return null;
            return item with { Report = report with { Directory = folder, Screenshots = screenshots, Recording = recording } };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or MediaException)
        {
            return null;
        }
    }

    internal static async Task<VisualReport> InspectAsync(string projectRoot, string studioData, GameVersion version,
        GameVersion? parent, CancellationToken ct)
    {
        if (parent is not null && parent.GameId != version.GameId)
            throw new InvalidDataException("Choose a comparison from the same game.");
        await Renderer.WaitAsync(ct);
        try
        {
            var key = Key(version);
            string? parentKey = parent is null ? null : Key(parent);
            var prior = parentKey is null ? null : Read(studioData, parentKey)?.Report;
            var runs = new List<VisualRun>();
            if (parent is not null && prior is null)
            {
                prior = await Render(projectRoot, studioData, parent, parentKey!, null, null, [], ct);
                runs.AddRange(prior.Runs.Select(run => run with { Tool = $"{run.Tool} (baseline)" }));
            }
            return await Render(projectRoot, studioData, version, key, parentKey, prior, runs, ct);
        }
        catch (Exception e) when (e is MediaException or UnauthorizedAccessException)
        {
            throw new IOException(e.Message, e);
        }
        finally { Renderer.Release(); }
    }

    private static async Task<VisualReport> Render(string projectRoot, string studioData, GameVersion version, string key,
        string? baseline, VisualReport? prior, List<VisualRun> runs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = Directory.CreateDirectory(Path.Combine(studioData, "visual-review")).FullName;
        StoreMedia.SafeDirectory(root);
        var directory = Directory.CreateDirectory(Path.Combine(root, key)).FullName;
        StoreMedia.SafeDirectory(directory);
        var id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(directory, id)).FullName;
        string temporary = Path.Combine(directory, id + ".tmp");
        var scratch = Directory.CreateTempSubdirectory("desav-inspect-");
        bool complete = false;
        try
        {
            var clock = Stopwatch.StartNew();
            var work = scratch.FullName;
            StoreCapture.Stage(projectRoot, work, version, inspection: true);
            var movie = Path.Combine(work, "review.avi");
            var log = await StoreCapture.Run(work, GameLauncher.Executable,
                ["--path", Path.Combine(work, "game"), "--log-file", Path.Combine(work, "review.log"),
                 "--resolution", "960x540", "--fixed-fps", "30", "--disable-vsync", "--quit-after", "150", "--write-movie", movie],
                folder, "VISUAL_CAPTURE_PASS ", "Godot could not render four seconds of play. Check the local display.", ct, inspection: true);
            var marker = Regex.Match(log, @"VISUAL_CAPTURE_PASS frames=120 active=(\d+) cues=(\d+)");
            if (!marker.Success) throw new IOException("Missing gameplay activity measurements.");
            int active = int.Parse(marker.Groups[1].Value, CultureInfo.InvariantCulture);
            int cues = int.Parse(marker.Groups[2].Value, CultureInfo.InvariantCulture);
            var screenshots = Stills.Select(name => Path.Combine(folder, name)).ToArray();
            foreach (var shot in screenshots) CheckFile(shot, 3_000_000);
            CheckFile(movie, 100_000_000);
            runs.Add(new("Godot", clock.ElapsedMilliseconds, $"960×540 · 120 frames · {active} active · {cues} sound cues · 3 screenshots"));

            var samplePath = Path.Combine(folder, "samples.rgb");
            if (Tool("magick") is { } magick)
            {
                clock.Restart();
                await StoreCapture.Run(work, magick, [.. screenshots, "-alpha", "off", "-colorspace", "sRGB",
                    "-resize", "160x90!", "-depth", "8", "-adjoin", "rgb:" + samplePath],
                    null, null, "ImageMagick could not sample the rendered playfield.", ct, inspection: true);
                runs.Add(new("ImageMagick", clock.ElapsedMilliseconds, "3 RGB playfield samples · 160×90"));
            }
            else
            {
                await using var target = File.Open(samplePath, FileMode.CreateNew);
                foreach (var shot in screenshots)
                    await target.WriteAsync(await File.ReadAllBytesAsync(Path.ChangeExtension(shot, ".rgb"), ct), ct);
            }
            foreach (var shot in screenshots) File.Delete(Path.ChangeExtension(shot, ".rgb"));
            var samples = await File.ReadAllBytesAsync(samplePath, ct);
            var before = prior is null ? null : await File.ReadAllBytesAsync(Path.Combine(prior.Directory, "samples.rgb"), ct);
            var metrics = VisualMetrics.Measure(samples, before);
            string recording;
            double? mean = null, peak = null;
            if (Tool("ffmpeg") is { } ffmpeg)
            {
                recording = Path.Combine(folder, "review.mp4");
                clock.Restart();
                var result = await StoreCapture.Run(work, ffmpeg,
                    ["-nostdin", "-hide_banner", "-nostats", "-n", "-i", movie, "-t", "4", "-map", "0:v:0", "-map", "0:a:0",
                     "-af", "volumedetect", "-c:v", "libx264", "-threads", "2", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                     "-c:a", "aac", "-movflags", "+faststart", recording],
                    null, null, "FFmpeg could not inspect the captured game mix or write the review video.", ct, inspection: true);
                mean = Volume(result, "mean");
                peak = Volume(result, "max");
                CheckFile(recording, 100_000_000);
                runs.Add(new("FFmpeg", clock.ElapsedMilliseconds, $"4 s H.264/AAC · mean {mean:F1} dBFS · peak {peak:F1} dBFS"));
            }
            else
            {
                recording = Path.Combine(folder, "review.avi");
                File.Copy(movie, recording);
            }
            var warnings = new List<string>();
            if (active < 10) warnings.Add("The gameplay pilot spent little time in play. Check the opening controls.");
            if (metrics.BlankFrames > 0) warnings.Add("A sampled playfield was nearly uniform. Review the camera and rendering.");
            if (metrics.Motion < 0.02) warnings.Add("The sampled playfield barely changed. Check for stalled play or missing feedback.");
            if (metrics.Brightness < 0.065 || metrics.Brightness > 0.93) warnings.Add("The playfield is very dark or very bright. Check exposure.");
            if (metrics.Contrast < 0.06 || prior is not null && metrics.Contrast < prior.Contrast * 0.6)
                warnings.Add("Low scene contrast. Check how well targets stand out against the background.");
            if (peak is null) warnings.Add("Install local FFmpeg to measure the recorded game mix.");
            else if (mean < -55 || peak < -45) warnings.Add("The recorded audio is quiet. Review the mix and action cues.");
            else if (peak >= -0.1) warnings.Add("Audio reaches full scale. Check for clipping.");
            if (mean is { } current && prior?.MeanVolumeDb is { } previous && current < previous - 12)
                warnings.Add("The mix is at least 12 dB quieter than the comparison build.");
            string summary = $"4 seconds of play · {active} active frames · {metrics.Motion:0.##}% motion · {cues} sound cues";
            if (metrics.Changed is { } changed) summary += $" · {changed:0.##}% of samples changed from the comparison build";
            var report = new VisualReport(DateTimeOffset.UtcNow, folder, screenshots, summary, metrics.Changed,
                [.. warnings], active >= 10 && metrics.BlankFrames == 0, [.. runs], recording, mean, peak,
                metrics.Motion, metrics.Contrast, active, cues);
            var hashes = screenshots.Append(recording).Append(samplePath).Select(Digest).ToArray();
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new Receipt(key, baseline, id, hashes, report)), ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, Path.Combine(directory, "report.json"), overwrite: true);
            complete = true;
            return report;
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
                if (!complete) Directory.Delete(folder, recursive: true);
                File.Delete(temporary);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static double Volume(string log, string name)
    {
        var match = Regex.Match(log, name + @"_volume:\s*(-?\d+(?:\.\d+)?) dB");
        if (!match.Success) throw new IOException("FFmpeg could not measure the recorded audio.");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
