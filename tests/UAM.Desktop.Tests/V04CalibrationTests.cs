using System.Text;
using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 3.2: the calibration phase is two seeded sessions with
/// condition A only, neutral gains, and the v0.4 study id. Those sessions are
/// the only data used to freeze the study gains.
/// </summary>
public sealed class V04CalibrationTests
{
    [Fact]
    public void GenerateCalibration_ReturnsTwoTaggedNeutralSessions()
    {
        var plans = new LabSessionGenerator().GenerateCalibration(
            "participant-1",
            seed: 20261128);

        Assert.Equal(LabSessionGenerator.CalibrationSessionCount, plans.Count);

        Assert.Equal(
            plans.Count,
            plans.Select(x => x.SessionId).Distinct().Count());
        Assert.Equal(
            plans.Count,
            plans.Select(x => x.Seed).Distinct().Count());

        foreach (var plan in plans)
        {
            Assert.Equal(StudyIds.UamV04, plan.StudyId);
            Assert.Equal(
                MotionGainTransform.DefaultWindowMilliseconds,
                plan.GainWindowMilliseconds);
            Assert.Null(plan.NegativeControlBlockIndex);
            Assert.Equal(2, plan.Blocks.Count);
            Assert.True(plan.Blocks[0].IsWarmUp);

            foreach (var block in plan.Blocks)
            {
                Assert.Equal(StudyCondition.A, block.Condition);
                Assert.Equal(StudyPhase.Calibration, block.StudyPhase);
                Assert.True(block.AppliedGains.IsNeutral());
                Assert.All(
                    block.Trials,
                    trial => Assert.Equal(block.BlockIndex, trial.BlockIndex));
            }
        }
    }

    [Fact]
    public void GenerateCalibration_IsDeterministicForASeed()
    {
        var generator = new LabSessionGenerator();

        var first = generator.GenerateCalibration("participant-1", 8675309);
        var second = generator.GenerateCalibration("participant-1", 8675309);
        var different = generator.GenerateCalibration("participant-1", 8675310);

        Assert.Equal(Describe(first), Describe(second));
        Assert.NotEqual(Describe(first), Describe(different));
    }

    [Fact]
    public void CalibrationCapture_CarriesStudyMetadataForImport()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];

        var capture = new LabSessionGenerator().ToPlannedTemplate(
            plan,
            new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc));

        Assert.Equal(StudyIds.UamV04, capture.StudyId);
        Assert.Equal(
            MotionGainTransform.DefaultWindowMilliseconds,
            capture.GainWindowMilliseconds);
        Assert.Equal(plan.Seed, capture.RandomSeed);
        Assert.True(capture.IsPlannedTemplate);
        Assert.All(capture.Trials, trial =>
        {
            Assert.Equal(StudyCondition.A, trial.Condition);
            Assert.Equal(StudyPhase.Calibration, trial.StudyPhase);
            Assert.True(trial.AppliedGains!.IsNeutral());
        });
    }

    private static string Describe(IReadOnlyList<LabSessionPlan> plans)
    {
        var builder = new StringBuilder();

        foreach (var plan in plans)
        {
            builder.Append(plan.SessionId)
                .Append('|')
                .Append(plan.Seed)
                .Append('|')
                .Append(plan.LatinSquareRow)
                .Append('|')
                .Append(plan.StudyId);

            foreach (var block in plan.Blocks)
            {
                builder.Append("||")
                    .Append(block.BlockIndex)
                    .Append(',')
                    .Append(block.Condition)
                    .Append(',')
                    .Append(block.StudyPhase)
                    .Append(',')
                    .Append(block.AppliedGains.ComputeHash());

                foreach (var trial in block.Trials)
                {
                    builder.Append(';')
                        .Append(trial.TrialIndex)
                        .Append(',')
                        .Append(trial.Sector)
                        .Append(',')
                        .Append(trial.Target.X.ToString("R"))
                        .Append(',')
                        .Append(trial.Target.Y.ToString("R"));
                }
            }
        }

        return builder.ToString();
    }
}
