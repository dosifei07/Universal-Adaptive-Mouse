namespace UAM.Input;

/// <summary>
/// Derives velocity, smoothness, direction and movement-consistency telemetry
/// from normalized samples. The processor never changes a sample and never
/// reads or writes a player model.
/// </summary>
public static class InputTelemetryProcessor
{
    public static InputTelemetrySnapshot Summarize(
        IReadOnlyList<NormalizedInputSample> samples,
        InputOperatingMode mode)
    {
        ArgumentNullException.ThrowIfNull(samples);

        if (samples.Count == 0)
        {
            return InputTelemetrySnapshot.Empty with { Mode = mode };
        }

        var first = samples[0];
        var last = samples[^1];
        var duration = Math.Max(
            0,
            (last.TimestampUtc - first.TimestampUtc).TotalSeconds);

        var path = 0.0;
        var peakSpeed = 0.0;
        var speedSum = 0.0;
        var speedSamples = 0;
        var unitX = 0.0;
        var unitY = 0.0;
        var directionChangeSum = 0.0;
        var directionChangeSamples = 0;
        var previousDirection = (double?)null;

        foreach (var sample in samples)
        {
            path += sample.DistancePixels;
            peakSpeed = Math.Max(peakSpeed, sample.SpeedPixelsPerSecond);

            if (sample.DeltaSeconds > 0)
            {
                speedSum += sample.SpeedPixelsPerSecond;
                speedSamples++;
            }

            if (sample.DistancePixels > 0)
            {
                var radians = sample.DirectionDegrees * Math.PI / 180;
                unitX += Math.Cos(radians);
                unitY += Math.Sin(radians);

                if (previousDirection is { } prior)
                {
                    directionChangeSum += Math.Abs(
                        ShortestAngleDistance(prior, sample.DirectionDegrees));
                    directionChangeSamples++;
                }

                previousDirection = sample.DirectionDegrees;
            }
        }

        var netX = samples.Sum(x => x.DeltaXPixels);
        var netY = samples.Sum(x => x.DeltaYPixels);
        var net = Math.Sqrt(netX * netX + netY * netY);

        var vectorCount = samples.Count(x => x.DistancePixels > 0);
        var consistency = vectorCount == 0
            ? 0
            : Math.Min(
                1,
                Math.Sqrt(unitX * unitX + unitY * unitY) / vectorCount);

        var smoothness = directionChangeSamples == 0
            ? (path > 0 ? 1 : 0)
            : Math.Clamp(
                1 - directionChangeSum / directionChangeSamples / 180,
                0,
                1);

        return new InputTelemetrySnapshot
        {
            SampleCount = samples.Count,
            DurationSeconds = duration,
            TotalPathPixels = path,
            NetDisplacementPixels = net,
            MeanSpeedPixelsPerSecond =
                speedSamples == 0 ? 0 : speedSum / speedSamples,
            PeakSpeedPixelsPerSecond = peakSpeed,
            PathEfficiency = path > 0 ? Math.Min(1, net / path) : 0,
            DirectionConsistency = consistency,
            Smoothness = smoothness,
            DeviceId = last.DeviceId,
            Mode = mode
        };
    }

    private static double ShortestAngleDistance(double from, double to)
    {
        var difference = Normalize(to - from + 180) - 180;
        return difference;
    }

    private static double Normalize(double degrees)
    {
        var normalized = degrees % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }
}
