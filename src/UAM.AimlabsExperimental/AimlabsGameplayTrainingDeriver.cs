namespace UAM.Research.Aimlabs;

/// <summary>
/// Builds experimental training trials from the decoded gameplay events of a
/// schema-valid replay. Each trial is one shot outcome the replay recorded: a
/// <c>TARGET_HIT</c> (type 8) or <c>TARGET_MISS</c> (type 3) event.
///
/// The current client does not emit a <c>PLAYER_SHOT</c> event for every shot
/// (some modes emit none), so shot outcomes, not shot events, are the trial
/// source. Hits keep the decoded target id. A miss has no target id in the
/// source events, so its endpoint error is measured against the nearest target
/// that was alive at the outcome time; the trial source records that
/// attribution. This is the only heuristic here, and it is marked, not hidden.
/// </summary>
public static class AimlabsGameplayTrainingDeriver
{
    public static IReadOnlyList<AimlabsDerivedTrial> Derive(
        AimlabsGameplayData gameplay,
        List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(gameplay);
        ArgumentNullException.ThrowIfNull(warnings);

        var outcomes = gameplay.Events
            .Where(x => x.Type is AimlabsEventType.TargetHit or
                        AimlabsEventType.TargetMiss)
            .OrderBy(x => x.Time)
            .ToList();

        if (outcomes.Count == 0)
        {
            warnings.Add(
                "The gameplay record decoded but contains no target-hit or " +
                "target-miss events, so no training trials were derived.");
            return [];
        }

        var shotEvents = gameplay.Events.Count(
            x => x.Type == AimlabsEventType.PlayerShot);

        if (shotEvents > 0 && shotEvents != outcomes.Count)
        {
            warnings.Add(
                $"The replay records {shotEvents} player-shot event(s) but " +
                $"{outcomes.Count} hit/miss outcome(s). Trials come from the " +
                "outcomes, which are the reliable per-shot signal.");
        }

        var targetsById = gameplay.Targets
            .Select((target, index) => (target, index))
            .ToDictionary(x => x.target.Id, x => (x.target, x.index));
        var trials = new List<AimlabsDerivedTrial>();
        var orphanHits = 0;
        var unattributedMisses = 0;
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var outcome in outcomes)
        {
            var isHit = outcome.Type == AimlabsEventType.TargetHit;
            AimlabsTargetData? target = null;
            var targetIndex = -1;
            string? source = null;

            if (isHit &&
                targetsById.TryGetValue(
                    outcome.ReceiverId,
                    out var hitTarget))
            {
                target = hitTarget.target;
                targetIndex = hitTarget.index;
                source = "target-hit-event";
            }
            else if (!isHit)
            {
                var nearest = FindNearestActiveTarget(
                    gameplay,
                    outcome.Time,
                    out var nearestIndex,
                    requireActive: true);

                if (nearest is not null)
                {
                    target = nearest;
                    targetIndex = nearestIndex;
                    source = "target-miss-event+nearest-active-target";
                }
                else
                {
                    // The shot happened while no target was alive (for
                    // example just after one expired). Attribute it to the
                    // nearest target that had spawned by then, and say so.
                    nearest = FindNearestActiveTarget(
                        gameplay,
                        outcome.Time,
                        out nearestIndex,
                        requireActive: false);

                    if (nearest is not null)
                    {
                        target = nearest;
                        targetIndex = nearestIndex;
                        source =
                            "target-miss-event+nearest-spawned-target";
                    }
                }
            }

            if (target is null)
            {
                if (isHit)
                {
                    orphanHits++;
                }
                else
                {
                    unattributedMisses++;
                }

                continue;
            }

            var trial = BuildTrial(
                gameplay,
                target,
                targetIndex,
                outcome.Time,
                isHit,
                source!,
                out var skipReason);

            if (trial is not null)
            {
                trials.Add(trial);
            }
            else
            {
                skipped[skipReason!] =
                    skipped.GetValueOrDefault(skipReason!) + 1;
            }
        }

        if (orphanHits > 0)
        {
            warnings.Add(
                $"{orphanHits} target-hit event(s) named a target that is not " +
                "in the replay's target list and were not turned into training " +
                "trials.");
        }

        if (unattributedMisses > 0)
        {
            warnings.Add(
                $"{unattributedMisses} miss event(s) had no live target to " +
                "measure endpoint error against and were not turned into " +
                "training trials.");
        }

