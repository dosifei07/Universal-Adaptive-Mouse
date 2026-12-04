using UAM.Cli;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

/// <summary>
/// `analyze --save` used to write observations straight into the training
/// store, bypassing provider terms, authorization and import provenance. It
/// must now take the same import path as every other write.
/// </summary>
public sealed class AnalyzeSaveTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-save-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public AnalyzeSaveTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    [Fact]
    public async Task AnalyzeSave_RecordsImportProvenance()
    {
        var file = WriteObservations("cli-save-1");

        var exit = await CliApplication.RunAsync(
            ["analyze", file, "--save", "--db", _databasePath]);

        Assert.Equal(0, exit);

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        var record = Assert.Single(await store.GetImportRecordsAsync());
        Assert.Equal(ProviderRegistry.CanonicalJson, record.Provider);
        Assert.Equal("cli-save-1", record.SourceSessionId);
        Assert.Equal(1, record.ObservationCount);
        Assert.Single(await store.GetSessionsAsync());
    }

    [Fact]
    public async Task AnalyzeSave_RepeatedFile_DoesNotWriteAgain()
    {
        var file = WriteObservations("cli-save-2");

        Assert.Equal(
            0,
            await CliApplication.RunAsync(
                ["analyze", file, "--save", "--db", _databasePath]));
        Assert.Equal(
            0,
            await CliApplication.RunAsync(
                ["analyze", file, "--save", "--db", _databasePath]));

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        var record = Assert.Single(await store.GetImportRecordsAsync());
        // The duplicate attempt touches provenance; it never writes rows again.
        Assert.Equal(2, record.ImportCount);
        Assert.Single(await store.GetSessionsAsync());
        Assert.Single(await store.LoadObservationsAsync());
    }

    private string WriteObservations(string sessionId)
    {
        var path = Path.Combine(_directory, $"{sessionId}.json");
        File.WriteAllText(
            path,
            $$"""
            [
              {
                "sessionId": "{{sessionId}}",
                "gameId": "valorant",
                "scenarioId": "gridshot",
                "timestampUtc": "2026-12-04T11:50:00Z",
                "directionDegrees": 0,
                "speedPixelsPerSecond": 650,
                "signedErrorRatio": 0.12,
                "acquisitionTimeMs": 320,
                "hit": true,
                "movementKind": "flick"
              }
            ]
            """);
        return path;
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
