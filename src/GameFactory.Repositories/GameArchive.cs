using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

// No paths or scripts come from an approval, queue receipt, review or draft.
internal sealed class GameArchive(StandalonePackage package)
{
    internal const string Descriptor = ".desav.json";
    private sealed record Entry(int Schema, string Marker, string GameId, string VersionId,
        string? ParentId, string Name, DateTimeOffset Created);

    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false, MaxDepth = 4,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    private static readonly Regex Credentials = new(
        @"(?i)github_pat_|gh[pousr]_[a-z0-9]{8,}|sk-[a-z0-9_-]{12,}|AKIA[A-Z0-9]{16}|-----BEGIN [^-]*PRIVATE KEY|https?://[^/\s]+@|(?:auth(?:orization)?|bearer|password|token|secret|api[_-]?key)\s*[:=]\s*[""']?[a-z0-9._/-]{8,}|\bbearer\s+[a-z0-9]{10,}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static void CheckText(string text)
    {
        if (Credentials.IsMatch(text))
            throw new RepositoryException("A possible credential was detected. Review the game before syncing.");
    }

    // Library rows and verified Git blobs can originate on different hosts.
    internal static bool SameManifest(string left, string right) => left == right ||
        left.Replace("\r\n", "\n", StringComparison.Ordinal) == right.Replace("\r\n", "\n", StringComparison.Ordinal);

    internal static string Prefix(string gameId) => $"DeSav Studio game {gameId} / ";

    internal static string GameFrom(string? marker)
    {
        var parts = marker?.Split(" / ");
        const string prefix = "DeSav Studio game ";
        if (parts is not [var label, var key] || !label.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(key, "N", out _))
            throw new RepositoryException("This repository does not have a DeSav game identity.");
        var gameId = label[prefix.Length..];
        if (!PrototypeGame.IsId(gameId) && !OriginalGame.IsId(gameId) && !ArcadeSpecs.Titles.Contains(gameId))
            throw new RepositoryException("Unsupported DeSav game identity.");
        return gameId;
    }

    internal static string Title(GameVersion game) =>
        PrototypeGame.IsId(game.GameId) ? PrototypeGame.Read(game.Manifest).Design.Title :
        OriginalGame.IsId(game.GameId) ? OriginalGame.Read(game.Manifest).Design.Title :
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(game.GameId.Replace('-', ' '));

    internal static string Name(GameVersion game, string pattern, int collision)
    {
        var title = Title(game);
        CheckText(title);
        var slug = Regex.Replace(title, "[^A-Za-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = game.GameId;
        if (!pattern.Contains("{GameName}", StringComparison.Ordinal) || pattern.Length > 100)
            throw new RepositoryException("The repository pattern must include {GameName} and fit in 100 characters.");
        var name = pattern.Replace("{GameName}", slug, StringComparison.Ordinal);
        CheckText(name);
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]*\z") || name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            throw new RepositoryException("Use letters, digits, periods, underscores and hyphens in the repository pattern.");
        var suffix = collision == 0 ? "" : $"-{collision + 1}";
        return name[..Math.Min(name.Length, 100 - suffix.Length)].TrimEnd('.') + suffix;
    }

    internal GameVersion Read(string descriptor, string manifest, string marker)
    {
        var entry = JsonSerializer.Deserialize<Entry>(descriptor, Strict);
        if (entry is not { Schema: 1 } || entry.Marker != marker ||
            entry.GameId != GameFrom(marker) ||
            ArcadeSpecs.Validate(manifest).GameId != entry.GameId)
            throw new RepositoryException("The repository metadata and game do not match.");
        var v = new GameVersion(entry.VersionId, entry.GameId, entry.Name, manifest, entry.ParentId, entry.Created);
        Validate(v);
        return v;
    }

    private static void Validate(GameVersion v)
    {
        static bool ValidId(string? id) => id is { Length: > 0 and <= 120 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        if (!ValidId(v.Id) || v.ParentId is not null && !ValidId(v.ParentId) ||
            string.IsNullOrWhiteSpace(v.Name) || v.Name.Length > 180 || v.Name.Any(char.IsControl))
            throw new RepositoryException("A game has unsupported version metadata.");
        CheckText(v.Name);
        if (PrototypeGame.IsId(v.GameId))
        {
            var design = PrototypeGame.Read(v.Manifest).Design;
            CheckText(design.Title);
            CheckText(design.Genre);
            CheckText(design.Pitch);
            foreach (var cue in design.Cues ?? []) CheckText(cue.Name);
        }
        if (OriginalGame.IsId(v.GameId))
        {
            using var doc = JsonDocument.Parse(v.Manifest);
            CheckText(doc.RootElement.GetProperty("design").GetProperty("title").GetString()!);
            if (doc.RootElement.TryGetProperty("previousLevels", out var previous))
                foreach (var level in previous.EnumerateArray())
                    CheckText(level.GetProperty("design").GetProperty("title").GetString()!);
        }
    }

    internal IReadOnlyDictionary<string, byte[]> Files(GameVersion version, string? marker,
        HistoricalRuntime? historical = null, bool legacyStage = false, string templateNewLine = "\n")
    {
        Validate(version);
        var files = new Dictionary<string, byte[]>(package.Build(version, historical, legacyStage, templateNewLine));
        if (marker is not null)
        {
            files.Add(Descriptor, JsonSerializer.SerializeToUtf8Bytes(new Entry(1, marker,
                version.GameId, version.Id, version.ParentId, version.Name, version.Created), Strict));
        }
        // Only hash-checked Ogg assets are binary. All text, including the
        // sound lock, controller, README and version metadata, stays scanned.
        foreach (var (path, contents) in files)
            if (!SoundBank.IsClip(path)) CheckText(Encoding.UTF8.GetString(contents));
        return files;
    }

    internal Dictionary<string, byte[]> PlaytestFiles(GameVersion version) =>
        Files(version, null).Where(f => f.Key is "project.godot" or "game.json" or SoundBank.Manifest ||
            SoundBank.IsClip(f.Key) || f.Key.EndsWith(".gd", StringComparison.Ordinal) ||
            f.Key.EndsWith(".tscn", StringComparison.Ordinal)).ToDictionary();

    internal static void Write(string directory, IReadOnlyDictionary<string, byte[]> files)
    {
        foreach (var (relative, bytes) in files)
        {
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
    }

    internal async Task VerifyAsync(string checkout, GameVersion v, CancellationToken ct,
        HistoricalRuntime? historical = null, bool legacyStage = false, byte[]? expectedBank = null)
    {
        try { await package.VerifyAsync(checkout, v, ct, historical, legacyStage, expectedBank); }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            throw new RepositoryException("Standalone Godot build or gameplay verification failed. Check Godot 4.8 and the saved game.");
        }
    }
}
