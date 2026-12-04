using System.Text;
using Microsoft.Data.Sqlite;
using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Core.Validation;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// Characterization tests for v0.4 behaviour that already exists before the
/// protocol work starts. They pin the leak guard, block-aware import identity,
/// database upgrades, the Williams square and seeded regeneration so later
/// steps cannot silently change them.
/// </summary>
public sealed class V04ScopeTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-v04-scope-tests",
        Guid.NewGuid().ToString("N"));

    public V04ScopeTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string NewDatabasePath(string name = "uam.db")
    {
        return Path.Combine(_directory, name);
    }

    private static TrainingObservation Observation(
        string sessionId,
        int index,
        StudyCondition condition = StudyConditions.Default,
        StudyPhase phase = StudyConditions.DefaultPhase,
        bool isReturnToBaseline = false,
        int blockIndex = 0,
        double errorRatio = 0.1,
        LabGainSet? gains = null,
        DateTime? timestampUtc = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = timestampUtc ?? Now.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        IsReturnToBaseline = isReturnToBaseline,
        BlockIndex = blockIndex,
        TrialIndex = index,
        AppliedGains = gains
    };

    private static TrainingDocument Document(
        string sessionId,
        int blockIndex,
        bool isReturnToBaseline,
        int count = 2) => new()
    {
        Provider = ProviderRegistry.UamLab,
        CaptureMethod = LabSessionEngine.CaptureMethod,
        SourceSessionId = sessionId,
        Condition = StudyCondition.A,
        StudyPhase = StudyPhase.Experimental,
        IsReturnToBaseline = isReturnToBaseline,
        BlockIndex = blockIndex,
        Observations = Enumerable.Range(0, count)
            .Select(index => Observation(
                sessionId,
                index,
                StudyCondition.A,
                StudyPhase.Experimental,
                isReturnToBaseline,
                blockIndex))
            .ToList()
    };

    [Fact]
    public void Analyzer_OnlyUsesBaselineCalibrationObservations()
    {
        var gains = LabGainSet.Uniform(1.1);

        var observations = new[]
        {
            Observation("s", 0, errorRatio: 0.10),
            Observation("s", 1, errorRatio: 0.12),
            Observation(
                "s",
                2,
                StudyCondition.B,
                StudyPhase.Calibration,
                errorRatio: 0.50,
                gains: gains),
            Observation(
                "s",
                3,
                StudyCondition.A,
                StudyPhase.Experimental,
                errorRatio: 0.70),
            Observation(
                "s",
                4,
                StudyCondition.A,
                StudyPhase.Experimental,
                isReturnToBaseline: true,
                blockIndex: 5,
                errorRatio: 0.90),
            Observation(
                "s",
                5,
                StudyCondition.D,
                StudyPhase.Experimental,
                errorRatio: 0.80,
                gains: gains),
            Observation(
                "s",
                6,
                StudyCondition.N,
                StudyPhase.Calibration,
                errorRatio: 1.20,
                gains: gains),
            Observation(
                "s",
                7,
                StudyCondition.A,
                StudyPhase.InstrumentCheck,
                errorRatio: 1.50)
        };

        var analyzer = new PerformanceAnalyzer(
            validator: new ObservationValidator(utcNow: () => Now));
        var report = analyzer.AnalyzeWithDiagnostics("player-001", observations);

        Assert.Equal(2, report.AcceptedCount);
        Assert.Equal(0, report.RejectedCount);

        var directional = Assert.Single(report.Model.DirectionalEstimates);
        Assert.Equal(2, directional.SampleCount);
        Assert.Equal(0.11, directional.MeanErrorRatio, 10);

        var speed = Assert.Single(report.Model.SpeedEstimates);
        Assert.Equal(2, speed.SampleCount);
        Assert.Equal(0.11, speed.MeanErrorRatio, 10);

        Assert.True(StudyConditions.IsModelFittingObservation(observations[0]));
        Assert.False(StudyConditions.IsModelFittingObservation(observations[2]));
        Assert.False(StudyConditions.IsModelFittingObservation(observations[4]));
    }

    [Fact]
    public async Task ImportIdentity_KeepsBaselineAndReturnToBaselineBlocks()
    {
        var factory = new TrainingStoreFactory(NewDatabasePath());
        var importService = new ImportService(factory);

        var baseline = Document("lab-blocks", blockIndex: 1, isReturnToBaseline: false);
        var returnToBaseline = Document("lab-blocks", blockIndex: 5, isReturnToBaseline: true);

        var first = await importService.ImportDocumentAsync(
            baseline,
            TrainingDocumentJson.ComputeContentHash("block-a"));
        var second = await importService.ImportDocumentAsync(
            returnToBaseline,
            TrainingDocumentJson.ComputeContentHash("block-a-prime"));
        var repeat = await importService.ImportDocumentAsync(
            baseline,
            TrainingDocumentJson.ComputeContentHash("block-a-prime"));

        Assert.Equal(ImportOutcome.Imported, first.Outcome);
        Assert.Equal(ImportOutcome.Imported, second.Outcome);
        Assert.Equal(ImportOutcome.Duplicate, repeat.Outcome);
        Assert.Equal(2, repeat.Record!.ImportCount);

        var records = await importService.GetImportsAsync();
        Assert.Equal(2, records.Count);
        Assert.Contains(
            records,
            x => !x.IsReturnToBaseline && x.BlockIndex == 1);
        Assert.Contains(
            records,
            x => x.IsReturnToBaseline && x.BlockIndex == 5);

        await using var store = await factory.CreateAsync();
        var loaded = await store.LoadObservationsAsync();

        Assert.Equal(4, loaded.Count);
        Assert.Equal(2, loaded.Count(x => !x.IsReturnToBaseline));
        Assert.Equal(2, loaded.Count(x => x.IsReturnToBaseline));
        Assert.Equal(
            [1, 5],
            loaded.Select(x => x.BlockIndex).Distinct().Order().ToArray());
    }

    [Fact]
    public async Task FreshDatabase_OpensSavesAndLoads()
    {
        var path = NewDatabasePath("fresh.db");

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();
            await store.InitializeAsync();

            var save = await store.SaveObservationsAsync(
            [
                Observation("fresh-session", 0)
            ]);

            Assert.Equal(1, save.SavedCount);
            Assert.Equal(0, save.RejectedCount);
        }

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var session = Assert.Single(await store.GetSessionsAsync());
            Assert.Equal("fresh-session", session.SessionId);
            Assert.Equal(1, session.ObservationCount);

            var loaded = Assert.Single(await store.LoadObservationsAsync());
            Assert.Equal(StudyCondition.A, loaded.Condition);
            Assert.Equal(StudyPhase.Calibration, loaded.StudyPhase);
        }
    }

    [Fact]
    public async Task VersionThreeDatabase_OpensAndReceivesAdditiveColumns()
    {
        var path = NewDatabasePath("v03.db");
        await CreateVersionThreeDatabaseAsync(path);

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var legacy = Assert.Single(await store.LoadObservationsAsync());
            Assert.Equal("legacy-session", legacy.SessionId);
            Assert.Equal(0.12, legacy.SignedErrorRatio, 10);
            Assert.Equal(StudyCondition.A, legacy.Condition);
            Assert.Equal(StudyPhase.Calibration, legacy.StudyPhase);
            Assert.False(legacy.IsReturnToBaseline);
            Assert.Equal(0, legacy.BlockIndex);
            Assert.Null(legacy.AppliedGains);

            var legacyImport = Assert.Single(await store.GetImportRecordsAsync());
            Assert.Equal("legacy-session", legacyImport.SourceSessionId);
            Assert.Equal(StudyCondition.A, legacyImport.Condition);
            Assert.Equal(StudyPhase.Calibration, legacyImport.StudyPhase);
            Assert.False(legacyImport.IsReturnToBaseline);
            Assert.Equal(0, legacyImport.BlockIndex);

            var gains = LabGainSet.Uniform(1.05);
            var save = await store.SaveObservationsAsync(
            [
                Observation(
                    "legacy-session",
                    1,
                    StudyCondition.B,
                    StudyPhase.Experimental,
                    blockIndex: 2,
                    gains: gains,
                    timestampUtc: Now.AddSeconds(1))
            ]);

            Assert.Equal(1, save.SavedCount);
        }

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var observations = await store.LoadObservationsAsync();
            Assert.Equal(2, observations.Count);

            var upgraded = observations.Single(x => x.Condition == StudyCondition.B);
            Assert.Equal(2, upgraded.BlockIndex);
            Assert.Equal(1, upgraded.TrialIndex);
            Assert.NotNull(upgraded.AppliedGains);
            Assert.Equal(1.05, upgraded.AppliedGains!.GlobalGain, 10);
        }
    }

    [Fact]
    public async Task LegacyObservationsWithoutExclusionColumn_KeepOldRowsAndAdmitATag()
    {
        var path = NewDatabasePath("legacy-exclusion.db");
        await CreateVersionThreeDatabaseAsync(path);

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var legacy = Assert.Single(await store.LoadObservationsAsync());
            Assert.Equal("legacy-session", legacy.SessionId);
            Assert.Equal(0.12, legacy.SignedErrorRatio, 10);
            Assert.Null(legacy.ExclusionReason);

            var tagged = Observation(
                "legacy-session",
                1,
                timestampUtc: Now.AddSeconds(1)) with
            {
                ExclusionReason =
                    StudyExclusionReasons.PointerConfinementUnavailable
            };

            var save = await store.SaveObservationsAsync([tagged]);
            Assert.Equal(1, save.SavedCount);
        }

        await using (var store = new TrainingStore(path))
        {
            await store.InitializeAsync();

            var observations = await store.LoadObservationsAsync();
            Assert.Equal(2, observations.Count);

            var legacy = Assert.Single(
                observations,
                x => x.TrialIndex == 0);
            Assert.Equal("legacy-session", legacy.SessionId);
            Assert.Equal(0.12, legacy.SignedErrorRatio, 10);
            Assert.Null(legacy.ExclusionReason);

            var tagged = Assert.Single(
                observations,
                x => x.TrialIndex == 1);
            Assert.Equal(
                StudyExclusionReasons.PointerConfinementUnavailable,
                tagged.ExclusionReason);
        }
    }

    [Fact]
    public void WilliamsLatinSquare_IsBalanced()
    {
        Assert.Equal(4, LabLatinSquare.Count);

        var conditions = new[]
        {
            StudyCondition.A,
            StudyCondition.B,
            StudyCondition.C,
            StudyCondition.D
        };

        var rows = Enumerable.Range(0, LabLatinSquare.Count)
            .Select(LabLatinSquare.GetRow)
            .ToList();

        foreach (var row in rows)
        {
            Assert.Equal(conditions, row.Order().ToArray());
        }

        for (var slot = 0; slot < 4; slot++)
        {
            var column = rows.Select(x => x[slot]).ToArray();
            Assert.Equal(conditions, column.Order().ToArray());
        }

        var orderedPairs = rows
            .SelectMany(row => Enumerable.Range(0, 3)
                .Select(index => (row[index], row[index + 1])))
            .ToArray();

        Assert.Equal(
            orderedPairs.Length,
            orderedPairs.Distinct().Count());
    }

    [Fact]
    public void ShuffledRowOrder_IsADeterministicPermutation()
    {
        var first = LabLatinSquare.ShuffledRowOrder(1234);
        var second = LabLatinSquare.ShuffledRowOrder(1234);

        Assert.Equal(first, second);
        Assert.Equal([0, 1, 2, 3], first.Order().ToArray());
        Assert.Equal(
            [0, 1, 2, 3],
            LabLatinSquare.ShuffledRowOrder(9876).Order().ToArray());
    }

    [Fact]
    public void Generator_RegeneratesTheSamePlanFromASeed()
    {
        var options = new LabSessionGeneratorOptions
        {
            TrialsPerBlock = 16,
            WarmUpTrials = 8,
            DistancesPixels = [100, 200],
            LatinSquareRow = 2,
            Seed = 424242,
            CalibrationGains = LabGainSet.Neutral()
        };

        var generator = new LabSessionGenerator();
        var first = generator.Generate("seeded-session", options);
        var second = generator.Generate("seeded-session", options);

        Assert.Equal(Describe(first), Describe(second));

        Assert.Equal(6, first.Blocks.Count);
        Assert.True(first.Blocks[0].IsWarmUp);
        Assert.Equal(
            [StudyCondition.C, StudyCondition.D, StudyCondition.B, StudyCondition.A],
            first.Blocks.Skip(1).Take(4).Select(x => x.Condition).ToArray());
        Assert.True(first.Blocks[^1].IsReturnToBaseline);
        Assert.Equal(StudyCondition.A, first.Blocks[^1].Condition);

        var different = generator.Generate(
            "seeded-session",
            options with { Seed = 424243 });

        Assert.NotEqual(Describe(first), Describe(different));
    }

    [Fact]
    public void Generator_RegeneratesNegativeControlSessionsDeterministically()
    {
        var options = new LabSessionGeneratorOptions
        {
            TrialsPerBlock = 16,
            WarmUpTrials = 8,
            DistancesPixels = [100, 200],
            LatinSquareRow = 1,
            Seed = 777,
            IncludeNegativeControl = true,
            CalibrationGains = LabGainSet.Neutral()
        };

        var generator = new LabSessionGenerator();
        var first = generator.Generate("negative-session", options);
        var second = generator.Generate("negative-session", options);

        Assert.Equal(Describe(first), Describe(second));
        Assert.NotNull(first.NegativeControlBlockIndex);
        Assert.Single(first.Blocks, x => x.Condition == StudyCondition.N);
    }

    private static string Describe(LabSessionPlan plan)
    {
        var builder = new StringBuilder();
        builder.Append(plan.SessionId)
            .Append('|')
            .Append(plan.Seed)
            .Append('|')
            .Append(plan.LatinSquareRow)
            .Append('|')
            .Append(plan.NegativeControlBlockIndex);

        foreach (var block in plan.Blocks)
        {
            builder.Append("||")
                .Append(block.BlockIndex)
                .Append(',')
                .Append(block.Condition)
                .Append(',')
                .Append(block.StudyPhase)
                .Append(',')
                .Append(block.IsReturnToBaseline)
                .Append(',')
                .Append(block.IsWarmUp)
                .Append(',')
                .Append(block.AppliedGains.GlobalGain);

            foreach (var trial in block.Trials)
            {
                builder.Append(';')
                    .Append(trial.TrialIndex)
                    .Append(',')
                    .Append(trial.Sector)
                    .Append(',')
                    .Append(trial.DistancePixels)
                    .Append(',')
                    .Append(trial.Target.X)
                    .Append(',')
                    .Append(trial.Target.Y);
            }
        }

        return builder.ToString();
    }

    private static async Task CreateVersionThreeDatabaseAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();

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
                CONSTRAINT "FK_TrainingObservations_TrainingSessions_SessionId_GameId"
                    FOREIGN KEY ("SessionId", "GameId")
                    REFERENCES "TrainingSessions" ("SessionId", "GameId")
                    ON DELETE CASCADE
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
            CREATE UNIQUE INDEX "IX_ImportRecords_Provider_SourceSessionId_ContentHash"
                ON "ImportRecords" ("Provider", "SourceSessionId", "ContentHash");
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
