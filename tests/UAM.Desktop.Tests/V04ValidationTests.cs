using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 13.1 and section 14.9: adjusted conditions only exist in
/// the experimental phase, baseline calibration gains must be neutral, and a
/// planned session template is not data.
/// </summary>
public sealed class V04ValidationTests
{
    private static readonly DateTime Now =
        new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    private static TrainingObservation Observation(
        StudyCondition condition,
        StudyPhase phase,
        LabGainSet? gains,
        bool isReturnToBaseline = false) => new()
    {
        SessionId = "validation-session",
        GameId = "uam-lab",
        ScenarioId = "lab",
        TimestampUtc = Now,
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.1,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        IsReturnToBaseline = isReturnToBaseline,
        BlockIndex = 1,
        TrialIndex = 0,
        AppliedGains = gains
    };

    private static TrainingDocument Document(
        StudyCondition condition,
        StudyPhase phase,
        LabGainSet? gains,
        int blockIndex = 1,
        TrainingObservation? observation = null) => new()
    {
        Provider = ProviderRegistry.UamLab,
        CaptureMethod = LabSessionEngine.CaptureMethod,
        SourceSessionId = "validation-session",
        Condition = condition,
        StudyPhase = phase,
        BlockIndex = blockIndex,
        AppliedGains = gains,
        Observations =
        [
            observation ?? Observation(condition, phase, gains)
        ]
    };

    [Fact]
    public void AdjustedConditionOutsideExperimentalPhase_IsRejected()
    {
        var document = Document(
            StudyCondition.B,
            StudyPhase.Calibration,
            LabGainSet.Uniform(1.05));

        Assert.Throws<JsonException>(
            () => TrainingDocumentJson.Serialize(document));
    }

    [Fact]
    public void AdjustedConditionCarriedByAnObservationOutsideExperimental_IsRejected()
    {
        var document = new TrainingDocument
        {
            Provider = ProviderRegistry.UamLab,
            CaptureMethod = LabSessionEngine.CaptureMethod,
            SourceSessionId = "validation-session",
            Observations =
            [
                Observation(
                    StudyCondition.B,
                    StudyPhase.Calibration,
                    LabGainSet.Uniform(1.05))
            ]
        };

        Assert.Throws<JsonException>(
            () => TrainingDocumentJson.Serialize(document));
    }

    [Fact]
    public void BaselineCalibrationWithNonNeutralGains_IsRejected()
    {
        var document = Document(
            StudyCondition.A,
            StudyPhase.Calibration,
            LabGainSet.Uniform(1.10));

        Assert.Throws<JsonException>(
            () => TrainingDocumentJson.Serialize(document));
    }

    [Fact]
    public void BaselineCalibrationWithNeutralGains_IsAccepted()
    {
        var document = Document(
            StudyCondition.A,
            StudyPhase.Calibration,
            LabGainSet.Neutral());

        var json = TrainingDocumentJson.Serialize(document);
        var loaded = TrainingDocumentJson.Deserialize(json);

        Assert.Equal(StudyCondition.A, loaded.Condition);
        Assert.Equal(StudyPhase.Calibration, loaded.StudyPhase);
    }

    [Fact]
    public void AdjustedExperimentalCondition_WithGains_IsAccepted()
    {
        var document = Document(
            StudyCondition.D,
            StudyPhase.Experimental,
            LabGainSet.Uniform(1.05));

        var json = TrainingDocumentJson.Serialize(document);
        var loaded = TrainingDocumentJson.Deserialize(json);

        Assert.Equal(StudyCondition.D, loaded.Condition);
        Assert.Equal(1.05, loaded.AppliedGains!.GlobalGain, 10);
    }

    [Fact]
    public void PlannedSessionTemplate_CannotBeImportedAsData()
    {
        var options = new LabSessionGeneratorOptions
        {
            TrialsPerBlock = 16,
            WarmUpTrials = 0,
            DistancesPixels = [100, 200],
            LatinSquareRow = 0,
            Seed = 99,
            CalibrationGains = LabGainSet.Neutral()
        };

        var generator = new LabSessionGenerator();
        var plan = generator.Generate("planned-session", options);
        var capture = generator.ToPlannedTemplate(plan, Now);

        Assert.True(capture.IsPlannedTemplate);
        Assert.Throws<InvalidOperationException>(
            () => new LabSessionEngine().BuildDocuments(capture));
    }
}