        if (skipped.Count > 0)
        {
            var details = string.Join(
                "; ",
                skipped.Select(x => $"{x.Value} x {x.Key}"));
            warnings.Add(
                $"{skipped.Values.Sum()} shot outcome(s) were not turned into " +
                $"training trials ({details}).");
        }

        if (trials.Count == 0)
        {
            warnings.Add(
                "The gameplay record decoded but no shot outcome could be " +
                "matched to a target; replay training conversion will refuse.");
        }

        return trials;
    }

    private static AimlabsTargetData? FindNearestActiveTarget(
        AimlabsGameplayData gameplay,
        double time,
        out int targetIndex,
        bool requireActive = true)
    {
        var cameraYaw = InterpolateYaw(gameplay.Player.Rotation, time);
        var cameraPitch = InterpolateLinear(gameplay.Player.Rotation, time).X;
        var cameraPosition = InterpolateVector(
            gameplay.Player.Position,
            time);
        var look = Look(cameraYaw, cameraPitch);

        AimlabsTargetData? nearest = null;
        var nearestError = double.PositiveInfinity;
        targetIndex = -1;

        for (var index = 0; index < gameplay.Targets.Count; index++)
        {
            var target = gameplay.Targets[index];

            if (requireActive)
            {
                if (!IsActive(target, time))
                {
                    continue;
                }
            }
            else if (target.SpawnTime > time)
            {
                continue;
            }

            var position = CentreAt(target, time);
            var vector = new AimlabsVector3(
                position.X - cameraPosition.X,
                position.Y - cameraPosition.Y,
                position.Z - cameraPosition.Z);
            var length = Length(vector);

            if (length <= double.Epsilon)
            {
                continue;
            }

            var unit = new AimlabsVector3(
                vector.X / length,
                vector.Y / length,
                vector.Z / length);
            var error = AngleBetween(look, unit);

            if (error < nearestError)
            {
                nearestError = error;
                nearest = target;
                targetIndex = index;
            }
        }

        return nearest;
    }

    private static bool IsActive(AimlabsTargetData target, double time)
    {
        return target.SpawnTime <= time &&
               (target.DestroyTime <= 0 || time <= target.DestroyTime);
    }

    /// <summary>
    /// Visual centre of a target at a time. The replay's <c>position</c> is the
    /// target pivot; the visible body extends from it by the shape's
    /// half-height. Aimlabs' own replay viewer places the centre at
    /// <c>position + (0, halfHeight, 0)</c>, so a sphere uses its radius as the
    /// half-height and a capsule uses its vertical scale.
    /// </summary>
    private static AimlabsVector3 CentreAt(
        AimlabsTargetData target,
        double time)
    {
        var position = InterpolateVector(target.Position, time);
        var (halfHeight, _) = ShapeAt(target, time);

        return new AimlabsVector3(
            position.X,
            position.Y + halfHeight,
            position.Z);
    }

    private static (double HalfHeight, double Radius) ShapeAt(
        AimlabsTargetData target,
        double time)
    {
        var scaling = InterpolateVector(target.Scaling, time);
        var horizontal = Math.Max(scaling.X, scaling.Z);

        // Aimlabs' viewer treats tall targets (and type 11) as vertical
        // capsules; everything else is a sphere sized by its largest axis.
        if (target.Type == 11 || scaling.Y > 1.3 * horizontal)
        {
            return (scaling.Y, horizontal / 2);
        }

        var radius = Math.Max(scaling.X, Math.Max(scaling.Y, scaling.Z)) / 2;
        return (radius, radius);
    }

    private static double AngularRadiusDegrees(
        AimlabsTargetData target,
        double time,
        AimlabsVector3 cameraPosition,
        AimlabsVector3 centre)
    {
        var (halfHeight, radius) = ShapeAt(target, time);
        var distance = Length(new AimlabsVector3(
            centre.X - cameraPosition.X,
            centre.Y - cameraPosition.Y,
            centre.Z - cameraPosition.Z));

        if (distance <= double.Epsilon)
        {
            return 0;
        }

        return RadiansToDegrees(Math.Atan(Math.Max(radius, halfHeight) / distance));
    }

    private static AimlabsDerivedTrial? BuildTrial(
        AimlabsGameplayData gameplay,
        AimlabsTargetData target,
        int targetIndex,
        double endTime,
        bool isHit,
        string source,
        out string? skipReason)
    {
        skipReason = null;
        var startTime = target.SpawnTime;

        if (endTime < startTime)
        {
            skipReason = "outcome before target spawn";
            return null;
        }

        var endPosition = InterpolateVector(gameplay.Player.Position, endTime);
        var endTarget = CentreAt(target, endTime);
        var targetUnit = UnitFrom(endPosition, endTarget);

        if (targetUnit is null)
        {
            skipReason = "zero-length camera-to-target vector at outcome";
            return null;
        }

        var targetRadius = AngularRadiusDegrees(
            target,
            endTime,
            endPosition,
            endTarget);

        var endYaw = InterpolateYaw(gameplay.Player.Rotation, endTime);
        var endPitch = InterpolatePitch(gameplay.Player.Rotation, endTime);
        var targetYaw = RadiansToDegrees(
            Math.Atan2(targetUnit.Value.X, targetUnit.Value.Z));
        var targetPitch = RadiansToDegrees(
            Math.Asin(Math.Clamp(-targetUnit.Value.Y, -1, 1)));
        var absoluteError = AngleBetween(
            Look(endYaw, endPitch),
            targetUnit.Value);

        if (!double.IsFinite(absoluteError))
        {
            skipReason = "non-finite endpoint error";
            return null;
        }

        var startYaw = InterpolateYaw(gameplay.Player.Rotation, startTime);
        var startPitch = InterpolatePitch(gameplay.Player.Rotation, startTime);
        var startPosition = InterpolateVector(gameplay.Player.Position, startTime);
        var startTarget = CentreAt(target, startTime);
        var startUnit = UnitFrom(startPosition, startTarget);

        if (startUnit is null)
        {
            skipReason = "zero-length camera-to-target vector at target spawn";
            return null;
        }

        var initialDistance = AngleBetween(
            Look(startYaw, startPitch),
            startUnit.Value);

        if (!double.IsFinite(initialDistance))
        {
            skipReason = "non-finite initial angle";
            return null;
        }

        var movement = MovementAt(gameplay.Player.Rotation, endTime);

        if (movement is null)
        {
            skipReason = "no camera movement sample at outcome";
            return null;
        }

        var (yawDelta, pitchDelta, deltaSeconds) = movement.Value;
        var yawError = AimlabsGameplayMovement.ShortestDeltaDegrees(
            endYaw,
            targetYaw);
        var pitchError = targetPitch - endPitch;
        var dot = (yawError * yawDelta) + (pitchError * pitchDelta);
        var signedError = dot switch
        {
            > 0 => -absoluteError,
            < 0 => absoluteError,
            _ => 0
        };

        var magnitude = Math.Sqrt(
            (yawDelta * yawDelta) + (pitchDelta * pitchDelta));

        return new AimlabsDerivedTrial
        {
            TargetIndex = targetIndex,
            TargetId = target.Id,
            TrialSource = source,
            StartTimeSeconds = startTime,
            EndTimeSeconds = endTime,
            DirectionDegrees = AimlabsGameplayMovement.NormalizeDegrees(
                Math.Atan2(pitchDelta, yawDelta) * 180 / Math.PI),
            AngularSpeedDegreesPerSecond = magnitude / deltaSeconds,
            SignedEndpointErrorDegrees = signedError,
            AbsoluteEndpointErrorDegrees = absoluteError,
            TargetAngularRadiusDegrees = targetRadius,
            InitialAngularDistanceDegrees = initialDistance,
            AcquisitionTimeMs = (endTime - startTime) * 1000,
            IsHit = isHit
        };
    }

    private static (double YawDelta, double PitchDelta, double Seconds)?
        MovementAt(AimlabsKeyedVector3 rotation, double time)
    {
        if (rotation.Keys.Count < 2)
        {
            return null;
        }

        var index = LastKeyAtOrBefore(rotation.Keys, time);

        if (index <= 0)
        {
            index = 1;
        }

        if (index >= rotation.Keys.Count)
        {
            index = rotation.Keys.Count - 1;
        }

        var deltaSeconds = rotation.Keys[index] - rotation.Keys[index - 1];

        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
        {
            return null;
        }

        var previous = rotation.Values[index - 1];
        var current = rotation.Values[index];

        return (
            AimlabsGameplayMovement.ShortestDeltaDegrees(
                previous.Y,
                current.Y),
            AimlabsGameplayMovement.ShortestDeltaDegrees(
                previous.X,
                current.X),
            deltaSeconds);
    }

    private static double InterpolateYaw(AimlabsKeyedVector3 track, double time)
    {
        return InterpolateCircular(track, time, x => x.Y);
    }

    /// <summary>
    /// Pitch is an Euler angle stored in [0, 360), so it must be interpolated
    /// circularly and returned in signed degrees (-180..180).
    /// </summary>
    private static double InterpolatePitch(AimlabsKeyedVector3 track, double time)
    {
        return NormalizeSignedDegrees(
            InterpolateCircular(track, time, x => x.X));
    }

    private static double NormalizeSignedDegrees(double value)
    {
        var normalized = AimlabsGameplayMovement.NormalizeDegrees(value);
        return normalized > 180 ? normalized - 360 : normalized;
    }

    private static AimlabsVector3 InterpolateLinear(
        AimlabsKeyedVector3 track,
        double time)
    {
        if (track.Keys.Count == 0)
        {
            return default;
        }

        if (track.Keys.Count == 1 || time <= track.Keys[0])
        {
            return track.Values[0];
        }

        if (time >= track.Keys[^1])
        {
            return track.Values[^1];
        }

        var index = LastKeyAtOrBefore(track.Keys, time);
        var span = track.Keys[index + 1] - track.Keys[index];
        var fraction = span > double.Epsilon
            ? (time - track.Keys[index]) / span
            : 0;
        var left = track.Values[index];
        var right = track.Values[index + 1];

        return new AimlabsVector3(
            left.X + ((right.X - left.X) * fraction),
            left.Y + ((right.Y - left.Y) * fraction),
            left.Z + ((right.Z - left.Z) * fraction));
    }

    private static double InterpolateCircular(
        AimlabsKeyedVector3 track,
        double time,
        Func<AimlabsVector3, double> component)
    {
        if (track.Keys.Count == 0)
        {
            return 0;
        }

        if (track.Keys.Count == 1 || time <= track.Keys[0])
        {
            return component(track.Values[0]);
        }

        if (time >= track.Keys[^1])
        {
            return component(track.Values[^1]);
        }

        var index = LastKeyAtOrBefore(track.Keys, time);
        var span = track.Keys[index + 1] - track.Keys[index];
        var fraction = span > double.Epsilon
            ? (time - track.Keys[index]) / span
            : 0;
        var start = component(track.Values[index]);
        var delta = AimlabsGameplayMovement.ShortestDeltaDegrees(
            start,
            component(track.Values[index + 1]));

        return start + (delta * fraction);
    }

    private static AimlabsVector3 InterpolateVector(
        AimlabsKeyedVector3 track,
        double time)
    {
        return InterpolateLinear(track, time);
    }

    private static int LastKeyAtOrBefore(
        IReadOnlyList<double> keys,
        double time)
    {
        var low = 0;
        var high = keys.Count - 1;
        var result = -1;

        while (low <= high)
        {
            var middle = (low + high) / 2;

            if (keys[middle] <= time)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    private static AimlabsVector3? UnitFrom(
        AimlabsVector3 from,
        AimlabsVector3 to)
    {
        var vector = new AimlabsVector3(
            to.X - from.X,
            to.Y - from.Y,
            to.Z - from.Z);
        var length = Length(vector);

        if (length <= double.Epsilon)
        {
            return null;
        }

        return new AimlabsVector3(
            vector.X / length,
            vector.Y / length,
            vector.Z / length);
    }

    private static AimlabsVector3 Look(double yawDegrees, double pitchDegrees)
    {
        var yaw = DegreesToRadians(yawDegrees);
        var pitch = DegreesToRadians(pitchDegrees);
        var cosine = Math.Cos(pitch);

        return new AimlabsVector3(
            cosine * Math.Sin(yaw),
            -Math.Sin(pitch),
            cosine * Math.Cos(yaw));
    }

    private static double AngleBetween(
        AimlabsVector3 left,
        AimlabsVector3 right)
    {
        var dot = (left.X * right.X) + (left.Y * right.Y) +
                  (left.Z * right.Z);

        return RadiansToDegrees(Math.Acos(Math.Clamp(dot, -1, 1)));
    }

    private static double Length(AimlabsVector3 vector)
    {
        return Math.Sqrt(
            (vector.X * vector.X) +
            (vector.Y * vector.Y) +
            (vector.Z * vector.Z));
    }

    private static double DegreesToRadians(double value)
    {
        return value * Math.PI / 180;
    }

    private static double RadiansToDegrees(double value)
    {
        return value * 180 / Math.PI;
    }
}
