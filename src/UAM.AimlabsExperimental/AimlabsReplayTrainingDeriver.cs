namespace UAM.Research.Aimlabs;

/// <summary>
/// Reconstructs experimental per-target training trials from a replay whose
/// camera and target-track interpretation passed the plausible track-fit gate.
///
/// This is deliberately conservative. It uses only the decoded camera stream,
/// target-track endpoints and the fitted camera position. It does not invent
/// shot events: "hit" is an angular-error heuristic, and both the document's
/// capture payload and the converter documentation say so. When the fit is not
/// plausible, no trials are produced.
/// </summary>
public static class AimlabsReplayTrainingDeriver
{
    /// <summary>
    /// Angular tolerance used for the experimental hit flag. The replay does
    /// not expose target size, so this is a fixed heuristic, not a decoded hit.
    /// </summary>
    public const double HitToleranceDegrees = 1.0;

    /// <summary>A target must subtend at least this much angle to normalise error.</summary>
    public const double MinimumInitialAngularDistanceDegrees = 0.5;

    private const double MinimumMovementRadians = 1e-9;

    public static IReadOnlyList<AimlabsDerivedTrial> Derive(
        AimlabsSeries camera,
        IReadOnlyList<AimlabsSeries> targetTracks,
        AimlabsTrackFitResult fit,
        List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(targetTracks);
        ArgumentNullException.ThrowIfNull(fit);
        ArgumentNullException.ThrowIfNull(warnings);

        if (!fit.IsPlausible)
        {
            warnings.Add(
                "Track fit is not plausible, so no replay training trials were " +
                "derived. The camera and target-track reading is not trustworthy " +
                "enough to turn movement samples into canonical observations.");
            return [];
        }

        var cameraTimes = AimlabsReplayDecoder.TimeValues(camera.Time);
        var cameraValues = AimlabsReplayDecoder.Values(camera.Values);
        var yawColumn = fit.YawColumn;
        var pitchColumn = fit.PitchColumn;
        var trials = new List<AimlabsDerivedTrial>();

        for (var targetIndex = 0; targetIndex < targetTracks.Count; targetIndex++)
        {
            var track = targetTracks[targetIndex];

            if (track.Count < 2)
            {
                continue;
            }

            var trackTimes = AimlabsReplayDecoder.TimeValues(track.Time);
            var startTime = trackTimes[0];
            var endTime = trackTimes[^1];

            if (endTime <= startTime)
            {
                continue;
            }

            var endPosition = new[]
            {
                (double)track.Values.Get(track.Count - 1, 0),
                (double)track.Values.Get(track.Count - 1, 1),
                (double)track.Values.Get(track.Count - 1, 2)
            };

            var targetVector = new[]
            {
                endPosition[0] - fit.CameraX,
                endPosition[1] - fit.CameraY,
                endPosition[2] - fit.CameraZ
            };

            var targetLength = Length(targetVector);

            if (targetLength <= double.Epsilon)
            {
                continue;
            }

            var targetUnit = Normalize(targetVector, targetLength);
            var targetYaw = RadiansToDegrees(
                Math.Atan2(targetUnit[0], targetUnit[2]));
            var targetPitch = RadiansToDegrees(
                Math.Asin(Math.Clamp(-targetUnit[1], -1, 1)));

            var cameraYawAtEnd = InterpolateCircular(
                cameraTimes,
                Column(cameraValues, yawColumn),
                endTime);
            var cameraPitchAtEnd = fit.PitchSign * Interpolate(
                cameraTimes,
                Column(cameraValues, pitchColumn),
                endTime);

            var yawError = AimlabsReplayDecoder.ShortestDeltaDegrees(
                cameraYawAtEnd,
                targetYaw);
            var pitchError = targetPitch - cameraPitchAtEnd;
            var absoluteError = AngleBetween(
                CameraLook(cameraYawAtEnd, cameraPitchAtEnd),
                targetUnit);

            if (!double.IsFinite(absoluteError))
            {
                continue;
            }

            var startCameraYaw = InterpolateCircular(
                cameraTimes,
                Column(cameraValues, yawColumn),
                startTime);
            var startCameraPitch = fit.PitchSign * Interpolate(
                cameraTimes,
                Column(cameraValues, pitchColumn),
                startTime);
            var initialDistance = AngleBetween(
                CameraLook(startCameraYaw, startCameraPitch),
                targetUnit);

            if (!double.IsFinite(initialDistance) ||
                initialDistance < MinimumInitialAngularDistanceDegrees)
            {
                continue;
            }

            var movement = MovementAt(
                cameraTimes,
                Column(cameraValues, yawColumn),
                Column(cameraValues, pitchColumn),
                fit.PitchSign,
                endTime);

            if (movement is null)
            {
                continue;
            }

            var (yawDelta, pitchDelta, deltaSeconds) = movement.Value;
            var movementMagnitude = Math.Sqrt(
                yawDelta * yawDelta + pitchDelta * pitchDelta);

            if (movementMagnitude < MinimumMovementRadians)
            {
                continue;
            }

            // Positive dot means the camera is still moving toward the target
            // (undershoot). Negative means it has passed it (overshoot).
            var dot = yawError * yawDelta + pitchError * pitchDelta;
            var signedError = dot switch
            {
                > 0 => -absoluteError,
                < 0 => absoluteError,
                _ => 0
            };

            var direction = RadiansToDegrees(Math.Atan2(pitchDelta, yawDelta));

            if (direction < 0)
            {
                direction += 360;
            }

            trials.Add(new AimlabsDerivedTrial
            {
                TargetIndex = targetIndex,
                StartTimeSeconds = startTime,
                EndTimeSeconds = endTime,
                DirectionDegrees = direction,
                AngularSpeedDegreesPerSecond =
                    movementMagnitude / deltaSeconds,
                SignedEndpointErrorDegrees = signedError,
                AbsoluteEndpointErrorDegrees = absoluteError,
                InitialAngularDistanceDegrees = initialDistance,
                AcquisitionTimeMs = (endTime - startTime) * 1000,
                IsHit = absoluteError <= HitToleranceDegrees
            });
        }

        if (trials.Count == 0)
        {
            warnings.Add(
                "The track fit was plausible but no target track yielded a " +
                "usable trial; replay training conversion will refuse.");
        }

        return trials;
    }

