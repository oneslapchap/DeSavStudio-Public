using System.Security.Cryptography;
using System.Text;

namespace GameFactory.Repositories;

// Before package newlines were fixed, Windows indented JSON with CRLF.
// The compiled document templates and checked-in sound manifest separately
// inherited the Studio checkout's line endings. Only reproduce those fields.
internal sealed class LegacyWindowsPackage(string templateNewLine, string? bankText)
{
    internal string TemplateNewLine { get; } = templateNewLine;
    internal string? CanonicalBank { get; } = bankText?.Replace("\r\n", "\n", StringComparison.Ordinal);
    private bool WindowsBank => bankText?.Contains("\r\n", StringComparison.Ordinal) == true;

    internal static async Task<LegacyWindowsPackage?> DetectAsync(string lockText, Func<string, Task<string>> readBlob)
    {
        if (!lockText.Contains("\r\n", StringComparison.Ordinal)) return null;
        if (lockText.Length > 32_768) throw new RepositoryException("The saved component lock exceeds its verification limit.");
        var ignore = await readBlob(".gitignore");
        var bank = lockText.Contains($"\"{SoundBank.Manifest}\":", StringComparison.Ordinal)
            ? await readBlob(SoundBank.Manifest) : null;
        if (bank?.Length > 16 * 1024) throw new RepositoryException("The saved sound bank exceeds its verification limit.");
        return new(ignore.StartsWith(".godot/\r\n", StringComparison.Ordinal) ? "\r\n" : "\n", bank);
    }

    private static string BankPin(string text) =>
        $"\"{SoundBank.Manifest}\": \"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}\"";

    internal string CanonicalLock(string lockText)
    {
        var canonical = lockText.Replace("\r\n", "\n", StringComparison.Ordinal);
        return WindowsBank ? canonical.Replace(BankPin(bankText!), BankPin(CanonicalBank!), StringComparison.Ordinal) : canonical;
    }

    // The input is reconstructed from Studio or a separately authenticated
    // whole-release lock. Never use repository bytes to produce the expected tree.
    internal IReadOnlyDictionary<string, byte[]> Encode(IReadOnlyDictionary<string, byte[]> trusted)
    {
        var files = new Dictionary<string, byte[]>(trusted);
        var lockText = Encoding.UTF8.GetString(files["components.lock.json"]);
        if (WindowsBank && files.TryGetValue(SoundBank.Manifest, out var original))
        {
            var bank = Encoding.UTF8.GetString(original);
            var windows = WithCrlf(bank);
            files[SoundBank.Manifest] = Encoding.UTF8.GetBytes(windows);
            lockText = lockText.Replace(BankPin(bank), BankPin(windows), StringComparison.Ordinal);
        }
        files["components.lock.json"] = Encoding.UTF8.GetBytes(WithCrlf(lockText));
        files["game.json"] = Encoding.UTF8.GetBytes(WithCrlf(Encoding.UTF8.GetString(files["game.json"])));
        return files;
    }

    private static string WithCrlf(string canonical) => canonical.Replace("\n", "\r\n", StringComparison.Ordinal);
}
