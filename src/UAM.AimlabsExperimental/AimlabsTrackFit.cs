namespace UAM.Research.Aimlabs;

public sealed record AimlabsTrack(double[] Times, double[,] Positions);

/// <summary>
/// The endpoint-fit experiment from the Aimlabs research notes. It assumes a
/// Unity-style right-handed frame (x right, y up, z forward), tries both camera
/// yaw columns and both pitch signs, and searches a coarse camera-position grid
/// for the placement that makes the camera look closest to the last sample of
/// every target track.
/// </summary>
public static class AimlabsTrackFit
{
    public static AimlabsTrackFitResult Fit(
        double[] cameraTimes,
        double[,] cameraValues,
        IReadOnlyList<AimlabsTrack> targets)
    {
        ArgumentNullException.ThrowIfNull(cameraTimes);
        ArgumentNullException.ThrowIfNull(cameraValues);
        ArgumentNullException.ThrowIfNull(targets);

        if (cameraTimes.Length < 2)
        {
            throw new ArgumentException(
                "The camera stream needs at least two samples.",
                nameof(cameraTimes));
        }

        if (CameraValuesInvalid(cameraValues, cameraTimes.Length))
        {
            throw new ArgumentException(
                "The camera stream must contain three values per sample.",
                nameof(cameraValues));
        }

        if (targets.Count < 5)
        {
            throw new ArgumentException(
                "Track fit needs at least five target tracks.",
                nameof(targets));
        }

        var order = Enumerable.Range(0, cameraTimes.Length)
            .OrderBy(index => cameraTimes[index])
            .ToArray();

        var times = order.Select(index => cameraTimes[index]).ToArray();
        var values = new double[times.Length, 3];

        for (var row = 0; row < times.Length; row++)
        {
            for (var component = 0; component < 3; component++)
            {
                values[row, component] = cameraValues[order[row], component];
            }
        }

        var endTimes = targets.Select(x => x.Times[^1]).ToArray();
        var endPositions = targets
            .Select(x => new[]
            {
                x.Positions[x.Positions.GetLength(0) - 1, 0],
                x.Positions[x.Positions.GetLength(0) - 1, 1],
                x.Positions[x.Positions.GetLength(0) - 1, 2]
            })
            .ToArray();

        BestFit? best = null;

        var cameraXs = Grid(-6, 6, 1.5);
        var cameraYs = Grid(0, 45, 1.5);
        var cameraZs = Grid(-30, 10, 2);

        for (var yawColumn = 0; yawColumn <= 1; yawColumn++)
        {
            var pitchColumn = 1 - yawColumn;
            var yaw = ToRadians(InterpolateCircular(
                endTimes,
                times,
                Column(values, yawColumn)));
            var pitch = ToRadians(InterpolateCircular(
                endTimes,
                times,
                Column(values, pitchColumn)));

            foreach (var pitchSign in new[] { 1, -1 })
            {
                var look = new double[endTimes.Length, 3];
                var signedPitch = pitchSign == 1 ? pitch : Negate(pitch);

                for (var index = 0; index < endTimes.Length; index++)
                {
                    var cosine = Math.Cos(signedPitch[index]);
                    look[index, 0] = cosine * Math.Sin(yaw[index]);
                    look[index, 1] = -Math.Sin(signedPitch[index]);
                    look[index, 2] = cosine * Math.Cos(yaw[index]);
                }

                foreach (var cameraX in cameraXs)
                {
                    foreach (var cameraY in cameraYs)
                    {
                        foreach (var cameraZ in cameraZs)
                        {
                            var errors = new double[endTimes.Length];

                            for (var index = 0; index < endTimes.Length; index++)
                            {
                                var dx = endPositions[index][0] - cameraX;
                                var dy = endPositions[index][1] - cameraY;
                                var dz = endPositions[index][2] - cameraZ;
                                var length = Math.Sqrt(
                                    dx * dx + dy * dy + dz * dz);

                                if (length <= double.Epsilon)
                                {
                                    errors[index] = 180;
                                    continue;
                                }

                                var dot =
                                    (look[index, 0] * dx +
                                     look[index, 1] * dy +
                                     look[index, 2] * dz) / length;

                                errors[index] = Math.Acos(
                                    Math.Clamp(dot, -1, 1)) * 180 / Math.PI;
                            }

                            var sorted = (double[])errors.Clone();
                            Array.Sort(sorted);
                            var median = Median(sorted);
                            var within3 = sorted.Count(x => x < 3) /
                                          (double)sorted.Length;
                            var within6 = sorted.Count(x => x < 6) /
                                          (double)sorted.Length;

                            if (best is null || median < best.Median)
                            {
                                best = new BestFit(
                                    median,
                                    yawColumn,
                                    pitchSign,
                                    new[] { cameraX, cameraY, cameraZ },
                                    within3,
                                    within6,
                                    errors);
                            }
                        }
                    }
                }
            }
        }

        var winner = best
            ?? throw new InvalidOperationException(
                "The track-fit search produced no candidate.");

        return new AimlabsTrackFitResult
        {
            TargetCount = targets.Count,
            YawColumn = winner.YawColumn,
            PitchColumn = 1 - winner.YawColumn,
            PitchSign = winner.PitchSign,
            CameraX = winner.Position[0],
            CameraY = winner.Position[1],
            CameraZ = winner.Position[2],
            MedianAngularErrorDegrees = winner.Median,
            FractionWithin3Degrees = winner.Within3,
            FractionWithin6Degrees = winner.Within6,
            TargetEndAngularErrors = winner.Errors
        };
    }

    private static bool CameraValuesInvalid(double[,] values, int expectedRows)
    {
        return values.GetLength(0) != expectedRows || values.GetLength(1) != 3;
    }

    private static double[] Grid(double start, double stop, double step)
    {
        var values = new List<double>();
        var count = (int)Math.Round((stop - start) / step);

        for (var index = 0; index <= count; index++)
        {
            values.Add(Math.Round(start + index * step, 6));
        }

        return values.ToArray();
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

    private static double[] Negate(double[] values)
    {
        return values.Select(x => -x).ToArray();
    }

    private static double[] ToRadians(double[] values)
    {
        return values.Select(x => x * Math.PI / 180).ToArray();
    }

    private static double[] InterpolateCircular(
        double[] queries,
        double[] times,
        double[] angles)
    {
        var unwrapped = new double[angles.Length];
        unwrapped[0] = angles[0];

        for (var index = 1; index < angles.Length; index++)
        {
            var delta = AimlabsReplayDecoder.ShortestDeltaDegrees(
                unwrapped[index - 1],
                angles[index]);
            unwrapped[index] = unwrapped[index - 1] + delta;
        }

        var result = new double[queries.Length];

        for (var index = 0; index < queries.Length; index++)
        {
            result[index] = Interpolate(queries[index], times, unwrapped);
        }

        return result;
    }

    private static double Interpolate(
        double query,
        double[] times,
        double[] values)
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
        return values[low] + (values[high] - values[low]) * fraction;
    }

    private static double Median(double[] sorted)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var middle = sorted.Length / 2;

        return sorted.Length % 2 == 0
            ? (sorted[middle - 1] + sorted[middle]) / 2
            : sorted[middle];
    }

    private sealed record BestFit(
        double Median,
        int YawColumn,
        int PitchSign,
        double[] Position,
        double Within3,
        double Within6,
        double[] Errors);
}