    private static (double YawDelta, double PitchDelta, double Seconds)?
        MovementAt(
            double[] times,
            double[] yaw,
            double[] pitch,
            int pitchSign,
            double time)
    {
        if (times.Length < 2)
        {
            return null;
        }

        var index = NearestIndex(times, time);

        if (index <= 0)
        {
            index = 1;
        }

        if (index >= times.Length)
        {
            index = times.Length - 1;
        }

        var deltaSeconds = times[index] - times[index - 1];

        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
        {
            return null;
        }

        return (
            AimlabsReplayDecoder.ShortestDeltaDegrees(
                yaw[index - 1],
                yaw[index]),
            pitchSign * AimlabsReplayDecoder.ShortestDeltaDegrees(
                pitch[index - 1],
                pitch[index]),
            deltaSeconds);
    }

    private static int NearestIndex(double[] times, double value)
    {
        var low = 0;
        var high = times.Length - 1;

        while (low < high)
        {
            var middle = (low + high) / 2;

            if (times[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low > 0 &&
            Math.Abs(times[low - 1] - value) <= Math.Abs(times[low] - value))
        {
            return low - 1;
        }

        return low;
    }

    private static double InterpolateCircular(
        double[] times,
        double[] angles,
        double query)
    {
        var unwrapped = new double[angles.Length];
        unwrapped[0] = angles[0];

        for (var index = 1; index < angles.Length; index++)
        {
            unwrapped[index] = unwrapped[index - 1] +
                AimlabsReplayDecoder.ShortestDeltaDegrees(
                    unwrapped[index - 1],
                    angles[index]);
        }

        return Interpolate(times, unwrapped, query);
    }

    private static double Interpolate(
        double[] times,
        double[] values,
        double query)
    {
        if (query <= times[0])
        {
            return values[0];
        }

        if (query >= times[^1])
        {
            return values[^1];
        }

        var low = 0;
        var high = times.Length - 1;

        while (high - low > 1)
        {
            var middle = (low + high) / 2;

            if (times[middle] <= query)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        var span = times[high] - times[low];

        if (span <= double.Epsilon)
        {
            return values[low];
        }

        var fraction = (query - times[low]) / span;
        return values[low] + ((values[high] - values[low]) * fraction);
    }

    private static double[] CameraLook(double yawDegrees, double pitchDegrees)
    {
        var yaw = DegreesToRadians(yawDegrees);
        var pitch = DegreesToRadians(pitchDegrees);
        var cosine = Math.Cos(pitch);

        return
        [
            cosine * Math.Sin(yaw),
            -Math.Sin(pitch),
            cosine * Math.Cos(yaw)
        ];
    }

    private static double AngleBetween(double[] left, double[] right)
    {
        var dot = (left[0] * right[0]) + (left[1] * right[1]) +
                  (left[2] * right[2]);

        return RadiansToDegrees(Math.Acos(Math.Clamp(dot, -1, 1)));
    }

    private static double[] Column(double[,] values, int component)
    {
        var column = new double[values.GetLength(0)];

        for (var row = 0; row < column.Length; row++)
        {
            column[row] = values[row, component];
        }

        return column;
    }

    private static double[] Normalize(double[] vector, double length)
    {
        return
        [
            vector[0] / length,
            vector[1] / length,
            vector[2] / length
        ];
    }

    private static double Length(double[] vector)
    {
        return Math.Sqrt(
            (vector[0] * vector[0]) +
            (vector[1] * vector[1]) +
            (vector[2] * vector[2]));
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
