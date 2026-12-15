using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

/// <summary>
/// Two UAM processes can share one database file: the app and the CLI, or two
/// CLI runs. These tests start real child processes and hold real SQLite
/// locks, so they exercise the busy retry and the cross-process cache
/// fingerprint instead of an in-process fake.
/// </summary>
public sealed class ConcurrencyStressTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-concurrency-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ConcurrencyStressTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    [Fact]
    public async Task ConcurrentProcesses_ImportAndReadOneDatabase_WithoutLostRows()
    {
        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
        }

        var factory = new TrainingStoreFactory(_databasePath);
        var options = new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            ApprovedBy = "concurrency-test"
        };
        var dashboard = new DashboardService(factory, options);

        Assert.Equal(0, (await dashboard.GetCountsAsync()).ObservationCount);

        const int writerCount = 4;
        const int perWriter = 15;

        var documents = Enumerable.Range(0, writerCount)
            .Select(index => WriteDocument($"stress-{index}", perWriter))
            .ToList();

        var writers = documents
            .Select(path => StartCli("import", path, "--db", _databasePath))
            .ToList();

        var readers = Enumerable.Range(0, 3)
            .Select(_ => StartCli("sessions", "--db", _databasePath))
            .ToList();

        var previous = 0;

        while (writers.Any(x => !x.Process.HasExited))
        {
            var counts = await dashboard.GetCountsAsync();

            Assert.True(
                counts.ObservationCount >= previous,
                "A cached read went backwards while another process wrote.");

            previous = counts.ObservationCount;
            await Task.Delay(20);
        }

        foreach (var writer in writers)
        {
            await FinishAsync(writer);
        }

        foreach (var reader in readers)
        {
            await FinishAsync(reader);
        }

        var expected = writerCount * perWriter;

        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
            Assert.Equal(expected, (await store.LoadObservationsAsync()).Count);
            Assert.Equal(writerCount, (await store.GetImportRecordsAsync()).Count);
            Assert.Equal(writerCount, (await store.GetSessionsAsync()).Count);
        }

        Assert.Equal(
            expected,
            (await dashboard.GetCountsAsync()).ObservationCount);
    }

    [Fact]
    public async Task Write_WaitsForAnotherConnection_ThenSucceeds()
    {
        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
        }

        await using var locker = OpenLocker();
        await BeginImmediateAsync(locker);

        var write = Task.Run(
            async () =>
            {
                await using var store = new TrainingStore(_databasePath);
                await store.InitializeAsync();
                return await store.SaveObservationsAsync(
                    CreateObservations("retry-session", 2));
            });

        // Hold the write lock past the one-second busy wait of the first
        // attempt, so the write succeeds only because it retried.
        await Task.Delay(1400);

        await using (var rollback = locker.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK;";
            await rollback.ExecuteNonQueryAsync();
        }

        var result = await write;

        Assert.Equal(2, result.SavedCount);
    }

    [Fact]
    public async Task Write_ReportsClearMessageWhenTheDatabaseStaysLocked()
    {
        await using (var store = new TrainingStore(_databasePath))
        {
            await store.InitializeAsync();
        }

        await using var locker = OpenLocker();
        await BeginImmediateAsync(locker);

        await using var blocked = new TrainingStore(_databasePath);
        await blocked.InitializeAsync();

        var error = await Assert.ThrowsAsync<DatabaseBusyException>(
            () => blocked.SaveObservationsAsync(
                CreateObservations("busy-session", 1)));

        Assert.Contains("another UAM window or command", error.Message);
        Assert.Contains("Wait a moment", error.Message);
        Assert.Contains("No data was lost", error.Message);
        Assert.Equal(_databasePath, error.DatabasePath);
    }

    private SqliteConnection OpenLocker()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static async Task BeginImmediateAsync(SqliteConnection connection)
    {
        await using var begin = connection.CreateCommand();
        begin.CommandText = "BEGIN IMMEDIATE;";
        await begin.ExecuteNonQueryAsync();
    }

    private static IReadOnlyList<TrainingObservation> CreateObservations(
        string sessionId,
        int count)
    {
        var start = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

        return Enumerable.Range(0, count)
            .Select(index => new TrainingObservation
            {
                SessionId = sessionId,
                GameId = "valorant",
                ScenarioId = "gridshot",
                TimestampUtc = start.AddSeconds(index),
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.12,
                AcquisitionTimeMs = 320,
                Hit = true,
                MovementKind = MovementKind.Flick
            })
            .ToList();
    }

    private string WriteDocument(string sessionId, int observations)
    {
        var builder = new StringBuilder();

        builder.AppendLine("{");
        builder.AppendLine("  \"schemaVersion\": \"1.0\",");
        builder.AppendLine("  \"provider\": \"canonical-json\",");
        builder.AppendLine("  \"captureMethod\": \"json-import\",");
        builder.AppendLine($"  \"sourceSessionId\": \"{sessionId}\",");
        builder.AppendLine("  \"observations\": [");

        var start = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        for (var index = 0; index < observations; index++)
        {
            var comma = index == observations - 1 ? string.Empty : ",";

            builder.AppendLine("    {");
            builder.AppendLine($"      \"sessionId\": \"{sessionId}\",");
            builder.AppendLine("      \"gameId\": \"valorant\",");
            builder.AppendLine("      \"scenarioId\": \"gridshot\",");
            builder.AppendLine(
                "      \"timestampUtc\": \"" +
                start.AddSeconds(index).ToString(
                    "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture) +
                "\",");
            builder.AppendLine(
                $"      \"directionDegrees\": {index % 8 * 45},");
            builder.AppendLine("      \"speedPixelsPerSecond\": 650,");
            builder.AppendLine("      \"signedErrorRatio\": 0.12,");
            builder.AppendLine("      \"acquisitionTimeMs\": 320,");
            builder.AppendLine("      \"hit\": true,");
            builder.AppendLine("      \"movementKind\": \"flick\"");
            builder.AppendLine("    }" + comma);
        }

        builder.AppendLine("  ]");
        builder.AppendLine("}");

        var path = Path.Combine(_directory, sessionId + ".json");
        File.WriteAllText(path, builder.ToString());
        return path;
    }

    private static RunningCli StartCli(params string[] args)
    {
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");

        if (string.IsNullOrWhiteSpace(dotnet))
        {
            dotnet = "dotnet";
        }

        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add(typeof(CliApplication).Assembly.Location);

        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start the CLI.");

        return new RunningCli
        {
            Process = process,
            Output = process.StandardOutput.ReadToEndAsync(),
            Error = process.StandardError.ReadToEndAsync()
        };
    }

    private static async Task<string> FinishAsync(RunningCli cli)
    {
        await cli.Process.WaitForExitAsync();

        var output = await cli.Output;
        var error = await cli.Error;

        Assert.True(
            cli.Process.ExitCode == 0,
            $"The CLI exited {cli.Process.ExitCode}. {output} {error}");

        return output;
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

    private sealed class RunningCli
    {
        public required Process Process { get; init; }

        public required Task<string> Output { get; init; }

        public required Task<string> Error { get; init; }
    }
}
