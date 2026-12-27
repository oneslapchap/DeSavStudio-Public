using System.Collections.Frozen;
using System.Text;
using GameFactory.Core;
using GameFactory.Library;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameFactory.Storage;

public sealed class SqliteGameLibrary : IGameLibrary
{
    private readonly string _databasePath;
    private readonly Lazy<Task> _initialized;

    public SqliteGameLibrary(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        _initialized = new(InitializeAsync);
    }

    public async Task<LibrarySnapshot> ReadAsync()
    {
        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        await using var snapshot = await database.Database.BeginTransactionAsync();
        var versions = await database.Versions.AsNoTracking().OrderByDescending(version => version.Created).ThenBy(version => version.Id).ToArrayAsync();
        var reviews = await database.Reviews.AsNoTracking().OrderBy(review => review.VersionId).ToArrayAsync();
        var drafts = await database.Drafts.AsNoTracking().OrderByDescending(draft => draft.Created).ThenBy(draft => draft.Id).ToArrayAsync();
        var settings = await database.Settings.AsNoTracking().SingleOrDefaultAsync(setting => setting.Id == 1);
        var adPreferences = await database.GameAds.AsNoTracking().ToDictionaryAsync(row => row.GameId, row => row.Disabled);
        var removed = await database.Database.SqlQueryRaw<string>(
            "SELECT GameId AS Value FROM GameVisibility WHERE Deleted=1").ToArrayAsync();
        var preferences = await database.Database.SqlQueryRaw<Preference>(
            "SELECT GameId, VersionId FROM PreferredVersions WHERE VersionId IS NOT NULL")
            .ToDictionaryAsync(row => row.GameId, row => row.VersionId);
        var reports = await Reports(database).OrderByDescending(row => row.Created).ThenBy(row => row.Id).ToArrayAsync();
        await snapshot.CommitAsync();
        return new LibrarySnapshot(versions, reviews, drafts, settings?.ToSettings() ?? new StudioSettings(), adPreferences)
        {
            DeletedGameIds = removed.ToFrozenSet(StringComparer.Ordinal),
            PreferredVersionIds = preferences,
            BugReports = reports.Select(row => row.ToReport()).ToArray()
        };
    }

    public async Task SaveVersionAsync(GameVersion version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version.Name);
        var manifest = ArcadeSpecs.Validate(version.Manifest);
        if (!string.Equals(manifest.GameId, version.GameId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The version game ID differs from its manifest.");
        }

        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        if (version.ParentId is { } parent &&
            !await database.Versions.AnyAsync(row => row.Id == parent && row.GameId == version.GameId))
        {
            throw new InvalidDataException("A version parent must exist in the same game.");
        }
        database.Versions.Add(version with { Manifest = manifest.Json });
        await database.SaveChangesAsync();
    }

