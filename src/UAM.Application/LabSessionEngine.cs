using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Application;

public readonly record struct LabPoint(double X, double Y);

public sealed record LabTarget
{
    public required int Index { get; init; }

    public required double X { get; init; }

    public required double Y { get; init; }

    public required double Radius { get; init; }
}

public sealed record LabTrial
{
    public required LabTarget Target { get; init; }

    public required LabPoint Start { get; init; }

    public required LabPoint End { get; init; }

    public required double StartMilliseconds { get; init; }

    public required double EndMilliseconds { get; init; }

    public required bool Hit { get; init; }

    /// <summary>
    /// Block metadata. When null the capture-level value is used, and when
    /// that is null the legacy default (condition A, calibration) applies.
    /// A document represents one block, so every trial in a block must carry
    /// the same condition, phase, return flag and gains.
    /// </summary>
    public StudyCondition? Condition { get; init; }

    public StudyPhase? StudyPhase { get; init; }

    public bool? IsReturnToBaseline { get; init; }

    public bool IsWarmUp { get; init; }

    public int? BlockIndex { get; init; }

    public int? TrialIndex { get; init; }

    /// <summary>
    /// Recentre echoes dropped between the previous click and this one. They
    /// are warp artefacts, not participant input, and are recorded per block in
    /// the document capture payload so the exclusion is auditable.
    /// </summary>
    public int DroppedEchoes { get; init; }

    public LabGainSet? AppliedGains { get; init; }

    /// <summary>
    /// The own-cursor path captured for this trial. Stored in the canonical
    /// document's capture payload, not in the analysable observations.
    /// </summary>
    public IReadOnlyList<LabTrajectoryPoint>? Trajectory { get; init; }
}

/// <summary>
/// A completed first-party pointer session. Coordinates are logical 2D canvas
/// units, not game camera angles; see <see cref="LabSessionEngine.Limitation"/>.
/// </summary>
public sealed record LabSessionCapture
{
    public required string SessionId { get; init; }

    public string GameId { get; init; } = "uam-lab";

    public string ScenarioId { get; init; } = "2d-flick-grid";

    /// <summary>Study participant id; null for legacy sessions.</summary>
    public string? ParticipantId { get; init; }

    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Document-level block metadata used when a trial omits it.</summary>
    public StudyCondition? Condition { get; init; }

    public StudyPhase? StudyPhase { get; init; }

    public bool? IsReturnToBaseline { get; init; }

    public int? BlockIndex { get; init; }

    public LabGainSet? AppliedGains { get; init; }

    public long? RandomSeed { get; init; }

    public int? LatinSquareRow { get; init; }

    /// <summary>Study identifier; null for pre-v0.4 captures.</summary>
    public string? StudyId { get; init; }

    /// <summary>Gain-selection window in milliseconds.</summary>
    public double? GainWindowMilliseconds { get; init; }

    public HardwareMetadata? Hardware { get; init; }

    public DisplayMetadata? Display { get; init; }

    /// <summary>
    /// True for a planned template produced by the generator, not for a
    /// completed run. Planned trials have no recorded timing or endpoint, so
    /// they must never be imported as study data (protocol section 14.9).
    /// </summary>
    public bool IsPlannedTemplate { get; init; }

    /// <summary>
    /// True for a pilot rehearsal. Everything it produces carries the tag into
    /// its canonical documents, which study import refuses.
    /// </summary>
    public bool IsPilot { get; init; }

    /// <summary>
    /// Session-level exclusion tag, for example when pointer confinement was
    /// unavailable. The tag follows the capture into every canonical document;
    /// the data is marked rather than deleted.
    /// </summary>
    public string? ExclusionReason { get; init; }

    public required IReadOnlyList<LabTrial> Trials { get; init; }
}

public sealed record LabSessionResult
{
    /// <summary>
    /// The first document produced by the capture. A capture that contains
    /// more than one block produces one document per block; see
    /// <see cref="Documents"/>.
    /// </summary>
    public required TrainingDocument Document { get; init; }

    /// <summary>The import result for <see cref="Document"/>.</summary>
    public required ImportResult Import { get; init; }

    public IReadOnlyList<TrainingDocument> Documents { get; init; } = [];

