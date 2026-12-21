namespace UAM.GameFeedback;

/// <summary>
/// Extracts a compact spectral feature vector from one 10 ms frame of 48 kHz
/// mono audio. Only the derived feature vector leaves this class: raw samples
/// are never stored, logged or written to disk.
/// </summary>
public static class AudioFeatureExtractor
{
    private const double GateRms = 0.002;

    // Goertzel band centres on the 100 Hz bin grid of a 480-sample frame.
    private static readonly int[] Bins =
    [
        1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 18, 22, 27, 33, 40, 50
    ];

    public static bool IsAboveGate(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
        {
            return false;
        }

        double sum = 0;

        foreach (var sample in samples)
        {
            if (!float.IsFinite(sample))
            {
                continue;
            }

            sum += sample * sample;
        }

        return Math.Sqrt(sum / samples.Length) >= GateRms;
    }

    public static double[] Extract(ReadOnlySpan<float> samples)
    {
        var features = new double[GameFeedbackFormat.FeatureCount];
        var count = Math.Min(samples.Length, GameFeedbackFormat.FrameSamples);

        if (count == 0)
        {
            return features;
        }

        // The Goertzel recurrence uses the frame length as the frequency grid,
        // so a 480-sample frame has a bin every 100 Hz.
        var length = GameFeedbackFormat.FrameSamples;

        for (var index = 0; index < Bins.Length; index++)
        {
            var bin = Bins[index];
            var omega = 2.0 * Math.PI * bin / length;
            var coefficient = 2.0 * Math.Cos(omega);
            double previous = 0;
            double beforePrevious = 0;

            for (var sample = 0; sample < count; sample++)
            {
                var value = float.IsFinite(samples[sample]) ? samples[sample] : 0;
                var current = value + (coefficient * previous) - beforePrevious;
                beforePrevious = previous;
                previous = current;
            }

            var power = (previous * previous) +
                (beforePrevious * beforePrevious) -
                (previous * beforePrevious * coefficient);

            features[index] = Math.Log(1.0 + Math.Max(0, power));
        }

        return Normalize(features);
    }

    public static double[] Normalize(double[] values)
    {
        double sum = 0;

        foreach (var value in values)
        {
            sum += value * value;
        }

        var norm = Math.Sqrt(sum);

        if (norm > 0)
        {
            for (var index = 0; index < values.Length; index++)
            {
                values[index] /= norm;
            }
        }

        return values;
    }

    public static double Similarity(
        IReadOnlyList<double> left,
        IReadOnlyList<double> right)
    {
        var count = Math.Min(left.Count, right.Count);
        double sum = 0;

        for (var index = 0; index < count; index++)
        {
            sum += left[index] * right[index];
        }

        var leftNorm = 0.0;
        var rightNorm = 0.0;

        for (var index = 0; index < count; index++)
        {
            leftNorm += left[index] * left[index];
            rightNorm += right[index] * right[index];
        }

        var denominator = Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm);

        return denominator > 0 ? Math.Clamp(sum / denominator, 0, 1) : 0;
    }
}

/// <summary>
/// Finds hitmarker candidates in the in-memory feature stream. A candidate
/// needs both an energy gate and a template similarity above the profile
/// threshold, with a minimum gap so one sound cannot be counted twice.
/// </summary>
public sealed class HitmarkerDetector
{
    private readonly double[] _template;
    private readonly double _threshold;
    private readonly long _minimumGapMilliseconds;
    private long _lastCandidateAt = long.MinValue / 2;

    public HitmarkerDetector(
        IReadOnlyList<double> template,
        double threshold,
        int minimumGapMilliseconds = 60)
    {
        ArgumentNullException.ThrowIfNull(template);

        _template = template.ToArray();
        _threshold = Math.Clamp(threshold, 0, 1);
        _minimumGapMilliseconds = Math.Max(0, minimumGapMilliseconds);
    }

    public bool IsCandidate(ReadOnlySpan<float> samples, long timestampMs)
    {
        if (!AudioFeatureExtractor.IsAboveGate(samples))
        {
            return false;
        }

        var features = AudioFeatureExtractor.Extract(samples);

        if (AudioFeatureExtractor.Similarity(features, _template) < _threshold)
        {
            return false;
        }

        if (timestampMs - _lastCandidateAt < _minimumGapMilliseconds)
        {
            return false;
        }

        _lastCandidateAt = timestampMs;
        return true;
    }
}
