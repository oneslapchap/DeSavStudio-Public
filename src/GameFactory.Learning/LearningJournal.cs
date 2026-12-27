using System.Text.Json;

namespace GameFactory.Learning;

/// <summary>Local profile, decision and failed-idea history. Writes replace a complete snapshot atomically.</summary>
public sealed class LearningJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
    private readonly string snapshotPath;
    private readonly string lockPath;

    public LearningJournal(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var directory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(directory);
        snapshotPath = Path.Combine(directory, "learning.json");
        lockPath = Path.Combine(directory, ".learning.lock");
    }

    public LearningSnapshot Read()
    {
        using var lease = AcquireLease();
        return ReadSnapshot();
    }

    public void SaveProfile(GameDna profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.VersionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.GameId);
        Update(existing =>
        {
            var old = existing.Profiles.FirstOrDefault(item => item.VersionId == profile.VersionId);
            if (old is not null && (old.GameId != profile.GameId || old.ParentVersionId != profile.ParentVersionId))
            {
                throw new InvalidOperationException("The game ID and parent of a recorded version are immutable.");
            }
            if (profile.ParentVersionId is not null &&
                (profile.ParentVersionId == profile.VersionId || existing.Profiles.All(item => item.VersionId != profile.ParentVersionId)))
            {
                throw new ArgumentException("A version's parent must be an existing journal profile.", nameof(profile));
            }
            return existing with
            {
                Profiles = existing.Profiles.Where(item => item.VersionId != profile.VersionId).Append(profile).ToArray()
            };
        });
    }

    public void RecordFailure(FailedIdea failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentException.ThrowIfNullOrWhiteSpace(failure.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(failure.Concept);
        ArgumentException.ThrowIfNullOrWhiteSpace(failure.Reason);
        Update(existing =>
        {
            var recorded = existing.Failures.FirstOrDefault(item => item.Id == failure.Id);
            if (recorded is not null)
            {
                return recorded == failure ? existing :
                    throw new InvalidOperationException("A failed idea note with this identifier is already recorded.");
            }
            return existing with { Failures = existing.Failures.Append(failure).ToArray() };
        });
    }

    public void SetOverride(OwnerDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.VersionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.Reason);
        if (!Enum.IsDefined(decision.Action))
        {
            throw new ArgumentOutOfRangeException(nameof(decision));
        }
        Update(existing => existing with
        {
            Overrides = existing.Overrides.Where(item => item.VersionId != decision.VersionId).Append(decision).ToArray()
        });
    }

    private void Update(Func<LearningSnapshot, LearningSnapshot> change)
    {
        using var lease = AcquireLease();
        var previous = ReadSnapshot();
        var updated = change(previous);
        if (ReferenceEquals(previous, updated))
        {
            return;
        }

        var temporary = snapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, updated, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, snapshotPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private LearningSnapshot ReadSnapshot()
    {
        if (!File.Exists(snapshotPath))
        {
            return new([], [], []);
        }
        using var stream = File.OpenRead(snapshotPath);
        return JsonSerializer.Deserialize<LearningSnapshot>(stream, JsonOptions)
            ?? throw new InvalidDataException("The learning journal has no snapshot.");
    }

    private FileStream AcquireLease()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(10);
            }
        }
    }
}
