using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 3.3 and section 3.4 (revision 2): condition N runs exactly
/// once per generated session, replaces only a B or C block, and its assignment
/// comes from a seeded stream that is separate from the target-order stream.
/// </summary>
public sealed class V04NegativeControlTests
{
    private static LabSessionGeneratorOptions Options(
        int row,
        long seed,
        bool includeNegativeControl) => new()
    {
        TrialsPerBlock = 16,
        WarmUpTrials = 8,
        DistancesPixels = [100, 200],
        LatinSquareRow = row,
        Seed = seed,
        IncludeNegativeControl = includeNegativeControl,
        CalibrationGains = new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = Enumerable.Range(0, 8)
                .ToDictionary(x => x, x => 1.0 + (x % 4) * 0.01),
            SpeedGains = Enum.GetValues<SpeedBand>()
                .ToDictionary(x => x, x => 1.0 + ((int)x + 1) * 0.01)
        }
    };

    [Fact]
    public void NegativeControl_ReplacesOnlyBOrC_ForEveryRowAndSeed()
    {
        var generator = new LabSessionGenerator();

        for (var row = 0; row < LabLatinSquare.Count; row++)
        {
            var original = LabLatinSquare.GetRow(row);

            for (var seed = 0; seed < 64; seed++)
            {
                var plan = generator.Generate(
                    $"n-{row}-{seed}",
                    Options(row, seed, includeNegativeControl: true));

                var index = plan.NegativeControlBlockIndex;
                Assert.NotNull(index);

                var replaced = plan.Blocks.Single(x => x.BlockIndex == index);
                Assert.Equal(StudyCondition.N, replaced.Condition);

                var originalCondition = original[index!.Value - 1];
                Assert.True(
                    originalCondition is StudyCondition.B or StudyCondition.C,
                    $"Row {row}, seed {seed} replaced {originalCondition} " +
                    "instead of B or C.");
            }
        }
    }

    [Fact]
    public void NegativeControl_RunsExactlyOncePerSession()
    {
        var generator = new LabSessionGenerator();

        for (var seed = 0; seed < 32; seed++)
        {
            var plan = generator.Generate(
                $"once-{seed}",
                Options(seed % LabLatinSquare.Count, seed, includeNegativeControl: true));

            Assert.Single(plan.Blocks, x => x.Condition == StudyCondition.N);
        }
    }

    [Fact]
    public void IncludingNegativeControl_DoesNotChangeAnyTargetSequence()
    {
        var generator = new LabSessionGenerator();

        for (var seed = 0; seed < 32; seed++)
        {
            var without = generator.Generate(
                "targets",
                Options(seed % LabLatinSquare.Count, seed, includeNegativeControl: false));

            var with = generator.Generate(
                "targets",
                Options(seed % LabLatinSquare.Count, seed, includeNegativeControl: true));

            Assert.Equal(
                TargetSequence(without),
                TargetSequence(with));
        }
    }

    [Fact]
    public void NegativeControl_UsesSignReversedDGains()
    {
        var generator = new LabSessionGenerator();
        var options = Options(2, 1234, includeNegativeControl: true);

        var plan = generator.Generate("n-gains", options);
        var block = plan.Blocks.Single(x => x.Condition == StudyCondition.N);

        var expected = LabGainSets
            .ForCondition(StudyCondition.D, options.CalibrationGains)
            .AsNegativeControl();

        Assert.Equal(expected.ComputeHash(), block.AppliedGains.ComputeHash());
    }

    [Fact]
    public void ParticipantPlan_AssignsNegativeControlToExactlyOneOfFourSessions()
    {
        for (var seed = 0; seed < 128; seed++)
        {
            var sessions = LabSessionGenerator.PlanParticipantSessions(seed);

            Assert.Equal(4, sessions.Count);
            Assert.Equal([1, 2, 3, 4], sessions.Select(x => x.SessionNumber).ToArray());
            Assert.Equal(
                [0, 1, 2, 3],
                sessions.Select(x => x.LatinSquareRow).Order().ToArray());
            Assert.Single(sessions, x => x.IncludesNegativeControl);
        }
    }

    [Fact]
    public void ParticipantPlan_IsDeterministicAndCanPickEverySession()
    {
        Assert.Equal(
            DescribeParticipantPlan(LabSessionGenerator.PlanParticipantSessions(99)),
            DescribeParticipantPlan(LabSessionGenerator.PlanParticipantSessions(99)));

        var chosen = new HashSet<int>();

        for (var seed = 0; seed < 256; seed++)
        {
            chosen.Add(LabSessionGenerator
                .PlanParticipantSessions(seed)
                .Single(x => x.IncludesNegativeControl)
                .SessionNumber);
        }

        Assert.Equal([1, 2, 3, 4], chosen.Order().ToArray());
        Assert.NotEqual(
            DescribeParticipantPlan(LabSessionGenerator.PlanParticipantSessions(1)),
            DescribeParticipantPlan(LabSessionGenerator.PlanParticipantSessions(2)));
    }

    [Fact]
    public void ParticipantPlan_NegativeControlSessionPutsNInOneOfItsBlocks()
    {
        var generator = new LabSessionGenerator();

        for (var seed = 0; seed < 32; seed++)
        {
            var sessions = LabSessionGenerator.PlanParticipantSessions(seed);

            foreach (var session in sessions)
            {
                var plan = generator.Generate(
                    $"participant-{seed}-{session.SessionNumber}",
                    Options(
                        session.LatinSquareRow,
                        seed * 31 + session.SessionNumber,
                        session.IncludesNegativeControl));

                Assert.Equal(
                    session.IncludesNegativeControl ? 1 : 0,
                    plan.Blocks.Count(x => x.Condition == StudyCondition.N));
            }
        }
    }

    private static string DescribeParticipantPlan(
        IReadOnlyList<LabParticipantSessionPlan> sessions)
    {
        return string.Join('|', sessions.Select(x =>
            $"{x.SessionNumber}:{x.LatinSquareRow}:{x.IncludesNegativeControl}"));
    }

    private static IReadOnlyList<string> TargetSequence(LabSessionPlan plan)
    {
        return plan.Blocks
            .SelectMany(block => block.Trials.Select(trial =>
                $"{block.BlockIndex}|{trial.TrialIndex}|{trial.Sector}|" +
                $"{trial.DistancePixels:R}|{trial.Target.X:R}|{trial.Target.Y:R}"))
            .ToList();
    }
}