    // A long-running local comparison must not supersede a newer upgrade or
    // append to a game that went to Trash while the simulations were running.
    public async Task<bool> TryAppendVersionAsync(GameVersion version, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(version.ParentId);
        var manifest = ArcadeSpecs.Validate(version.Manifest);
        if (manifest.GameId != version.GameId) throw new InvalidDataException("This version belongs to a different game.");
        await _initialized.Value;
        var ticks = version.Created.UtcTicks;
        await using var db = new LibraryDatabase(_databasePath);
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Versions(Id,GameId,Name,Manifest,ParentId,Created)
            SELECT {version.Id},{version.GameId},{version.Name},{manifest.Json},p.Id,{ticks}
            FROM Versions p WHERE p.Id={version.ParentId} AND p.GameId={version.GameId}
              AND p.Manifest<>{manifest.Json}
              AND NOT EXISTS (SELECT 1 FROM GameVisibility g WHERE g.GameId=p.GameId AND g.Deleted=1)
              AND NOT EXISTS (SELECT 1 FROM Versions v WHERE v.GameId=p.GameId AND (v.ParentId=p.Id OR v.Created>p.Created))
              AND NOT EXISTS (SELECT 1 FROM Versions v WHERE v.Id={version.Id})
            """, ct);
        return added == 1;
    }

    public async Task SaveReviewAsync(GameReview review)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(review.VersionId);
        ArgumentOutOfRangeException.ThrowIfLessThan(review.Rating, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(review.Rating, 10);
        ArgumentNullException.ThrowIfNull(review.Feedback);

        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Reviews" ("VersionId", "Rating", "Feedback")
            VALUES ({review.VersionId}, {review.Rating}, {review.Feedback})
            ON CONFLICT ("VersionId") DO UPDATE SET "Rating" = excluded."Rating", "Feedback" = excluded."Feedback"
            """);
    }

    private sealed record ReportRow(string Id, string SourceVersionId, string Actual, string Expected,
        string Steps, long Created, string? CandidateVersionId, string Status, string? ReplayId)
    {
        public BugReport ToReport() => new(Id, SourceVersionId, Actual, Expected, Steps,
            new DateTimeOffset(Created, TimeSpan.Zero), CandidateVersionId, Status, ReplayId);
    }

    private static IQueryable<ReportRow> Reports(LibraryDatabase db) => db.Database.SqlQueryRaw<ReportRow>("""
        SELECT Id,SourceVersionId,Actual,Expected,Steps,Created,CandidateVersionId,Status,ReplayId FROM BugReports
        """);

    private static string BugText(string? value, string label, bool required)
    {
        var text = value?.Trim() ?? "";
        if (required && text.Length == 0) throw new ArgumentException($"{label} is required.");
        // SQLite length() counts Unicode scalar values. Reject invalid UTF-16
        // and embedded NULs so saving the report cannot silently change it.
        var remaining = text.AsSpan();
        for (var count = 0; !remaining.IsEmpty; count++)
        {
            if (count == 400 || Rune.DecodeFromUtf16(remaining, out var rune, out var length) !=
                System.Buffers.OperationStatus.Done || rune.Value == 0)
                throw new ArgumentException($"{label} must contain at most 400 valid characters.");
            remaining = remaining[length..];
        }
        return text;
    }

    public async Task<BugReport> ReportBugAsync(string sourceVersionId, string actual, string expected, string steps,
        string? replayId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersionId);
        if (replayId is not null && (replayId.Length != 32 || !replayId.All(char.IsAsciiHexDigitLower)))
            throw new ArgumentException("Choose a valid local replay.", nameof(replayId));
        var report = new BugReport(Guid.NewGuid().ToString("N"), sourceVersionId,
            BugText(actual, "Actual behavior", true), BugText(expected, "Expected behavior", true),
            BugText(steps, "Steps", false), DateTimeOffset.UtcNow, ReplayId: replayId);
        await _initialized.Value;
        await using var db = new LibraryDatabase(_databasePath);
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO BugReports(Id,SourceVersionId,Actual,Expected,Steps,Created,ReplayId)
            SELECT {report.Id},v.Id,{report.Actual},{report.Expected},{report.Steps},{report.Created.UtcTicks},{replayId}
            FROM Versions v WHERE v.Id={sourceVersionId}
              AND NOT EXISTS (SELECT 1 FROM GameVisibility g WHERE g.GameId=v.GameId AND g.Deleted=1)
            """);
        if (added != 1) throw new ArgumentException("Select a saved version outside Trash.");
        return report;
    }

    public async Task SaveBugFixAsync(string reportId, GameVersion candidate, string? expectedCandidateId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportId);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate.Manifest);
        (string GameId, string Json) manifest;
        try { manifest = ArcadeSpecs.Validate(candidate.Manifest); }
        catch (InvalidDataException) { throw new ArgumentException("The proposed fix has an invalid game manifest."); }
        candidate = candidate with { Manifest = manifest.Json };
        await _initialized.Value;
        await using var db = new LibraryDatabase(_databasePath);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var report = await Reports(db).SingleOrDefaultAsync(row => row.Id == reportId)
            ?? throw new ArgumentException("The bug report was not found.");
        var source = await db.Versions.FromSqlInterpolated($"""
            SELECT v.* FROM Versions v WHERE v.Id={report.SourceVersionId}
              AND NOT EXISTS (SELECT 1 FROM GameVisibility g WHERE g.GameId=v.GameId AND g.Deleted=1)
            """).AsNoTracking().SingleOrDefaultAsync()
            ?? throw new InvalidOperationException("Restore this game from Trash before saving a fix.");
        if (candidate.ParentId != source.Id || candidate.GameId != source.GameId || manifest.GameId != source.GameId ||
            candidate.Manifest == source.Manifest)
            throw new ArgumentException("A fix must change the reported version and belong to the same game.");

        var existing = await db.Versions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == candidate.Id);
        if (existing is not null)
        {
            // Recovery may regenerate the save time. Only an exact prior
            // publication for this attempt can replay without changing status.
            if (existing != (candidate with { Created = existing.Created }) ||
                !await db.Database.SqlQuery<string>($"""
                    SELECT CandidateVersionId AS Value FROM BugFixAttempts
                    WHERE ReportId={reportId} AND CandidateVersionId={candidate.Id}
                      AND PreviousCandidateId IS {expectedCandidateId}
                    """).AnyAsync())
                throw new InvalidOperationException("A different version already uses this fix ID.");
            return;
        }

        if (report.Status is not ("Open" or "Still happening") || report.CandidateVersionId != expectedCandidateId)
            throw new InvalidOperationException("This report changed. Refresh the Library before proposing another fix.");
        if (await db.Database.SqlQuery<string>($"""
                SELECT a.CandidateVersionId AS Value FROM BugFixAttempts a JOIN Versions v ON v.Id=a.CandidateVersionId
                WHERE a.ReportId={reportId} AND v.Manifest={candidate.Manifest}
                """).AnyAsync())
            throw new ArgumentException("This fix was already tried. Choose a different change.");
        db.Versions.Add(candidate);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO BugFixAttempts(ReportId,CandidateVersionId,PreviousCandidateId)
            VALUES ({reportId},{candidate.Id},{expectedCandidateId})
            """);
        var linked = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE BugReports SET CandidateVersionId={candidate.Id},Status='Retest'
            WHERE Id={reportId} AND CandidateVersionId IS {expectedCandidateId} AND Status IN ('Open','Still happening')
            """);
        if (linked != 1) throw new InvalidOperationException("This report changed. Refresh the Library and try again.");
        await transaction.CommitAsync();
    }

    public async Task RetestBugAsync(string reportId, string candidateVersionId, bool fixedIt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportId);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateVersionId);
        await _initialized.Value;
        await using var db = new LibraryDatabase(_databasePath);
        var status = fixedIt ? "Fixed" : "Still happening";
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE BugReports SET Status={status}
            WHERE Id={reportId} AND CandidateVersionId={candidateVersionId} AND Status='Retest'
              AND NOT EXISTS (
                  SELECT 1 FROM Versions v JOIN GameVisibility g ON g.GameId=v.GameId
                  WHERE v.Id=BugReports.SourceVersionId AND g.Deleted=1)
            """);
        if (changed != 1)
            throw new InvalidOperationException("Only the current fix awaiting retest can be marked. Refresh the Library.");
    }

    public async Task SaveDraftAsync(StudioDraft draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Idea);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.Status);

        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        database.Drafts.Add(draft);
        await database.SaveChangesAsync();
    }

    public async Task SaveSettingsAsync(StudioSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.StudioName);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Publisher);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Autonomy);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ModelPreference);

        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Settings" ("Id", "StudioName", "Publisher", "Autonomy", "AdsDisabled", "ModelPreference")
            VALUES (1, {settings.StudioName}, {settings.Publisher}, {settings.Autonomy}, {settings.AdsDisabled}, {settings.ModelPreference})
            ON CONFLICT ("Id") DO UPDATE SET "StudioName" = excluded."StudioName", "Publisher" = excluded."Publisher",
                "Autonomy" = excluded."Autonomy", "AdsDisabled" = excluded."AdsDisabled", "ModelPreference" = excluded."ModelPreference"
            """);
    }

    public async Task SetGameAdsDisabledAsync(string gameId, bool disabled)
    {
        if (!ArcadeSpecs.Titles.Contains(gameId, StringComparer.Ordinal))
        {
            throw new InvalidDataException("The advertising preference game ID is unknown.");
        }

        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "GameAds" ("GameId", "Disabled") VALUES ({gameId}, {disabled})
            ON CONFLICT ("GameId") DO UPDATE SET "Disabled" = excluded."Disabled"
            """);
    }

    // Share the publication lock so no previously queued push can start after
    // removal. Closing the process releases it even after an interrupted sync.
    internal static FileStream AcquireRepositoryLease(string databasePath)
    {
        try
        {
            return new FileStream(Path.GetFullPath(databasePath) + ".repositories.lock",
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new RepositoryBusyException();
        }
    }

    public async Task SetGameDeletedAsync(string gameId, bool deleted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        await _initialized.Value;
        using var lease = AcquireRepositoryLease(_databasePath);
        await using var database = new LibraryDatabase(_databasePath);
        var changed = await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO GameVisibility(GameId, Deleted)
            SELECT {gameId}, {deleted} WHERE EXISTS (SELECT 1 FROM Versions WHERE GameId={gameId})
            ON CONFLICT(GameId) DO UPDATE SET Deleted=excluded.Deleted
            """);
        if (changed != 1) throw new ArgumentException("Saved game was not found.", nameof(gameId));
    }

    private sealed record Preference(string GameId, string VersionId);

    public async Task SetPreferredVersionAsync(string gameId, string? versionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        if (versionId is not null) ArgumentException.ThrowIfNullOrWhiteSpace(versionId);
        await _initialized.Value;
        await using var db = new LibraryDatabase(_databasePath);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO PreferredVersions(GameId,VersionId)
            SELECT {gameId},{versionId}
            WHERE EXISTS (
                SELECT 1 FROM Versions v WHERE v.GameId={gameId} AND ({versionId} IS NULL OR v.Id={versionId})
                    AND NOT EXISTS (SELECT 1 FROM GameVisibility g WHERE g.GameId=v.GameId AND g.Deleted=1))
            ON CONFLICT(GameId) DO UPDATE SET VersionId=excluded.VersionId
            """);
        if (changed != 1) throw new ArgumentException("Select a version of this game outside Trash.");
    }

    public async Task BackupAsync(string destination)
    {
        await _initialized.Value;
        await CopyDatabaseAsync(_databasePath, destination);
    }

    public static Task RestoreAsync(string backup, string destination) => CopyDatabaseAsync(backup, destination);

    public async Task<StoragePreview> PreviewStorageAsync()
    {
        await _initialized.Value;
        await using var database = new LibraryDatabase(_databasePath);
        await using var snapshot = await database.Database.BeginTransactionAsync();
        int versionCount = await database.Versions.CountAsync();
        int reviewCount = await database.Reviews.CountAsync();
        long databaseBytes = new FileInfo(_databasePath).Length;
        await snapshot.CommitAsync();
        return new StoragePreview(databaseBytes, versionCount, reviewCount);
    }

    private async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var connection = new SqliteConnection(LibraryDatabase.ConnectionString(_databasePath, SqliteOpenMode.ReadWriteCreate));
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
        var schemaEntries = (long)(await command.ExecuteScalarAsync())!;
        if (schemaEntries == 0L)
        {
            command.CommandText = "PRAGMA application_id";
            var applicationId = (long)(await command.ExecuteScalarAsync())!;
            command.CommandText = "PRAGMA user_version";
            var schemaVersion = (long)(await command.ExecuteScalarAsync())!;
            if (applicationId != 0L || schemaVersion != 0L)
            {
                throw new InvalidDataException("Empty database has a reserved application or schema identifier.");
            }

            await using var database = new LibraryDatabase(_databasePath);
            command.CommandText = database.Database.GenerateCreateScript() + $"""

                PRAGMA application_id = {LibraryDatabase.ApplicationId};
                PRAGMA user_version = {LibraryDatabase.SchemaVersion};
                """;
            await command.ExecuteNonQueryAsync();
        }
        await VerifySchemaAsync(command);
        // Additive extension for existing v1 libraries and restored v1 backups.
        // Visibility is independent of every immutable version and its reviews.
        command.CommandText = EmbeddedSchema.Read<SqliteGameLibrary>("LibraryExtensions.sql");
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    private static async Task CopyDatabaseAsync(string source, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (File.Exists(destination))
        {
            throw new IOException("Backup or restore destination already exists.");
        }

        await using var sourceConnection = new SqliteConnection(LibraryDatabase.ConnectionString(source, SqliteOpenMode.ReadOnly));
        await sourceConnection.OpenAsync();
        await using var sourceCommand = sourceConnection.CreateCommand();
        await VerifySchemaAsync(sourceCommand);

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + $".{Guid.NewGuid():N}.partial";
        try
        {
            await using (var copy = new SqliteConnection(LibraryDatabase.ConnectionString(temporary, SqliteOpenMode.ReadWriteCreate)))
            {
                await copy.OpenAsync();
                sourceConnection.BackupDatabase(copy);
                await using var copyCommand = copy.CreateCommand();
                await VerifySchemaAsync(copyCommand);
                copyCommand.CommandText = "PRAGMA quick_check";
                if (!string.Equals(await copyCommand.ExecuteScalarAsync() as string, "ok", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("SQLite rejected the backup integrity check.");
                }
                copyCommand.CommandText = "PRAGMA foreign_key_check";
                if (await copyCommand.ExecuteScalarAsync() is not null)
                {
                    throw new InvalidDataException("SQLite rejected the backup foreign-key check.");
                }
            }
            File.Move(temporary, destination);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task VerifySchemaAsync(SqliteCommand command)
    {
        command.CommandText = "PRAGMA application_id";
        var applicationId = (long)(await command.ExecuteScalarAsync())!;
        command.CommandText = "PRAGMA user_version";
        var schemaVersion = (long)(await command.ExecuteScalarAsync())!;
        if (applicationId != LibraryDatabase.ApplicationId || schemaVersion != LibraryDatabase.SchemaVersion)
        {
            throw new InvalidDataException("Unsupported DeSav SQLite application ID or schema version.");
        }

        command.CommandText = """
            SELECT count(*) FROM sqlite_schema
            WHERE type = 'table' AND name IN ('Versions', 'Reviews', 'Drafts', 'Settings', 'GameAds')
            """;
        var tableCount = (long)(await command.ExecuteScalarAsync())!;
        if (tableCount != 5)
        {
            throw new InvalidDataException("The DeSav database schema is incomplete.");
        }
    }
}
