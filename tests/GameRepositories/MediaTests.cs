using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;

internal static class MediaTests
{
    internal static async Task RunAsync(string root, GameVersion source, CancellationToken ct, string? generated = null)
    {
        var temp = Directory.CreateTempSubdirectory("desav local media ");
        try
        {
            string PathFor(string name) => Path.Combine(temp.FullName, name);
            var github = new FixtureGitHub(temp.FullName);
            var local = github.Git;
            var marker = GameArchive.Prefix(source.GameId) + Guid.NewGuid().ToString("N");
            var remote = new RemoteRepository(414142, github.Account, "Media-1",
                $"https://github.com/{github.Account}/Media-1", true, marker, 23, false);
            github.Remotes.Add(remote.Name, remote);
            var bare = github.PathFor(remote);
            await local.RunAsync(temp.FullName, ct, "init", "--bare", "--initial-branch=main", bare);
            await local.RunAsync(bare, ct, "config", "uploadpack.allowFilter", "true");
            async Task<string> Read(params string[] args) => (await local.RunAsync(bare, ct, args)).Trim();
            var work = Directory.CreateDirectory(PathFor("source")).FullName;
            var db = PathFor("library.sqlite");
            var library = new SqliteGameLibrary(db);
            GameRepositoryService Service(string? file = null, GitCommand? git = null, bool enabled = true) =>
                new(root, file ?? db, enabled, GameRepositoryService.DefaultPattern, github, git ?? github.Git);
            var service = Service();
            var game = source.GameId;
            var newer = source with { Id = "second", ParentId = source.Id, Created = source.Created.AddMinutes(1) };
            await library.SaveVersionAsync(source);
            await library.SaveVersionAsync(newer);
            await local.RunAsync(work, ct, "init", "--initial-branch=main");
            async Task<Revision> Commit(GameVersion version)
            {
                await File.WriteAllTextAsync(Path.Combine(work, "game.json"), version.Manifest, ct);
                await File.WriteAllTextAsync(Path.Combine(work, ".desav.json"), version.Id, ct);
                await local.RunAsync(work, ct, "add", "--", "game.json", ".desav.json");
                await local.CommitAsync(work, version.Id, version.Created, ct);
                return new((await local.RunAsync(work, ct, "rev-parse", "HEAD")).Trim(), version);
            }
            var first = await Commit(source);
            var main = await Commit(newer);
            await local.RunAsync(work, ct, "push", bare, "refs/heads/main:refs/heads/main");
            var dir = Directory.CreateDirectory(PathFor("capture")).FullName;
            var screen = Path.Combine(dir, "screenshot-01.png");
            var video = Path.Combine(dir, "trailer.mp4");
            var png = Image();
            for (int i = 1; i <= 5; i++) await File.WriteAllBytesAsync(Path.Combine(dir, $"screenshot-0{i}.png"), png, ct);
            await File.WriteAllBytesAsync(video, Trailer(1), ct);
            Task<GameMediaPush> Push() => service.PushMediaAsync(game, source.Id, dir, ct);
            await Reject(Push);
            var store = new RepositoryStore(db);
            var row = new Binding(game, marker, remote.Owner, remote.Name, remote.Id, remote.Url, main.Sha, State: "Synced");
            store.Save(row, [main]);
            await Reject(Push); // A saved version alone has no proof of publication.
            store.Save(row, [first, main]);
            if (generated is not null)
            {
                // Optional, read-only input from a synthetic native capture.
                // Both pushes are confined to this test's local bare repository.
                var published = await service.PushMediaAsync(game, source.Id, generated, ct);
                var replay = await Service().PushMediaAsync(game, source.Id, generated, ct);
                var location = published.Url.Split('/')[^1];
                using var proof = JsonDocument.Parse(await Read("show", $"studio-media:{location}/manifest.json"));
                var files = proof.RootElement.GetProperty("files");
                Check(published == replay && files.GetArrayLength() == 6 &&
                    await Read("rev-parse", "studio-media") == published.Commit &&
                    await Read("rev-list", "--count", "studio-media") == "1" &&
                    await Read("rev-parse", "main") == main.Sha && github.Creates == 0, "native capture recovery");
                foreach (var file in files.EnumerateArray())
                {
                    var name = file.GetProperty("name").GetString()!;
                    Check(Path.GetFileName(name) == name, "fixed native media path");
                    await using var stream = File.OpenRead(Path.Combine(generated, name));
                    var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
                    Check(digest == file.GetProperty("sha256").GetString() &&
                        file.GetProperty("gitBlob").GetString() == await Read("rev-parse", $"studio-media:{location}/{name}"),
                        "native payload and committed file identities");
                }
                Console.WriteLine("MEDIA_NATIVE_PASS 5_png mp4 verified_blobs unchanged_main retry");
                return;
            }
            await Reject(() => Service(enabled: false).PushMediaAsync(game, source.Id, dir, ct));
            await library.SetGameDeletedAsync(game, true);
            await Reject(Push);
            await library.SetGameDeletedAsync(game, false);

            var extra = Path.Combine(dir, ".env");
            await File.WriteAllTextAsync(extra, "not part of a capture", ct);
            await Reject(Push);
            File.Move(extra, PathFor("extra"));
            File.Move(screen, PathFor("one.png"));
            await Reject(Push);
            File.CreateSymbolicLink(screen, PathFor("one.png"));
            await Reject(Push);
            File.Move(screen, PathFor("link.png"));
            File.Move(PathFor("one.png"), screen);
            Directory.CreateSymbolicLink(PathFor("alias"), dir);
            await Reject(() => service.PushMediaAsync(game, source.Id, PathFor("alias"), ct));
            png[^1] ^= 1;
            await File.WriteAllBytesAsync(screen, png, ct);
            await Reject(Push);
            await File.WriteAllBytesAsync(screen, Image(), ct);
            using (var large = File.OpenWrite(video)) large.SetLength(70 * 1024 * 1024 + 1);
            await Reject(Push);
            var bad = Trailer(1);
            Encoding.ASCII.GetBytes("ghp_" + new string('x', 30)).CopyTo(bad, bad.Length - 40);
            await File.WriteAllBytesAsync(video, bad, ct);
            await Reject(Push);
            await File.WriteAllBytesAsync(video, Trailer(1)[..^1], ct);
            await Reject(Push);
            await File.WriteAllBytesAsync(video, Trailer(1), ct);
            Check(github.Calls == 0 && github.Creates == 0, "invalid and unbound captures stay local");
            github.Account = "other";
            await Reject(Push);
            github.Account = remote.Owner;
            foreach (var other in new[] { remote with { Private = false }, remote with { Archived = true },
                remote with { Id = 9 }, remote with { Description = GameArchive.Prefix(game) + Guid.NewGuid().ToString("N") } })
            {
                github.Remotes[remote.Name] = other;
                await Reject(Push);
            }
            github.Remotes[remote.Name] = remote;
            store.Save(row with { LatestCommit = first.Sha });
            await Reject(Push);
            store.Save(row);
            Check(await Read("branch", "--format=%(refname:short)") == "main", "no media before successful checks");

            // Simulate process loss after receiving the push but before Git's
            // independent acknowledgement. A restart returns the original URL.
            github.DisconnectAt = github.Endpoints + 4;
            await Reject(Push);
            var initial = await Read("rev-parse", "studio-media");
            service = Service();
            var receipt = await Push();
            Check(receipt.Commit == initial && receipt.Url.StartsWith($"{remote.Url}/tree/{initial}/{first.Sha}-"),
                "recovered media pinned to the selected source version");
            var folder = receipt.Url.Split('/')[^1];
            var manifest = await Read("show", $"studio-media:{folder}/manifest.json");
            using var json = JsonDocument.Parse(manifest);
            var data = json.RootElement;
            Check(data.GetProperty("repositoryId").GetInt64() == remote.Id && data.GetProperty("marker").GetString() == marker &&
                data.GetProperty("versionId").GetString() == source.Id && data.GetProperty("sourceCommit").GetString() == first.Sha &&
                data.GetProperty("files").GetArrayLength() == 6 &&
                data.GetProperty("files")[0].GetProperty("sha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(Trailer(1))) &&
                await Read("rev-list", "--count", "studio-media") == "1", "attested capture with six hashes");

            var peer = PathFor("peer.sqlite");
            await library.BackupAsync(peer);
            var enteringPush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowPush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var writer = Service(peer, new GitCommand(r =>
            {
                if (++calls == 4)
                {
                    enteringPush.TrySetResult();
                    allowPush.Task.WaitAsync(ct).GetAwaiter().GetResult();
                }
                return github.PathFor(r);
            }));
            var racing = Task.Run(() => writer.PushMediaAsync(game, newer.Id, dir, ct), ct);
            try
            {
                await enteringPush.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
                await File.WriteAllBytesAsync(video, Trailer(2), ct);
                var won = await Push();
                Check(await Read("rev-parse", "studio-media^") == initial && won.Commit != initial, "new media appends");
            }
            finally { allowPush.TrySetResult(); }
            await Reject(() => racing);
            await File.WriteAllBytesAsync(video, Trailer(1), ct);
            var retried = await service.PushMediaAsync(game, newer.Id, dir, ct);
            Check(retried.Commit != initial && await Push() == receipt &&
                await Read("rev-list", "--count", "studio-media") == "3" &&
                (await Read("ls-tree", "-r", "--name-only", "studio-media")).Split('\n').Length == 21,
                "concurrent retry and deduplication preserve every earlier folder");

            // Even a plausible copy of the metadata must not authenticate a
            // foreign tree that replaces existing files with unrelated data.
            await local.RunAsync(work, ct, "fetch", bare, "refs/heads/studio-media");
            var tree = await Read("rev-parse", "main^{tree}");
            var forgery = (await Read("log", "-1", "--format=%B", initial))
                .Replace(Convert.ToHexStringLower(SHA256.HashData(Trailer(1))), new string('0', 64));
            var foreign = (await local.RunAsync(work, ct, "commit-tree", tree, "-p", retried.Commit, "-m", forgery)).Trim();
            await local.RunAsync(work, ct, "push", bare, $"{foreign}:refs/heads/studio-media");
            await Reject(Push);
            Check(await Read("rev-parse", "studio-media") == foreign && await Read("rev-parse", "main") == main.Sha &&
                store.Read(game) == row && github.Creates == 0, "foreign branch refused and main untouched");
            Console.WriteLine("MEDIA_PASS private receipt immutable dedup interrupted concurrent foreign safety");
        }
        finally { temp.Delete(true); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Failed media test " + label);
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (RepositoryException) { return; }
        throw new Exception("Unsafe media operation was accepted.");
    }

    private static byte[] Number(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    // Container structure only. Native encoder verification checks the live streams.
    private static byte[] Trailer(byte sample)
    {
        static byte[] Box(string type, byte[] payload) => [.. Number(payload.Length + 8), .. Encoding.ASCII.GetBytes(type), .. payload];
        static byte[] Track(byte[] codec) =>
            Box("trak", Box("mdia", Box("minf", Box("stbl", Box("stsd", [.. Number(0), .. Number(1), .. codec])))));
        var video = Track(Box("avc1", [.. new byte[24], 5, 0, 2, 208, .. new byte[50], .. Box("avcC", [1, 100, 0, 40])]));
        var sound = Track(Box("mp4a", new byte[28]));
        return [.. Box("ftyp", [.. "mp42"u8, .. Number(0), .. "isom"u8]),
            .. Box("moov", [.. video, .. sound]), .. Box("mdat", [sample, .. new byte[128]])];
    }

    private static byte[] Image()
    {
        static byte[] Chunk(string name, byte[] data)
        {
            var chunk = Encoding.ASCII.GetBytes(name).Concat(data).ToArray();
            uint crc = uint.MaxValue;
            foreach (byte value in chunk)
            {
                crc ^= value;
                for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
            }
            return [.. Number(data.Length), .. chunk, .. Number(unchecked((int)~crc))];
        }
        using var buffer = new MemoryStream();
        using (var compressed = new ZLibStream(buffer, CompressionLevel.Fastest))
            compressed.Write(new byte[(1280 * 3 + 1) * 720]);
        return [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", [.. Number(1280), .. Number(720), 8, 2, 0, 0, 0]),
            .. Chunk("sRGB", [0]), .. Chunk("IDAT", buffer.ToArray()), .. Chunk("IEND", [])];
    }
}
