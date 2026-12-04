using System.Reflection;
using System.Security.Cryptography;
using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 3.2, 13.1 and 14.8: frozen gains come from all eligible
/// calibration data (v0.4 study, condition A, calibration phase, neutral gains,
/// at least two sessions) through one audited function, deterministically and
/// independently of input order.
/// </summary>
public sealed class V04LabGainFreezeTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Lazy<StudyRegistration> Registered = new(() =>
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "uam-freeze-registration");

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
        double errorRatio = 0.5,
        string? studyId = StudyIds.UamV04,
        StudyCondition condition = StudyCondition.A,
        StudyPhase phase = StudyPhase.Calibration,
        LabGainSet? gains = null,
        double speed = 650) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        TimestampUtc = Now.AddMinutes(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = speed,
        SignedErrorRatio = errorRatio,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        BlockIndex = 1,
        TrialIndex = index,
        StudyId = studyId,
        GainWindowMilliseconds = 40,
        AppliedGains = gains
    };

    private static List<TrainingObservation> TwoSessions(int count = 10) =>
        Enumerable.Range(0, count)
            .Select(x => Calibration("cal-a", x))
            .Concat(Enumerable.Range(0, count)
                .Select(x => Calibration("cal-b", x)))
            .ToList();

    [Fact]
    public void Freeze_ReturnsGainsHashAndTheInputsItUsed()
    {
        var frozen = LabGainFreezer.Freeze(TwoSessions(), Registered.Value);

        Assert.Equal(StudyIds.UamV04, frozen.Inputs.StudyId);
        Assert.Equal(2, frozen.Inputs.SessionCount);
        Assert.Equal(["cal-a", "cal-b"], frozen.Inputs.SessionIds);
        Assert.Equal(20, frozen.Inputs.ObservationCount);

        Assert.Equal(frozen.Gains.ComputeHash(), frozen.GainsHash);
        Assert.Equal(1.0, frozen.Gains.GlobalGain);
        Assert.Equal(0.98, frozen.Gains.DirectionalGains[0], 10);
        Assert.Equal(0.98, frozen.Gains.SpeedGains[SpeedBand.Medium], 10);
        Assert.Equal(1.0, frozen.Gains.SpeedGains[SpeedBand.Fast]);
    }

    [Fact]
    public void Freeze_IsDeterministicAndIndependentOfInputOrder()
    {
        var observations = TwoSessions();
        var reversed = Enumerable.Reverse(observations).ToList();

        var first = LabGainFreezer.Freeze(observations, Registered.Value);
        var second = LabGainFreezer.Freeze(observations, Registered.Value);
        var shuffled = LabGainFreezer.Freeze(reversed, Registered.Value);

        Assert.Equal(first.GainsHash, second.GainsHash);
        Assert.Equal(first.GainsHash, shuffled.GainsHash);
        Assert.Equal(first.Inputs.SessionIds, shuffled.Inputs.SessionIds);
    }

    [Fact]
    public void Freeze_UsesOnlyEligibleCalibrationData()
    {
        var observations = TwoSessions();

        observations.Add(Calibration("legacy", 0, studyId: null));
        observations.Add(Calibration("v03", 0, studyId: "uam-v0.3"));
        observations.Add(Calibration(
            "adjusted",
            0,
            condition: StudyCondition.D,
            phase: StudyPhase.Experimental,
            gains: new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = Enumerable.Range(0, 8)
                    .ToDictionary(x => x, _ => 1.01),
                SpeedGains = Enum.GetValues<SpeedBand>()
                    .ToDictionary(x => x, _ => 1.0)
            }));
        observations.Add(Calibration(
            "experimental-a",
            0,
            phase: StudyPhase.Experimental));
        observations.Add(Calibration(
            "non-neutral",
            0,
            gains: new LabGainSet
            {
                GlobalGain = 1.0,
                DirectionalGains = Enumerable.Range(0, 8)
                    .ToDictionary(x => x, _ => 1.02),
                SpeedGains = Enum.GetValues<SpeedBand>()
                    .ToDictionary(x => x, _ => 1.0)
            }));

        var frozen = LabGainFreezer.Freeze(observations, Registered.Value);

        Assert.Equal(2, frozen.Inputs.SessionCount);
        Assert.Equal(20, frozen.Inputs.ObservationCount);
    }

    [Fact]
    public void Freeze_ExcludesWarmUpRows()
    {
        var observations = TwoSessions();

        observations.AddRange(
            Enumerable.Range(0, 10)
                .Select(x => Calibration("warm-up", x, errorRatio: 3.0) with
                {
                    IsWarmUp = true
                }));

        var frozen = LabGainFreezer.Freeze(observations, Registered.Value);

        Assert.Equal(2, frozen.Inputs.SessionCount);
        Assert.Equal(20, frozen.Inputs.ObservationCount);
        Assert.DoesNotContain("warm-up", frozen.Inputs.SessionIds);
        Assert.Equal(0.98, frozen.Gains.DirectionalGains[0], 10);
    }

    [Fact]
    public void Freeze_RequiresAtLeastTwoCalibrationSessions()
    {
        var oneSession = Enumerable.Range(0, 10)
            .Select(x => Calibration("cal-a", x))
            .ToList();

        Assert.Throws<InvalidOperationException>(
            () => LabGainFreezer.Freeze(oneSession, Registered.Value));
    }

    [Fact]
    public void Freeze_IsTheOnlyPublicPathFromAProfileToLabGains()
    {
        var conversions = new List<string>();

        foreach (var type in typeof(LabGainFreezer).Assembly.GetExportedTypes())
        {
            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (!typeof(LabGainSet).IsAssignableFrom(method.ReturnType))
                {
                    continue;
                }

                if (method.GetParameters().Any(x =>
                        x.ParameterType == typeof(GameProfile) ||
                        x.ParameterType == typeof(OptimizationRecommendation)))
                {
                    conversions.Add($"{type.Name}.{method.Name}");
                }
            }
        }

        Assert.Empty(conversions);
    }
}
