using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The balanced (Williams) Latin square from protocol section 3.4. Each
/// participant receives all four rows, one per experimental session.
/// </summary>
public static class LabLatinSquare
{
    private static readonly StudyCondition[][] Rows =
    [
        [StudyCondition.A, StudyCondition.B, StudyCondition.D, StudyCondition.C],
        [StudyCondition.B, StudyCondition.C, StudyCondition.A, StudyCondition.D],
        [StudyCondition.C, StudyCondition.D, StudyCondition.B, StudyCondition.A],
        [StudyCondition.D, StudyCondition.A, StudyCondition.C, StudyCondition.B]
    ];

    public static int Count => Rows.Length;

    public static IReadOnlyList<StudyCondition> GetRow(int row)
    {
        if (row < 0 || row >= Rows.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(row));
        }

        return Rows[row];
    }

    /// <summary>
    /// The seeded order in which a participant receives the four rows.
    /// </summary>
    public static IReadOnlyList<int> ShuffledRowOrder(long seed)
    {
        var order = Enumerable.Range(0, Rows.Length).ToList();
        new SeededRandom(seed).Shuffle(order);
        return order;
    }
}

public sealed record LabSessionGeneratorOptions
{
    /// <summary>96 = 8 sectors x 3 distances x 4 repetitions by default.</summary>
    public int TrialsPerBlock { get; init; } = 96;

    public int WarmUpTrials { get; init; } = 16;

    public IReadOnlyList<double> DistancesPixels { get; init; } = [100, 200, 300];

    public double TargetDiameterPixels { get; init; } = 26;

    public double CanvasWidth { get; init; } = LabCanvasMapping.DefaultCanvasWidth;

    public double CanvasHeight { get; init; } = LabCanvasMapping.DefaultCanvasHeight;

    /// <summary>Row of the Williams Latin square, 0 through 3.</summary>
    public int LatinSquareRow { get; init; }

    public long Seed { get; init; }

    /// <summary>Replaces one of the four scored blocks with condition N.</summary>
    public bool IncludeNegativeControl { get; init; }

    public LabGainSet? CalibrationGains { get; init; }
}

public sealed record LabPlannedTrial
{
    public required int BlockIndex { get; init; }

    public required int TrialIndex { get; init; }

    public required int Sector { get; init; }

    public required double DistancePixels { get; init; }

    public required LabTarget Target { get; init; }
}

public sealed record LabPlannedBlock
{
    public required int BlockIndex { get; init; }

    public required StudyCondition Condition { get; init; }

    public required StudyPhase StudyPhase { get; init; }

    public bool IsReturnToBaseline { get; init; }

    public bool IsWarmUp { get; init; }

    public required LabGainSet AppliedGains { get; init; }

    public required IReadOnlyList<LabPlannedTrial> Trials { get; init; }
}

/// <summary>
/// One of a participant's twelve experimental sessions. Condition N is
/// assigned to exactly one of them (protocol section 3.3).
/// </summary>
public sealed record LabParticipantSessionPlan
{
    /// <summary>1-based position in the participant's schedule.</summary>
    public required int SessionNumber { get; init; }

    public required int LatinSquareRow { get; init; }

    /// <summary>True for the single session that runs the negative control.</summary>
    public required bool IncludesNegativeControl { get; init; }
}

/// <summary>
/// A deterministic plan for one Lab session. Generating twice from the same
/// seed and options yields an identical plan, so a stored seed is enough to
/// regenerate a session exactly.
/// </summary>
public sealed record LabSessionPlan
{
    public required string SessionId { get; init; }

    public required long Seed { get; init; }

    public required int LatinSquareRow { get; init; }

    /// <summary>
    /// The pixel space the generated target coordinates belong to. The Lab
    /// canvas maps this arena onto its own local bounds when it draws.
    /// </summary>
    public required LabBounds Arena { get; init; }

    public string? StudyId { get; init; }

    public double? GainWindowMilliseconds { get; init; }

    public int? NegativeControlBlockIndex { get; init; }

    /// <summary>
    /// True for a pilot rehearsal. The plan keeps the study id and phase so the
    /// rehearsal exercises the real pipeline, but every document it produces is
    /// tagged and refused by study import.
    /// </summary>
    public bool IsPilot { get; init; }

    public required IReadOnlyList<LabPlannedBlock> Blocks { get; init; }

    public IEnumerable<LabPlannedTrial> Trials => Blocks.SelectMany(x => x.Trials);
}

