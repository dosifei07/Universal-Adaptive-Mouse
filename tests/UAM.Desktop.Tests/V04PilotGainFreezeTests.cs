using System.Security.Cryptography;
using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 13.1 and 14.8: pilot rehearsal happens before the
/// registration marker exists, so its gains come from eligible calibration data
/// without a registration boundary. The result is a separate, explicitly
/// unfrozen type, so it can never be mistaken for the frozen study gains the
/// hash check admits.
/// </summary>
public sealed class V04PilotGainFreezeTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Lazy<StudyRegistration> Registered = new(() =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-pilot-freeze-registration");

        Directory.CreateDirectory(directory);

        var protocol = Path.Combine(directory, "v0.4-protocol.md");

        File.WriteAllText(protocol, "# test protocol\n");

        var protocolHash = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(protocol)));
        var dummy = new string('a', 64);
        var path = Path.Combine(directory, "v0.4-registration.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "studyId": "uam-v0.4",
              "registeredAtUtc": "2026-11-01T00:00:00Z",
              "registrationCommit": "test",
              "protocolSha256": "{{protocolHash}}",
              "thresholdsSha256": "{{dummy}}",
              "analysisScriptSha256": "{{dummy}}",
              "analysisConfigSha256": "{{dummy}}",
              "fixturesSha256": { "fixtures/a.json": "{{dummy}}" }
            }
            """);

        return StudyRegistrationFile.Load(path);
    });

    private static TrainingObservation Calibration(
        string sessionId,
        int index,
        string? studyId = StudyIds.UamV04,
        StudyCondition condition = StudyCondition.A,
        StudyPhase phase = StudyPhase.Calibration,
        DateTime? timestamp = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        TimestampUtc = timestamp ?? Now.AddMinutes(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.5,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        BlockIndex = 1,
        TrialIndex = index,
        StudyId = studyId,
        GainWindowMilliseconds = 40
    };

    private static List<TrainingObservation> TwoSessions(int count = 10) =>
        Enumerable.Range(0, count)
            .Select(x => Calibration("cal-a", x))
            .Concat(Enumerable.Range(0, count)
                .Select(x => Calibration("cal-b", x)))
            .ToList();

    [Fact]
    public void PilotFreeze_Uses192RowsFromTwoCalibrationSessions()
    {
        // Each session records 112 rows: a 16-trial warm-up block plus a
        // 96-trial scored block. The freezer drops the 16 explicit warm-up rows
        // and keeps all 96 scored rows, so two sessions contribute 192.
        var observations = new[] { "cal-a", "cal-b" }
            .SelectMany(session => Enumerable.Range(0, 112)
                .Select(x => Calibration(session, x) with
                {
                    IsWarmUp = x < 16
                }))
            .ToList();

        var pilot = LabGainFreezer.FreezePilot(observations);

        Assert.Equal(2, pilot.SessionIds.Count);
        Assert.Equal(192, pilot.ObservationCount);
    }

    [Fact]
    public void PilotFreeze_CountsAttemptIdsSeparatelyAndIgnoresExcludedRows()
    {
        var observations = Enumerable.Range(0, 10)
            .Select(x => Calibration("p-calibration-1", x))
            .Concat(Enumerable.Range(0, 10)
                .Select(x => Calibration("p-calibration-1-attempt-2", x)))
            .Concat(Enumerable.Range(0, 10)
                .Select(x => Calibration("p-calibration-1-excluded", x)
                    with
                    {
                        ExclusionReason = "pointer-confinement-unavailable"
                    }))
            .ToList();

        var pilot = LabGainFreezer.FreezePilot(observations);

        Assert.Equal(2, pilot.SessionIds.Count);
        Assert.Equal(
            ["p-calibration-1", "p-calibration-1-attempt-2"],
            pilot.SessionIds);
        Assert.Equal(20, pilot.ObservationCount);
    }

    [Fact]
    public void PilotFreeze_IsLabelledUnfrozen()
    {
        var pilot = LabGainFreezer.FreezePilot(TwoSessions());

        Assert.Equal("pilot-unfrozen", pilot.Label);
        Assert.False(pilot.IsFrozen);
        Assert.Equal(pilot.Gains.ComputeHash(), pilot.GainsHash);
        Assert.Equal(["cal-a", "cal-b"], pilot.SessionIds);
        Assert.Equal(20, pilot.ObservationCount);
    }

    [Fact]
    public void PilotFreeze_TakesCalibrationRowsFromBeforeAnyRegistration()
    {
        var observations = TwoSessions();

        observations.Add(Calibration(
            "pilot-early",
            0,
            timestamp: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        var pilot = LabGainFreezer.FreezePilot(observations);

        Assert.Equal(3, pilot.SessionIds.Count);
        Assert.Contains("pilot-early", pilot.SessionIds);
    }

    [Fact]
    public void PilotFreeze_StillExcludesDataOutsideTheCalibrationPhase()
    {
        var observations = TwoSessions();

        observations.Add(Calibration("legacy", 0, studyId: null));
        observations.Add(Calibration("adjusted", 0, condition: StudyCondition.D));
        observations.Add(Calibration(
            "experimental",
            0,
            phase: StudyPhase.Experimental));

        var pilot = LabGainFreezer.FreezePilot(observations);

        Assert.Equal(2, pilot.SessionIds.Count);
        Assert.Equal(20, pilot.ObservationCount);
    }

    [Fact]
    public void PilotFreeze_RequiresTwoCalibrationSessions()
    {
        var oneSession = Enumerable.Range(0, 10)
            .Select(x => Calibration("cal-a", x))
            .ToList();

        Assert.Throws<InvalidOperationException>(
            () => LabGainFreezer.FreezePilot(oneSession));
    }

    [Fact]
    public void PilotFreeze_FitsTheSameGainsAsTheFrozenFreezeOverTheSameRows()
    {
        var observations = TwoSessions();

        var frozen = LabGainFreezer.Freeze(observations, Registered.Value);
        var pilot = LabGainFreezer.FreezePilot(observations);

        Assert.Equal(frozen.GainsHash, pilot.GainsHash);
        Assert.Equal(frozen.Gains.DirectionalGains[0], pilot.Gains.DirectionalGains[0]);
    }
}
