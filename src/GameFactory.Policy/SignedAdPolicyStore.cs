using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Policy;

public sealed record SignedPolicy(string PayloadBase64, string SignatureBase64);

public sealed record AdPolicyPayload(int SchemaVersion, long Sequence, long Revision,
    DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, bool AdsAllowed, string Kind,
    long? RollbackFrom, string? Reason);

public enum PolicyStatus { Effective, Missing, Expired, Disconnected, ClockUnavailable, InvalidState }

public sealed record PolicyDecision(bool AdsAllowed, PolicyStatus Status, long? Sequence = null, long? Revision = null);

public sealed record PolicyAudit(long Sequence, long Revision, string Kind, long? RollbackFrom,
    string? Reason, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, bool AdsAllowed);

public sealed class SignedAdPolicyStore
{
    private const int MaximumRecords = 256;
    private const int MaximumFileBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    private readonly byte[] policyKey;
    private readonly byte[] rollbackKey;
    private readonly string snapshotPath;
    private readonly string lockPath;
    private readonly TimeProvider clock;

    public SignedAdPolicyStore(string directory, byte[] policyPublicKey, byte[] rollbackPublicKey,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(policyPublicKey);
        ArgumentNullException.ThrowIfNull(rollbackPublicKey);
        using var policy = ImportKey(policyPublicKey);
        using var rollback = ImportKey(rollbackPublicKey);
        policyKey = policy.ExportSubjectPublicKeyInfo();
        rollbackKey = rollback.ExportSubjectPublicKeyInfo();
        if (policyKey.AsSpan().SequenceEqual(rollbackKey))
        {
            throw new ArgumentException("Rollback requires a separate public key.", nameof(rollbackPublicKey));
        }
        var root = Directory.CreateDirectory(directory).FullName;
        snapshotPath = Path.Combine(root, "ad-policy.json");
        lockPath = Path.Combine(root, "ad-policy.lock");
        this.clock = clock ?? TimeProvider.System;
    }

    public PolicyDecision Apply(SignedPolicy envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var candidate = Verify(envelope);
        using var lease = Acquire();
        var state = Load();
        var now = clock.GetUtcNow();
        if (candidate.IssuedAt > now || candidate.ExpiresAt <= now)
        {
            throw new InvalidDataException("A policy must be within its signed authorization period.");
        }
        if (state.Payloads.Count >= MaximumRecords)
        {
            throw new InvalidDataException("Local policy history is at capacity. No policy was changed.");
        }

        CheckTransition(state.Payloads, candidate);
        Save(state.Snapshot with { Envelopes = [.. state.Snapshot.Envelopes, envelope] });
        return Decision(candidate, PolicyStatus.Effective);
    }

    public PolicyDecision ReadEffective(bool connected = true)
    {
        try
        {
            using var lease = Acquire();
            var state = Load();
            if (state.Payloads.Count == 0)
            {
                return new(false, connected ? PolicyStatus.Missing : PolicyStatus.Disconnected);
            }
            var current = state.Payloads[^1];
            var now = clock.GetUtcNow();
            if (current.Sequence <= state.Snapshot.ExpiredThrough)
            {
                return Decision(current, PolicyStatus.Expired);
            }
            if (current.ExpiresAt <= now)
            {
                Save(state.Snapshot with { ExpiredThrough = current.Sequence });
                return Decision(current, PolicyStatus.Expired);
            }
            if (now < current.IssuedAt)
            {
                return Decision(current, PolicyStatus.ClockUnavailable);
            }
            return Decision(current, connected ? PolicyStatus.Effective : PolicyStatus.Disconnected);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or CryptographicException)
        {
            return new(false, PolicyStatus.InvalidState);
        }
    }

    public IReadOnlyList<PolicyAudit> ReadAudit()
    {
        using var lease = Acquire();
        return Load().Payloads.Select(item => new PolicyAudit(item.Sequence, item.Revision, item.Kind,
            item.RollbackFrom, item.Reason, item.IssuedAt, item.ExpiresAt, item.AdsAllowed)).ToArray();
    }

    private static PolicyDecision Decision(AdPolicyPayload payload, PolicyStatus status) =>
        new(status == PolicyStatus.Effective && payload.AdsAllowed, status, payload.Sequence, payload.Revision);

