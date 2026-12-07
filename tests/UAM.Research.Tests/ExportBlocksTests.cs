using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;

namespace UAM.Research.Tests;

/// <summary>
/// The research executable must be able to export stored blocks as canonical
/// documents, one per block, without going through the application or UI.
/// </summary>
public sealed class ExportBlocksTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-research-tests",
        Guid.NewGuid().ToString("N"));

    public ExportBlocksTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    private string OutputPath => Path.Combine(_directory, "blocks");

    private static TrainingObservation Observation(
        string sessionId,
        int blockIndex,
        int trialIndex,
        StudyCondition condition,
        StudyPhase phase,
        bool isReturnToBaseline = false,
        LabGainSet? gains = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        TimestampUtc = Now.AddSeconds(trialIndex),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.05,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        IsReturnToBaseline = isReturnToBaseline,
        BlockIndex = blockIndex,
        TrialIndex = trialIndex,
        StudyId = StudyIds.UamV04,
        GainWindowMilliseconds = 40,
        TargetDistancePixels = 150,
        TargetDiameterPixels = 20,
        AppliedGains = gains
    };

    private static LabGainSet AdjustedGains() => new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, _ => 1.01),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, _ => 0.99)
    };

    [Fact]
    public async Task ExportBlocks_WritesOneCanonicalDocumentPerBlock()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("session-a", 1, 0, StudyCondition.A,
                    StudyPhase.Experimental),
                Observation("session-a", 1, 1, StudyCondition.A,
                    StudyPhase.Experimental),
                Observation("session-a", 2, 0, StudyCondition.D,
                    StudyPhase.Experimental, gains: AdjustedGains()),
                Observation("session-b", 0, 0, StudyCondition.A,
                    StudyPhase.Calibration)
            ]);
        }

        var result = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);

        Assert.Equal(3, result.Files.Count);
        Assert.Equal(4, result.ObservationCount);

        var documents = result.Files
            .Select(path => TrainingDocumentJson.Deserialize(
                File.ReadAllText(path)))
            .OrderBy(x => x.SourceSessionId, StringComparer.Ordinal)
            .ThenBy(x => x.BlockIndex)
            .ToList();

        Assert.Equal(3, documents.Count);
        Assert.Single(documents, x =>
            x.SourceSessionId == "session-a" &&
            x.BlockIndex == 2 &&
            x.Condition == StudyCondition.D &&
            x.StudyId == StudyIds.UamV04 &&
            x.GainWindowMilliseconds == 40 &&
            x.Observations.Count == 1);

        Assert.Equal(
            2,
            documents.Single(x =>
                x.SourceSessionId == "session-a" &&
                x.BlockIndex == 1).Observations.Count);

        Assert.Contains(documents, x =>
            x.SourceSessionId == "session-b" &&
            x.StudyPhase == StudyPhase.Calibration);
    }

    [Fact]
    public async Task ExportBlocks_AttemptIdsWriteSeparateFiles()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("p-calibration-1", 1, 0, StudyCondition.A,
                    StudyPhase.Calibration),
                Observation("p-calibration-1", 1, 1, StudyCondition.A,
                    StudyPhase.Calibration),
                Observation("p-calibration-1-attempt-2", 1, 0, StudyCondition.A,
                    StudyPhase.Calibration),
                Observation("p-calibration-1-attempt-2", 1, 1, StudyCondition.A,
                    StudyPhase.Calibration)
            ]);
        }

        var result = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);

        Assert.Equal(2, result.Files.Count);
        Assert.Equal(2, result.Files.Distinct(StringComparer.Ordinal).Count());
        Assert.All(result.Files, path => Assert.True(File.Exists(path)));
        Assert.Contains(
            result.Files,
            path => Path.GetFileName(path) ==
                "p-calibration-1-block-1-Calibration-A.json");
        Assert.Contains(
            result.Files,
            path => Path.GetFileName(path) ==
                "p-calibration-1-attempt-2-block-1-Calibration-A.json");

        var metrics = await File.ReadAllTextAsync(result.MetricsFile!);
        Assert.Equal(3, metrics.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task ExportBlocks_IsDeterministicAndOverwritesTheSameFiles()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("session-a", 1, 0, StudyCondition.A,
                    StudyPhase.Experimental)
            ]);
        }

        var first = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);
        var second = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);

        Assert.Equal(first.Files, second.Files);
        Assert.Equal(
            File.ReadAllText(first.Files[0]),
            File.ReadAllText(second.Files[0]));
    }

    [Fact]
    public async Task ExportBlocks_OmitsTaggedSessionsFromDocumentsAndMetrics()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("included", 0, 0, StudyCondition.A,
                    StudyPhase.Experimental),
                Observation("tagged", 0, 0, StudyCondition.A,
                    StudyPhase.Experimental) with
                {
                    ExclusionReason =
                        StudyExclusionReasons.PointerConfinementUnavailable
                }
            ]);
        }

        var result = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);

        Assert.Single(result.Files);
        Assert.Equal(1, result.ObservationCount);

        var document = TrainingDocumentJson.Deserialize(
            File.ReadAllText(result.Files[0]));
        Assert.Equal("included", document.SourceSessionId);

        var metrics = File.ReadAllText(result.MetricsFile!);
        Assert.Contains("included", metrics, StringComparison.Ordinal);
        Assert.DoesNotContain("tagged", metrics, StringComparison.Ordinal);

        var exclusions = File.ReadAllText(result.ExclusionsFile);
        Assert.Contains("tagged", exclusions, StringComparison.Ordinal);
        Assert.Contains(
            StudyExclusionReasons.PointerConfinementUnavailable,
            exclusions,
            StringComparison.Ordinal);
        Assert.Contains(",experimental,", exclusions, StringComparison.Ordinal);
        Assert.DoesNotContain("signedErrorRatio", exclusions);
    }

    [Fact]
    public async Task ExportBlocks_WritesExclusionsCsvWithoutTrialData()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("excluded-a", 0, 0, StudyCondition.A,
                    StudyPhase.Calibration) with
                {
                    ParticipantId = "participant-1",
                    ExclusionReason = "operator-requested"
                },
                Observation("excluded-a", 0, 1, StudyCondition.A,
                    StudyPhase.Calibration) with
                {
                    ParticipantId = "participant-1",
                    ExclusionReason = "operator-requested"
                },
                Observation("excluded-b", 0, 0, StudyCondition.A,
                    StudyPhase.Experimental) with
                {
                    ParticipantId = "participant-2",
                    ExclusionReason = "confinement, unavailable"
                }
            ]);
        }

        var result = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputPath);

        Assert.Empty(result.Files);
        Assert.True(File.Exists(result.ExclusionsFile));

        var lines = File.ReadAllText(result.ExclusionsFile)
            .TrimEnd()
            .Split('\n');

        Assert.Equal(3, lines.Length);
        Assert.Equal("participantId,sessionId,plan,reason,rowCount", lines[0]);
        Assert.Equal(
            "participant-1,excluded-a,calibration,operator-requested,2",
            lines[1]);
        Assert.Equal(
            "participant-2,excluded-b,experimental,\"confinement, unavailable\",1",
            lines[2]);
        Assert.DoesNotContain("signedErrorRatio", lines[0]);
    }

    [Fact]
    public async Task RunAsync_ExportBlocksCommandSucceeds()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                Observation("session-a", 1, 0, StudyCondition.A,
                    StudyPhase.Experimental)
            ]);
        }

        var exitCode = await ResearchApplication.RunAsync(
        [
            "export-blocks",
            "--db", DatabasePath,
            "--out", OutputPath
        ]);

        Assert.Equal(0, exitCode);

        // One canonical document plus the metrics and exclusions CSVs.
        Assert.Equal(3, Directory.GetFiles(OutputPath).Length);
    }

    [Fact]
    public async Task RunAsync_RejectsUnknownOrIncompleteCommands()
    {
        Assert.Equal(1, await ResearchApplication.RunAsync([]));
        Assert.Equal(1, await ResearchApplication.RunAsync(["export-blocks"]));
        Assert.Equal(
            1,
            await ResearchApplication.RunAsync(["unknown", "--db", DatabasePath]));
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
