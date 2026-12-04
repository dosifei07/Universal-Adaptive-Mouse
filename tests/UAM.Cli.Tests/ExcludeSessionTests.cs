using UAM.Cli;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

public sealed class ExcludeSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-exclude-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ExcludeSessionTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    [Fact]
    public async Task ExcludeSession_TagsEveryRowAndWritesTheAuditLog()
    {
        await SeedAsync("session-1", count: 2);

        var exit = await CliApplication.RunAsync(
        [
            "exclude-session",
            "session-1",
            "--reason",
            "participant withdrew",
            "--actor",
            "researcher-1",
            "--db",
            _databasePath
        ]);

        Assert.Equal(0, exit);

        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
            var observations = await store.LoadObservationsAsync();

            Assert.Equal(2, observations.Count);
            Assert.All(observations, row =>
                Assert.Equal("participant withdrew", row.ExclusionReason));
        }

        var auditPath = Path.Combine(
            Path.GetDirectoryName(_databasePath)!,
            "uam-exclusions.log");
        Assert.True(File.Exists(auditPath));

        var audit = await File.ReadAllTextAsync(auditPath);
        Assert.Contains("\"sessionId\":\"session-1\"", audit);
        Assert.Contains("\"reason\":\"participant withdrew\"", audit);
        Assert.Contains("\"actor\":\"researcher-1\"", audit);
        Assert.Contains("\"rowCount\":2", audit);
    }

    [Fact]
    public async Task ExcludeSession_RequiresAReasonAndRefusesAnUnknownSession()
    {
        await SeedAsync("session-1", count: 1);

        Assert.Equal(
            1,
            await CliApplication.RunAsync(
                ["exclude-session", "session-1", "--db", _databasePath]));

        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
            var observation = Assert.Single(await store.LoadObservationsAsync());
            Assert.Null(observation.ExclusionReason);
        }

        Assert.Equal(
            1,
            await CliApplication.RunAsync(
            [
                "exclude-session",
                "missing",
                "--reason",
                "not stored",
                "--db",
                _databasePath
            ]));

        Assert.False(File.Exists(Path.Combine(
            Path.GetDirectoryName(_databasePath)!,
            "uam-exclusions.log")));
    }

    private async Task SeedAsync(string sessionId, int count)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        await store.SaveObservationsAsync(
            Enumerable.Range(0, count)
                .Select(index => new TrainingObservation
                {
                    SessionId = sessionId,
                    GameId = "uam-lab",
                    ScenarioId = "2d-flick-grid",
                    ParticipantId = "participant-1",
                    TimestampUtc = new DateTime(
                        2026,
                        12,
                        4,
                        10,
                        0,
                        index,
                        DateTimeKind.Utc),
                    DirectionDegrees = 0,
                    SpeedPixelsPerSecond = 650,
                    SignedErrorRatio = 0.1,
                    AcquisitionTimeMs = 300,
                    Hit = true,
                    MovementKind = MovementKind.Flick,
                    Condition = StudyCondition.A,
                    StudyPhase = StudyPhase.Calibration,
                    BlockIndex = 0,
                    TrialIndex = index,
                    StudyId = StudyIds.UamV04
                })
                .ToList());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
