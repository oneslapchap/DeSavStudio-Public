using GameFactory.Assets;

using var workspace = new TestDirectory();
var source = new AssetProvenance("Locally generated fixture", "DeSav Studio", "Original work");
var credited = new AssetProvenance("Supplied local fixture", "Sample Artist", "Example distribution terms",
    "Fixture courtesy of Sample Artist");
var store = new AssetCatalog(workspace.Path);

AssetRecord Put(string id, byte[] bytes, AssetProvenance provenance)
{
    using var stream = new MemoryStream(bytes);
    return store.Ingest(id, stream, provenance);
}

var art = Put("orchard-art", [1, 2, 3], source);
var sameContent = Put("variant-art", [1, 2, 3], credited);
Check(art.Digest == sameContent.Digest && art.Id != sameContent.Id, "shared bytes");
Check(store.PlanStorage() is { AssetCount: 2, BlobCount: 1, LogicalBytes: 6, StoredBytes: 3 },
    "deduplication plan");
Check(Put("orchard-art", [1, 2, 3], source) == art, "same asset ingest is idempotent");
Throws<InvalidOperationException>(() => Put("orchard-art", [1, 2, 4], source));
Throws<ArgumentException>(() => Put("../../escape", [1, 2, 3], source));
Throws<InvalidDataException>(() => Put("empty", [], source));

Check(!store.CheckRelease("unrecorded").Eligible, "missing lock blocks release");
store.SetVersionReferences("orchard-1", ["orchard-art", "variant-art"]);
store.ConfirmDistributionRights("orchard-art", "Owner confirmed the original local art for distribution.");
var missing = store.CheckRelease("orchard-1");
Check(!missing.Eligible && missing.Issues.Count == 1 && missing.Issues[0].Contains("variant-art"),
    "asset-specific rights for duplicated bytes");
store.ConfirmDistributionRights("variant-art", "Reviewed signed fixture license and required credit.");
Check(store.CheckRelease("orchard-1").Eligible, "release permitted after rights confirmation");
Throws<InvalidOperationException>(() => store.SetVersionReferences("orchard-1", ["variant-art"]));
store.Archive("variant-art");
Throws<InvalidOperationException>(() => store.SetVersionReferences("orchard-2", ["variant-art"]));

var newStore = new AssetCatalog(workspace.Path);
Check(newStore.CheckRelease("orchard-1").Eligible, "archived historical reference survives restart");
Check(newStore.Read().Assets.Single(asset => asset.Id == "variant-art").Provenance.Attribution == credited.Attribution,
    "credit survives restart");
store.Archive("orchard-art");
Check(store.PlanStorage().ReclaimableBytes == 0, "archive preserves all referenced blobs");
var unused = Put("discarded-bug-sprite", [4, 5], source);
store.Archive(unused.Id);
var preview = store.PlanStorage();
Check(preview.ReclaimableBytes == 2 && preview.UnreferencedArchivedDigests.SequenceEqual([unused.Digest]),
    "dry-run only identifies unreferenced archive bytes");
Check(File.Exists(System.IO.Path.Combine(workspace.Path, "blobs", unused.Digest)), "dry run retains bytes");

var stored = System.IO.Path.Combine(workspace.Path, "blobs", art.Digest);
File.WriteAllBytes(stored, [7, 8, 9]);
Check(!newStore.CheckRelease("orchard-1").Eligible, "tampered bytes block release");
Throws<InvalidDataException>(() => Put("another-duplicate", [1, 2, 3], source));

await Task.WhenAll(Enumerable.Range(0, 4).Select(index => Task.Run(() =>
{
    using var stream = new MemoryStream([6, 8, 9]);
    new AssetCatalog(workspace.Path).Ingest($"parallel-{index}", stream, source);
})));
Check(store.Read().Assets.Count == 7, "concurrent catalog writes preserve every provenance entry");
Check(store.PlanStorage().BlobCount == 3, "concurrent deduplication retains one additional blob");
Console.WriteLine("ASSETS_TEST_PASS dedup provenance rights restart archive dry_run integrity concurrent_ingest");

static void Check(bool success, string description)
{
    if (!success)
    {
        throw new Exception($"Asset catalog assertion failed: {description}");
    }
}

static void Throws<T>(Action body) where T : Exception
{
    try
    {
        body();
    }
    catch (T)
    {
        return;
    }
    throw new Exception($"Expected {typeof(T).Name}");
}

file sealed class TestDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("desav-assets-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
