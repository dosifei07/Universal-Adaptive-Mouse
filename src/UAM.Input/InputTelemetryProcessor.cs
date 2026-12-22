namespace UAM.Input;

/// <summary>
/// Derives velocity, smoothness, direction and movement-consistency telemetry
/// from normalized samples. The processor never changes a sample and never
/// reads or writes a player model. Accumulating the counters as samples
/// arrive lets an open-ended passive monitoring session keep one snapshot
/// without retaining every sample in memory until it stops.
/// </summary>
public static class InputTelemetryProcessor
{
    public static InputTelemetrySnapshot Summarize(
        IReadOnlyList<NormalizedInputSample> samples,
        InputOperatingMode mode)
    {
        ArgumentNullException.ThrowIfNull(samples);

        var accumulator = new Accumulator(mode);

        foreach (var sample in samples)
        {
            accumulator.Add(sample);
        }

        return accumulator.Build();
    }

    internal sealed class Accumulator
    {
        private readonly InputOperatingMode _mode;
        private NormalizedInputSample _first = null!;
        private NormalizedInputSample _last = null!;
        private bool _hasSamples;
        private int _count;
        private double _path;
        private double _peakSpeed;
        private double _speedSum;
        private int _speedSamples;
        private double _unitX;
        private double _unitY;
        private int _vectorCount;
        private double _directionChangeSum;
        private int _directionChangeSamples;
        private double? _previousDirection;
        private double _netX;
        private double _netY;

        public Accumulator(InputOperatingMode mode)
        {
            _mode = mode;
        }

        public void Add(NormalizedInputSample sample)
        {
            if (!_hasSamples)
            {
                _first = sample;
                _hasSamples = true;
            }

            _last = sample;
            _count++;
            _path += sample.DistancePixels;
            _netX += sample.DeltaXPixels;
            _netY += sample.DeltaYPixels;
            _peakSpeed = Math.Max(_peakSpeed, sample.SpeedPixelsPerSecond);

            if (sample.DeltaSeconds > 0)
            {
                _speedSum += sample.SpeedPixelsPerSecond;
                _speedSamples++;
            }

            if (sample.DistancePixels > 0)
            {
                var radians = sample.DirectionDegrees * Math.PI / 180;
                _unitX += Math.Cos(radians);
                _unitY += Math.Sin(radians);
                _vectorCount++;

                if (_previousDirection is { } prior)
                {
                    _directionChangeSum += Math.Abs(
                        ShortestAngleDistance(prior, sample.DirectionDegrees));
                    _directionChangeSamples++;
                }

                _previousDirection = sample.DirectionDegrees;
            }
        }

        public InputTelemetrySnapshot Build()
        {
            if (_count == 0)
            {
                return InputTelemetrySnapshot.Empty with { Mode = _mode };
            }

            var duration = Math.Max(
                0,
                (_last.TimestampUtc - _first.TimestampUtc).TotalSeconds);
            var net = Math.Sqrt(_netX * _netX + _netY * _netY);
            var consistency = _vectorCount == 0
                ? 0
                : Math.Min(
                    1,
                    Math.Sqrt(_unitX * _unitX + _unitY * _unitY) / _vectorCount);
            var smoothness = _directionChangeSamples == 0
                ? (_path > 0 ? 1 : 0)
                : Math.Clamp(
                    1 - _directionChangeSum / _directionChangeSamples / 180,
                    0,
                    1);

            return new InputTelemetrySnapshot
            {
                SampleCount = _count,
                DurationSeconds = duration,
                TotalPathPixels = _path,
                NetDisplacementPixels = net,
                MeanSpeedPixelsPerSecond =
                    _speedSamples == 0 ? 0 : _speedSum / _speedSamples,
                PeakSpeedPixelsPerSecond = _peakSpeed,
                PathEfficiency = _path > 0 ? Math.Min(1, net / _path) : 0,
                DirectionConsistency = consistency,
                Smoothness = smoothness,
                DeviceId = _last.DeviceId,
                Mode = _mode
            };
        }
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
