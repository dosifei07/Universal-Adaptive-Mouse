using System.Security.Cryptography;
using System.Text.Json;
using UAM.AdaptiveEngine;
using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 3.2, 13.1 and 14.8: frozen gains come only from data
/// collected after registration, through one audited function that uses the
/// unmodified OptimizationEngine. A registration marker file is mandatory and
/// its hash is recorded.
/// </summary>
public sealed class V04RegistrationTests : IDisposable
{
    private static readonly DateTime RegisteredAt =
        new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Now =
        new(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-registration-tests",
        Guid.NewGuid().ToString("N"));

    public V04RegistrationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string WriteMarker(
        string studyId = StudyIds.UamV04,
        string registeredAt = "2026-11-01T00:00:00Z")
    {
        var path = Path.Combine(
            _directory,
            $"v0.4-registration-{Guid.NewGuid():N}.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "studyId": "{{studyId}}",
              "registeredAtUtc": "{{registeredAt}}",
              "registrationCommit": "abc123"
            }
            """);

        return path;
    }

    private static TrainingObservation Calibration(
        string sessionId,
        int index,
        DateTime? timestampUtc = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        ParticipantId = "participant-1",
        TimestampUtc = timestampUtc ??
            Now.AddMinutes(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.5,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = StudyCondition.A,
        StudyPhase = StudyPhase.Calibration,
        BlockIndex = 1,
        TrialIndex = index,
        StudyId = StudyIds.UamV04,
        GainWindowMilliseconds = 40
    };

    private static List<TrainingObservation> TwoSessions(int count = 10) =>
        Enumerable.Range(0, count)
            .Select(x => Calibration("cal-a", x))
            .Concat(Enumerable.Range(0, count)
                .Select(x => Calibration("cal-b", x)))
            .ToList();

    [Fact]
    public void DefaultMarkerPath_IsTheDocumentedRegistrationFile()
    {
        Assert.Equal(
            Path.Combine("docs", "research", "v0.4-registration.json"),
            StudyRegistrationFile.DefaultRelativePath);
    }

    [Fact]
    public void Load_RecordsTheMarkerHashAndRegistrationTime()
    {
        var path = WriteMarker();
        var registration = StudyRegistrationFile.Load(path);

        Assert.Equal(StudyIds.UamV04, registration.StudyId);
        Assert.Equal(RegisteredAt, registration.RegisteredAtUtc);
        Assert.Equal("abc123", registration.RegistrationCommit);
        Assert.Equal(
            Convert.ToHexStringLower(
                SHA256.HashData(File.ReadAllBytes(path))),
            registration.FileHash);
        Assert.Equal(Path.GetFullPath(path), registration.SourcePath);
    }

    [Fact]
    public void Load_RequiresAnExplicitUtcRegistrationTime()
    {
        var path = WriteMarker(registeredAt: "2026-11-01T00:00:00");

        Assert.Throws<JsonException>(
            () => StudyRegistrationFile.Load(path));
    }

    [Fact]
    public void Load_RejectsAnotherStudy()
    {
        var path = WriteMarker(studyId: "uam-v0.5");

        Assert.Throws<InvalidOperationException>(
            () => StudyRegistrationFile.Load(path));
    }

    [Fact]
    public void Load_RequiresTheMarkerToExist()
    {
        Assert.Throws<FileNotFoundException>(() =>
            StudyRegistrationFile.Load(
                Path.Combine(_directory, "missing.json")));
    }

    [Fact]
    public void Freeze_RejectsCalibrationDataBeforeRegistration()
    {
        var registration = StudyRegistrationFile.Load(WriteMarker());

        var observations = TwoSessions();
        observations.AddRange(Enumerable.Range(0, 10).Select(x =>
            Calibration(
                "pre-registration",
                x,
                new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc)
                    .AddMinutes(x))));

        var frozen = LabGainFreezer.Freeze(observations, registration);

        Assert.Equal(2, frozen.Inputs.SessionCount);
        Assert.Equal(20, frozen.Inputs.ObservationCount);
        Assert.Equal(10, frozen.Inputs.PreRegistrationExcludedCount);
        Assert.Equal(registration.RegisteredAtUtc, frozen.Inputs.RegisteredAtUtc);
        Assert.Equal(registration.FileHash, frozen.Inputs.RegistrationFileHash);
    }

    [Fact]
    public void Freeze_ThrowsWhenOnlyPreRegistrationSessionsRemain()
    {
        var registration = StudyRegistrationFile.Load(WriteMarker());

        var observations = Enumerable.Range(0, 10)
            .Select(x => Calibration(
                $"early-{x % 2}",
                x,
                new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc)
                    .AddMinutes(x)))
            .ToList();

        Assert.Throws<InvalidOperationException>(
            () => LabGainFreezer.Freeze(observations, registration));
    }

    [Fact]
    public void Freeze_UsesTheUnmodifiedOptimizationEngine()
    {
        var registration = StudyRegistrationFile.Load(WriteMarker());
        var observations = TwoSessions();

        var frozen = LabGainFreezer.Freeze(observations, registration);

        var model = new PerformanceAnalyzer()
            .Analyze(LabGainFreezer.PlayerId, observations);

        var recommendation = new OptimizationEngine().BuildRecommendation(
            LabGainFreezer.GameId,
            model,
            PlayerModel.Empty(LabGainFreezer.GameId));

        var expected = new LabGainSet
        {
            GlobalGain = recommendation.ProposedProfile.BaseSensitivity,
            DirectionalGains = recommendation.ProposedProfile.DirectionalGains
                .ToDictionary(x => x.Key, x => x.Value),
            SpeedGains = recommendation.ProposedProfile.SpeedGains
                .ToDictionary(x => x.Key, x => x.Value)
        };

        Assert.Equal(expected.ComputeHash(), frozen.GainsHash);
        Assert.Equal(
            recommendation.ProposedProfile.DirectionalGains[0],
            frozen.Gains.DirectionalGains[0]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp output is disposable.
        }
    }
}
