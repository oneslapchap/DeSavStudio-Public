using System.Security.Cryptography;
using System.Text.Json;

namespace GameFactory.Assets;

public sealed record AssetProvenance(string Source, string Creator, string License, string? Attribution = null);
public sealed record AssetRecord(string Id, string Digest, long Bytes, AssetProvenance Provenance,
    string? DistributionEvidence = null, bool Archived = false);
public sealed record AssetVersion(string VersionId, IReadOnlyList<string> AssetIds);
public sealed record AssetSnapshot(IReadOnlyList<AssetRecord> Assets, IReadOnlyList<AssetVersion> Versions);
public sealed record AssetReleaseCheck(bool Eligible, IReadOnlyList<string> Issues);
public sealed record AssetStoragePlan(int AssetCount, int BlobCount, long LogicalBytes, long StoredBytes,
    IReadOnlyList<string> UnreferencedArchivedDigests, long ReclaimableBytes);

public sealed class AssetCatalog
{
    private const int MaximumAssetBytes = 100 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string snapshotPath;
    private readonly string leasePath;
    private readonly string blobDirectory;

    public AssetCatalog(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var directory = Path.GetFullPath(dataDirectory);
        blobDirectory = Path.Combine(directory, "blobs");
        Directory.CreateDirectory(blobDirectory);
        snapshotPath = Path.Combine(directory, "assets.json");
        leasePath = Path.Combine(directory, ".assets.lock");
    }

