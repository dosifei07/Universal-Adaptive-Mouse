using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 7: recommendation evidence (contributors, leave-one-game prior
/// influence, dispersion, tracking quality, calibrated confidence and
/// persistence) and item 8: de-identified study bundle export.
/// </summary>
public sealed class EvidenceAndStudyBundleTests : IDisposable
{
    private static readonly DateTime Start =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-evidence-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;
    private readonly TrainingStoreFactory _factory;
    private readonly UamApplicationOptions _options;

    public EvidenceAndStudyBundleTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _factory = new TrainingStoreFactory(_databasePath);
        _options = new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            ApprovedBy = "evidence-test"
        };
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

    private static TrainingObservation Observation(
        string gameId,
        string sessionId,
        int index,
        double error,
        string? participant = "participant-1") => new()
    {
        SessionId = sessionId,
        GameId = gameId,
        ScenarioId = "gridshot",
        ParticipantId = participant,
        TimestampUtc = Start.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = error,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private async Task SeedTwoGamesAsync()
    {
        var observations = new List<TrainingObservation>();
        for (var i = 0; i < 60; i++)
        {
            var jitter = (i % 5 - 2) * 0.01;
            observations.Add(Observation(
                "valorant", "session-v", i, 0.20 + jitter, "raw-participant-secret"));
            observations.Add(Observation(
                "cs2", "session-c", i, -0.10 + jitter, "raw-participant-secret"));
        }

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();
        await store.SaveObservationsAsync(observations);
    }

    [Fact]
    public async Task Recommendation_IncludesContributorsPriorInfluenceAndQualityEvidence()
    {
        await SeedTwoGamesAsync();
        var analysis = new AnalysisService(_factory, _options);
        var service = new OptimizationService(_factory, analysis, _options);

        var stored = await service.GenerateAsync("valorant");

        var evidence = stored.Recommendation.Evidence;
        Assert.NotNull(evidence);
        Assert.Equal(2, evidence!.ContributingGames.Count);
        Assert.Contains(
            evidence.ContributingGames,
            x => x.GameId == "valorant" && x.SessionCount == 1 && x.ObservationCount == 60);
        Assert.Contains(
            evidence.ContributingGames,
            x => x.GameId == "cs2" && x.ObservationCount == 60);
        Assert.True(evidence.GameObservationCount >= 60);
        Assert.True(evidence.PriorObservationCount > 0);
        Assert.True(evidence.PriorInfluenceShare > 0);
        Assert.True(evidence.MeanCrossSessionReliability >= 0);
        Assert.False(string.IsNullOrWhiteSpace(evidence.TrackingQuality));
        Assert.Contains("valorant", evidence.Summary);
        Assert.Equal(11, evidence.Estimates.Count);
        Assert.Contains(evidence.Estimates, x => x.Kind == "direction" && x.Sector == 0);
        Assert.Contains(evidence.Estimates, x => x.Kind == "speed" && x.Band is not null);

        var direction = evidence.Estimates.Single(x => x.Kind == "direction" && x.Sector == 0);
        Assert.Equal(60, direction.GameSampleCount);
        Assert.Equal(1, direction.GameSessionCount);
        Assert.True(direction.PriorSampleCount > 0);
        Assert.True(direction.PriorWeightShare >= 0 && direction.PriorWeightShare <= 1);
        Assert.Equal(1.0, direction.PriorWeightShare + direction.GameWeightShare, 6);
        Assert.True(direction.Variance >= 0);
        Assert.True(direction.CalibratedConfidence <= direction.BaseConfidence + 1e-12);
        Assert.True(direction.CalibratedConfidence >= 0 && direction.CalibratedConfidence <= 1);
        Assert.Equal(direction.Gain - 1.0, direction.Adjustment, 12);

        // The panel view model exposes the same evidence text and rows.
        var item = new RecommendationItemViewModel(stored);
        Assert.True(item.HasEvidence);
        Assert.Equal(evidence.Summary, item.EvidenceSummary);
        Assert.Contains("Tracking quality:", item.TrackingQualityText);
        Assert.Contains("Leave-one-game prior influence", item.PriorInfluenceText);
        Assert.Contains("valorant", item.ContributingGamesText);
        Assert.Equal(11, item.EvidenceRows.Count);
    }

    [Fact]
    public async Task Evidence_RoundTripsThroughSqlite_AndLegacyRowsLoadWithNullEvidence()
    {
        await SeedTwoGamesAsync();
        var analysis = new AnalysisService(_factory, _options);
        var service = new OptimizationService(_factory, analysis, _options);
        var stored = await service.GenerateAsync("valorant");

        await using (var store = await _factory.CreateAsync())
        {
            var loaded = await store.GetRecommendationAsync(stored.Id);
            Assert.NotNull(loaded);
            var evidence = loaded!.Recommendation.Evidence;
            Assert.NotNull(evidence);
            Assert.Equal(
                stored.Recommendation.Evidence!.Estimates.Count,
                evidence!.Estimates.Count);
            Assert.Equal(
                stored.Recommendation.Evidence.PriorInfluenceShare,
                evidence.PriorInfluenceShare);
            Assert.Equal(
                stored.Recommendation.Evidence.Summary,
                evidence.Summary);
            Assert.Equal(2, evidence.ContributingGames.Count);
        }

        // Simulate a row written before the EvidenceJson migration existed.
        await using (var connection = new SqliteConnection(
            $"Data Source={_databasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE Recommendations SET EvidenceJson = NULL WHERE Id = $id";
            command.Parameters.AddWithValue("$id", stored.Id);
            await command.ExecuteNonQueryAsync();
        }

        await using (var store = await _factory.CreateAsync())
        {
            var legacy = await store.GetRecommendationAsync(stored.Id);
            Assert.NotNull(legacy);
            Assert.Null(legacy!.Recommendation.Evidence);
            var item = new RecommendationItemViewModel(legacy);
            Assert.False(item.HasEvidence);
            Assert.Empty(item.EvidenceRows);
        }
    }

    [Fact]
    public async Task StudyBundle_IsDeidentifiedDeterministicAndChecksummed()
    {
        await SeedTwoGamesAsync();
        var service = new StudyBundleService(_factory);
        var fixedTime = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
        var options = new StudyBundleOptions
        {
            StudyId = StudyIds.UamV04,
            ProtocolRevision = "v0.4-revision-test",
            ProtocolSha256 = new string('a', 64),
            PseudonymSalt = "unit-test-salt",
            GeneratedAtUtc = fixedTime,
            ToolVersion = "1.2.4-test"
        };

        var first = await service.ExportAsync(
            Path.Combine(_directory, "bundle-1"), options);
        var second = await service.ExportAsync(
            Path.Combine(_directory, "bundle-2"), options);

        Assert.Equal(1, first.ParticipantCount);
        Assert.Equal(2, first.SessionCount);
        Assert.Equal(120, first.ObservationCount);

        // Raw identifiers never appear anywhere in the bundle.
        foreach (var file in Directory.GetFiles(first.DirectoryPath))
        {
            var text = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("raw-participant-secret", text);
            Assert.DoesNotContain("session-v", text);
            Assert.DoesNotContain("session-c", text);
        }

        // Same options and timestamp produce byte-identical files.
        foreach (var name in first.Files)
        {
            Assert.Equal(
                await File.ReadAllTextAsync(Path.Combine(first.DirectoryPath, name)),
                await File.ReadAllTextAsync(Path.Combine(second.DirectoryPath, name)));
        }

        var manifestJson = await File.ReadAllTextAsync(first.ManifestPath);
        using var manifest = JsonDocument.Parse(manifestJson);
        var root = manifest.RootElement;
        Assert.Equal("1.0", root.GetProperty("schemaVersion").GetString());
        Assert.Equal(StudyIds.UamV04, root.GetProperty("studyId").GetString());
        Assert.Equal("v0.4-revision-test", root.GetProperty("protocolRevision").GetString());
        Assert.Equal(new string('a', 64), root.GetProperty("protocolSha256").GetString());
        Assert.Equal("1.2.4-test", root.GetProperty("toolVersion").GetString());
        Assert.Equal(1, root.GetProperty("participantCount").GetInt32());
        Assert.Equal(2, root.GetProperty("sessionCount").GetInt32());
        Assert.Equal(120, root.GetProperty("observationCount").GetInt32());
        Assert.Contains("UAM.Cli analyze", root.GetProperty("analysisCommand").GetString());

        var analysisBytes = await File.ReadAllBytesAsync(
            Path.Combine(first.DirectoryPath, "analysis.json"));
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(analysisBytes)),
            root.GetProperty("analysisResultSha256").GetString());

        // Every file hash in the manifest matches disk and SHA256SUMS.txt.
        var files = root.GetProperty("files");
        foreach (var entry in files.EnumerateObject())
        {
            var bytes = await File.ReadAllBytesAsync(
                Path.Combine(first.DirectoryPath, entry.Name));
            Assert.Equal(
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                entry.Value.GetProperty("sha256").GetString());
            Assert.Equal(
                bytes.LongLength,
                entry.Value.GetProperty("bytes").GetInt64());
        }

        var checksums = (await File.ReadAllTextAsync(
            Path.Combine(first.DirectoryPath, "SHA256SUMS.txt")))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in checksums)
        {
            var parts = line.Split("  ", 2);
            Assert.Equal(2, parts.Length);
            var bytes = await File.ReadAllBytesAsync(
                Path.Combine(first.DirectoryPath, parts[1]));
            Assert.Equal(
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                parts[0]);
        }
        Assert.Contains(
            checksums,
            line => line.EndsWith("  manifest.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StudyBundle_GameFilterAndStablePseudonyms()
    {
        await SeedTwoGamesAsync();
        var service = new StudyBundleService(_factory);
        var options = new StudyBundleOptions
        {
            GameId = "valorant",
            PseudonymSalt = "filter-salt",
            GeneratedAtUtc = Start
        };

        var result = await service.ExportAsync(
            Path.Combine(_directory, "bundle-filtered"), options);
        var observations = await File.ReadAllTextAsync(
            Path.Combine(result.DirectoryPath, "observations.json"));

        Assert.Equal(60, result.ObservationCount);
        Assert.Equal(1, result.SessionCount);
        Assert.Contains("valorant", observations);
        Assert.DoesNotContain("cs2", observations);
        Assert.Contains("participant-", observations);
    }
}
