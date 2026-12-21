using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Core.Validation;
using UAM.Data.Entities;
using UAM.GameFeedback;

namespace UAM.Data;

public sealed record TrainingStoreDeletionResult
{
    public int SessionsDeleted { get; init; }

    public int ObservationsDeleted { get; init; }

    public int ImportRecordsDeleted { get; init; }
}

public sealed record SessionBlockCounts
{
    public int StoredCount { get; init; }

    public int ExcludedCount { get; init; }
}

public sealed record TrainingStoreSaveResult
{
    public int SavedCount { get; init; }

    public int RejectedCount { get; init; }

    public required IReadOnlyList<RejectedObservation> Rejections { get; init; }
}

/// <summary>
/// Aggregate counts used by the dashboard. These are read from SQLite; they
/// are never fabricated in the UI.
/// </summary>
public sealed record TrainingDataCounts
{
    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public int GameCount { get; init; }

    public int PendingRecommendationCount { get; init; }

    public int ApprovedProfileCount { get; init; }

    public DateTime? LastObservationUtc { get; init; }
}

/// <summary>
/// One session's scored aggregate, calculated by SQLite for the History
/// progress panel so a large observation table is not materialized in memory.
/// </summary>
public sealed record ProgressSessionAggregate(
    string SessionId,
    string GameId,
    string ScenarioId,
    DateTime StartedUtc,
    DateTime EndedUtc,
    int TrialCount,
    int HitCount,
    double MeanAbsoluteErrorRatio,
    double MeanAcquisitionTimeMs);

/// <summary>
/// Local SQLite persistence for training sessions. Validation happens before
/// rows are written, so analysis never has to defend against corrupt storage.
/// </summary>
public sealed class TrainingStore : IAsyncDisposable
{
    private readonly DbContextOptions<UamDbContext> _options;
    private readonly ObservationValidator _validator;
    private UamDbContext _db;

    public TrainingStore(string databasePath, ObservationValidator? validator = null)
        : this(CreateOptions(databasePath), validator)
    {
    }

    public TrainingStore(
        DbContextOptions<UamDbContext> options,
        ObservationValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        _db = new UamDbContext(options);
        _validator = validator ?? new ObservationValidator();

        var dataSource = _db.Database.GetDbConnection().DataSource;

        DatabasePath = string.IsNullOrWhiteSpace(dataSource)
            ? "(unknown)"
            : dataSource;
    }