    public IReadOnlyList<ImportResult> Imports { get; init; } = [];

    public int TrialCount { get; init; }

    public int HitCount { get; init; }

    public double HitRate => TrialCount == 0
        ? 0
        : (double)HitCount / TrialCount;

    public bool IsMultiBlock => Documents.Count > 1;
}

/// <summary>
/// Converts a first-party 2D pointer session into canonical observations.
/// This engine has no UI dependency; the Avalonia canvas only feeds it points.
///
/// A canonical document represents one block. A capture that spans several
/// conditions, phases or repeated baseline blocks therefore becomes several
/// documents that share the source session id and differ by block metadata.
/// </summary>
public sealed class LabSessionEngine
{
    public const string ProviderId = ProviderRegistry.UamLab;

    public const string CaptureMethod = "2d-canvas";

    /// <summary>
    /// Recorded limitation: this task measures 2D pointer flicks on a flat
    /// canvas. It is not first-person camera aiming and cannot model 3D
    /// sensitivity, field of view, or game-engine acceleration.
    /// </summary>
    public const string Limitation =
        "UAM Lab is a 2D pointer task, not first-person camera aiming. " +
        "Results describe mouse movement on a flat canvas and must not be " +
        "treated as game sensitivity measurements.";

    public TrainingDocument BuildDocument(LabSessionCapture capture)
    {
        var documents = BuildDocuments(capture);

        if (documents.Count != 1)
        {
            throw new InvalidOperationException(
                "This capture contains more than one block. Use BuildDocuments " +
                "so each block becomes its own canonical document.");
        }

        return documents[0];
    }

    public IReadOnlyList<TrainingDocument> BuildDocuments(LabSessionCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);

        if (string.IsNullOrWhiteSpace(capture.SessionId))
        {
            throw new ArgumentException(
                "A lab session needs a session id.",
                nameof(capture));
        }

        if (capture.Trials is null || capture.Trials.Count == 0)
        {
            throw new ArgumentException(
                "A lab session needs at least one completed trial.",
                nameof(capture));
        }

        if (capture.IsPlannedTemplate)
        {
            throw new InvalidOperationException(
                "A planned session template is not data. Complete the trials " +
                "first so each one has recorded timing and an endpoint.");
        }

        if (capture.Hardware is { } hardware)
        {
            if (!string.Equals(
                    hardware.InputSource,
                    InputSources.UiPointerPosition,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Lab capture records input source " +
                    $"'{hardware.InputSource}'; protocol section 5 requires " +
                    $"'{InputSources.UiPointerPosition}'.");
            }

            if (hardware.PointerAccelerationEnabled ||
                hardware.PointerAcceleration ==
                PointerAccelerationState.Enabled)
            {
                throw new InvalidOperationException(
                    "Sessions with OS pointer acceleration enabled are " +
                    "excluded by protocol section 5.");
            }

            if (hardware.AccelerationAttestation is { } attestation)
            {
                ValidateAttestation(attestation);
            }

            if (hardware.PointerAcceleration ==
                    PointerAccelerationState.Unknown &&
                hardware.AccelerationAttestation is null)
            {
                throw new InvalidOperationException(
                    "OS pointer acceleration state is Unknown. Protocol " +
                    "section 5 admits the session only with a recorded " +
                    "participant attestation that acceleration is off.");
            }
        }

