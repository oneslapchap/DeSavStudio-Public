using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameFactory.Repositories;

// Only Studio's local bank authorizes paths and bytes. Never discover files
// by enumerating a directory or by reading a restored game's own list.
internal static class SoundBank
{
    internal const string Script = "shared/game_sound.gd";
    internal const string Folder = "shared/sounds/";
    internal const string Manifest = Folder + "bank.json";
    internal const string ExportFilter = "game.json," + Manifest;
    private const int MaxBank = 12 * 1024 * 1024;
    private const int MaxClip = 4 * 1024 * 1024;
    private const string NamePattern = @"[a-z0-9][a-z0-9_-]{0,62}\.ogg";
    private static readonly Regex Name = new(@"\A" + NamePattern + @"\z", RegexOptions.CultureInvariant);
    private static readonly Regex Imported = new(@"\Aimported/" + NamePattern + @"-[0-9a-f]{32}\.oggvorbisstr\z",
        RegexOptions.CultureInvariant);

    internal static bool IsClip(string path) =>
        path.StartsWith(Folder, StringComparison.Ordinal) && Name.IsMatch(path[Folder.Length..]);

    internal static bool IsImported(string path) => Imported.IsMatch(path);

    internal static IReadOnlyDictionary<string, byte[]> Read(string trustedRoot, string? checkout = null, byte[]? expectedBank = null)
    {
        var source = StandalonePackage.ReadBytes(trustedRoot, Manifest, 16 * 1024);
        var text = new UTF8Encoding(false, true).GetString(source).Replace("\r\n", "\n", StringComparison.Ordinal);
        var manifest = Encoding.UTF8.GetBytes(text);
        var script = Encoding.UTF8.GetBytes(StandalonePackage.ReadSource(trustedRoot, Script));
        if (checkout is not null)
        {
            var copy = StandalonePackage.ReadBytes(checkout, Manifest, 16 * 1024);
            var controller = Encoding.UTF8.GetBytes(StandalonePackage.ReadSource(checkout, Script));
            if (!(expectedBank ?? manifest).AsSpan().SequenceEqual(copy) || !script.AsSpan().SequenceEqual(controller))
                throw new InvalidDataException("Sound sources changed before import.");
            manifest = copy;
            script = controller;
        }
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [Script] = script,
            [Manifest] = manifest
        };
        try
        {
            using var doc = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.GetPropertyCount() is < 1 or > 64)
                throw Invalid();
            var remaining = MaxBank;
            foreach (var pin in doc.RootElement.EnumerateObject())
            {
                if (!Name.IsMatch(pin.Name) || pin.Value.ValueKind != JsonValueKind.String ||
                    pin.Value.GetString() is not { Length: 64 } digest)
                    throw Invalid();
                var path = Folder + pin.Name;
                var clip = StandalonePackage.ReadBytes(checkout ?? trustedRoot, path, Math.Min(MaxClip, remaining));
                if (!Vorbis(clip) || Convert.ToHexStringLower(SHA256.HashData(clip)) != digest) throw Invalid();
                remaining -= clip.Length;
                result.Add(path, clip);
            }
        }
        catch (JsonException) { throw Invalid(); }
        return result;
    }

    private static InvalidDataException Invalid() =>
        new("The trusted Ogg Vorbis sound bank is missing, malformed or does not match its SHA-256 lock.");

    private static bool Vorbis(ReadOnlySpan<byte> bytes)
    {
        // Ogg beginning-of-stream page with the Vorbis identification packet.
        if (bytes.Length < 58 || !bytes.StartsWith("OggS"u8) || bytes[4] != 0 || bytes[5] != 2 || bytes[26] < 1)
            return false;
        int offset = 27 + bytes[26];
        return bytes.Length >= offset + 30 && bytes[27] == 30 && bytes[offset..].StartsWith("\x01vorbis"u8);
    }
}