    /// <summary>Path of the SQLite file this store works on.</summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Brings the database to the schema of this build. A new file is created
    /// by the migrations in <c>Migrations/</c>. A file written before those
    /// migrations existed is repaired with additive statements and then
    /// stamped as already at the baseline, so no table is created twice and no
    /// row is rewritten.
    /// </summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return RetryWriteAsync(
            () => InitializeCoreAsync(cancellationToken),
            cancellationToken);
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        var history = _db.Database.GetService<IHistoryRepository>();
        var known = _db.Database.GetMigrations().ToList();

        // A file that another, newer build migrated is refused before anything
        // is read. There is no down-migration, and a partial read of a changed
        // column is worse than a clear stop.
        if (await history.ExistsAsync(cancellationToken))
        {
            var applied = await GetAppliedMigrationsOrRefuseNewerAsync(
                history,
                known,
                cancellationToken);

            // Every migration this build knows is already recorded. Skipping
            // MigrateAsync avoids opening a write transaction (which also
            // dirties the WAL file) on every short-lived store.
            if (known.All(id => applied.Contains(id)))
            {
                return;
            }
        }

        if ((await GetTableNamesAsync(cancellationToken)).Count == 0)
        {
            await _db.Database.MigrateAsync(cancellationToken);
            return;
        }

        if (!await history.ExistsAsync(cancellationToken))
        {
            await RepairPreMigrationSchemaAsync(cancellationToken);

            // Stamping the baseline is a promise that the file already looks
            // like the baseline. If a repair did not finish, the promise is
            // false, and MigrateAsync would never create the missing part.
            await EnsureBaselineShapeAsync(cancellationToken);

            await MarkRepairedMigrationsAppliedAsync(history, known, cancellationToken);
        }

        await _db.Database.MigrateAsync(cancellationToken);
    }

    private Task RetryWriteAsync(
        Func<Task> operation,
        CancellationToken cancellationToken)
    {
        return SqliteBusyRetry.ExecuteAsync(
            DatabasePath,
            async () =>
            {
                await operation().ConfigureAwait(false);
                return true;
            },
            ResetContext,
            cancellationToken);
    }

    private Task<T> RetryWriteAsync<T>(
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        return SqliteBusyRetry.ExecuteAsync(
            DatabasePath,
            operation,
            ResetContext,
            cancellationToken);
    }

    /// <summary>
    /// A failed attempt can leave the context with pending changes or a broken
    /// transaction, so a retry starts with a fresh context on the same file.
    /// </summary>
    private void ResetContext()
    {
        _db.Dispose();
        _db = new UamDbContext(_options);
    }

    /// <summary>
    /// Runs one write in a transaction and bumps the file's write revision
    /// (<c>PRAGMA user_version</c>) in the same commit. Readers use that
    /// revision as part of the cache fingerprint, so a commit by another
    /// process is visible to them before a checkpoint touches the main file.
    /// </summary>
    private async Task WriteWithRevisionAsync(
        Func<CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(
            cancellationToken).ConfigureAwait(false);

        await write(cancellationToken).ConfigureAwait(false);
        await IncrementWriteRevisionAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task IncrementWriteRevisionAsync(
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = "PRAGMA user_version;";

        var current = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        var next = (current + 1) & 0x7FFFFFFF;

        command.CommandText =
            "PRAGMA user_version = " +
            next.ToString(CultureInfo.InvariantCulture) +
            ";";

        await command.ExecuteNonQueryAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the migration ids recorded in the file, and stops when the file
    /// records a migration this build does not contain. The ids come from the
    /// file, so a newer build is the only way to get one.
    /// </summary>
    private async Task<HashSet<string>> GetAppliedMigrationsOrRefuseNewerAsync(
        IHistoryRepository history,
        IReadOnlyCollection<string> known,
        CancellationToken cancellationToken)
    {
        var knownSet = new HashSet<string>(known, StringComparer.Ordinal);

        var applied = await history.GetAppliedMigrationsAsync(cancellationToken);

        var unknown = applied
            .Select(x => x.MigrationId)
            .Where(id => !knownSet.Contains(id))
            .ToList();

        if (unknown.Count == 0)
        {
            return applied
                .Select(x => x.MigrationId)
                .ToHashSet(StringComparer.Ordinal);
        }

        const int shown = 3;

        var detail = string.Join(", ", unknown.Take(shown));

        if (unknown.Count > shown)
        {
            detail += $", and {unknown.Count - shown} more";
        }

        throw new DatabaseNewerThanBuildException(
            "This uam.db was written by a newer build of UAM: it records the " +
            "schema change " + detail + ", which this build does not know. " +
            "Nothing was read or changed. Open the file with the newer build. " +
            "To use this build, move the file aside first and restore an " +
            "earlier copy from a backup.");
    }

    /// <summary>
    /// Compares the file with the model before the baseline is recorded as
    /// applied. A table or column the model needs and the file does not have
    /// means the additive repair could not finish, so the open stops with a
    /// message naming the gap instead of claiming a schema the file lacks.
    /// </summary>
    private async Task EnsureBaselineShapeAsync(
        CancellationToken cancellationToken)
    {
        var missing = new List<string>();

        foreach (var entity in _db.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();

            if (string.IsNullOrEmpty(table))
            {
                continue;
            }

            var columns = await GetTableColumnsAsync(table, cancellationToken);

            if (columns.Count == 0)
            {
                missing.Add(table);
                continue;
            }

            foreach (var property in entity.GetProperties())
            {
                var column = property.GetColumnName();

                if (!string.IsNullOrEmpty(column) && !columns.Contains(column))
                {
                    missing.Add($"{table}.{column}");
                }
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        const int shown = 10;

        var detail = string.Join(", ", missing.Take(shown));

        if (missing.Count > shown)
        {
            detail += $", and {missing.Count - shown} more";
        }

        throw new InvalidOperationException(
            "This database is older than this build and its upgrade did not " +
            "complete: " + detail + ". It was not marked as migrated, so the " +
            "missing part is not silently skipped. Start from a backup, or use " +
            "a build whose upgrade handles this file.");
    }

    /// <summary>
    /// Records the first migration as applied without running it. Every table it
    /// would create is already present, so running it would fail on the first
    /// CREATE TABLE.
    /// </summary>
    private async Task MarkRepairedMigrationsAppliedAsync(
        IHistoryRepository history,
        IReadOnlyCollection<string> known,
        CancellationToken cancellationToken)
    {
        if (known.Count == 0)
        {
            return;
        }

        await _db.Database.ExecuteSqlRawAsync(
            history.GetCreateIfNotExistsScript(),
            cancellationToken);

        // The repair path applies every additive table, column and index this
        // build expects, and EnsureBaselineShapeAsync has just verified the file
        // matches the current model. Recording each known migration keeps
        // MigrateAsync from replaying DDL that the repair already performed.
        var applied = new HashSet<string>(
            (await history.GetAppliedMigrationsAsync(cancellationToken))
                .Select(x => x.MigrationId),
            StringComparer.Ordinal);

        foreach (var migration in known)
        {
            if (applied.Contains(migration))
            {
                continue;
            }

            await _db.Database.ExecuteSqlRawAsync(
                history.GetInsertScript(
                    new HistoryRow(migration, ProductInfo.GetVersion())),
                cancellationToken);
        }
    }

    /// <summary>
    /// The pre-migration upgrade path: additive tables, columns and indexes.
    /// It runs only for a database with no migrations history, and only after
    /// <see cref="DatabaseMaintenanceService"/> has copied a different-version
    /// file. It never drops, renames or rewrites a row.
    /// </summary>
    private async Task RepairPreMigrationSchemaAsync(
        CancellationToken cancellationToken)
    {
        // Additive table and column statements keep old files usable without a
        // destructive change.
        foreach (var sql in SchemaCreateStatements)
        {
            await _db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
        }

        // Ask SQLite which columns already exist instead of attempting every
        // ALTER on every open and swallowing the resulting exceptions. A freshly
        // created database therefore runs no failing statements at all.
        foreach (var group in AdditiveColumns.GroupBy(x => x.Table))
        {
            var existing = await GetTableColumnsAsync(
                group.Key,
                cancellationToken);

            foreach (var column in group)
            {
                if (existing.Contains(column.Column))
                {
                    continue;
                }

                try
                {
                    // Table, column and definition are compile-time constants,
                    // not user input; SQLite does not parameterize identifiers.
#pragma warning disable EF1003
                    await _db.Database.ExecuteSqlRawAsync(
                        $"ALTER TABLE \"{column.Table}\" " +
                        $"ADD COLUMN \"{column.Column}\" {column.Definition};",
                        cancellationToken);
#pragma warning restore EF1003
                }
                catch (SqliteException exception) when (
                    exception.Message.Contains(
                        "duplicate column name",
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Another connection added the column between the check and
                    // the ALTER. The end state is the same.
                }
            }
        }

        foreach (var sql in SchemaIndexStatements)
        {
            await ExecuteIndexUpgradeAsync(sql, cancellationToken);
        }
    }

    private static readonly string[] SchemaCreateStatements =
    [
        """
        CREATE TABLE IF NOT EXISTS "ImportRecords" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ImportRecords" PRIMARY KEY,
            "Provider" TEXT NOT NULL,
            "SourceSessionId" TEXT NOT NULL,
            "Condition" INTEGER NOT NULL DEFAULT 0,
            "StudyPhase" INTEGER NOT NULL DEFAULT 1,
            "IsReturnToBaseline" INTEGER NOT NULL DEFAULT 0,
            "BlockIndex" INTEGER NOT NULL DEFAULT 0,
            "ContentHash" TEXT NOT NULL,
            "CaptureMethod" TEXT NOT NULL,
            "ObservationCount" INTEGER NOT NULL,
            "FirstImportedAtUtc" TEXT NOT NULL,
            "LastImportedAtUtc" TEXT NOT NULL,
            "ImportCount" INTEGER NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "ProfileRevisions" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ProfileRevisions" PRIMARY KEY,
            "GameId" TEXT NOT NULL,
            "ProfileJson" TEXT NOT NULL,
            "SourceProfileId" TEXT NULL,
            "RecommendationId" TEXT NULL,
            "CreatedAtUtc" TEXT NOT NULL,
            "Actor" TEXT NOT NULL,
            "Reason" TEXT NOT NULL,
            "IsManuallyEdited" INTEGER NOT NULL DEFAULT 0,
            "GainBasis" INTEGER NOT NULL DEFAULT 0
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "TransformationRuns" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_TransformationRuns" PRIMARY KEY,
            "StartedAtUtc" TEXT NOT NULL,
            "EndedAtUtc" TEXT NOT NULL,
            "Status" INTEGER NOT NULL,
            "ApplicationBoundary" TEXT NOT NULL,
            "SchemaVersion" TEXT NOT NULL,
            "SummaryJson" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "GameFeedbackProfiles" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_GameFeedbackProfiles" PRIMARY KEY,
            "GameId" TEXT NOT NULL,
            "Boundary" TEXT NOT NULL,
            "Platform" TEXT NOT NULL,
            "Status" INTEGER NOT NULL,
            "CreatedAtUtc" TEXT NOT NULL,
            "UpdatedAtUtc" TEXT NOT NULL,
            "ProfileJson" TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS "GameFeedbackRuns" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_GameFeedbackRuns" PRIMARY KEY,
            "TransformationRunId" TEXT NULL,
            "ProfileId" TEXT NOT NULL,
            "GameId" TEXT NOT NULL,
            "StartedAtUtc" TEXT NOT NULL,
            "EndedAtUtc" TEXT NOT NULL,
            "Status" INTEGER NOT NULL,
            "SchemaVersion" TEXT NOT NULL,
            "SummaryJson" TEXT NOT NULL
        );
        """
    ];

    private static readonly (string Table, string Column, string Definition)[]
        AdditiveColumns =
        [
            ("ImportRecords", "Condition", "INTEGER NOT NULL DEFAULT 0"),
            ("ImportRecords", "StudyPhase", "INTEGER NOT NULL DEFAULT 1"),
            ("ImportRecords", "IsReturnToBaseline", "INTEGER NOT NULL DEFAULT 0"),
            ("ImportRecords", "BlockIndex", "INTEGER NOT NULL DEFAULT 0"),
            ("ImportRecords", "StudyId", "TEXT NULL"),
            ("ImportRecords", "GainWindowMilliseconds", "REAL NULL"),
            ("TrainingObservations", "Condition", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingObservations", "StudyPhase", "INTEGER NOT NULL DEFAULT 1"),
            ("TrainingObservations", "IsReturnToBaseline", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingObservations", "IsWarmUp", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingObservations", "BlockIndex", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingObservations", "TrialIndex", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingObservations", "AppliedGainsJson", "TEXT NULL"),
            ("TrainingObservations", "GainsHash", "TEXT NULL"),
            ("TrainingObservations", "RandomSeed", "INTEGER NULL"),
            ("TrainingObservations", "LatinSquareRow", "INTEGER NULL"),
            ("TrainingObservations", "TargetDistancePixels", "REAL NULL"),
            ("TrainingObservations", "TargetDiameterPixels", "REAL NULL"),
            ("TrainingObservations", "ParticipantId", "TEXT NULL"),
            ("TrainingObservations", "StudyId", "TEXT NULL"),
            ("TrainingObservations", "GainWindowMilliseconds", "REAL NULL"),
            ("TrainingObservations", "ExclusionReason", "TEXT NULL"),
            ("Recommendations", "EvidenceJson", "TEXT NULL"),
            ("ApprovedProfiles", "GainBasis", "INTEGER NOT NULL DEFAULT 0"),
            ("TrainingSessions", "ParticipantId", "TEXT NULL"),
            ("TrainingSessions", "StudyId", "TEXT NULL"),
            ("TrainingSessions", "GainWindowMilliseconds", "REAL NULL")
        ];

    private static readonly string[] SchemaIndexStatements =
    [
        """
        DROP INDEX IF EXISTS
            "IX_ImportRecords_Provider_SourceSessionId_ContentHash";
        """,
        """
        DROP INDEX IF EXISTS
            "IX_ImportRecords_Provider_ConditionId_SourceSessionId_ContentHash";
        """,
        """
        CREATE UNIQUE INDEX IF NOT EXISTS
            "IX_ImportRecords_Provider_SourceSessionId_Condition_StudyPhase_IsReturnToBaseline_BlockIndex_ContentHash"
            ON "ImportRecords"
            ("Provider", "SourceSessionId", "Condition", "StudyPhase",
             "IsReturnToBaseline", "BlockIndex", "ContentHash");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_ImportRecords_ContentHash"
            ON "ImportRecords" ("ContentHash");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_ImportRecords_LastImportedAtUtc"
            ON "ImportRecords" ("LastImportedAtUtc");
        """,
        """
        DROP INDEX IF EXISTS
            "IX_TrainingObservations_ConditionId_Phase";
        """,
        """
        CREATE INDEX IF NOT EXISTS
            "IX_TrainingObservations_Condition_StudyPhase"
            ON "TrainingObservations" ("Condition", "StudyPhase");
        """,
        """
        CREATE INDEX IF NOT EXISTS
            "IX_TrainingObservations_SessionId_BlockIndex"
            ON "TrainingObservations" ("SessionId", "BlockIndex");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_ProfileRevisions_GameId"
            ON "ProfileRevisions" ("GameId");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_ProfileRevisions_CreatedAtUtc"
            ON "ProfileRevisions" ("CreatedAtUtc");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_TransformationRuns_StartedAtUtc"
            ON "TransformationRuns" ("StartedAtUtc");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_GameFeedbackProfiles_GameId"
            ON "GameFeedbackProfiles" ("GameId");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_GameFeedbackProfiles_UpdatedAtUtc"
            ON "GameFeedbackProfiles" ("UpdatedAtUtc");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_GameFeedbackRuns_StartedAtUtc"
            ON "GameFeedbackRuns" ("StartedAtUtc");
        """,
        """
        CREATE INDEX IF NOT EXISTS "IX_GameFeedbackRuns_TransformationRunId"
            ON "GameFeedbackRuns" ("TransformationRunId");
        """
    ];

    private async Task<HashSet<string>> GetTableNamesAsync(
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master " +
            "WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private async Task<HashSet<string>> GetTableColumnsAsync(
        string table,
        CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM pragma_table_info($table);";

        var parameter = command.CreateParameter();
        parameter.ParameterName = "$table";
        parameter.Value = table;
        command.Parameters.Add(parameter);

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private async Task ExecuteIndexUpgradeAsync(
        string sql,
        CancellationToken cancellationToken)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
        }
        catch (SqliteException exception) when (
            exception.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
        {
            // An old database can contain duplicate provenance records from
            // before the identity was enforced. Keep the first record for each
            // identity, then create the unique index.
            await _db.Database.ExecuteSqlRawAsync(
                """
                DELETE FROM "ImportRecords"
                WHERE rowid NOT IN (
                    SELECT MIN(rowid) FROM "ImportRecords"
                    GROUP BY "Provider", "SourceSessionId", "Condition",
                             "StudyPhase", "IsReturnToBaseline", "BlockIndex",
                             "ContentHash"
                );
                """,
                cancellationToken);

            await _db.Database.ExecuteSqlRawAsync(sql, cancellationToken);
        }
    }

    public Task<TrainingStoreSaveResult> SaveObservationsAsync(
        IEnumerable<TrainingObservation> observations,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(observations);

        return RetryWriteAsync(
            () => SaveObservationsCoreAsync(
                observations,
                cancellationToken,
                progress),
            cancellationToken);
    }

    private async Task<TrainingStoreSaveResult> SaveObservationsCoreAsync(
        IEnumerable<TrainingObservation> observations,
        CancellationToken cancellationToken,
        IProgress<int>? progress)
    {
        var (accepted, rejections) = ValidateObservations(
            observations,
            cancellationToken,
            progress);
        var processedOffset = accepted.Count + rejections.Count;
        var saved = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                saved = await SaveObservationRowsAsync(
                        accepted,
                        token,
                        processedOffset,
                        progress)
                    .ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return new TrainingStoreSaveResult
        {
            SavedCount = saved,
            RejectedCount = rejections.Count,
            Rejections = rejections
        };
    }

    private (List<TrainingObservation> Accepted,
        List<RejectedObservation> Rejections) ValidateObservations(
        IEnumerable<TrainingObservation> observations,
        CancellationToken cancellationToken,
        IProgress<int>? progress)
    {
        var accepted = new List<TrainingObservation>();
        var rejections = new List<RejectedObservation>();
        var processed = 0;

        foreach (var observation in observations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var validation = _validator.Validate(observation);
            processed++;

            if (processed % 1000 == 0)
            {
                progress?.Report(processed);
            }

            if (validation.IsValid)
            {
                accepted.Add(observation);
            }
            else
            {
                rejections.Add(new RejectedObservation(observation, validation));
            }
        }

        return (accepted, rejections);
    }

    /// <summary>
    /// Writes the rows that passed validation inside the caller's transaction.
    /// Saving is idempotent for observations already in this database. The
    /// same file can be analysed with --save repeatedly (or a retry can run
    /// after an interrupted import) without doubling its statistical weight.
    /// Rows duplicated within one batch are retained: they are a producer's
    /// data, not a repeated save.
    /// </summary>
    private async Task<int> SaveObservationRowsAsync(
        List<TrainingObservation> accepted,
        CancellationToken cancellationToken,
        int processedOffset = 0,
        IProgress<int>? progress = null)
    {
        if (accepted.Count > 0)
        {
            var sessionIds = accepted
                .Select(x => x.SessionId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var existingKeys = new HashSet<string>(StringComparer.Ordinal);

            var existing = await _db.Observations
                .AsNoTracking()
                .Where(x => sessionIds.Contains(x.SessionId))
                .ToListAsync(cancellationToken);

            foreach (var entity in existing)
            {
                existingKeys.Add(BuildObservationKey(entity));
            }

            accepted = accepted
                .Where(x => !existingKeys.Contains(BuildObservationKey(x)))
                .ToList();
        }

        foreach (var group in accepted.GroupBy(
                     x => new { x.SessionId, x.GameId }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessionId = group.Key.SessionId;
            var gameId = group.Key.GameId;

            var session = await _db.Sessions.FindAsync(
                [sessionId, gameId],
                cancellationToken);

            var first = group.Min(x => x.TimestampUtc);
            var last = group.Max(x => x.TimestampUtc);

            if (session is null)
            {
                session = new TrainingSessionEntity
                {
                    SessionId = sessionId,
                    GameId = gameId,
                    ScenarioId = group.First().ScenarioId,
                    ParticipantId = group.First().ParticipantId,
                    StudyId = group.First().StudyId,
                    GainWindowMilliseconds = group.First().GainWindowMilliseconds,
                    FirstObservationUtc = first,
                    LastObservationUtc = last,
                    ObservationCount = group.Count()
                };

                _db.Sessions.Add(session);
            }
            else
            {
                session.ParticipantId ??= group.First().ParticipantId;
                session.StudyId ??= group.First().StudyId;
                session.GainWindowMilliseconds ??=
                    group.First().GainWindowMilliseconds;

                session.FirstObservationUtc =
                    first < session.FirstObservationUtc
                        ? first
                        : session.FirstObservationUtc;

                session.LastObservationUtc =
                    last > session.LastObservationUtc
                        ? last
                        : session.LastObservationUtc;

                session.ObservationCount += group.Count();
            }

            var inGroup = 0;
            foreach (var observation in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++inGroup % 1000 == 0)
                {
                    progress?.Report(processedOffset + inGroup);
                }
                _db.Observations.Add(new TrainingObservationEntity
                {
                    SessionId = observation.SessionId,
                    GameId = observation.GameId,
                    ScenarioId = observation.ScenarioId,
                    ParticipantId = observation.ParticipantId,
                    TimestampUtc = observation.TimestampUtc,
                    DirectionDegrees = observation.DirectionDegrees,
                    SpeedPixelsPerSecond = observation.SpeedPixelsPerSecond,
                    SignedErrorRatio = observation.SignedErrorRatio,
                    AcquisitionTimeMs = observation.AcquisitionTimeMs,
                    Hit = observation.Hit,
                    MovementKind = observation.MovementKind,
                    Condition = observation.Condition,
                    StudyPhase = observation.StudyPhase,
                    IsReturnToBaseline = observation.IsReturnToBaseline,
                    IsWarmUp = observation.IsWarmUp,
                    BlockIndex = observation.BlockIndex,
                    TrialIndex = observation.TrialIndex,
                    AppliedGainsJson = observation.AppliedGains is null
                        ? null
                        : LabGainSetJson.Serialize(observation.AppliedGains),
                    GainsHash = observation.GainsHash,
                    RandomSeed = observation.RandomSeed,
                    LatinSquareRow = observation.LatinSquareRow,
                    StudyId = observation.StudyId,
                    GainWindowMilliseconds = observation.GainWindowMilliseconds,
                    ExclusionReason = observation.ExclusionReason,
                    TargetDistancePixels = observation.TargetDistancePixels,
                    TargetDiameterPixels = observation.TargetDiameterPixels
                });
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        return accepted.Count;
    }

    /// <summary>
    /// Writes an import's observations and its provenance record in one
    /// transaction. Either both persist or neither does, so a failed record
    /// cannot leave rows that the next import would write again.
    /// </summary>
    public Task<TrainingStoreSaveResult> SaveImportAsync(
        IEnumerable<TrainingObservation> observations,
        ImportRecord record,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(observations);
        ArgumentNullException.ThrowIfNull(record);

        return RetryWriteAsync(
            () => SaveImportCoreAsync(
                observations,
                record,
                cancellationToken,
                progress),
            cancellationToken);
    }

    private async Task<TrainingStoreSaveResult> SaveImportCoreAsync(
        IEnumerable<TrainingObservation> observations,
        ImportRecord record,
        CancellationToken cancellationToken,
        IProgress<int>? progress)
    {
        var (accepted, rejections) = ValidateObservations(
            observations,
            cancellationToken,
            progress);
        var processedOffset = accepted.Count + rejections.Count;
        var saved = 0;

        // A document whose rows were all already present is still a distinct
        // document by content hash; record that it was seen rather than
        // reporting a validation failure. Only a document with no valid rows at
        // all is refused provenance.
        var allRejected = accepted.Count == 0 && rejections.Count > 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                saved = await SaveObservationRowsAsync(
                        accepted,
                        token,
                        processedOffset,
                        progress)
                    .ConfigureAwait(false);

                if (!allRejected)
                {
                    await AddImportRecordEntityAsync(
                        record with { ObservationCount = saved },
                        token).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);

        return new TrainingStoreSaveResult
        {
            SavedCount = saved,
            RejectedCount = rejections.Count,
            Rejections = rejections
        };
    }

    /// <summary>
    /// Tags every stored row of a session for exclusion. No schema change is
    /// needed: the existing observation column is the same tag the capture and
    /// export paths already use. Returns the number of rows tagged.
    /// </summary>
    public Task<int> ExcludeSessionAsync(
        string sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                "An exclusion reason is required.",
                nameof(reason));
        }

        var trimmed = reason.Trim();

        return RetryWriteAsync(
            () => ExcludeSessionCoreAsync(sessionId, trimmed, cancellationToken),
            cancellationToken);
    }

    private async Task<int> ExcludeSessionCoreAsync(
        string sessionId,
        string trimmed,
        CancellationToken cancellationToken)
    {
        var count = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                var rows = await _db.Observations
                    .Where(x => x.SessionId == sessionId)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                foreach (var row in rows)
                {
                    row.ExclusionReason = trimmed;
                }

                count = rows.Count;

                if (count > 0)
                {
                    await _db.SaveChangesAsync(token).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);

        return count;
    }

    /// <summary>
    /// Clears the exclusion tag on every row of a session. Because exclusion is
    /// only a tag on retained rows, undo is lossless and atomic.
    /// </summary>
    public Task<int> UndoSessionExclusionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        return RetryWriteAsync(
            () => UndoSessionExclusionCoreAsync(sessionId, cancellationToken),
            cancellationToken);
    }

    private async Task<int> UndoSessionExclusionCoreAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        var updated = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                updated = await _db.Observations
                    .Where(x => x.SessionId == sessionId &&
                                x.ExclusionReason != null)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(
                            x => x.ExclusionReason,
                            (string?)null),
                        token)
                    .ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return updated;
    }

    /// <summary>
    /// Tags every row in every listed session in one transaction. Returns the
    /// number of rows tagged; either all sessions are tagged or none is.
    /// </summary>
    public Task<int> ExcludeSessionsAsync(
        IEnumerable<string> sessionIds,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                "An exclusion reason is required.",
                nameof(reason));
        }

        var ids = sessionIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (ids.Count == 0)
        {
            return Task.FromResult(0);
        }

        var trimmed = reason.Trim();

        return RetryWriteAsync(
            () => ExcludeSessionsCoreAsync(ids, trimmed, cancellationToken),
            cancellationToken);
    }

    private async Task<int> ExcludeSessionsCoreAsync(
        List<string> ids,
        string trimmed,
        CancellationToken cancellationToken)
    {
        var updated = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                updated = await _db.Observations
                    .Where(x => ids.Contains(x.SessionId))
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(
                            x => x.ExclusionReason,
                            trimmed),
                        token)
                    .ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return updated;
    }

    /// <summary>Counts stored and excluded rows for one import block.</summary>
    public async Task<SessionBlockCounts> GetImportBlockCountsAsync(
        ImportRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var query = _db.Observations
            .AsNoTracking()
            .Where(x => x.SessionId == record.SourceSessionId &&
                        x.Condition == record.Condition &&
                        x.StudyPhase == record.StudyPhase &&
                        x.IsReturnToBaseline == record.IsReturnToBaseline &&
                        x.BlockIndex == record.BlockIndex);

        var stored = await query.CountAsync(cancellationToken);
        var excluded = await query.CountAsync(
            x => x.ExclusionReason != null && x.ExclusionReason != string.Empty,
            cancellationToken);

        return new SessionBlockCounts
        {
            StoredCount = stored,
            ExcludedCount = excluded
        };
    }

    /// <summary>
    /// Deletes the observations belonging to one import record and the record
    /// itself in one transaction. Session summaries are recalculated from the
    /// rows that remain, and empty sessions are removed.
    /// </summary>
    public Task<TrainingStoreDeletionResult> DeleteImportAsync(
        string importId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importId);

        return RetryWriteAsync(
            () => DeleteImportCoreAsync(importId, cancellationToken),
            cancellationToken);
    }

    private async Task<TrainingStoreDeletionResult> DeleteImportCoreAsync(
        string importId,
        CancellationToken cancellationToken)
    {
        var result = new TrainingStoreDeletionResult();

        await WriteWithRevisionAsync(
            async token =>
            {
                var record = await _db.ImportRecords
                    .FirstOrDefaultAsync(x => x.Id == importId, token)
                    .ConfigureAwait(false);

                if (record is null)
                {
                    result = new TrainingStoreDeletionResult();
                    return;
                }

                var rows = await _db.Observations
                    .Where(x => x.SessionId == record.SourceSessionId &&
                                x.Condition == record.Condition &&
                                x.StudyPhase == record.StudyPhase &&
                                x.IsReturnToBaseline == record.IsReturnToBaseline &&
                                x.BlockIndex == record.BlockIndex)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                var affectedSessions = rows
                    .Select(x => new { x.SessionId, x.GameId })
                    .Distinct()
                    .ToList();

                _db.Observations.RemoveRange(rows);
                _db.ImportRecords.Remove(record);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);

                var sessionsDeleted = 0;

                foreach (var key in affectedSessions)
                {
                    var session = await _db.Sessions.FindAsync(
                        [key.SessionId, key.GameId],
                        token).ConfigureAwait(false);

                    if (session is null)
                    {
                        continue;
                    }

                    var remaining = await _db.Observations
                        .Where(x => x.SessionId == key.SessionId &&
                                    x.GameId == key.GameId)
                        .Select(x => x.TimestampUtc)
                        .ToListAsync(token)
                        .ConfigureAwait(false);

                    if (remaining.Count == 0)
                    {
                        _db.Sessions.Remove(session);
                        sessionsDeleted++;
                    }
                    else
                    {
                        session.ObservationCount = remaining.Count;
                        session.FirstObservationUtc = remaining.Min();
                        session.LastObservationUtc = remaining.Max();
                    }
                }

                await _db.SaveChangesAsync(token).ConfigureAwait(false);

                result = new TrainingStoreDeletionResult
                {
                    SessionsDeleted = sessionsDeleted,
                    ObservationsDeleted = rows.Count,
                    ImportRecordsDeleted = 1
                };
            },
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Deletes a session and all its rows across games in one transaction.
    /// Provenance records whose source session id matches are removed too, so
    /// re-importing the old document is possible if the user wants it back.
    /// </summary>
    public Task<TrainingStoreDeletionResult> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        return RetryWriteAsync(
            () => DeleteSessionCoreAsync(sessionId, cancellationToken),
            cancellationToken);
    }

    private async Task<TrainingStoreDeletionResult> DeleteSessionCoreAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        var result = new TrainingStoreDeletionResult();

        await WriteWithRevisionAsync(
            async token =>
            {
                var rows = await _db.Observations
                    .Where(x => x.SessionId == sessionId)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                var sessions = await _db.Sessions
                    .Where(x => x.SessionId == sessionId)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                var imports = await _db.ImportRecords
                    .Where(x => x.SourceSessionId == sessionId)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                _db.Observations.RemoveRange(rows);
                _db.Sessions.RemoveRange(sessions);
                _db.ImportRecords.RemoveRange(imports);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);

                result = new TrainingStoreDeletionResult
                {
                    SessionsDeleted = sessions.Count,
                    ObservationsDeleted = rows.Count,
                    ImportRecordsDeleted = imports.Count
                };
            },
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Rows whose session's last observation is strictly before the cutoff.
    /// Used to build an archive before the same rows are deleted.
    /// </summary>
    public async Task<IReadOnlyList<TrainingObservation>> LoadObservationsForSessionsAsync(
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);

        if (sessionIds.Count == 0)
        {
            return [];
        }

        var ids = sessionIds.ToList();

        var query = _db.Observations
            .AsNoTracking()
            .Where(x => ids.Contains(x.SessionId));

        return (await query
                .OrderBy(x => x.TimestampUtc)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken))
            .Select(ToDomain)
            .ToList();
    }

    /// <summary>Deletes the named sessions and their rows atomically.</summary>
    public Task<TrainingStoreDeletionResult> DeleteSessionsAsync(
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);

        var ids = sessionIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (ids.Count == 0)
        {
            return Task.FromResult(new TrainingStoreDeletionResult());
        }

        return RetryWriteAsync(
            () => DeleteSessionsCoreAsync(ids, cancellationToken),
            cancellationToken);
    }

    private async Task<TrainingStoreDeletionResult> DeleteSessionsCoreAsync(
        List<string> ids,
        CancellationToken cancellationToken)
    {
        var result = new TrainingStoreDeletionResult();

        await WriteWithRevisionAsync(
            async token =>
            {
                var rows = await _db.Observations
                    .Where(x => ids.Contains(x.SessionId))
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                var sessions = await _db.Sessions
                    .Where(x => ids.Contains(x.SessionId))
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                var imports = await _db.ImportRecords
                    .Where(x => ids.Contains(x.SourceSessionId))
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                _db.Observations.RemoveRange(rows);
                _db.Sessions.RemoveRange(sessions);
                _db.ImportRecords.RemoveRange(imports);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);

                result = new TrainingStoreDeletionResult
                {
                    SessionsDeleted = sessions.Count,
                    ObservationsDeleted = rows.Count,
                    ImportRecordsDeleted = imports.Count
                };
            },
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    public async Task<IReadOnlyList<TrainingObservation>> LoadObservationsAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Observations.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(gameId))
        {
            query = query.Where(x => x.GameId == gameId);
        }

        var entities = await query
            .OrderBy(x => x.TimestampUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return entities.Select(ToDomain).ToList();
    }

    private static TrainingObservation ToDomain(TrainingObservationEntity x)
    {
        return new TrainingObservation
        {
            SessionId = x.SessionId,
            GameId = x.GameId,
            ScenarioId = x.ScenarioId,
            ParticipantId = x.ParticipantId,
            TimestampUtc = x.TimestampUtc,
            DirectionDegrees = x.DirectionDegrees,
            SpeedPixelsPerSecond = x.SpeedPixelsPerSecond,
            SignedErrorRatio = x.SignedErrorRatio,
            AcquisitionTimeMs = x.AcquisitionTimeMs,
            Hit = x.Hit,
            MovementKind = x.MovementKind,
            Condition = x.Condition,
            StudyPhase = x.StudyPhase,
            IsReturnToBaseline = x.IsReturnToBaseline,
            IsWarmUp = x.IsWarmUp,
            BlockIndex = x.BlockIndex,
            TrialIndex = x.TrialIndex,
            AppliedGains = LabGainSetJson.TryDeserialize(x.AppliedGainsJson),
            GainsHash = x.GainsHash,
            RandomSeed = x.RandomSeed,
            LatinSquareRow = x.LatinSquareRow,
            StudyId = x.StudyId,
            GainWindowMilliseconds = x.GainWindowMilliseconds,
            ExclusionReason = x.ExclusionReason,
            TargetDistancePixels = x.TargetDistancePixels,
            TargetDiameterPixels = x.TargetDiameterPixels
        };
    }

    private static string BuildObservationKey(TrainingObservation x)
    {
        return BuildObservationKey(
            x.SessionId,
            x.GameId,
            x.ScenarioId,
            x.ParticipantId,
            x.TimestampUtc.Ticks,
            x.DirectionDegrees,
            x.SpeedPixelsPerSecond,
            x.SignedErrorRatio,
            x.AcquisitionTimeMs,
            x.Hit,
            x.MovementKind,
            x.Condition,
            x.StudyPhase,
            x.IsReturnToBaseline,
            x.IsWarmUp,
            x.BlockIndex,
            x.TrialIndex,
            x.AppliedGains is null
                ? null
                : LabGainSetJson.Serialize(x.AppliedGains),
            x.GainsHash,
            x.RandomSeed,
            x.LatinSquareRow,
            x.StudyId,
            x.GainWindowMilliseconds,
            x.ExclusionReason,
            x.TargetDistancePixels,
            x.TargetDiameterPixels);
    }

    private static string BuildObservationKey(TrainingObservationEntity x)
    {
        return BuildObservationKey(
            x.SessionId,
            x.GameId,
            x.ScenarioId,
            x.ParticipantId,
            x.TimestampUtc.Ticks,
            x.DirectionDegrees,
            x.SpeedPixelsPerSecond,
            x.SignedErrorRatio,
            x.AcquisitionTimeMs,
            x.Hit,
            x.MovementKind,
            x.Condition,
            x.StudyPhase,
            x.IsReturnToBaseline,
            x.IsWarmUp,
            x.BlockIndex,
            x.TrialIndex,
            x.AppliedGainsJson,
            x.GainsHash,
            x.RandomSeed,
            x.LatinSquareRow,
            x.StudyId,
            x.GainWindowMilliseconds,
            x.ExclusionReason,
            x.TargetDistancePixels,
            x.TargetDiameterPixels);
    }

    private static string BuildObservationKey(
        string sessionId,
        string gameId,
        string scenarioId,
        string? participantId,
        long timestampTicks,
        double directionDegrees,
        double speedPixelsPerSecond,
        double signedErrorRatio,
        double acquisitionTimeMs,
        bool hit,
        MovementKind movementKind,
        StudyCondition condition,
        StudyPhase studyPhase,
        bool isReturnToBaseline,
        bool isWarmUp,
        int blockIndex,
        int trialIndex,
        string? appliedGainsJson,
        string? gainsHash,
        long? randomSeed,
        int? latinSquareRow,
        string? studyId,
        double? gainWindowMilliseconds,
        string? exclusionReason,
        double? targetDistancePixels,
        double? targetDiameterPixels)
    {
        static string Number(double value) =>
            value.ToString("R", CultureInfo.InvariantCulture);

        static string NumberOrEmpty(double? value) =>
            value is null ? "" : Number(value.Value);

        return string.Join(
            '\u001f',
            sessionId,
            gameId,
            scenarioId,
            participantId ?? "",
            timestampTicks.ToString(CultureInfo.InvariantCulture),
            Number(directionDegrees),
            Number(speedPixelsPerSecond),
            Number(signedErrorRatio),
            Number(acquisitionTimeMs),
            hit ? "1" : "0",
            ((int)movementKind).ToString(CultureInfo.InvariantCulture),
            ((int)condition).ToString(CultureInfo.InvariantCulture),
            ((int)studyPhase).ToString(CultureInfo.InvariantCulture),
            isReturnToBaseline ? "1" : "0",
            isWarmUp ? "1" : "0",
            blockIndex.ToString(CultureInfo.InvariantCulture),
            trialIndex.ToString(CultureInfo.InvariantCulture),
            appliedGainsJson ?? "",
            gainsHash ?? "",
            randomSeed?.ToString(CultureInfo.InvariantCulture) ?? "",
            latinSquareRow?.ToString(CultureInfo.InvariantCulture) ?? "",
            studyId ?? "",
            NumberOrEmpty(gainWindowMilliseconds),
            exclusionReason ?? "",
            NumberOrEmpty(targetDistancePixels),
            NumberOrEmpty(targetDiameterPixels));
    }

    /// <summary>
    /// Session ids stored for one participant, grouped with their observation
    /// counts. Rows tagged for exclusion are retained but do not count as
    /// usable data; a redo is allowed only when every row is tagged.
    /// </summary>
    public async Task<IReadOnlyList<SessionAttemptSummary>>
        GetSessionAttemptsAsync(
            string participantId,
            CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        return await _db.Observations
            .AsNoTracking()
            .Where(x => x.ParticipantId == participantId)
            .GroupBy(x => x.SessionId)
            .Select(group => new SessionAttemptSummary(
                group.Key,
                group.Count(),
                group.Count(x => x.ExclusionReason == null ||
                                 x.ExclusionReason == string.Empty),
                group.Max(x => x.TimestampUtc)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        return await LoadSessionSummariesAsync(
            _db.Sessions.AsNoTracking(),
            cancellationToken);
    }

    public async Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        string? gameId,
        string? scenarioId,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Sessions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(gameId))
        {
            query = query.Where(x => x.GameId == gameId);
        }

        if (!string.IsNullOrWhiteSpace(scenarioId))
        {
            query = query.Where(x => x.ScenarioId == scenarioId);
        }

        return await LoadSessionSummariesAsync(query, cancellationToken);
    }

    /// <summary>
    /// Builds history rows and fills the exclusion counts the Sessions table
    /// does not store. Counts are keyed by the same (SessionId, GameId) pair as
    /// the session row; a session with every row tagged is fully excluded.
    /// </summary>
    private async Task<IReadOnlyList<TrainingSessionSummary>>
        LoadSessionSummariesAsync(
            IQueryable<TrainingSessionEntity> query,
            CancellationToken cancellationToken)
    {
        var sessions = await query
            .OrderByDescending(x => x.LastObservationUtc)
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return [];
        }

        var sessionIds = sessions
            .Select(x => x.SessionId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var excluded = await _db.Observations
            .AsNoTracking()
            .Where(x => sessionIds.Contains(x.SessionId))
            .GroupBy(x => new { x.SessionId, x.GameId })
            .Select(group => new
            {
                group.Key.SessionId,
                group.Key.GameId,
                Count = group.Count(x => x.ExclusionReason != null &&
                                        x.ExclusionReason != string.Empty)
            })
            .ToListAsync(cancellationToken);

        var excludedBySession = excluded.ToDictionary(
            x => (x.SessionId, x.GameId),
            x => x.Count);

        return sessions
            .Select(x => new TrainingSessionSummary
            {
                SessionId = x.SessionId,
                GameId = x.GameId,
                ScenarioId = x.ScenarioId,
                ParticipantId = x.ParticipantId,
                StudyId = x.StudyId,
                GainWindowMilliseconds = x.GainWindowMilliseconds,
                FirstObservationUtc = x.FirstObservationUtc,
                LastObservationUtc = x.LastObservationUtc,
                ObservationCount = x.ObservationCount,
                ExcludedObservationCount = excludedBySession
                    .GetValueOrDefault((x.SessionId, x.GameId))
            })
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetGameIdsAsync(
        CancellationToken cancellationToken = default)
    {
        return await _db.Sessions
            .AsNoTracking()
            .Select(x => x.GameId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Games with at least one observation that is not tagged for exclusion.
    /// This is the same set the optimization and analysis pages need, read
    /// with one distinct query instead of materializing every observation.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetIncludedGameIdsAsync(
        CancellationToken cancellationToken = default)
    {
        return await _db.Observations
            .AsNoTracking()
            .Where(x => x.ExclusionReason == null ||
                        x.ExclusionReason.Trim() == string.Empty)
            .Select(x => x.GameId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Computes the scored per-session progress values in SQLite. The service
    /// maps these rows to <c>SessionProgressPoint</c>; sessions whose id is
    /// reused across games or scenarios fall back to the in-memory analyzer so
    /// its grouping rule is preserved.
    /// </summary>
    public async Task<IReadOnlyList<ProgressSessionAggregate>>
        GetProgressSessionAggregatesAsync(
            string? gameId = null,
            string? scenarioId = null,
            CancellationToken cancellationToken = default)
    {
        var query = _db.Observations
            .AsNoTracking()
            .Where(x => x.Condition == StudyCondition.A &&
                        x.StudyPhase == StudyPhase.Calibration)
            .Where(x => !x.IsWarmUp)
            .Where(x => x.ExclusionReason == null ||
                        x.ExclusionReason.Trim() == string.Empty);

        if (!string.IsNullOrWhiteSpace(gameId))
        {
            query = query.Where(x => x.GameId == gameId);
        }

        if (scenarioId is not null)
        {
            query = query.Where(x => x.ScenarioId == scenarioId);
        }

        return await query
            .GroupBy(x => new { x.SessionId, x.GameId, x.ScenarioId })
            .Select(group => new ProgressSessionAggregate(
                group.Key.SessionId,
                group.Key.GameId,
                group.Key.ScenarioId,
                group.Min(x => x.TimestampUtc),
                group.Max(x => x.TimestampUtc),
                group.Count(),
                group.Count(x => x.Hit),
                group.Average(x => Math.Abs(x.SignedErrorRatio)),
                group.Average(x => x.AcquisitionTimeMs)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetScenarioIdsAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Sessions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(gameId))
        {
            query = query.Where(x => x.GameId == gameId);
        }

        return await query
            .Select(x => x.ScenarioId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);
    }

    public async Task<TrainingDataCounts> GetDataCountsAsync(
        CancellationToken cancellationToken = default)
    {
        var sessionCount = await _db.Sessions.CountAsync(cancellationToken);

        // Excluded rows stay stored for the record but do not contribute to
        // usable training data, matching the dashboard summary's total.
        var observationCount = await _db.Observations
            .CountAsync(
                x => x.ExclusionReason == null || x.ExclusionReason == string.Empty,
                cancellationToken);
        var gameCount = await _db.Sessions
            .Select(x => x.GameId)
            .Distinct()
            .CountAsync(cancellationToken);
        var pendingCount = await _db.Recommendations
            .CountAsync(
                x => x.Status == RecommendationStatus.Pending,
                cancellationToken);
        var approvedProfileCount = await _db.ApprovedProfiles
            .Select(x => x.GameId)
            .Distinct()
            .CountAsync(cancellationToken);

        DateTime? lastObservation = await _db.Observations
            .OrderByDescending(x => x.TimestampUtc)
            .Select(x => (DateTime?)x.TimestampUtc)
            .FirstOrDefaultAsync(cancellationToken);

        return new TrainingDataCounts
        {
            SessionCount = sessionCount,
            ObservationCount = observationCount,
            GameCount = gameCount,
            PendingRecommendationCount = pendingCount,
            ApprovedProfileCount = approvedProfileCount,
            LastObservationUtc = lastObservation
        };
    }

    public Task SaveRecommendationAsync(
        StoredRecommendation recommendation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recommendation);

        return RetryWriteAsync(
            () => SaveRecommendationCoreAsync(recommendation, cancellationToken),
            cancellationToken);
    }

    private async Task SaveRecommendationCoreAsync(
        StoredRecommendation recommendation,
        CancellationToken cancellationToken)
    {
        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = new RecommendationEntity
                {
                    Id = recommendation.Id,
                    GameId = recommendation.Recommendation.GameId,
                    Status = recommendation.Status,
                    IsActionable = recommendation.Recommendation.IsActionable,
                    RequiresApproval = recommendation.Recommendation.RequiresApproval,
                    Confidence = recommendation.Recommendation.Confidence,
                    Reason = recommendation.Recommendation.Reason,
                    EvidenceJson = recommendation.Recommendation.Evidence is { } evidence
                        ? JsonSerializer.Serialize(evidence, EvidenceJsonOptions)
                        : null,
                    ProposedProfileJson =
                        ProfileJson.Serialize(
                            recommendation.Recommendation.ProposedProfile),
                    CreatedAtUtc = recommendation.Recommendation.CreatedAtUtc,
                    StoredAtUtc = recommendation.StoredAtUtc,
                    DecidedAtUtc = recommendation.DecidedAtUtc,
                    DecisionNote = recommendation.DecisionNote
                };

                _db.Recommendations.Add(entity);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredRecommendation>> GetRecommendationsAsync(
        RecommendationStatus? status = null,
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Recommendations.AsNoTracking();

        if (status is not null)
        {
            query = query.Where(x => x.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(gameId))
        {
            query = query.Where(x => x.GameId == gameId);
        }

        var entities = await query
            .OrderByDescending(x => x.StoredAtUtc)
            .ToListAsync(cancellationToken);

        return entities.Select(ToDomain).ToList();
    }

    public async Task<StoredRecommendation?> GetRecommendationAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entity = await _db.Recommendations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public Task<StoredRecommendation?> UpdateRecommendationStatusAsync(
        string id,
        RecommendationStatus status,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RetryWriteAsync(
            () => UpdateRecommendationStatusCoreAsync(
                id,
                status,
                note,
                cancellationToken),
            cancellationToken);
    }

    private async Task<StoredRecommendation?> UpdateRecommendationStatusCoreAsync(
        string id,
        RecommendationStatus status,
        string? note,
        CancellationToken cancellationToken)
    {
        StoredRecommendation? updated = null;

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.Recommendations
                    .FirstOrDefaultAsync(x => x.Id == id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    return;
                }

                entity.Status = status;
                entity.DecidedAtUtc = DateTime.UtcNow;
                entity.DecisionNote = note;

                await _db.SaveChangesAsync(token).ConfigureAwait(false);

                updated = ToDomain(entity);
            },
            cancellationToken).ConfigureAwait(false);

        return updated;
    }

    public Task SaveApprovedProfileAsync(
        ApprovedProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return RetryWriteAsync(
            () => SaveApprovedProfileCoreAsync(profile, cancellationToken),
            cancellationToken);
    }

    private async Task SaveApprovedProfileCoreAsync(
        ApprovedProfile profile,
        CancellationToken cancellationToken)
    {
        await WriteWithRevisionAsync(
            async token =>
            {
                // A new approved profile replaces the previous one for this
                // game. Keep the replaced copy first, so a bad tweak can be
                // reverted. This is the only write path to ApprovedProfiles,
                // so no caller can skip the snapshot.
                var previous = await _db.ApprovedProfiles
                    .AsNoTracking()
                    .Where(x => x.GameId == profile.GameId)
                    .OrderByDescending(x => x.ApprovedAtUtc)
                    .FirstOrDefaultAsync(token)
                    .ConfigureAwait(false);

                if (previous is not null)
                {
                    _db.ProfileRevisions.Add(new ProfileRevisionEntity
                    {
                        Id = $"rev_{Guid.NewGuid():N}",
                        GameId = previous.GameId,
                        ProfileJson = previous.ProfileJson,
                        SourceProfileId = previous.Id,
                        RecommendationId = previous.RecommendationId,
                        CreatedAtUtc = DateTime.UtcNow,
                        Actor = previous.ApprovedBy,
                        Reason = ProfileRevisionReasons.Superseded,
                        IsManuallyEdited = previous.IsManuallyEdited,
                        GainBasis = previous.GainBasis
                    });
                }

                _db.ApprovedProfiles.Add(new ApprovedProfileEntity
                {
                    Id = profile.Id,
                    GameId = profile.GameId,
                    RecommendationId = profile.RecommendationId,
                    ProfileJson = ProfileJson.Serialize(profile.Profile),
                    ApprovedBy = profile.ApprovedBy,
                    ApprovedAtUtc = profile.ApprovedAtUtc,
                    IsManuallyEdited = profile.IsManuallyEdited,
                    GainBasis = profile.GainBasis
                });

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ApprovedProfile>> GetApprovedProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        var entities = await _db.ApprovedProfiles
            .AsNoTracking()
            .OrderByDescending(x => x.ApprovedAtUtc)
            .ToListAsync(cancellationToken);

        return entities.Select(ToDomain).ToList();
    }

    public async Task<IReadOnlyList<ProfileRevision>> GetProfileRevisionsAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        var entities = await _db.ProfileRevisions
            .AsNoTracking()
            .Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return entities.Select(ToDomain).ToList();
    }

    public async Task<ProfileRevision?> GetProfileRevisionAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entity = await _db.ProfileRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public async Task<ApprovedProfile?> GetApprovedProfileAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        var entity = await _db.ApprovedProfiles
            .AsNoTracking()
            .Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.ApprovedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public async Task<ImportRecord?> FindImportRecordAsync(
        string provider,
        string sourceSessionId,
        string contentHash,
        ImportBlock block,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);

        var entity = await _db.ImportRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Provider == provider &&
                     x.SourceSessionId == sourceSessionId &&
                     x.ContentHash == contentHash &&
                     x.Condition == block.Condition &&
                     x.StudyPhase == block.StudyPhase &&
                     x.IsReturnToBaseline == block.IsReturnToBaseline &&
                     x.BlockIndex == block.BlockIndex,
                cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public async Task<ImportRecord?> FindImportRecordByHashAsync(
        string contentHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);

        var entity = await _db.ImportRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.ContentHash == contentHash,
                cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public async Task<ImportRecord?> FindImportRecordBySessionAsync(
        string provider,
        string sourceSessionId,
        ImportBlock block,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSessionId);

        var entity = await _db.ImportRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Provider == provider &&
                     x.SourceSessionId == sourceSessionId &&
                     x.Condition == block.Condition &&
                     x.StudyPhase == block.StudyPhase &&
                     x.IsReturnToBaseline == block.IsReturnToBaseline &&
                     x.BlockIndex == block.BlockIndex,
                cancellationToken);

        return entity is null ? null : ToDomain(entity);
    }

    public Task<ImportRecord> AddImportRecordAsync(
        ImportRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        return RetryWriteAsync(
            () => AddImportRecordCoreAsync(record, cancellationToken),
            cancellationToken);
    }

    private async Task<ImportRecord> AddImportRecordCoreAsync(
        ImportRecord record,
        CancellationToken cancellationToken)
    {
        await WriteWithRevisionAsync(
            token => AddImportRecordEntityAsync(record, token),
            cancellationToken).ConfigureAwait(false);

        return record;
    }

    private async Task AddImportRecordEntityAsync(
        ImportRecord record,
        CancellationToken cancellationToken)
    {
        var entity = new ImportRecordEntity
        {
            Id = record.Id,
            Provider = record.Provider,
            SourceSessionId = record.SourceSessionId,
            Condition = record.Condition,
            StudyPhase = record.StudyPhase,
            IsReturnToBaseline = record.IsReturnToBaseline,
            BlockIndex = record.BlockIndex,
            StudyId = record.StudyId,
            GainWindowMilliseconds = record.GainWindowMilliseconds,
            ContentHash = record.ContentHash,
            CaptureMethod = record.CaptureMethod,
            ObservationCount = record.ObservationCount,
            FirstImportedAtUtc = record.FirstImportedAtUtc,
            LastImportedAtUtc = record.LastImportedAtUtc,
            ImportCount = record.ImportCount
        };

        _db.ImportRecords.Add(entity);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records another attempt at content that was already imported. Only the
    /// attempt metadata changes; no observation is written.
    /// </summary>
    public Task<ImportRecord?> TouchImportRecordAsync(
        string id,
        DateTime attemptedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RetryWriteAsync(
            () => TouchImportRecordCoreAsync(id, attemptedAtUtc, cancellationToken),
            cancellationToken);
    }

    private async Task<ImportRecord?> TouchImportRecordCoreAsync(
        string id,
        DateTime attemptedAtUtc,
        CancellationToken cancellationToken)
    {
        ImportRecord? touched = null;

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.ImportRecords
                    .FirstOrDefaultAsync(x => x.Id == id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    return;
                }

                entity.LastImportedAtUtc = attemptedAtUtc;
                entity.ImportCount += 1;

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
                touched = ToDomain(entity);
            },
            cancellationToken).ConfigureAwait(false);

        return touched;
    }

    public async Task<IReadOnlyList<ImportRecord>> GetImportRecordsAsync(
        string? provider = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.ImportRecords.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(provider))
        {
            query = query.Where(x => x.Provider == provider);
        }

        var entities = await query
            .OrderByDescending(x => x.LastImportedAtUtc)
            .ToListAsync(cancellationToken);

        return entities.Select(ToDomain).ToList();
    }

    /// <summary>
    /// Stores one opted-in transformation-run summary. Saving the same opaque
    /// id again replaces the payload, so a finalization retry stays idempotent.
    /// The write only touches the dedicated TransformationRuns table.
    /// </summary>
    public Task SaveTransformationRunSummaryAsync(
        TransformationRunSummary summary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);

        TransformationRunSummaryValidator.Validate(summary);

        return RetryWriteAsync(
            () => SaveTransformationRunSummaryCoreAsync(
                summary,
                cancellationToken),
            cancellationToken);
    }

    private async Task SaveTransformationRunSummaryCoreAsync(
        TransformationRunSummary summary,
        CancellationToken cancellationToken)
    {
        var json = TransformationRunSummaryJson.Serialize(summary);

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.TransformationRuns
                    .FirstOrDefaultAsync(x => x.Id == summary.Id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    entity = new TransformationRunEntity { Id = summary.Id };
                    _db.TransformationRuns.Add(entity);
                }

                entity.StartedAtUtc = summary.StartedAtUtc;
                entity.EndedAtUtc = summary.EndedAtUtc;
                entity.Status = (int)summary.Status;
                entity.ApplicationBoundary = summary.ApplicationBoundary;
                entity.SchemaVersion = summary.SchemaVersion;
                entity.SummaryJson = json;

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TransformationRunSummary>>
        GetTransformationRunSummariesAsync(
            CancellationToken cancellationToken = default)
    {
        var entities = await _db.TransformationRuns
            .AsNoTracking()
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToDomain)
            .ToList();
    }

    public async Task<TransformationRunSummary?> GetTransformationRunSummaryAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entity = await _db.TransformationRuns
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return entity is null ? null : ToDomain(entity);
    }

    public Task<bool> DeleteTransformationRunSummaryAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RetryWriteAsync(
            () => DeleteTransformationRunSummaryCoreAsync(id, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> DeleteTransformationRunSummaryCoreAsync(
        string id,
        CancellationToken cancellationToken)
    {
        var deleted = false;

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.TransformationRuns
                    .FirstOrDefaultAsync(x => x.Id == id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    return;
                }

                _db.TransformationRuns.Remove(entity);

                // A linked inferred-feedback row goes in the same transaction,
                // so a deleted summary never leaves a hidden feedback record.
                var linked = await _db.GameFeedbackRuns
                    .Where(x => x.TransformationRunId == id)
                    .ToListAsync(token)
                    .ConfigureAwait(false);

                if (linked.Count > 0)
                {
                    _db.GameFeedbackRuns.RemoveRange(linked);
                }

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
                deleted = true;
            },
            cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    /// <summary>Deletes every stored transformation-run summary.</summary>
    public Task<int> ClearTransformationRunSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        return RetryWriteAsync(
            () => ClearTransformationRunSummariesCoreAsync(cancellationToken),
            cancellationToken);
    }

    private async Task<int> ClearTransformationRunSummariesCoreAsync(
        CancellationToken cancellationToken)
    {
        var deleted = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                await _db.GameFeedbackRuns
                    .Where(x => x.TransformationRunId != null)
                    .ExecuteDeleteAsync(token)
                    .ConfigureAwait(false);

                deleted = await _db.TransformationRuns
                    .ExecuteDeleteAsync(token)
                    .ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    /// <summary>
    /// Stores a local game feedback calibration profile in its own table. The
    /// profile holds only a derived feature template and validation metadata.
    /// </summary>
    public Task SaveGameFeedbackProfileAsync(
        GameFeedbackProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        GameFeedbackValidator.ValidateProfile(profile);

        return RetryWriteAsync(
            () => SaveGameFeedbackProfileCoreAsync(profile, cancellationToken),
            cancellationToken);
    }

    private async Task SaveGameFeedbackProfileCoreAsync(
        GameFeedbackProfile profile,
        CancellationToken cancellationToken)
    {
        var json = GameFeedbackJson.SerializeProfile(profile);

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.GameFeedbackProfiles
                    .FirstOrDefaultAsync(x => x.Id == profile.Id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    entity = new GameFeedbackProfileEntity { Id = profile.Id };
                    _db.GameFeedbackProfiles.Add(entity);
                }

                entity.GameId = profile.GameId;
                entity.Boundary = profile.Boundary;
                entity.Platform = profile.Platform;
                entity.Status = (int)profile.Status;
                entity.CreatedAtUtc = profile.CreatedAtUtc;
                entity.UpdatedAtUtc = profile.UpdatedAtUtc;
                entity.ProfileJson = json;

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GameFeedbackProfile>>
        GetGameFeedbackProfilesAsync(CancellationToken cancellationToken = default)
    {
        var entities = await _db.GameFeedbackProfiles
            .AsNoTracking()
            .OrderByDescending(x => x.UpdatedAtUtc)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(x => GameFeedbackJson.DeserializeProfile(x.ProfileJson))
            .ToList();
    }

    public async Task<GameFeedbackProfile?> GetGameFeedbackProfileAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entity = await _db.GameFeedbackProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : GameFeedbackJson.DeserializeProfile(entity.ProfileJson);
    }

    /// <summary>
    /// Deletes one profile explicitly. Historical feedback runs keep their own
    /// snapshots, so they are not deleted silently with the profile.
    /// </summary>
    public Task<bool> DeleteGameFeedbackProfileAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RetryWriteAsync(
            () => DeleteGameFeedbackProfileCoreAsync(id, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> DeleteGameFeedbackProfileCoreAsync(
        string id,
        CancellationToken cancellationToken)
    {
        var deleted = false;

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.GameFeedbackProfiles
                    .FirstOrDefaultAsync(x => x.Id == id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    return;
                }

                _db.GameFeedbackProfiles.Remove(entity);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);
                deleted = true;
            },
            cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    public Task SaveGameFeedbackRunAsync(
        GameFeedbackRunSummary run,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        GameFeedbackValidator.ValidateRun(run);

        return RetryWriteAsync(
            () => SaveGameFeedbackRunCoreAsync(run, cancellationToken),
            cancellationToken);
    }

    private async Task SaveGameFeedbackRunCoreAsync(
        GameFeedbackRunSummary run,
        CancellationToken cancellationToken)
    {
        var json = GameFeedbackJson.SerializeRun(run);

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.GameFeedbackRuns
                    .FirstOrDefaultAsync(x => x.Id == run.Id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    entity = new GameFeedbackRunEntity { Id = run.Id };
                    _db.GameFeedbackRuns.Add(entity);
                }

                entity.TransformationRunId = run.TransformationRunId;
                entity.ProfileId = run.ProfileId;
                entity.GameId = run.GameId;
                entity.StartedAtUtc = run.StartedAtUtc;
                entity.EndedAtUtc = run.EndedAtUtc;
                entity.Status = (int)run.Status;
                entity.SchemaVersion = run.SchemaVersion;
                entity.SummaryJson = json;

                await _db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GameFeedbackRunSummary>>
        GetGameFeedbackRunsAsync(CancellationToken cancellationToken = default)
    {
        var entities = await _db.GameFeedbackRuns
            .AsNoTracking()
            .OrderByDescending(x => x.StartedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(x => GameFeedbackJson.DeserializeRun(x.SummaryJson))
            .ToList();
    }

    public async Task<GameFeedbackRunSummary?> GetGameFeedbackRunAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var entity = await _db.GameFeedbackRuns
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : GameFeedbackJson.DeserializeRun(entity.SummaryJson);
    }

    public async Task<GameFeedbackRunSummary?>
        GetGameFeedbackRunForTransformationAsync(
            string transformationRunId,
            CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transformationRunId);

        var entity = await _db.GameFeedbackRuns
            .AsNoTracking()
            .Where(x => x.TransformationRunId == transformationRunId)
            .OrderByDescending(x => x.StartedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : GameFeedbackJson.DeserializeRun(entity.SummaryJson);
    }

    public Task<bool> DeleteGameFeedbackRunAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return RetryWriteAsync(
            () => DeleteGameFeedbackRunCoreAsync(id, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> DeleteGameFeedbackRunCoreAsync(
        string id,
        CancellationToken cancellationToken)
    {
        var deleted = false;

        await WriteWithRevisionAsync(
            async token =>
            {
                var entity = await _db.GameFeedbackRuns
                    .FirstOrDefaultAsync(x => x.Id == id, token)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    return;
                }

                _db.GameFeedbackRuns.Remove(entity);
                await _db.SaveChangesAsync(token).ConfigureAwait(false);
                deleted = true;
            },
            cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    public Task<int> ClearGameFeedbackRunsAsync(
        CancellationToken cancellationToken = default)
    {
        return RetryWriteAsync(
            () => ClearGameFeedbackRunsCoreAsync(cancellationToken),
            cancellationToken);
    }

    private async Task<int> ClearGameFeedbackRunsCoreAsync(
        CancellationToken cancellationToken)
    {
        var deleted = 0;

        await WriteWithRevisionAsync(
            async token =>
            {
                deleted = await _db.GameFeedbackRuns
                    .ExecuteDeleteAsync(token)
                    .ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    public ValueTask DisposeAsync()
    {
        return _db.DisposeAsync();
    }

    private static readonly JsonSerializerOptions EvidenceJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static RecommendationEvidence? DeserializeEvidence(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RecommendationEvidence>(
                json,
                EvidenceJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static StoredRecommendation ToDomain(RecommendationEntity entity)
    {
        return new StoredRecommendation
        {
            Id = entity.Id,
            Status = entity.Status,
            StoredAtUtc = entity.StoredAtUtc,
            DecidedAtUtc = entity.DecidedAtUtc,
            DecisionNote = entity.DecisionNote,
            Recommendation = new OptimizationRecommendation
            {
                GameId = entity.GameId,
                ProposedProfile = ProfileJson.Deserialize(entity.ProposedProfileJson),
                IsActionable = entity.IsActionable,
                RequiresApproval = entity.RequiresApproval,
                Confidence = entity.Confidence,
                Reason = entity.Reason,
                Evidence = DeserializeEvidence(entity.EvidenceJson),
                CreatedAtUtc = entity.CreatedAtUtc
            }
        };
    }

    private static ApprovedProfile ToDomain(ApprovedProfileEntity entity)
    {
        return new ApprovedProfile
        {
            Id = entity.Id,
            GameId = entity.GameId,
            RecommendationId = entity.RecommendationId,
            Profile = ProfileJson.Deserialize(entity.ProfileJson),
            ApprovedBy = entity.ApprovedBy,
            ApprovedAtUtc = entity.ApprovedAtUtc,
            IsManuallyEdited = entity.IsManuallyEdited,
            GainBasis = entity.GainBasis
        };
    }

    private static ProfileRevision ToDomain(ProfileRevisionEntity entity)
    {
        return new ProfileRevision
        {
            Id = entity.Id,
            GameId = entity.GameId,
            Profile = ProfileJson.Deserialize(entity.ProfileJson),
            SourceProfileId = entity.SourceProfileId,
            RecommendationId = entity.RecommendationId,
            CreatedAtUtc = entity.CreatedAtUtc,
            Actor = entity.Actor,
            Reason = entity.Reason,
            IsManuallyEdited = entity.IsManuallyEdited,
            GainBasis = entity.GainBasis
        };
    }

    private static TransformationRunSummary ToDomain(
        TransformationRunEntity entity)
    {
        return TransformationRunSummaryJson.Deserialize(entity.SummaryJson);
    }

    private static ImportRecord ToDomain(ImportRecordEntity entity)
    {
        return new ImportRecord
        {
            Id = entity.Id,
            Provider = entity.Provider,
            SourceSessionId = entity.SourceSessionId,
            Condition = entity.Condition,
            StudyPhase = entity.StudyPhase,
            IsReturnToBaseline = entity.IsReturnToBaseline,
            BlockIndex = entity.BlockIndex,
            StudyId = entity.StudyId,
            GainWindowMilliseconds = entity.GainWindowMilliseconds,
            ContentHash = entity.ContentHash,
            CaptureMethod = entity.CaptureMethod,
            ObservationCount = entity.ObservationCount,
            FirstImportedAtUtc = entity.FirstImportedAtUtc,
            LastImportedAtUtc = entity.LastImportedAtUtc,
            ImportCount = entity.ImportCount
        };
    }

    private static DbContextOptions<UamDbContext> CreateOptions(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,

            // One second of waiting per statement keeps a busy or locked file
            // from freezing the UI for the old 30-second default. The retry
            // loop in this class then waits a little, and gives the user a
            // clear message if the lock stays held.
            DefaultTimeout = 1
        }.ToString();

        return new DbContextOptionsBuilder<UamDbContext>()
            .UseSqlite(connectionString)
            .Options;
    }
}
