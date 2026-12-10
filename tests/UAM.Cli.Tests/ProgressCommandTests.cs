using UAM.Cli;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

/// <summary>
/// The `progress` command. It reads the stored sessions and prints the same
/// trend the History page shows.
/// </summary>
public sealed class ProgressCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-progress-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ProgressCommandTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private async Task SeedAsync(
        params (string SessionId, double Error, int DaysAgo)[] sessions)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        var start = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var rows = new List<TrainingObservation>();

        foreach (var session in sessions)
        {
            for (var index = 0; index < 10; index++)
            {
                rows.Add(new TrainingObservation
                {
                    SessionId = session.SessionId,
                    GameId = "valorant",
                    ScenarioId = "gridshot",
                    TimestampUtc = start
                        .AddDays(-session.DaysAgo)
                        .AddSeconds(index),
                    DirectionDegrees = 0,
                    SpeedPixelsPerSecond = 650,
                    SignedErrorRatio = session.Error,
                    AcquisitionTimeMs = 400,
                    Hit = true,
                    MovementKind = MovementKind.Flick,
                    BlockIndex = 0,
                    TrialIndex = index
                });
            }
        }

        await store.SaveObservationsAsync(rows);
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(
        params string[] args)
    {
        var original = Console.Out;
        using var writer = new StringWriter();
        Console.SetOut(writer);

        try
        {
            var exit = await CliApplication.RunAsync(args);
            return (exit, writer.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public async Task Progress_PrintsTheSessionTrend()
    {
        await SeedAsync(("s1", 0.15, 3), ("s2", 0.12, 2), ("s3", 0.09, 1));

        var (exit, output) = await RunAsync("progress", "--db", _databasePath);

        Assert.Equal(0, exit);
        Assert.Contains("SESSION PROGRESS", output);
        Assert.Contains("s3", output);
        Assert.Contains("Trend: improving", output);
        Assert.Contains("-40.0%", output);
        Assert.Contains("-0.0300", output);
        Assert.Contains("Best: s3", output);
        Assert.Contains("30 scored trials", output);
        Assert.DoesNotContain("Plateau", output);
    }

    [Fact]
    public async Task Progress_CallsANoisyTrendFlat()
    {
        await SeedAsync(("s1", 0.10, 3), ("s2", 0.18, 2), ("s3", 0.09, 1));

        var (exit, output) = await RunAsync("progress", "--db", _databasePath);

        Assert.Equal(0, exit);
        Assert.Contains("Trend: flat", output);
        Assert.Contains("0.1000 -> 0.0900 across 3 sessions", output);
        Assert.Contains("smaller than the spread, so it is noise", output);
        Assert.DoesNotContain("Error:", output);
    }

    [Fact]
    public async Task Progress_ReportsWhenFewerThanThreeSessionsExist()
    {
        await SeedAsync(("only", 0.10, 1));

        var (exit, output) = await RunAsync("progress", "--db", _databasePath);

        Assert.Equal(0, exit);
        Assert.Contains("not enough sessions", output);
    }

    [Fact]
    public async Task Progress_PrintsJsonWhenAsked()
    {
        await SeedAsync(("s1", 0.15, 3), ("s2", 0.12, 2), ("s3", 0.09, 1));

        var (exit, output) = await RunAsync(
            "progress",
            "--game",
            "valorant",
            "--json",
            "--db",
            _databasePath);

        Assert.Equal(0, exit);
        Assert.Contains("\"sessionCount\": 3", output.ReplaceLineEndings("\n"));
        Assert.Contains("\"hasTrend\": true", output.ReplaceLineEndings("\n"));
        Assert.Contains("\"bestSession\"", output);
        Assert.Contains("\"meanAbsoluteErrorRatio\"", output);
    }

    [Fact]
    public async Task Progress_OnAnEmptyDatabaseSaysSo()
    {
        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
        }

        var (exit, output) = await RunAsync("progress", "--db", _databasePath);

        Assert.Equal(0, exit);
        Assert.Contains("No sessions with scored trials", output);
    }

    [Fact]
    public async Task Progress_IgnoresAnUnknownOption()
    {
        var (exit, output) = await RunAsync("progress", "--week", "2");

        Assert.Equal(1, exit);
        Assert.Empty(output);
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