/// <summary>
/// Builds seeded, counterbalanced Lab sessions. Block order comes from the
/// Williams Latin square, target order is a seeded shuffle of balanced
/// sector x distance x repetition cells, and A' is always the final block.
/// </summary>
public sealed class LabSessionGenerator
{
    public const int DirectionSectors = 8;

    /// <summary>Protocol section 3.2: two calibration sessions.</summary>
    public const int CalibrationSessionCount = 2;

    /// <summary>
    /// Protocol section 3.2 (revision 5): twelve experimental sessions, three
    /// full cycles of the four Williams rows.
    /// </summary>
    public const int ExperimentalSessionCount = 12;

    /// <summary>
    /// Salt for the calibration-session seed stream, so the two sessions get
    /// independent seeds without touching the experimental target streams.
    /// </summary>
    private const long CalibrationStreamSalt = 0x43414C4942520003L;

    /// <summary>
    /// Salt for the negative-control stream. Keeping N on a separate seeded
    /// stream means the target sequences are identical with and without N.
    /// </summary>
    private const long NegativeControlStreamSalt = 0x4E434E54524C0001L;

    /// <summary>
    /// Separate salt for choosing which of a participant's twelve sessions runs
    /// the negative control, so that choice cannot disturb the row order.
    /// </summary>
    private const long NegativeControlSessionStreamSalt = 0x4E43534553530002L;

    /// <summary>
    /// A stable per-participant seed for the session schedule. The desktop app
    /// derives the row order and the condition-N session from this, not from
    /// the per-session target seed, so all twelve sessions of a participant
    /// share one schedule while their target sequences remain independent.
    /// </summary>
    public static long ParticipantScheduleSeed(string participantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;

        foreach (var value in System.Text.Encoding.UTF8.GetBytes(participantId))
        {
            hash ^= value;
            hash *= prime;
        }

        return (long)(hash & 0x7FFFFFFFFFFFFFFFUL);
    }