        if (capture.StartedUtc.Kind == DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "The lab session start time must include a UTC kind.",
                nameof(capture));
        }

        var blocks = capture.Trials
            .Select(trial => Resolve(capture, trial))
            .GroupBy(x => new LabBlockKey(
                x.Condition,
                x.StudyPhase,
                x.IsReturnToBaseline,
                x.BlockIndex))
            .OrderBy(x => x.Key.BlockIndex)
            .ThenBy(x => x.Key.IsReturnToBaseline)
            .ThenBy(x => x.Key.Condition)
            .ToList();

        var gainHashes = new Dictionary<LabBlockKey, string?>();

        foreach (var block in blocks)
        {
            var hashes = block
                .Select(x => x.AppliedGains?.ComputeHash())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (hashes.Count > 1)
            {
                throw new InvalidOperationException(
                    $"Block {block.Key.BlockIndex} declares more than one gain set.");
            }

            gainHashes[block.Key] = hashes.Count == 1 ? hashes[0] : null;
        }

        return blocks
            .Select(block => ToDocument(capture, block.Key, block.ToList(), gainHashes[block.Key]))
            .ToList();
    }

    private static TrainingDocument ToDocument(
        LabSessionCapture capture,
        LabBlockKey key,
        IReadOnlyList<ResolvedTrial> trials,
        string? gainsHash)
    {
        var gains = trials[0].AppliedGains;

        if (StudyConditions.IsAdjusted(key.Condition) && gains is null)
        {
            throw new InvalidOperationException(
                $"Block {key.BlockIndex} claims adjusted condition " +
                $"{StudyConditions.Label(key.Condition, key.IsReturnToBaseline)} " +
                "without a recorded gain set.");
        }

        return new TrainingDocument
        {
            SchemaVersion = TrainingDocumentFormat.CurrentSchemaVersion,
            Provider = ProviderId,
            CaptureMethod = CaptureMethod,
            SourceSessionId = capture.SessionId,
            ParticipantId = capture.ParticipantId,
            Condition = key.Condition,
            StudyPhase = key.StudyPhase,
            IsReturnToBaseline = key.IsReturnToBaseline,
            BlockIndex = key.BlockIndex,
            AppliedGains = gains,
            GainsHash = gainsHash,
            RandomSeed = capture.RandomSeed,
            LatinSquareRow = capture.LatinSquareRow,
            StudyId = capture.StudyId,
            IsPilot = capture.IsPilot,
            ExclusionReason = capture.ExclusionReason,
            GainWindowMilliseconds = capture.GainWindowMilliseconds,
            Hardware = capture.Hardware,
            Display = capture.Display,
            Observations = trials
                .Select(x => ToObservation(capture, x))
                .ToList(),
            Capture = BuildCapture(trials)
        };
    }

    private static ResolvedTrial Resolve(
        LabSessionCapture capture,
        LabTrial trial)
    {
        ArgumentNullException.ThrowIfNull(trial);

        return new ResolvedTrial(
            trial,
            trial.Condition ?? capture.Condition ?? StudyConditions.Default,
            trial.StudyPhase ?? capture.StudyPhase ?? StudyConditions.DefaultPhase,
            trial.IsReturnToBaseline ?? capture.IsReturnToBaseline ?? false,
            trial.BlockIndex ?? capture.BlockIndex ?? 0,
            trial.AppliedGains ?? capture.AppliedGains);
    }

    private static TrainingObservation ToObservation(
        LabSessionCapture capture,
        ResolvedTrial resolved)
    {
        var trial = resolved.Trial;
        var start = trial.Start;
        var target = trial.Target;
        var end = trial.End;

        var targetDx = target.X - start.X;
        var targetDy = target.Y - start.Y;
        var targetDistance = Math.Sqrt(targetDx * targetDx + targetDy * targetDy);

        var direction = targetDistance <= double.Epsilon
            ? 0
            : NormalizeDegrees(
                Math.Atan2(-targetDy, targetDx) * 180.0 / Math.PI);

        var moveDx = end.X - start.X;
        var moveDy = end.Y - start.Y;
        var moveDistance = Math.Sqrt(moveDx * moveDx + moveDy * moveDy);

        var durationMs = Math.Max(0, trial.EndMilliseconds - trial.StartMilliseconds);
        var speed = durationMs <= double.Epsilon
            ? 0
            : moveDistance / (durationMs / 1000.0);

        double errorRatio;

        if (targetDistance <= double.Epsilon)
        {
            errorRatio = 0;
        }
        else
        {
            var unitX = targetDx / targetDistance;
            var unitY = targetDy / targetDistance;
            var projected = moveDx * unitX + moveDy * unitY;

            // Positive means the endpoint travelled past the target centre
            // along the intended direction (overshoot).
            errorRatio = Math.Clamp(
                (projected - targetDistance) / targetDistance,
                -2.0,
                2.0);
        }

        return new TrainingObservation
        {
            SessionId = capture.SessionId,
            GameId = capture.GameId,
            ScenarioId = capture.ScenarioId,
            ParticipantId = capture.ParticipantId,
            TimestampUtc = capture.StartedUtc.AddMilliseconds(trial.EndMilliseconds),
            DirectionDegrees = direction,
            SpeedPixelsPerSecond = Math.Clamp(speed, 0, 100_000),
            SignedErrorRatio = errorRatio,
            AcquisitionTimeMs = Math.Min(durationMs, 60_000),
            Hit = trial.Hit,
            MovementKind = Classify(trial, targetDistance, durationMs),
            Condition = resolved.Condition,
            StudyPhase = resolved.StudyPhase,
            IsReturnToBaseline = resolved.IsReturnToBaseline,
            IsWarmUp = trial.IsWarmUp,
            BlockIndex = resolved.BlockIndex,
            TrialIndex = trial.TrialIndex ?? trial.Target.Index,
            AppliedGains = resolved.AppliedGains,
            GainsHash = resolved.AppliedGains?.ComputeHash(),
            RandomSeed = capture.RandomSeed,
            LatinSquareRow = capture.LatinSquareRow,
            StudyId = capture.StudyId,
            GainWindowMilliseconds = capture.GainWindowMilliseconds,
            TargetDistancePixels = targetDistance,
            TargetDiameterPixels = target.Radius * 2.0
        };
    }

    /// <summary>
    /// Writes the block's raw capture payload as
    /// <c>{ "droppedEchoes": N, "trajectories": [ ... ] }</c>. The dropped echo
    /// count is the number of recentre artefacts discarded for this block.
    /// Trajectories and the count are omitted when absent, so a legacy capture
    /// produces no payload at all. This is provider-specific capture data, not
    /// a canonical document field, so it does not change the schema or an old
    /// document's content hash.
    /// </summary>
    private static JsonElement? BuildCapture(
        IReadOnlyList<ResolvedTrial> trials)
    {
        var droppedEchoes = trials.Sum(x => Math.Max(0, x.Trial.DroppedEchoes));

        var withTrajectory = trials
            .Where(x => x.Trial.Trajectory is { Count: > 0 })
            .ToList();

        if (withTrajectory.Count == 0 && droppedEchoes == 0)
        {
            return null;
        }

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("droppedEchoes", droppedEchoes);
            writer.WriteStartArray("trajectories");

            foreach (var entry in withTrajectory)
            {
                writer.WriteStartObject();
                writer.WriteNumber(
                    "trialIndex",
                    entry.Trial.TrialIndex ?? entry.Trial.Target.Index);
                writer.WriteStartArray("points");

                foreach (var point in entry.Trial.Trajectory!)
                {
                    writer.WriteStartArray();
                    writer.WriteNumberValue(point.X);
                    writer.WriteNumberValue(point.Y);
                    writer.WriteNumberValue(point.TimeMilliseconds);
                    writer.WriteEndArray();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        using var parsed = JsonDocument.Parse(buffer.ToArray());
        return parsed.RootElement.Clone();
    }

    private static void ValidateAttestation(AccelerationAttestation attestation)
    {
        if (string.IsNullOrWhiteSpace(attestation.Wording))
        {
            throw new InvalidOperationException(
                "The acceleration attestation needs the recorded participant " +
                "wording.");
        }

        if (attestation.AttestedAtUtc.Kind == DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "The acceleration attestation time must include a UTC kind.",
                nameof(attestation));
        }
    }

    private static MovementKind Classify(
        LabTrial trial,
        double targetDistance,
        double durationMs)
    {
        if (targetDistance > 0 && targetDistance < 60)
        {
            return MovementKind.MicroCorrection;
        }

        if (durationMs >= 600)
        {
            return MovementKind.Tracking;
        }

        return MovementKind.Flick;
    }

    private static double NormalizeDegrees(double degrees)
    {
        var normalized = degrees % 360.0;

        if (normalized < 0)
        {
            normalized += 360.0;
        }

        return normalized;
    }

    private readonly record struct LabBlockKey(
        StudyCondition Condition,
        StudyPhase StudyPhase,
        bool IsReturnToBaseline,
        int BlockIndex);

    private sealed record ResolvedTrial(
        LabTrial Trial,
        StudyCondition Condition,
        StudyPhase StudyPhase,
        bool IsReturnToBaseline,
        int BlockIndex,
        LabGainSet? AppliedGains);
}