    private AdPolicyPayload Verify(SignedPolicy envelope)
    {
        if (envelope is null || string.IsNullOrEmpty(envelope.PayloadBase64) || envelope.PayloadBase64.Length > 3072 ||
            string.IsNullOrEmpty(envelope.SignatureBase64) || envelope.SignatureBase64.Length > 128)
        {
            throw new InvalidDataException("Invalid signed policy envelope.");
        }

        try
        {
            var bytes = Convert.FromBase64String(envelope.PayloadBase64);
            var signature = Convert.FromBase64String(envelope.SignatureBase64);
            var payload = JsonSerializer.Deserialize<AdPolicyPayload>(bytes, JsonOptions);
            if (payload is null || payload.SchemaVersion != 1 || payload.Sequence <= 0 || payload.Revision <= 0 ||
                payload.Kind is not ("policy" or "rollback") || payload.IssuedAt.Offset != TimeSpan.Zero ||
                payload.ExpiresAt.Offset != TimeSpan.Zero || payload.ExpiresAt <= payload.IssuedAt ||
                payload.ExpiresAt - payload.IssuedAt > TimeSpan.FromDays(7) ||
                payload.Reason is { } reason && (reason.Length > 160 || reason.Any(char.IsControl)) ||
                (payload.Kind == "policy" ? payload.RollbackFrom is not null :
                    payload.RollbackFrom is null || string.IsNullOrWhiteSpace(payload.Reason)))
            {
                throw new InvalidDataException("Policy payload failed schema validation.");
            }
            using var verifier = ImportKey(payload.Kind == "rollback" ? rollbackKey : policyKey);
            if (!verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                throw new InvalidDataException("Policy signature could not be verified.");
            }
            return payload;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or CryptographicException)
        {
            throw new InvalidDataException("Policy payload or signature was malformed.", exception);
        }
    }

    private static ECDsa ImportKey(byte[] publicKey)
    {
        var verifier = ECDsa.Create();
        try
        {
            verifier.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
            if (bytesRead != publicKey.Length ||
                verifier.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            {
                throw new CryptographicException("Expected a complete ECDSA P-256 public key.");
            }
            return verifier;
        }
        catch
        {
            verifier.Dispose();
            throw;
        }
    }

    private static void CheckTransition(IReadOnlyList<AdPolicyPayload> history, AdPolicyPayload candidate)
    {
        if (history.Count > 0 && (candidate.Sequence <= history[^1].Sequence || candidate.IssuedAt < history[^1].IssuedAt))
        {
            throw new InvalidDataException("Policy sequence and issue time cannot move backward.");
        }
        if (candidate.Kind == "policy")
        {
            if (history.Any(entry => entry.Revision >= candidate.Revision))
            {
                throw new InvalidDataException("Policy revision downgrade rejected.");
            }
            return;
        }

        if (history.Count == 0 || candidate.RollbackFrom != history[^1].Revision ||
            candidate.Revision >= candidate.RollbackFrom ||
            !history.Any(entry => entry.Kind == "policy" && entry.Revision == candidate.Revision &&
                entry.AdsAllowed == candidate.AdsAllowed))
        {
            throw new InvalidDataException("Rollback must restore a known older policy and name its current source revision.");
        }
    }

    private (Snapshot Snapshot, List<AdPolicyPayload> Payloads) Load()
    {
        using var stream = OpenSnapshot();
        var snapshot = stream is null
            ? new Snapshot([], 0)
            : JsonSerializer.Deserialize<Snapshot>(stream, JsonOptions);
        if (snapshot?.Envelopes is null || snapshot.Envelopes.Length > MaximumRecords ||
            snapshot.ExpiredThrough < 0)
        {
            throw new InvalidDataException("Stored policy state is invalid.");
        }
        var verified = new List<AdPolicyPayload>();
        foreach (var envelope in snapshot.Envelopes)
        {
            var payload = Verify(envelope);
            CheckTransition(verified, payload);
            verified.Add(payload);
        }
        if (snapshot.ExpiredThrough != 0 && !verified.Any(entry => entry.Sequence == snapshot.ExpiredThrough))
        {
            throw new InvalidDataException("Stored policy expiry is inconsistent.");
        }
        return (snapshot, verified);
    }

    private FileStream? OpenSnapshot()
    {
        try
        {
            var stream = File.OpenRead(snapshotPath);
            if (stream.Length <= MaximumFileBytes)
            {
                return stream;
            }
            stream.Dispose();
            throw new InvalidDataException("Stored policy state exceeds the size limit.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private FileStream Acquire() => new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private void Save(Snapshot snapshot)
    {
        var temporary = snapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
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

    private sealed record Snapshot(SignedPolicy[] Envelopes, long ExpiredThrough);
}
