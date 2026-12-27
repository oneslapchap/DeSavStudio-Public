using GameFactory.Dispatch;
using Microsoft.Data.Sqlite;

namespace GameFactory.Attempts;

public sealed class SqliteAttemptLedger : IAttemptLedger
{
    private const int MaximumAttemptsPerJob = 4;
    private static readonly TimeSpan JobWindow = TimeSpan.FromMinutes(10);
    private readonly string _connectionString;
    private readonly TimeProvider _clock;

    static SqliteAttemptLedger() => SQLitePCL.Batteries_V2.Init();

    public SqliteAttemptLedger(string databasePath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            DefaultTimeout = 5,
            Pooling = false
        }.ToString();
        _clock = clock ?? TimeProvider.System;
    }

    public Task<bool> TryReserveAsync(AttemptReservation reservation, int authorizedTotalCents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        ArgumentOutOfRangeException.ThrowIfNegative(authorizedTotalCents);
        ArgumentOutOfRangeException.ThrowIfNegative(reservation.MaximumCents);
        ValidateId(reservation.AttemptId);
        ValidateId(reservation.JobId);
        ValidateId(reservation.Provider);
        ValidateId(reservation.RequestedModel);
        if (reservation.ApprovedInputDigest.Length != 64 || !reservation.ApprovedInputDigest.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Store a hexadecimal SHA-256 input digest only.", nameof(reservation));
        }

        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO dispatch_attempts_v1
                (attempt_id, job_id, provider, requested_model, maximum_cents, created_ms, digest, state)
            SELECT $id, $job, $provider, $model, $maximum, $created, $digest, $reserved
            WHERE $maximum + (
                SELECT COALESCE(SUM(COALESCE(settled_cents, maximum_cents)), 0) FROM dispatch_attempts_v1
            ) <= $cap
              AND NOT EXISTS (
                SELECT 1 FROM dispatch_attempts_v1
                WHERE attempt_id = $id
                   OR (job_id = $job AND (state <> $settled OR outcome = $completed))
                   OR (provider = $provider AND
                       (retry_at_ms > $now OR (outcome = $rateLimited AND retry_at_ms IS NULL)))
                   OR (job_id = $job AND created_ms <= $deadline)
            )
              AND (SELECT COUNT(*) FROM dispatch_attempts_v1 WHERE job_id = $job) < $attemptLimit
            """;
        command.Parameters.AddWithValue("$id", reservation.AttemptId);
        command.Parameters.AddWithValue("$job", reservation.JobId);
        command.Parameters.AddWithValue("$provider", reservation.Provider);
        command.Parameters.AddWithValue("$model", reservation.RequestedModel);
        command.Parameters.AddWithValue("$maximum", reservation.MaximumCents);
        command.Parameters.AddWithValue("$created", reservation.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$digest", reservation.ApprovedInputDigest);
        command.Parameters.AddWithValue("$cap", authorizedTotalCents);
        var now = _clock.GetUtcNow();
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$deadline", (now - JobWindow).ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$rateLimited", (int)ProviderOutcome.RateLimited);
        command.Parameters.AddWithValue("$reserved", (int)AttemptState.Reserved);
        command.Parameters.AddWithValue("$completed", (int)ProviderOutcome.Completed);
        command.Parameters.AddWithValue("$attemptLimit", MaximumAttemptsPerJob);
        command.Parameters.AddWithValue("$settled", (int)AttemptState.Settled);
        cancellationToken.ThrowIfCancellationRequested();
        bool inserted = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return Task.FromResult(inserted);
    }

    public Task FinishAsync(string attemptId, ProviderResult result, int? actualCents, CancellationToken cancellationToken)
    {
        ValidateId(attemptId);
        ArgumentNullException.ThrowIfNull(result);
        if (actualCents is { } cost)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(cost);
        }
        if (!Enum.IsDefined(result.Outcome))
        {
            throw new ArgumentException("Unsupported provider outcome.", nameof(result));
        }

        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE dispatch_attempts_v1
            SET state = $next,
                outcome = $outcome,
                settled_cents = $actual,
                reported_model = COALESCE($model, reported_model),
                provider_request_id = COALESCE($request, provider_request_id),
                input_tokens = COALESCE($inputTokens, input_tokens),
                output_tokens = COALESCE($outputTokens, output_tokens),
                retry_at_ms = NULLIF(MAX(COALESCE(retry_at_ms, 0), $retry), 0)
            WHERE attempt_id = $id AND state <> $settled
            """;
        command.Parameters.AddWithValue("$id", attemptId);
        command.Parameters.AddWithValue("$next", actualCents.HasValue
            ? (int)AttemptState.Settled
            : (int)AttemptState.PendingReconciliation);
        command.Parameters.AddWithValue("$settled", (int)AttemptState.Settled);
        command.Parameters.AddWithValue("$outcome", (int)result.Outcome);
        command.Parameters.AddWithValue("$actual", (object?)actualCents ?? DBNull.Value);
        command.Parameters.AddWithValue("$model", MetadataValue(result.ReportedModel));
        command.Parameters.AddWithValue("$request", MetadataValue(result.ProviderRequestId));
        command.Parameters.AddWithValue("$inputTokens", UsageValue(result.InputTokens));
        command.Parameters.AddWithValue("$outputTokens", UsageValue(result.OutputTokens));
        command.Parameters.AddWithValue("$retry", result.Outcome == ProviderOutcome.RateLimited
            ? result.RetryAt?.ToUnixTimeMilliseconds() ?? 0L : 0L);
        cancellationToken.ThrowIfCancellationRequested();
        if (command.ExecuteNonQuery() == 0)
        {
            using var lookup = connection.CreateCommand();
            lookup.Transaction = transaction;
            lookup.CommandText = "SELECT settled_cents, outcome FROM dispatch_attempts_v1 WHERE attempt_id = $id";
            lookup.Parameters.AddWithValue("$id", attemptId);
            using var settled = lookup.ExecuteReader();
            if (!settled.Read())
            {
                throw new KeyNotFoundException("Attempt was not found.");
            }
            if (actualCents != settled.GetInt32(0) || result.Outcome != (ProviderOutcome)settled.GetInt32(1))
            {
                throw new InvalidOperationException("The terminal attempt settlement is immutable.");
            }
        }
        transaction.Commit();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AttemptEntry>> ReadAsync(CancellationToken cancellationToken)
    {
        using var connection = Open(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT attempt_id, job_id, provider, requested_model, maximum_cents, created_ms, digest,
                   state, settled_cents, outcome, reported_model, provider_request_id,
                   input_tokens, output_tokens, retry_at_ms
            FROM dispatch_attempts_v1 ORDER BY created_ms, rowid
            """;
        using var reader = command.ExecuteReader();
        var entries = new List<AttemptEntry>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reservation = new AttemptReservation(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetInt32(4), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.GetString(6));
            entries.Add(new AttemptEntry(reservation, (AttemptState)reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : (ProviderOutcome)reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetInt32(12), reader.IsDBNull(13) ? null : reader.GetInt32(13),
                reader.IsDBNull(14) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(14))));
        }
        return Task.FromResult<IReadOnlyList<AttemptEntry>>(entries);
    }

    private SqliteConnection Open(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS dispatch_attempts_v1 (
                    attempt_id TEXT NOT NULL PRIMARY KEY,
                    job_id TEXT NOT NULL,
                    provider TEXT NOT NULL,
                    requested_model TEXT NOT NULL,
                    maximum_cents INTEGER NOT NULL CHECK (maximum_cents >= 0),
                    created_ms INTEGER NOT NULL,
                    digest TEXT NOT NULL,
                    state INTEGER NOT NULL CHECK (state IN (0, 1, 2)),
                    settled_cents INTEGER CHECK (settled_cents >= 0),
                    outcome INTEGER,
                    reported_model TEXT,
                    provider_request_id TEXT,
                    input_tokens INTEGER CHECK (input_tokens >= 0),
                    output_tokens INTEGER CHECK (output_tokens >= 0),
                    retry_at_ms INTEGER,
                    CHECK ((state = 1) = (settled_cents IS NOT NULL))
                )
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ValidateId(string value)
    {
        if (!IsIdentifier(value))
        {
            throw new ArgumentException("Use an identifier of up to 256 ASCII characters.", nameof(value));
        }
    }

    private static object MetadataValue(string? value) => IsIdentifier(value) ? value! : DBNull.Value;

    private static object UsageValue(int? value) => value is >= 0 ? value.Value : DBNull.Value;

    private static bool IsIdentifier(string? value) => value is { Length: > 0 and <= 256 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':' or '/');
}
