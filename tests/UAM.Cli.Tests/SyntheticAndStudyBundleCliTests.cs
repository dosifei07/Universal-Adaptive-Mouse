using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

/// <summary>
/// Item 3 and item 8 CLI entry points: deterministic synthetic dataset
/// generation and de-identified study bundle export from a seeded database.
/// </summary>
public sealed class SyntheticAndStudyBundleCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-synthetic-tests",
        Guid.NewGuid().ToString("N"));

    public SyntheticAndStudyBundleCliTests()
    {
        Directory.CreateDirectory(_directory);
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

    [Fact]
    public async Task Synthetic_IsDeterministicAndSplitsSessionsIntoDocuments()
    {
        var first = Path.Combine(_directory, "first");
        var second = Path.Combine(_directory, "second");

        Assert.Equal(0, await CliApplication.RunAsync(
            ["synthetic", "--out", first, "--observations", "12",
             "--sessions", "3", "--seed", "42"]));
        Assert.Equal(0, await CliApplication.RunAsync(
            ["synthetic", "--out", second, "--observations", "12",
             "--sessions", "3", "--seed", "42"]));

        var firstFiles = Directory.GetFiles(first, "*.json")
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        var secondFiles = Directory.GetFiles(second, "*.json")
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(3, firstFiles.Count);
        Assert.Equal(
            firstFiles.Select(Path.GetFileName),
            secondFiles.Select(Path.GetFileName));

        var total = 0;
        foreach (var file in firstFiles)
        {
            var other = Path.Combine(second, Path.GetFileName(file));
            Assert.Equal(
                await File.ReadAllTextAsync(file),
                await File.ReadAllTextAsync(other));
            var document = UAM.Core.Serialization.TrainingDocumentJson
                .Deserialize(await File.ReadAllTextAsync(file));
            Assert.Equal(ProviderRegistry.CanonicalJson, document.Provider);
            Assert.Equal("synthetic-generator", document.CaptureMethod);
            Assert.NotEmpty(document.Observations);
            total += document.Observations.Count;
        }
        Assert.Equal(12, total);
    }

    [Fact]
    public async Task Synthetic_RejectsInvalidObservationCount()
    {
        var exit = await CliApplication.RunAsync(
            ["synthetic", "--out", Path.Combine(_directory, "bad"),
             "--observations", "0"]);

        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task StudyBundle_ExportsDeidentifiedFixtureFromDatabase()
    {
        var database = Path.Combine(_directory, "uam.db");
        await using (var store = new TrainingStore(database))
        {
            await store.InitializeAsync();
            await store.SaveObservationsAsync(
            [
                new TrainingObservation
                {
                    SessionId = "raw-session-secret",
                    GameId = "valorant",
                    ScenarioId = "gridshot",
                    ParticipantId = "raw-participant-secret",
                    TimestampUtc = new DateTime(
                        2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
                    DirectionDegrees = 0,
                    SpeedPixelsPerSecond = 650,
                    SignedErrorRatio = 0.1,
                    AcquisitionTimeMs = 300,
                    Hit = true,
                    MovementKind = MovementKind.Flick
                }
            ]);
        }

        var output = Path.Combine(_directory, "bundle");
        var exit = await CliApplication.RunAsync(
        [
            "study-bundle", "--db", database, "--out", output,
            "--game", "valorant", "--study", "uam-v0.4",
            "--salt", "cli-salt", "--protocol-revision", "rev-9"
        ]);

        Assert.Equal(0, exit);
        var manifestPath = Path.Combine(output, "manifest.json");
        Assert.True(File.Exists(manifestPath));
        using var manifest = JsonDocument.Parse(
            await File.ReadAllTextAsync(manifestPath));
        Assert.Equal(
            "rev-9",
            manifest.RootElement.GetProperty("protocolRevision").GetString());
        Assert.Equal(
            "uam-v0.4",
            manifest.RootElement.GetProperty("studyId").GetString());
        var observations = await File.ReadAllTextAsync(
            Path.Combine(output, "observations.json"));
        Assert.DoesNotContain("raw-session-secret", observations);
        Assert.DoesNotContain("raw-participant-secret", observations);
    }
}
