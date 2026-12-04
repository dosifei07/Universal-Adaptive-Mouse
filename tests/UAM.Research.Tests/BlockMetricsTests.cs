using UAM.Core.Models;
using UAM.Data;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol sections 7 and 15: the research export also writes per-block
/// metrics, one row per block, with the participant, exclusions and per-sector
/// bias alongside the canonical documents.
/// </summary>
public sealed class BlockMetricsTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-block-metrics-tests",
        Guid.NewGuid().ToString("N"));

    public BlockMetricsTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    private string OutputDirectory => Path.Combine(_directory, "blocks");

    private static TrainingObservation Observation(
        int trialIndex,
        int sector,
        bool isWarmUp = false,
        double errorRatio = 0.1,
        bool hit = true) => new()
    {
        SessionId = "session-a",
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        ParticipantId = "participant-1",
        TimestampUtc = Now.AddMilliseconds(trialIndex * 250),
        DirectionDegrees = sector * 45.0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = hit,
        MovementKind = MovementKind.Flick,
        Condition = StudyCondition.A,
        StudyPhase = StudyPhase.Experimental,
        IsWarmUp = isWarmUp,
        BlockIndex = 1,
        TrialIndex = trialIndex,
        StudyId = StudyIds.UamV04,
        GainWindowMilliseconds = 40,
        TargetDistancePixels = 150,
        TargetDiameterPixels = 20,
        AppliedGains = LabGainSet.Neutral()
    };

    private static List<TrainingObservation> TwentyTrials() =>
        Enumerable.Range(0, 20)
            .Select(x => Observation(
                x,
                x % 8,
                isWarmUp: x == 0,
                errorRatio: x >= 17 ? 0.3 : 0.1,
                hit: x != 18))
            .ToList();

    [Fact]
    public void Compute_ExcludesWarmUpAndTheFirstTrialsOfTheBlock()
    {
        var metrics = BlockMetrics.Compute(
            TwentyTrials(),
            warmUpTrialsPerBlock: 16);

        Assert.Equal("participant-1", metrics.ParticipantId);
        Assert.Equal("session-a", metrics.SessionId);
        Assert.Equal(1, metrics.BlockIndex);
        Assert.Equal(StudyCondition.A, metrics.Condition);
        Assert.Equal(20, metrics.TrialCount);

        // One warm-up row plus the first 16 scored trials are excluded.
        Assert.Equal(17, metrics.ExcludedCount);
        Assert.Equal(3, metrics.ScoredCount);

        Assert.Equal(2.0 / 3.0, metrics.HitRate, 10);
        Assert.Equal(300, metrics.MeanMovementTimeMs, 10);
        Assert.True(metrics.ThroughputBitsPerSecond > 0);
    }

    [Fact]
    public void Compute_ReportsPerSectorBiasForEverySector()
    {
        var metrics = BlockMetrics.Compute(
            TwentyTrials(),
            warmUpTrialsPerBlock: 16);

        Assert.Equal(8, metrics.SectorBias.Count);

        // The last three trials are sectors 1, 2 and 3 with error 0.3.
        Assert.Equal(0.3, metrics.SectorBias[1]!.Value, 10);
        Assert.Equal(0.3, metrics.SectorBias[2]!.Value, 10);
        Assert.Equal(0.3, metrics.SectorBias[3]!.Value, 10);

        Assert.Null(metrics.SectorBias[5]);
        Assert.Equal(0.3, metrics.MeanAbsoluteErrorRatio, 10);
    }

    [Fact]
    public void Compute_UsesParticipantFromTheRows()
    {
        var rows = TwentyTrials();
        rows[0] = rows[0] with { ParticipantId = null };

        var metrics = BlockMetrics.Compute(rows, warmUpTrialsPerBlock: 16);

        Assert.Equal("participant-1", metrics.ParticipantId);
    }

    [Fact]
    public void Compute_ExcludesRowsFromTaggedSessions()
    {
        var rows = TwentyTrials()
            .Select(row => row with
            {
                ExclusionReason =
                    StudyExclusionReasons.PointerConfinementUnavailable
            })
            .ToList();

        var exception = Assert.Throws<ArgumentException>(
            () => BlockMetrics.Compute(rows, warmUpTrialsPerBlock: 16));

        Assert.Contains("exclusions", exception.Message);

        rows[1] = rows[1] with { ExclusionReason = null };

        // Even a single included trial keeps the block analysable; the tagged
        // rows never contribute to the count.
        var metrics = BlockMetrics.Compute(rows, warmUpTrialsPerBlock: 0);

        // Every recorded row is counted; tagged rows are excluded from scoring.
        Assert.Equal(20, metrics.TrialCount);
        Assert.Equal(19, metrics.ExcludedCount);
        Assert.Equal(1, metrics.ScoredCount);
    }

    [Fact]
    public void Csv_WritesAHeaderAndInvariantRows()
    {
        var metrics = BlockMetrics.Compute(
            TwentyTrials(),
            warmUpTrialsPerBlock: 16);

        var csv = BlockMetricsCsv.Serialize([metrics]);
        var lines = csv.TrimEnd().Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.StartsWith(
            "participantId,sessionId,blockIndex,condition,studyPhase," +
            "isReturnToBaseline,trialCount,excludedCount,scoredCount," +
            "throughputBitsPerSecond,meanMovementTimeMs,hitRate," +
            "meanAbsoluteErrorRatio,sector0Bias",
            lines[0]);

        Assert.Equal(8, metrics.SectorBias.Count);
        Assert.Contains(",A,experimental,false,20,17,3,", lines[1]);
        Assert.Contains("participant-1,session-a,1,", lines[1]);
    }

    [Fact]
    public async Task Export_WritesTheMetricsCsvNextToTheDocuments()
    {
        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(TwentyTrials());
        }

        var exported = await ResearchApplication.ExportBlocksAsync(
            DatabasePath,
            OutputDirectory);

        Assert.Single(exported.Files);
        Assert.NotNull(exported.MetricsFile);
        Assert.True(File.Exists(exported.MetricsFile));

        var lines = File.ReadAllText(exported.MetricsFile!)
            .TrimEnd()
            .Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("participantId,sessionId,blockIndex", lines[0]);
        Assert.StartsWith("participant-1,session-a,1,A,experimental,false",
            lines[1]);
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
