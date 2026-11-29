using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 14.1: schema 1.1 tags documents and observations with the
/// study id and the gain-selection window, and those values survive the JSON
/// and SQLite round trips. Version 1.0 documents stay valid.
/// </summary>
public sealed class V04SchemaTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-v04-schema-tests",
        Guid.NewGuid().ToString("N"));

    public V04SchemaTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    private static TrainingObservation Observation() => new()
    {
        SessionId = "schema-session",
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = Now,
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.1,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private static TrainingDocument Document() => new()
    {
        Provider = ProviderRegistry.UamLab,
        CaptureMethod = LabSessionEngine.CaptureMethod,
        SourceSessionId = "schema-session",
        StudyId = StudyIds.UamV04,
        GainWindowMilliseconds = 40,
        Observations = [Observation()]
    };

    [Fact]
    public void Document_RoundTripsStudyIdAndGainWindow()
    {
        var json = TrainingDocumentJson.Serialize(Document());
        var loaded = TrainingDocumentJson.Deserialize(json);

        Assert.Equal(StudyIds.UamV04, loaded.StudyId);
        Assert.Equal(40, loaded.GainWindowMilliseconds);

        var observation = Assert.Single(loaded.Observations);
        Assert.Equal(StudyIds.UamV04, observation.StudyId);
        Assert.Equal(40, observation.GainWindowMilliseconds);
    }

    [Fact]
    public void LegacyDocument_WithoutStudyMetadata_RemainsValid()
    {
        var document = Document() with
        {
            SchemaVersion = "1.0",
            StudyId = null,
            GainWindowMilliseconds = null
        };

        var json = TrainingDocumentJson.Serialize(document);
        var loaded = TrainingDocumentJson.Deserialize(json);

        Assert.Null(loaded.StudyId);
        Assert.Null(loaded.GainWindowMilliseconds);
        Assert.Null(Assert.Single(loaded.Observations).StudyId);
        Assert.Null(Assert.Single(loaded.Observations).GainWindowMilliseconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidGainWindow_IsRejected(double window)
    {
        var document = Document() with { GainWindowMilliseconds = window };

        Assert.Throws<JsonException>(
            () => TrainingDocumentJson.Serialize(document));
    }

    [Fact]
    public async Task Store_RoundTripsStudyMetadataOnObservationsAndSessions()
    {
        var observation = Observation() with
        {
            StudyId = StudyIds.UamV04,
            GainWindowMilliseconds = 40
        };

        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            Assert.Equal(1, (await store.SaveObservationsAsync([observation])).SavedCount);
        }

        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();

            var loaded = Assert.Single(await store.LoadObservationsAsync());
            Assert.Equal(StudyIds.UamV04, loaded.StudyId);
            Assert.Equal(40, loaded.GainWindowMilliseconds);

            var session = Assert.Single(await store.GetSessionsAsync());
            Assert.Equal(StudyIds.UamV04, session.StudyId);
            Assert.Equal(40, session.GainWindowMilliseconds);
        }
    }

    [Fact]
    public async Task ImportRecord_CarriesStudyMetadata()
    {
        var service = new ImportService(new TrainingStoreFactory(DatabasePath));

        var result = await service.ImportContentAsync(
            TrainingDocumentJson.Serialize(Document()));

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(StudyIds.UamV04, result.Record!.StudyId);
        Assert.Equal(40, result.Record.GainWindowMilliseconds);

        var record = Assert.Single(await service.GetImportsAsync());
        Assert.Equal(StudyIds.UamV04, record.StudyId);
        Assert.Equal(40, record.GainWindowMilliseconds);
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
