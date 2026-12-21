using Microsoft.Data.Sqlite;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// The database is now built by EF migrations instead of <c>EnsureCreated</c>.
/// A file written before the migrations existed must still open: it is repaired
/// with additive statements and then recorded as already at the baseline, so no
/// row is rewritten and no table is created twice.
/// </summary>
public sealed class DatabaseMigrationTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-migration-tests",
        Guid.NewGuid().ToString("N"));

    public DatabaseMigrationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string NewDatabasePath(string name = "uam.db")
    {
        return Path.Combine(_directory, name);
    }

    [Fact]
    public async Task NewDatabase_IsCreatedByTheBaselineMigration()
    {
        var path = NewDatabasePath();

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();
        }

        var tables = await ReadTableNamesAsync(path);

        foreach (var expected in new[]
                 {
                     "TrainingSessions",
                     "TrainingObservations",
                     "Recommendations",
                     "ApprovedProfiles",
                     "ProfileRevisions",
                     "ImportRecords",
                     "TransformationRuns",
                     "GameFeedbackProfiles",
                     "GameFeedbackRuns",
                     "__EFMigrationsHistory"
                 })
        {
            Assert.Contains(expected, tables);
        }

        var applied = await ReadAppliedMigrationsAsync(path);

        Assert.Equal(4, applied.Count);
        Assert.EndsWith("_InitialCreate", applied[0], StringComparison.Ordinal);
        Assert.EndsWith(
            "_AddRecommendationEvidence",
            applied[1],
            StringComparison.Ordinal);
        Assert.EndsWith(
            "_AddTransformationRuns",
            applied[2],
            StringComparison.Ordinal);
        Assert.EndsWith(
            "_AddGameFeedback",
            applied[3],
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreMigrationDatabase_IsAdoptedWithEveryRowKept()
    {
        var path = NewDatabasePath("v02.db");
        await CreatePreMigrationDatabaseAsync(path);

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var observations = await store.LoadObservationsAsync();
            var legacy = Assert.Single(observations);
            Assert.Equal("legacy-session", legacy.SessionId);
            Assert.Equal(0.12, legacy.SignedErrorRatio, 10);

            var sessions = await store.GetSessionsAsync();
            Assert.Single(sessions);

            var records = await store.GetImportRecordsAsync();
            Assert.Single(records);
        }

        // The file is stamped, not migrated: one history row, and the same rows
        // are still there.
        var applied = await ReadAppliedMigrationsAsync(path);
        Assert.Equal(4, applied.Count);

        // Opening it again must not add a second history row or repeat the
        // additive repair.
        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();
            Assert.Single(await store.LoadObservationsAsync());
        }

        Assert.Equal(4, (await ReadAppliedMigrationsAsync(path)).Count);

        var tables = await ReadTableNamesAsync(path);
        Assert.Contains("ProfileRevisions", tables);
        Assert.Contains("TransformationRuns", tables);
        Assert.Contains("GameFeedbackProfiles", tables);
        Assert.Contains("GameFeedbackRuns", tables);

        var columns = await ReadColumnsAsync(path, "TrainingObservations");
        Assert.Contains("ExclusionReason", columns);
        Assert.Contains("AppliedGainsJson", columns);
    }

    [Fact]
    public async Task PreMigrationDatabaseWithDuplicateImportRecords_KeepsOnePerIdentity()
    {
        var path = NewDatabasePath("duplicates.db");
        await CreatePreMigrationDatabaseAsync(path);

        await using (var connection = new SqliteConnection(
                         new SqliteConnectionStringBuilder
                         {
                             DataSource = path
                         }.ToString()))
        {
            await connection.OpenAsync();

            // Two rows that the current unique identity would have collapsed.
            await ExecuteAsync(
                connection,
                """
                INSERT INTO "ImportRecords"
                    ("Id", "Provider", "SourceSessionId", "ContentHash",
                     "CaptureMethod", "ObservationCount", "FirstImportedAtUtc",
                     "LastImportedAtUtc", "ImportCount")
                VALUES
                    ('imp_legacy_duplicate', 'canonical-json', 'legacy-session',
                     $hash, 'json-import', 1, $timestamp, $timestamp, 1);
                """,
                ("$hash", new string('a', 64)),
                ("$timestamp", Now));
        }

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();
            Assert.Single(await store.GetImportRecordsAsync());
        }
    }

    [Fact]
    public async Task HalfRepairedDatabase_FailsBeforeTheBaselineIsStamped()
    {
        var path = NewDatabasePath("half-repaired.db");
        await CreatePreMigrationDatabaseAsync(path);

        // The additive repair has no statement for this column, so it stays
        // missing. Recording the baseline anyway would hide the gap forever,
        // because MigrateAsync never runs the baseline on a stamped file.
        await using (var connection = new SqliteConnection(
                         new SqliteConnectionStringBuilder
                         {
                             DataSource = path
                         }.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(
                connection,
                "ALTER TABLE \"TrainingObservations\" DROP COLUMN \"MovementKind\";");
        }

        await using (var store = new TrainingStore(path))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.InitializeAsync());

            Assert.Contains(
                "TrainingObservations.MovementKind",
                error.Message,
                StringComparison.Ordinal);
            Assert.Contains(
                "did not complete",
                error.Message,
                StringComparison.Ordinal);
        }

        Assert.Empty(await ReadAppliedMigrationsAsync(path));
    }

    [Fact]
    public async Task NewerDatabase_IsRefusedBeforeAnythingIsRead()
    {
        var path = NewDatabasePath("newer.db");

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();
        }

        // A migration this build does not have can only come from a newer
        // build, so the file is treated as newer than the code.
        await using (var connection = new SqliteConnection(
                         new SqliteConnectionStringBuilder
                         {
                             DataSource = path
                         }.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(
                connection,
                """
                INSERT INTO "__EFMigrationsHistory"
                    ("MigrationId", "ProductVersion")
                VALUES
                    ('20990101000000_FromTheFuture', '99.0.0');
                """);
        }

        await using (var store = new TrainingStore(path))
        {
            var error = await Assert.ThrowsAsync<DatabaseNewerThanBuildException>(
                () => store.InitializeAsync());

            Assert.Contains(
                "20990101000000_FromTheFuture",
                error.Message,
                StringComparison.Ordinal);
            Assert.Contains("newer build", error.Message, StringComparison.Ordinal);
            Assert.IsAssignableFrom<InvalidOperationException>(error);
        }

        // Nothing was applied or removed: the known migration rows and the
        // unknown row are all still recorded.
        Assert.Equal(5, (await ReadAppliedMigrationsAsync(path)).Count);
    }

    private static async Task<HashSet<string>> ReadTableNamesAsync(string path)
    {
        return await ReadStringsAsync(
            path,
            "SELECT name FROM sqlite_master " +
            "WHERE type = 'table' AND name NOT LIKE 'sqlite_%';");
    }

    private static async Task<List<string>> ReadAppliedMigrationsAsync(string path)
    {
        try
        {
            var rows = await ReadStringsAsync(
                path,
                "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" " +
                "ORDER BY \"MigrationId\";");

            return rows.ToList();
        }
        catch (SqliteException exception) when (
            exception.Message.Contains(
                "no such table",
                StringComparison.OrdinalIgnoreCase))
        {
            // No history table means nothing was recorded.
            return [];
        }
    }

    private static async Task<HashSet<string>> ReadColumnsAsync(
        string path,
        string table)
    {
        return await ReadStringsAsync(
            path,
            $"SELECT name FROM pragma_table_info('{table}');");
    }

    private static async Task<HashSet<string>> ReadStringsAsync(
        string path,
        string sql)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path
            }.ToString());

        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    /// <summary>
    /// A database as an older build left it: no migrations history, no study
    /// columns, and no <c>ProfileRevisions</c> table.
    /// </summary>
    private static async Task CreatePreMigrationDatabaseAsync(string path)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path
            }.ToString());

        await connection.OpenAsync();

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE "TrainingSessions" (
                "SessionId" TEXT NOT NULL,
                "GameId" TEXT NOT NULL,
                "ScenarioId" TEXT NOT NULL,
                "FirstObservationUtc" TEXT NOT NULL,
                "LastObservationUtc" TEXT NOT NULL,
                "ObservationCount" INTEGER NOT NULL,
                CONSTRAINT "PK_TrainingSessions"
                    PRIMARY KEY ("SessionId", "GameId")
            );
            """);

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE "TrainingObservations" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_TrainingObservations"
                    PRIMARY KEY AUTOINCREMENT,
                "SessionId" TEXT NOT NULL,
                "GameId" TEXT NOT NULL,
                "ScenarioId" TEXT NOT NULL,
                "TimestampUtc" TEXT NOT NULL,
                "DirectionDegrees" REAL NOT NULL,
                "SpeedPixelsPerSecond" REAL NOT NULL,
                "SignedErrorRatio" REAL NOT NULL,
                "AcquisitionTimeMs" REAL NOT NULL,
                "Hit" INTEGER NOT NULL,
                "MovementKind" INTEGER NOT NULL,
                CONSTRAINT "FK_TrainingObservations_TrainingSessions"
                    FOREIGN KEY ("SessionId", "GameId")
                    REFERENCES "TrainingSessions" ("SessionId", "GameId")
                    ON DELETE CASCADE
            );
            """);

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE "Recommendations" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Recommendations" PRIMARY KEY,
                "GameId" TEXT NOT NULL,
                "Status" INTEGER NOT NULL,
                "IsActionable" INTEGER NOT NULL,
                "RequiresApproval" INTEGER NOT NULL,
                "Confidence" REAL NOT NULL,
                "Reason" TEXT NOT NULL,
                "ProposedProfileJson" TEXT NOT NULL,
                "CreatedAtUtc" TEXT NOT NULL,
                "StoredAtUtc" TEXT NOT NULL,
                "DecidedAtUtc" TEXT NULL,
                "DecisionNote" TEXT NULL
            );
            """);

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE "ApprovedProfiles" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_ApprovedProfiles" PRIMARY KEY,
                "GameId" TEXT NOT NULL,
                "RecommendationId" TEXT NOT NULL,
                "ProfileJson" TEXT NOT NULL,
                "ApprovedBy" TEXT NOT NULL,
                "ApprovedAtUtc" TEXT NOT NULL,
                "IsManuallyEdited" INTEGER NOT NULL
            );
            """);

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE "ImportRecords" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_ImportRecords" PRIMARY KEY,
                "Provider" TEXT NOT NULL,
                "SourceSessionId" TEXT NOT NULL,
                "ContentHash" TEXT NOT NULL,
                "CaptureMethod" TEXT NOT NULL,
                "ObservationCount" INTEGER NOT NULL,
                "FirstImportedAtUtc" TEXT NOT NULL,
                "LastImportedAtUtc" TEXT NOT NULL,
                "ImportCount" INTEGER NOT NULL
            );
            """);

        await ExecuteAsync(
            connection,
            """
            INSERT INTO "TrainingSessions"
                ("SessionId", "GameId", "ScenarioId", "FirstObservationUtc",
                 "LastObservationUtc", "ObservationCount")
            VALUES
                ('legacy-session', 'valorant', 'gridshot', $timestamp,
                 $timestamp, 1);
            """,
            ("$timestamp", Now));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO "TrainingObservations"
                ("SessionId", "GameId", "ScenarioId", "TimestampUtc",
                 "DirectionDegrees", "SpeedPixelsPerSecond", "SignedErrorRatio",
                 "AcquisitionTimeMs", "Hit", "MovementKind")
            VALUES
                ('legacy-session', 'valorant', 'gridshot', $timestamp,
                 0, 650, 0.12, 300, 1, 0);
            """,
            ("$timestamp", Now));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO "ImportRecords"
                ("Id", "Provider", "SourceSessionId", "ContentHash",
                 "CaptureMethod", "ObservationCount", "FirstImportedAtUtc",
                 "LastImportedAtUtc", "ImportCount")
            VALUES
                ('imp_legacy', 'canonical-json', 'legacy-session', $hash,
                 'json-import', 1, $timestamp, $timestamp, 1);
            """,
            ("$hash", new string('a', 64)),
            ("$timestamp", Now));
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may briefly hold the file; temp output is disposable.
        }
    }
}
