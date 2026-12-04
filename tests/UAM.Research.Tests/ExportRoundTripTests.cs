using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;

namespace UAM.Research.Tests;

/// <summary>
/// A research export must be re-importable exactly. Timestamps are written with
/// an explicit UTC marker, enum values use the importer's camel-case casing,
/// and a fresh database receives the same observations and timestamps.
/// </summary>
public sealed class ExportRoundTripTests : IDisposable
{
    private static readonly DateTime BaseTime =
        new(2026, 11, 28, 10, 0, 0, 123, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-export-round-trip-tests",
        Guid.NewGuid().ToString("N"));

    public ExportRoundTripTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string SourceDatabase => Path.Combine(_directory, "source.db");

    private string FreshDatabase => Path.Combine(_directory, "fresh.db");

    private string OutputDirectory => Path.Combine(_directory, "blocks");

    private static LabGainSet AdjustedGains() => new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + (x % 4) * 0.01),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 0.99)
    };

    private static TrainingObservation Observation(
        string sessionId,
        int blockIndex,
        int trialIndex,
        StudyCondition condition,
        StudyPhase phase,
        LabGainSet? gains = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        ParticipantId = "participant-1",
        TimestampUtc = BaseTime.AddMilliseconds(trialIndex * 250),
        DirectionDegrees = 45,
        SpeedPixelsPerSecond = 650.5,
        SignedErrorRatio = 0.125,
        AcquisitionTimeMs = 300.25,
        Hit = trialIndex % 2 == 0,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        IsReturnToBaseline = false,
        IsWarmUp = false,
        BlockIndex = blockIndex,
        TrialIndex = trialIndex,
        AppliedGains = gains,
        GainWindowMilliseconds = 40,
        StudyId = StudyIds.UamV04,
        TargetDistancePixels = 150,
        TargetDiameterPixels = 20
    };

    private static List<TrainingObservation> Rows() =>
    [
        Observation("session-a", 1, 0, StudyCondition.A, StudyPhase.Calibration),
        Observation("session-a", 1, 1, StudyCondition.A, StudyPhase.Calibration),
        Observation("session-a", 2, 0, StudyCondition.N,
            StudyPhase.Experimental, AdjustedGains()),
        Observation("session-a", 2, 1, StudyCondition.N,
            StudyPhase.Experimental, AdjustedGains())
    ];

    [Fact]
    public async Task ExportedBlock_HasExplicitUtcTimestamps()
    {
        await using (var store = new TrainingStore(SourceDatabase))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(Rows());
        }

        var exported = await ResearchApplication.ExportBlocksAsync(
            SourceDatabase,
            OutputDirectory);

        Assert.Equal(2, exported.Files.Count);

        foreach (var file in exported.Files)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));

            var timestamps = json.RootElement
                .GetProperty("observations")
                .EnumerateArray()
                .Select(x => x.GetProperty("timestampUtc").GetString())
                .ToList();

            Assert.NotEmpty(timestamps);
            Assert.All(
                timestamps,
                value => Assert.EndsWith("Z", value));

            var document = TrainingDocumentJson.Deserialize(
                File.ReadAllText(file));

            Assert.All(
                document.Observations,
                x => Assert.Equal(DateTimeKind.Utc, x.TimestampUtc.Kind));
        }
    }

    [Fact]
    public async Task ExportedConditions_UseTheImporterCasingAndAreAccepted()
    {
        await using (var store = new TrainingStore(SourceDatabase))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(Rows());
        }

        var exported = await ResearchApplication.ExportBlocksAsync(
            SourceDatabase,
            OutputDirectory);

        var negative = exported.Files
            .Single(x => x.Contains("-N.json", StringComparison.Ordinal));

        using (var json = JsonDocument.Parse(File.ReadAllText(negative)))
        {
            Assert.Equal("n", json.RootElement.GetProperty("condition").GetString());
            Assert.Equal(
                "experimental",
                json.RootElement.GetProperty("studyPhase").GetString());
        }

        var importService = new ImportService(
            new TrainingStoreFactory(FreshDatabase));

        var result = await importService.ImportContentAsync(
            File.ReadAllText(negative));

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(StudyCondition.N, result.Document.Condition);
        Assert.Equal(StudyPhase.Experimental, result.Document.StudyPhase);
    }

    [Fact]
    public async Task ExportedBlocks_ReimportIntoAFreshDatabaseIdentically()
    {
        var original = Rows();

        await using (var store = new TrainingStore(SourceDatabase))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(original);
        }

        var exported = await ResearchApplication.ExportBlocksAsync(
            SourceDatabase,
            OutputDirectory);

        var importService = new ImportService(
            new TrainingStoreFactory(FreshDatabase));

        foreach (var file in exported.Files)
        {
            var result = await importService.ImportContentAsync(
                File.ReadAllText(file));

            Assert.Equal(ImportOutcome.Imported, result.Outcome);
        }

        var source = await LoadAsync(SourceDatabase);
        var fresh = await LoadAsync(FreshDatabase);

        Assert.Equal(source.Count, fresh.Count);

        for (var index = 0; index < source.Count; index++)
        {
            AssertSame(original[index], source[index]);
            AssertSame(source[index], fresh[index]);

            // The stored wall clock is the original UTC instant.
            Assert.Equal(
                original[index].TimestampUtc.Ticks,
                fresh[index].TimestampUtc.Ticks);
        }
    }

    private static async Task<IReadOnlyList<TrainingObservation>> LoadAsync(
        string databasePath)
    {
        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync();

        return (await store.LoadObservationsAsync())
            .OrderBy(x => x.SessionId, StringComparer.Ordinal)
            .ThenBy(x => x.BlockIndex)
            .ThenBy(x => x.TrialIndex)
            .ToList();
    }

    private static void AssertSame(
        TrainingObservation expected,
        TrainingObservation actual)
    {
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.ParticipantId, actual.ParticipantId);
        Assert.Equal(expected.GameId, actual.GameId);
        Assert.Equal(expected.ScenarioId, actual.ScenarioId);
        Assert.Equal(expected.TimestampUtc.Ticks, actual.TimestampUtc.Ticks);
        Assert.Equal(expected.DirectionDegrees, actual.DirectionDegrees, 10);
        Assert.Equal(expected.SpeedPixelsPerSecond, actual.SpeedPixelsPerSecond, 10);
        Assert.Equal(expected.SignedErrorRatio, actual.SignedErrorRatio, 10);
        Assert.Equal(expected.AcquisitionTimeMs, actual.AcquisitionTimeMs, 10);
        Assert.Equal(expected.Hit, actual.Hit);
        Assert.Equal(expected.MovementKind, actual.MovementKind);
        Assert.Equal(expected.Condition, actual.Condition);
        Assert.Equal(expected.StudyPhase, actual.StudyPhase);
        Assert.Equal(expected.IsReturnToBaseline, actual.IsReturnToBaseline);
        Assert.Equal(expected.IsWarmUp, actual.IsWarmUp);
        Assert.Equal(expected.BlockIndex, actual.BlockIndex);
        Assert.Equal(expected.TrialIndex, actual.TrialIndex);
        Assert.Equal(expected.StudyId, actual.StudyId);
        Assert.Equal(
            expected.GainWindowMilliseconds,
            actual.GainWindowMilliseconds);
        Assert.Equal(
            expected.TargetDistancePixels,
            actual.TargetDistancePixels);
        Assert.Equal(
            expected.TargetDiameterPixels,
            actual.TargetDiameterPixels);
        Assert.Equal(
            expected.AppliedGains?.ComputeHash(),
            actual.AppliedGains?.ComputeHash());

        // The importer records the derived hash when the source row omitted it.
        if (actual.GainsHash is not null)
        {
            Assert.Equal(actual.AppliedGains?.ComputeHash(), actual.GainsHash);
        }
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
