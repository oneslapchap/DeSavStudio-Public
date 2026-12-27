using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Repositories;

// Each click appends a directory to an independent, checkout-free history.
// The commit carries the same small manifest as the directory so every tree
// can be reconstructed without downloading the preceding videos and images.
internal sealed class GameMedia(GitCommand git, string work, Binding binding, IReadOnlyDictionary<string, string> receipts)
{
    private const string Branch = "studio-media";
    private const string Ref = "refs/heads/" + Branch;
    private const string Subject = "Save DeSav Studio trailer and screenshots\n\n";
    private const int MaxCaptures = 128;
    private const int MiB = 1024 * 1024;
    private static readonly string[] Names =
        ["trailer.mp4", "screenshot-01.png", "screenshot-02.png", "screenshot-03.png", "screenshot-04.png", "screenshot-05.png"];
    private sealed record Payload(string Name, int Bytes, string Sha256, string GitBlob);
    private sealed record Capture(int Schema, long RepositoryId, string Marker, string GameId,
        string VersionId, string SourceCommit, Payload[] Files);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 5, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true
    };

    private static RepositoryException Invalid() =>
        new("The capture must contain exactly five generated PNG screenshots and one H.264/AAC MP4 trailer.");
    private static RepositoryException Foreign() =>
        new("The studio-media branch does not match this game's verified media history. No files were replaced.");
    private static RepositoryException Changed() =>
        new("The private repository changed or did not confirm the upload. Check sync and retry this capture.");
    private static int Limit(string name) => (name == Names[0] ? 70 : 12) * MiB;
    private static bool Hex(string? value, int length = 40) =>
        value?.Length == length && value.All(c => char.IsAsciiHexDigitLower(c));
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Folder(Capture capture, byte[] json) => $"{capture.SourceCommit}-{Digest(json)}";
    private GameMediaPush Link(string commit, string folder) =>
        new($"{binding.Url}/tree/{commit}/{Uri.EscapeDataString(folder)}", commit);

    internal async Task<GameMediaPush> PushAsync(string version, string directory,
        Func<Task<RemoteRepository>> confirm, CancellationToken ct)
    {
        await git.RunAsync(work, ct, "init", "--initial-branch=" + Branch);
        var capture = await ReadCaptureAsync(directory, version, ct);
        var json = JsonSerializer.SerializeToUtf8Bytes(capture, Json);
        var folder = Folder(capture, json);
        var remote = await confirm();
        if (remote.Url != binding.Url) throw Changed();
        var head = await HeadAsync(remote, ct);
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        if (head is not null) await VerifyBranchAsync(remote, head, saved, ct);
        if (saved.TryGetValue(folder, out var existing)) return Link(existing, folder);
        if (saved.Count >= MaxCaptures)
            throw new RepositoryException("This media branch has reached its capture limit. Keep the new files locally.");
        var tree = await AddTreeAsync(capture, json, ct);
        var commit = (await git.RunAsync(work, ct, ["commit-tree", tree,
            .. head is null ? Array.Empty<string>() : ["-p", head], "-m", Subject + Encoding.UTF8.GetString(json)])).Trim();
        if (!Hex(commit) || (await confirm()).Url != remote.Url || await HeadAsync(remote, ct) != head)
            throw Changed();
        // A concurrent writer can still win between the read and the push.
        // Only a normal fast-forward can succeed. An interrupted push is
        // reconciled by the next explicit request with the same digest.
        await git.RunAsync(work, ct, "push", "--no-follow-tags", "--recurse-submodules=no",
            git.Endpoint(remote), $"{commit}:{Ref}");
        if ((await confirm()).Url != remote.Url || await HeadAsync(remote, ct) != commit) throw Changed();
        return Link(commit, folder);
    }

    private async Task<string?> HeadAsync(RemoteRepository remote, CancellationToken ct)
    {
        // A matching main tip anchors the verified local receipts. No source
        // objects, executables or other remote branches need to be fetched.
        var refs = (await git.RunAsync(work, ct, "ls-remote", "--refs", git.Endpoint(remote),
            "refs/heads/main", Ref)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (refs.Length is < 1 or > 2 || !refs.Contains($"{binding.LatestCommit}\trefs/heads/main"))
            throw Changed();
        if (refs.Length == 1) return null;
        var line = refs.SingleOrDefault(r => r.EndsWith("\t" + Ref, StringComparison.Ordinal));
        if (line is null || line.IndexOf('\t') != 40 || !Hex(line[..40])) throw Changed();
        return line[..40];
    }

    private async Task VerifyBranchAsync(RemoteRepository remote, string head, Dictionary<string, string> saved, CancellationToken ct)
    {
        // A named remote lets Git track the intentionally absent large blobs.
        await git.RunAsync(work, ct, "remote", "add", "--no-tags", "-t", Branch, "media", git.Endpoint(remote));
        await git.RunAsync(work, ct, "fetch", "--no-tags", "--no-recurse-submodules", "--filter=blob:none", "media", Ref);
        var log = await git.RunAsync(work, ct, "log", "--reverse", $"--max-count={MaxCaptures + 1}",
            "--format=%H%x09%P%x09%T%x09%B%x00", "FETCH_HEAD");
        var parent = "";
        foreach (var record in log.Split("\0\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\t', 4);
            if (fields.Length != 4 || !Hex(fields[0]) || fields[1] != parent || !Hex(fields[2]) ||
                !fields[3].StartsWith(Subject, StringComparison.Ordinal) || fields[3].Length > 3072 ||
                saved.Count >= MaxCaptures) throw Foreign();
            Capture? capture;
            try { capture = JsonSerializer.Deserialize<Capture>(fields[3][Subject.Length..], Json); }
            catch (JsonException) { throw Foreign(); }
            if (capture is not { Schema: 1, Files.Length: 6, VersionId: not null } ||
                capture.Marker != binding.Marker || capture.RepositoryId != binding.RepositoryId ||
                capture.GameId != binding.GameId || !Hex(capture.SourceCommit) ||
                !receipts.TryGetValue(capture.VersionId, out var source) || source != capture.SourceCommit)
                throw Foreign();
            for (var i = 0; i < Names.Length; i++)
            {
                var file = capture.Files[i];
                if (file is null || file.Name != Names[i] || file.Bytes <= 0 || file.Bytes > Limit(file.Name) ||
                    !Hex(file.Sha256, 64) || !Hex(file.GitBlob)) throw Foreign();
            }
            var json = JsonSerializer.SerializeToUtf8Bytes(capture, Json);
            if (fields[3] != Subject + Encoding.UTF8.GetString(json) + "\n" ||
                !saved.TryAdd(Folder(capture, json), fields[0]) ||
                await AddTreeAsync(capture, json, ct) != fields[2]) throw Foreign();
            parent = fields[0];
        }
        if (parent != head) throw Changed();
    }

    private async Task<string> AddTreeAsync(Capture capture, byte[] json, CancellationToken ct)
    {
        var folder = Folder(capture, json);
        var args = new List<string> { "update-index", "--add" };
        void Blob(string name, string oid) => args.AddRange(["--cacheinfo", $"100644,{oid},{folder}/{name}"]);
        foreach (var file in capture.Files) Blob(file.Name, file.GitBlob);
        Blob("manifest.json", await StoreAsync(json, ct));
        await git.RunAsync(work, ct, args.ToArray());
        // Old binary objects intentionally remain on the server. All modes
        // and paths must still produce the exact tree of each prior commit.
        var tree = (await git.RunAsync(work, ct, "write-tree", "--missing-ok")).Trim();
        return Hex(tree) ? tree : throw Foreign();
    }

    private async Task<string> StoreAsync(byte[] bytes, CancellationToken ct)
    {
        await File.WriteAllBytesAsync(Path.Combine(work, "payload"), bytes, ct);
        var oid = (await git.RunAsync(work, ct, "hash-object", "-w", "--no-filters", "--", "payload")).Trim();
        return Hex(oid) ? oid : throw Invalid();
    }

    private async Task<Capture> ReadCaptureAsync(string directory, string version, CancellationToken ct)
    {
        GameArchive.CheckText(version);
        if (!Hex(receipts[version])) throw Changed();
        var folder = new DirectoryInfo(directory);
        void CheckFolder()
        {
            folder.Refresh();
            if (!folder.Exists || folder.LinkTarget is not null || folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !folder.EnumerateFileSystemInfos().Take(Names.Length + 1).Select(f => f.Name)
                    .Order(StringComparer.Ordinal).SequenceEqual(Names.Order(StringComparer.Ordinal))) throw Invalid();
        }
        CheckFolder();
        var payloads = new List<Payload>();
        var video = (0, 0);
        var images = (0, 0);
        foreach (var name in Names)
        {
            ct.ThrowIfCancellationRequested();
            var file = new FileInfo(Path.Combine(folder.FullName, name));
            bool Safe() => file.Exists && file.LinkTarget is null &&
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) == 0 &&
                file.Length > 0 && file.Length <= Limit(name);
            if (!Safe()) throw Invalid();
            var stamp = file.LastWriteTimeUtc;
            var bytes = new byte[checked((int)file.Length)];
            await using (var stream = file.OpenRead())
            {
                if (!stream.CanSeek || stream.Length != bytes.Length) throw Invalid();
                await stream.ReadExactlyAsync(bytes, ct);
                file.Refresh();
                if (!Safe() || file.Length != bytes.Length || file.LastWriteTimeUtc != stamp) throw Invalid();
            }
            CheckPrintableText(bytes);
            if (name == Names[0]) video = Movie(bytes);
            else
            {
                var size = Png(bytes);
                if (images != (0, 0) && images != size) throw Invalid();
                images = size;
            }
            // Hash and stage the same bounded copy. Git never reads a path
            // from the capture folder or runs a filter on an uploaded file.
            payloads.Add(new(name, bytes.Length, Digest(bytes), await StoreAsync(bytes, ct)));
        }
        CheckFolder();
        if (video != (images == (2796, 1290) ? (1920, 886) : images)) throw Invalid();
        return new(1, binding.RepositoryId!.Value, binding.Marker, binding.GameId, version, receipts[version], [.. payloads]);
    }

    // Scan printable runs for the same credential patterns as game packages.
    // Never log media bytes, metadata, input paths or credential matches.
    private static void CheckPrintableText(byte[] bytes)
    {
        var start = 0;
        for (var i = 0; i <= bytes.Length; i++)
        {
            if (i < bytes.Length && bytes[i] is >= 32 and <= 126) continue;
            for (var offset = start; i - offset >= 11; offset += 384)
                GameArchive.CheckText(Encoding.ASCII.GetString(bytes, offset, Math.Min(512, i - offset)));
            start = i + 1;
        }
    }

    // Godot RGB/RGBA captures have no text, location, EXIF or external chunks.
    private static (int, int) Png(byte[] bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!data.StartsWith(signature)) throw Invalid();
        var size = (0, 0);
        var pixels = false;
        var color = false;
        for (int i = 8; i <= data.Length - 12;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data[i..]);
            if (length < 0 || length > data.Length - i - 12) throw Invalid();
            var part = data.Slice(i + 8, length);
            var type = data.Slice(i + 4, 4);
            var crc = uint.MaxValue;
            foreach (var b in data.Slice(i + 4, 4 + length)) crc = Crc[(crc ^ b) & 255] ^ (crc >> 8);
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(data[(i + 8 + length)..])) throw Invalid();
            if (i == 8)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13 || part[8] != 8 || part[9] is not (2 or 6) ||
                    part[10] != 0 || part[11] != 0 || part[12] != 0) throw Invalid();
                size = (BinaryPrimitives.ReadInt32BigEndian(part), BinaryPrimitives.ReadInt32BigEndian(part[4..]));
                if (size is not ((2796, 1290) or (1920, 1080) or (1280, 720))) throw Invalid();
            }
            else if (!pixels && !color && type.SequenceEqual("sRGB"u8) && length == 1 && part[0] <= 3) color = true;
            else if (type.SequenceEqual("IDAT"u8) && length > 0) pixels = true;
            else if (type.SequenceEqual("IEND"u8) && pixels && length == 0 && i + 12 == data.Length) return size;
            else throw Invalid();
            i += 12 + length;
        }
        throw Invalid();
    }

    private static readonly uint[] Crc = Enumerable.Range(0, 256).Select(i =>
    {
        var crc = (uint)i;
        for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
        return crc;
    }).ToArray();

    private readonly record struct Box(string Type, int Start, int End);

    // Only inspect container structure and codec descriptions. The capture
    // encoder verifies decoding, duration and frame count before this call.
    private static (int, int) Movie(byte[] bytes)
    {
        Box[] Boxes(Box parent, int skip = 0)
        {
            var result = new List<Box>();
            for (int at = parent.Start + skip; at < parent.End;)
            {
                if (parent.End - at < 8 || result.Count >= 128) throw Invalid();
                var size = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at));
                int header = size == 1 ? 16 : 8;
                if (parent.End - at < header) throw Invalid();
                long length = header == 16 ? BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(at + 8)) : size;
                if (length < header || length > parent.End - at) throw Invalid();
                result.Add(new(Encoding.ASCII.GetString(bytes, at + 4, 4), at + header, at + (int)length));
                at += (int)length;
            }
            return result.ToArray();
        }
        var top = Boxes(new("", 0, bytes.Length));
        if (top.Length < 3 || top[0].Type != "ftyp" || top[0].End - top[0].Start < 8 ||
            Encoding.ASCII.GetString(bytes, top[0].Start, 4) is not ("mp42" or "mp41" or "isom" or "iso2" or "avc1") ||
            top.Skip(1).Any(b => b.Type is not ("moov" or "mdat" or "free" or "wide" or "skip")) ||
            !top.Any(b => b.Type == "mdat" && b.End - b.Start >= 32)) throw Invalid();
        var tracks = Boxes(top.Single(b => b.Type == "moov")).Where(b => b.Type == "trak").ToArray();
        if (tracks.Length != 2) throw Invalid();
        var video = (0, 0);
        var audio = false;
        foreach (var track in tracks)
        {
            var box = track;
            foreach (var type in new[] { "mdia", "minf", "stbl", "stsd" }) box = Boxes(box).Single(b => b.Type == type);
            var entry = Boxes(box, 8).Single();
            if (entry.Type == "avc1" && entry.End - entry.Start >= 78 &&
                Boxes(entry, 78).Any(b => b.Type == "avcC"))
                video = (BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(entry.Start + 24)),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(entry.Start + 26)));
            else if (entry.Type == "mp4a" && entry.End - entry.Start >= 28) audio = true;
            else throw Invalid();
        }
        return audio && video != (0, 0) ? video : throw Invalid();
    }
}