    public AssetRecord Ingest(string id, Stream content, AssetProvenance provenance)
    {
        ValidateId(id);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(provenance);
        ValidateText(provenance.Source);
        ValidateText(provenance.Creator);
        ValidateText(provenance.License);
        if (provenance.Attribution is not null)
        {
            ValidateText(provenance.Attribution);
        }

        using var lease = AcquireLease();
        var snapshot = ReadSnapshot();
        var existing = snapshot.Assets.FirstOrDefault(item => item.Id == id);
        var temporary = TemporaryPath(blobDirectory);
        try
        {
            var (digest, bytes) = CopyWithDigest(content, temporary);
            if (existing is not null && (existing.Digest != digest || existing.Provenance != provenance))
            {
                throw new InvalidOperationException("The contents and provenance of an asset ID are immutable.");
            }

            var blob = BlobPath(digest);
            if (File.Exists(blob))
            {
                VerifyBlob(blob, digest, bytes);
            }
            else
            {
                File.Move(temporary, blob);
            }

            if (existing is not null)
            {
                return existing;
            }
            var asset = new AssetRecord(id, digest, bytes, provenance);
            SaveSnapshot(snapshot with { Assets = snapshot.Assets.Append(asset).ToArray() });
            return asset;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void ConfirmDistributionRights(string id, string evidence)
    {
        ValidateText(evidence);
        UpdateAsset(id, asset =>
        {
            if (asset.DistributionEvidence is not null && asset.DistributionEvidence != evidence)
            {
                throw new InvalidOperationException("The distribution review already has evidence. Record a separate provenance entry for a new review.");
            }
            return asset with { DistributionEvidence = evidence };
        });
    }

    public void Archive(string id) => UpdateAsset(id, asset => asset with { Archived = true });

    public void SetVersionReferences(string versionId, IEnumerable<string> assetIds)
    {
        ValidateId(versionId);
        ArgumentNullException.ThrowIfNull(assetIds);
        var ids = assetIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            throw new ArgumentException("Record at least one asset reference.", nameof(assetIds));
        }
        foreach (var id in ids)
        {
            ValidateId(id);
        }

        using var lease = AcquireLease();
        var snapshot = ReadSnapshot();
        var existing = snapshot.Versions.FirstOrDefault(item => item.VersionId == versionId);
        if (existing is not null)
        {
            if (!existing.AssetIds.SequenceEqual(ids, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("An asset lock is immutable. Record changes under a new version ID.");
            }
            return;
        }
        foreach (var id in ids)
        {
            var record = FindAsset(snapshot, id);
            if (record.Archived)
            {
                throw new InvalidOperationException($"Asset '{id}' is archived and cannot be assigned to a new version.");
            }
            VerifyBlob(BlobPath(record.Digest), record.Digest, record.Bytes);
        }
        SaveSnapshot(snapshot with { Versions = snapshot.Versions.Append(new AssetVersion(versionId, ids)).ToArray() });
    }

    public AssetReleaseCheck CheckRelease(string versionId)
    {
        ValidateId(versionId);
        using var lease = AcquireLease();
        var snapshot = ReadSnapshot();
        var version = snapshot.Versions.FirstOrDefault(item => item.VersionId == versionId);
        if (version is null || version.AssetIds.Count == 0)
        {
            return new(false, ["No asset lock exists for this version."]);
        }

        var issues = new List<string>();
        var checkedDigests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in version.AssetIds)
        {
            var asset = snapshot.Assets.FirstOrDefault(item => item.Id == id);
            if (asset is null)
            {
                issues.Add($"Asset '{id}' is missing from the catalog.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(asset.DistributionEvidence))
            {
                issues.Add($"Asset '{id}' has no confirmed distribution rights.");
            }
            if (checkedDigests.Add(asset.Digest))
            {
                try
                {
                    VerifyBlob(BlobPath(asset.Digest), asset.Digest, asset.Bytes);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException)
                {
                    issues.Add($"Asset '{id}' failed stored-content verification.");
                }
            }
        }
        return new(issues.Count == 0, issues.ToArray());
    }

    public AssetSnapshot Read()
    {
        using var lease = AcquireLease();
        return ReadSnapshot();
    }

    public AssetStoragePlan PlanStorage()
    {
        using var lease = AcquireLease();
        var snapshot = ReadSnapshot();
        var referenced = snapshot.Versions.SelectMany(version => version.AssetIds).ToHashSet(StringComparer.Ordinal);
        var groups = snapshot.Assets.GroupBy(asset => asset.Digest, StringComparer.Ordinal).ToArray();
        var blobs = groups
            .Select(group => (Digest: group.Key, Length: new FileInfo(BlobPath(group.Key)), Retained:
                group.Any(asset => !asset.Archived || referenced.Contains(asset.Id))))
            .Where(item => item.Length.Exists)
            .ToArray();
        var reclaimable = blobs.Where(item => !item.Retained).OrderBy(item => item.Digest).ToArray();
        return new(snapshot.Assets.Count, blobs.Length, snapshot.Assets.Sum(asset => asset.Bytes),
            blobs.Sum(item => item.Length.Length), reclaimable.Select(item => item.Digest).ToArray(),
            reclaimable.Sum(item => item.Length.Length));
    }

    private void UpdateAsset(string id, Func<AssetRecord, AssetRecord> update)
    {
        ValidateId(id);
        using var lease = AcquireLease();
        var snapshot = ReadSnapshot();
        var previous = FindAsset(snapshot, id);
        var updated = update(previous);
        if (previous != updated)
        {
            SaveSnapshot(snapshot with { Assets = snapshot.Assets.Select(item => item.Id == id ? updated : item).ToArray() });
        }
    }

    private AssetSnapshot ReadSnapshot()
    {
        if (!File.Exists(snapshotPath))
        {
            return new([], []);
        }
        using var stream = File.OpenRead(snapshotPath);
        return JsonSerializer.Deserialize<AssetSnapshot>(stream, JsonOptions)
            ?? throw new InvalidDataException("The asset catalog snapshot is missing.");
    }

    private void SaveSnapshot(AssetSnapshot snapshot)
    {
        var temporary = TemporaryPath(Path.GetDirectoryName(snapshotPath)!);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, snapshot, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, snapshotPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private FileStream AcquireLease()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static (string Digest, long Bytes) CopyWithDigest(Stream source, string destination)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        long bytes = 0;
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            bytes += count;
            if (bytes > MaximumAssetBytes)
            {
                throw new InvalidDataException("The asset is larger than 100 MiB.");
            }
            digest.AppendData(buffer.AsSpan(0, count));
            stream.Write(buffer.AsSpan(0, count));
        }
        if (bytes == 0)
        {
            throw new InvalidDataException("An empty asset cannot be cataloged.");
        }
        stream.Flush(flushToDisk: true);
        return (Convert.ToHexStringLower(digest.GetHashAndReset()), bytes);
    }

    private static void VerifyBlob(string path, string digest, long bytes)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length != bytes || Convert.ToHexStringLower(SHA256.HashData(stream)) != digest)
        {
            throw new InvalidDataException("Stored asset content does not match its catalog entry.");
        }
    }

    private string BlobPath(string digest)
    {
        if (digest.Length != 64 || digest.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidDataException("The stored asset digest is invalid.");
        }
        return Path.Combine(blobDirectory, digest);
    }

    private static AssetRecord FindAsset(AssetSnapshot snapshot, string id) =>
        snapshot.Assets.FirstOrDefault(item => item.Id == id) ?? throw new ArgumentException($"Asset '{id}' is missing.");

    private static string TemporaryPath(string directory) => Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");

    private static void ValidateId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Length > 120 || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
        {
            throw new ArgumentException("Use an identifier of up to 120 ASCII letters, digits, hyphens, underscores or periods.");
        }
    }

    private static void ValidateText(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 4000)
        {
            throw new ArgumentException("Provenance and distribution evidence must be 4000 characters or fewer.");
        }
    }
}