    /// <summary>
    /// Assigns the Williams rows to a participant's experimental sessions and
    /// picks exactly one session to include condition N. The row order from
    /// <see cref="LabLatinSquare.ShuffledRowOrder"/> is repeated in full cycles,
    /// so twelve sessions are three complete balanced cycles. The session
    /// choice comes from its own seeded stream, so it is independent of the row
    /// order and of every target sequence (protocol section 3.4).
    /// </summary>
    public static IReadOnlyList<LabParticipantSessionPlan> PlanParticipantSessions(
        long seed,
        int sessionCount = ExperimentalSessionCount)
    {
        if (sessionCount < LabLatinSquare.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sessionCount),
                $"An experimental schedule needs at least " +
                $"{LabLatinSquare.Count} sessions.");
        }

        var rows = LabLatinSquare.ShuffledRowOrder(seed);

        var stream = new SeededRandom(
            unchecked(seed ^ NegativeControlSessionStreamSalt));

        var negativeSession = stream.NextInt(sessionCount) + 1;

        return Enumerable.Range(0, sessionCount)
            .Select(index => new LabParticipantSessionPlan
            {
                SessionNumber = index + 1,
                LatinSquareRow = rows[index % rows.Count],
                IncludesNegativeControl = index + 1 == negativeSession
            })
            .ToList();
    }

    /// <summary>
    /// Draws the single block that condition N replaces from its own seeded
    /// stream. Only a B or C slot is eligible, so the baseline (A) and primary
    /// condition (D) are present in every session (protocol section 3.3).
    /// </summary>
    public static int ChooseNegativeControlBlock(
        IReadOnlyList<StudyCondition> row,
        long seed)
    {
        ArgumentNullException.ThrowIfNull(row);

        var eligible = new List<int>();

        for (var slot = 0; slot < row.Count; slot++)
        {
            if (row[slot] is StudyCondition.B or StudyCondition.C)
            {
                eligible.Add(slot + 1);
            }
        }

        if (eligible.Count == 0)
        {
            throw new InvalidOperationException(
                "The session row has no B or C block for the negative control.");
        }

        var stream = new SeededRandom(
            unchecked(seed ^ NegativeControlStreamSalt));

        return eligible[stream.NextInt(eligible.Count)];
    }

    public LabSessionPlan Generate(
        string sessionId,
        LabSessionGeneratorOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        var random = new SeededRandom(options.Seed);
        var row = LabLatinSquare.GetRow(options.LatinSquareRow);

        // The N assignment comes from its own stream and only ever replaces a
        // B or C block. Consuming it here must not advance the target-order
        // stream, so including N cannot change any target sequence.
        int? negativeBlock = options.IncludeNegativeControl
            ? ChooseNegativeControlBlock(row, options.Seed)
            : null;

        var blocks = new List<LabPlannedBlock>
        {
            CreateWarmUp(options, random)
        };

        for (var slot = 0; slot < row.Count; slot++)
        {
            var blockIndex = slot + 1;
            var condition = negativeBlock == blockIndex
                ? StudyCondition.N
                : row[slot];

            var gains = LabGainSets.ForCondition(
                condition,
                options.CalibrationGains);

            blocks.Add(CreateBlock(
                blockIndex,
                condition,
                StudyPhase.Experimental,
                isReturnToBaseline: false,
                isWarmUp: false,
                options.TrialsPerBlock,
                gains,
                options,
                random));
        }

        blocks.Add(CreateBlock(
            blocks.Count,
            StudyCondition.A,
            StudyPhase.Experimental,
            isReturnToBaseline: true,
            isWarmUp: false,
            options.TrialsPerBlock,
            LabGainSet.Neutral(),
            options,
            random));

        return new LabSessionPlan
        {
            SessionId = sessionId,
            Seed = options.Seed,
            LatinSquareRow = options.LatinSquareRow,
            Arena = LabBounds.FromSize(options.CanvasWidth, options.CanvasHeight),
            StudyId = StudyIds.UamV04,
            GainWindowMilliseconds =
                MotionGainTransform.DefaultWindowMilliseconds,
            NegativeControlBlockIndex = negativeBlock,
            Blocks = blocks
        };
    }

    /// <summary>
    /// The calibration phase: two seeded sessions with condition A only, in the
    /// calibration phase, with neutral gains and the v0.4 study id. Only this
    /// data is eligible for the frozen study gains (protocol section 3.2).
    /// </summary>
    public IReadOnlyList<LabSessionPlan> GenerateCalibration(
        string participantId,
        long seed,
        LabSessionGeneratorOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(participantId);

        options ??= new LabSessionGeneratorOptions();

        var seeds = new SeededRandom(
            unchecked(seed ^ CalibrationStreamSalt));

        var plans = new List<LabSessionPlan>(CalibrationSessionCount);

        for (var index = 0; index < CalibrationSessionCount; index++)
        {
            var sessionSeed = unchecked((long)seeds.NextUInt64());

            plans.Add(GenerateCalibrationSession(
                $"{participantId}-calibration-{index + 1}",
                sessionSeed,
                options));
        }

        return plans;
    }

    /// <summary>
    /// One instrument-check session: a uniform global gain of 0.90 followed by
    /// 1.10. The mean signed error ratio should shift in the predictable
    /// direction if the capture can detect an effect (protocol section 3.5).
    /// </summary>
    public LabSessionPlan GenerateInstrumentCheck(
        string sessionId,
        long seed,
        LabSessionGeneratorOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        options ??= new LabSessionGeneratorOptions { Seed = seed };
        options = options with { Seed = seed };
        Validate(options);

        var random = new SeededRandom(seed);

        var blocks = new List<LabPlannedBlock>
        {
            CreateBlock(
                0,
                StudyCondition.A,
                StudyPhase.InstrumentCheck,
                isReturnToBaseline: false,
                isWarmUp: false,
                options.TrialsPerBlock,
                LabGainSet.Uniform(0.90),
                options,
                random),
            CreateBlock(
                1,
                StudyCondition.A,
                StudyPhase.InstrumentCheck,
                isReturnToBaseline: false,
                isWarmUp: false,
                options.TrialsPerBlock,
                LabGainSet.Uniform(1.10),
                options,
                random)
        };

        return new LabSessionPlan
        {
            SessionId = sessionId,
            Seed = seed,
            LatinSquareRow = options.LatinSquareRow,
            Arena = LabBounds.FromSize(options.CanvasWidth, options.CanvasHeight),
            StudyId = StudyIds.UamV04,
            GainWindowMilliseconds =
                MotionGainTransform.DefaultWindowMilliseconds,
            Blocks = blocks
        };
    }

    /// <summary>
    /// Turns a plan into a planned template with explicit block metadata.
    /// Trials have no timing or endpoint yet, so the result is marked
    /// <see cref="LabSessionCapture.IsPlannedTemplate"/> and is rejected by the
    /// import path. The Lab UI supplies timing and endpoints as the participant
    /// completes each target.
    /// </summary>
    public LabSessionCapture ToPlannedTemplate(
        LabSessionPlan plan,
        DateTime startedUtc,
        HardwareMetadata? hardware = null,
        DisplayMetadata? display = null)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (startedUtc.Kind == DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "The session start time must include a UTC kind.",
                nameof(startedUtc));
        }

        var trials = new List<LabTrial>();

        foreach (var block in plan.Blocks)
        {
            foreach (var planned in block.Trials)
            {
                trials.Add(new LabTrial
                {
                    Target = planned.Target,
                    Start = new LabPoint(
                        planned.Target.X -
                        Math.Cos(planned.Sector * Math.PI / 4.0) * planned.DistancePixels,
                        planned.Target.Y +
                        Math.Sin(planned.Sector * Math.PI / 4.0) * planned.DistancePixels),
                    End = new LabPoint(planned.Target.X, planned.Target.Y),
                    StartMilliseconds = 0,
                    EndMilliseconds = 0,
                    Hit = true,
                    Condition = block.Condition,
                    StudyPhase = block.StudyPhase,
                    IsReturnToBaseline = block.IsReturnToBaseline,
                    IsWarmUp = block.IsWarmUp,
                    BlockIndex = block.BlockIndex,
                    TrialIndex = planned.TrialIndex,
                    AppliedGains = block.AppliedGains
                });
            }
        }

        return new LabSessionCapture
        {
            SessionId = plan.SessionId,
            StartedUtc = startedUtc,
            RandomSeed = plan.Seed,
            LatinSquareRow = plan.LatinSquareRow,
            StudyId = plan.StudyId,
            GainWindowMilliseconds = plan.GainWindowMilliseconds,
            Hardware = hardware,
            Display = display,
            IsPlannedTemplate = true,
            Trials = trials
        };
    }

    private LabSessionPlan GenerateCalibrationSession(
        string sessionId,
        long seed,
        LabSessionGeneratorOptions options)
    {
        var sessionOptions = options with
        {
            Seed = seed,
            LatinSquareRow = 0,
            IncludeNegativeControl = false,
            CalibrationGains = null
        };

        Validate(sessionOptions);

        var random = new SeededRandom(seed);

        var blocks = new List<LabPlannedBlock>
        {
            CreateBlock(
                0,
                StudyCondition.A,
                StudyPhase.Calibration,
                isReturnToBaseline: false,
                isWarmUp: true,
                sessionOptions.WarmUpTrials,
                LabGainSet.Neutral(),
                sessionOptions,
                random),
            CreateBlock(
                1,
                StudyCondition.A,
                StudyPhase.Calibration,
                isReturnToBaseline: false,
                isWarmUp: false,
                sessionOptions.TrialsPerBlock,
                LabGainSet.Neutral(),
                sessionOptions,
                random)
        };

        return new LabSessionPlan
        {
            SessionId = sessionId,
            Seed = seed,
            LatinSquareRow = 0,
            Arena = LabBounds.FromSize(
                sessionOptions.CanvasWidth,
                sessionOptions.CanvasHeight),
            StudyId = StudyIds.UamV04,
            GainWindowMilliseconds =
                MotionGainTransform.DefaultWindowMilliseconds,
            Blocks = blocks
        };
    }

    private static LabPlannedBlock CreateWarmUp(
        LabSessionGeneratorOptions options,
        SeededRandom random)
    {
        return CreateBlock(
            0,
            StudyCondition.A,
            StudyPhase.Experimental,
            isReturnToBaseline: false,
            isWarmUp: true,
            options.WarmUpTrials,
            LabGainSet.Neutral(),
            options,
            random);
    }

    private static LabPlannedBlock CreateBlock(
        int blockIndex,
        StudyCondition condition,
        StudyPhase phase,
        bool isReturnToBaseline,
        bool isWarmUp,
        int trialCount,
        LabGainSet gains,
        LabSessionGeneratorOptions options,
        SeededRandom random)
    {
        var cells = BalancedCells(trialCount, options.DistancesPixels.Count);
        random.Shuffle(cells);

        var centerX = options.CanvasWidth / 2.0;
        var centerY = options.CanvasHeight / 2.0;
        var radius = options.TargetDiameterPixels / 2.0;
        var trials = new List<LabPlannedTrial>(cells.Count);

        for (var index = 0; index < cells.Count; index++)
        {
            var (sector, distanceIndex, _) = cells[index];
            var distance = options.DistancesPixels[distanceIndex];
            var angle = sector * Math.PI / 4.0;

            var x = centerX + Math.Cos(angle) * distance;
            var y = centerY - Math.Sin(angle) * distance;

            if (x - radius < 0 || y - radius < 0 ||
                x + radius > options.CanvasWidth ||
                y + radius > options.CanvasHeight)
            {
                throw new InvalidOperationException(
                    $"Distance {distance} at sector {sector} places the target " +
                    "outside the canvas.");
            }

            trials.Add(new LabPlannedTrial
            {
                BlockIndex = blockIndex,
                TrialIndex = index,
                Sector = sector,
                DistancePixels = distance,
                Target = new LabTarget
                {
                    Index = index,
                    X = x,
                    Y = y,
                    Radius = radius
                }
            });
        }

        return new LabPlannedBlock
        {
            BlockIndex = blockIndex,
            Condition = condition,
            StudyPhase = phase,
            IsReturnToBaseline = isReturnToBaseline,
            IsWarmUp = isWarmUp,
            AppliedGains = gains,
            Trials = trials
        };
    }

    /// <summary>
    /// Balanced sector x distance cells. The scored block size must divide
    /// evenly so every cell has the same repetition count.
    /// </summary>
    private static List<(int Sector, int DistanceIndex, int Repetition)> BalancedCells(
        int trialCount,
        int distanceCount)
    {
        if (trialCount <= 0)
        {
            return [];
        }

        var cells = new List<(int, int, int)>(trialCount);

        if (trialCount % (DirectionSectors * distanceCount) == 0)
        {
            var repetitions = trialCount / (DirectionSectors * distanceCount);

            for (var sector = 0; sector < DirectionSectors; sector++)
            {
                for (var distance = 0; distance < distanceCount; distance++)
                {
                    for (var repetition = 0; repetition < repetitions; repetition++)
                    {
                        cells.Add((sector, distance, repetition));
                    }
                }
            }

            return cells;
        }

        if (trialCount % DirectionSectors != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(trialCount),
                "A scored block must contain a whole number of repetitions of " +
                "every sector and distance.");
        }

        // Warm-up blocks are unscored, so they only need sector balance.
        var rounds = trialCount / DirectionSectors;

        for (var sector = 0; sector < DirectionSectors; sector++)
        {
            for (var round = 0; round < rounds; round++)
            {
                cells.Add((sector, round % distanceCount, round));
            }
        }

        return cells;
    }

    private static void Validate(LabSessionGeneratorOptions options)
    {
        if (options.LatinSquareRow < 0 ||
            options.LatinSquareRow >= LabLatinSquare.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "LatinSquareRow must be between 0 and 3.");
        }

        if (options.TrialsPerBlock <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "TrialsPerBlock must be positive.");
        }

        if (options.DistancesPixels is null || options.DistancesPixels.Count == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "At least one target distance is required.");
        }

        if (options.DistancesPixels.Any(x => !double.IsFinite(x) || x <= 0) ||
            options.DistancesPixels.Distinct().Count() != options.DistancesPixels.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Distances must be finite, positive and distinct.");
        }

        if (!double.IsFinite(options.TargetDiameterPixels) ||
            options.TargetDiameterPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "TargetDiameterPixels must be positive.");
        }

        if (!double.IsFinite(options.CanvasWidth) ||
            !double.IsFinite(options.CanvasHeight) ||
            options.CanvasWidth <= 0 ||
            options.CanvasHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Canvas dimensions must be positive.");
        }

        var required = LabCanvasMapping.MinimumCanvasForTargets(
            options.DistancesPixels.Max(),
            options.TargetDiameterPixels);

        if (options.CanvasWidth < required.Width ||
            options.CanvasHeight < required.Height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Canvas {options.CanvasWidth:R} x {options.CanvasHeight:R} is " +
                $"too small for a {options.TargetDiameterPixels:R}-pixel " +
                $"target at {options.DistancesPixels.Max():R} pixels. The Lab " +
                $"canvas must be at least {required.Width:R} x " +
                $"{required.Height:R}.");
        }

        if (options.WarmUpTrials < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "WarmUpTrials cannot be negative.");
        }

        if (options.TrialsPerBlock %
            (DirectionSectors * options.DistancesPixels.Count) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "TrialsPerBlock must be a multiple of 8 x distance count.");
        }
    }
}

/// <summary>
/// Small deterministic SplitMix64 generator. System.Random's sequence is not
/// guaranteed to stay stable across runtimes; a stored seed must keep
/// regenerating the same session.
/// </summary>
internal struct SeededRandom
{
    private ulong _state;

    public SeededRandom(long seed)
    {
        _state = unchecked((ulong)seed);
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            var value = _state;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    public int NextInt(int maximum)
    {
        if (maximum <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }

        return (int)(NextUInt64() % (ulong)maximum);
    }

    public void Shuffle<T>(IList<T> values)
    {
        for (var index = values.Count - 1; index > 0; index--)
        {
            var other = NextInt(index + 1);
            (values[index], values[other]) = (values[other], values[index]);
        }
    }
}
