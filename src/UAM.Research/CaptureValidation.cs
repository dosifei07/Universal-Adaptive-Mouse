using System.Security.Cryptography;
using System.Text.Json;

namespace UAM.Research;

public static class CaptureGateNames
{
    public const string MedianInterEventInterval =
        "median-inter-event-interval";

    public const string DroppedEvents = "dropped-events";

    public const string Jitter = "jitter";

    public const string LatencyKnown = "latency-known";
}

/// <summary>
/// Capture gate thresholds (protocol section 11). Every value is required:
/// there is deliberately no default instance anywhere in code, so a run without
/// a thresholds file is reported ungated rather than silently gated.
/// </summary>
public sealed record CaptureValidationThresholds
{
    public required double MedianInterEventTolerancePercent { get; init; }

    public required double MaximumDroppedEventPercent { get; init; }

    public required double MaximumJitterP95Milliseconds { get; init; }
}

/// <summary>Thresholds loaded from a file, with the file's SHA-256 for audit.</summary>
public sealed record CaptureThresholdsFile
{
    public required CaptureValidationThresholds Thresholds { get; init; }

    /// <summary>Lower-case SHA-256 of the exact thresholds file bytes.</summary>
    public required string FileHash { get; init; }

    public required string SourcePath { get; init; }
}

/// <summary>
/// An externally measured end-to-end latency. The method name is part of the
/// record because a software estimate and a hardware measurement are not
/// interchangeable.
/// </summary>
public sealed record CaptureLatencyMeasurement
{
    public required double Milliseconds { get; init; }

    public required string Method { get; init; }
}

/// <summary>Raw capture measurements for one validation run.</summary>
public sealed record CaptureValidationSample
{
    public required double NominalPollingRateHz { get; init; }

    public required IReadOnlyList<double> InterEventIntervalsMilliseconds { get; init; }

    public int ExpectedEventCount { get; init; }

    public int ObservedEventCount { get; init; }

    public CaptureLatencyMeasurement? Latency { get; init; }
}

public sealed record CaptureGateResult
{
    public required string Name { get; init; }

    public double? Measured { get; init; }

    public double? Threshold { get; init; }

    public bool Passed { get; init; }
}

public sealed record CaptureValidationReport
{
    public double NominalInterEventIntervalMilliseconds { get; init; }

    public double MedianInterEventIntervalMilliseconds { get; init; }

    public double MedianDeviationPercent { get; init; }

    public double DroppedEventPercent { get; init; }

    public double JitterP95Milliseconds { get; init; }

    public double? LatencyMilliseconds { get; init; }

    public string? LatencyMethod { get; init; }

    /// <summary>False when no thresholds file was supplied; gates are then empty.</summary>
    public bool IsGated { get; init; }

    public string? ThresholdsFileHash { get; init; }

    public string? ThresholdsSourcePath { get; init; }

    /// <summary>"verified" when the thresholds hash matched the marker.</summary>
    public string Verification { get; init; } = "UNVERIFIED";

    public string? VerificationMarkerPath { get; init; }

    public required IReadOnlyList<CaptureGateResult> Gates { get; init; }

    public bool Passed => !IsGated || Gates.All(x => x.Passed);

    public string Limitation { get; init; } = CaptureValidation.LatencyLimitation;
}

/// <summary>
/// Protocol section 11. Reports interval, dropped-event, jitter and latency
/// metrics, and applies gates only when a thresholds file was supplied. The
/// latency is always an externally supplied value with its method; a
/// software-only latency estimate carries the stated limitation.
/// </summary>
public static class CaptureValidation
{
    public const string LatencyLimitation =
        "Latency is reported only from the supplied external measurement and " +
        "its method. A latency measured in software includes operating-system " +
        "scheduling and rendering delays, so a software-only latency value is " +
        "an estimate and is not comparable across machines or conditions.";

    private static readonly JsonSerializerOptions ThresholdsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Loads the only source of thresholds. A missing or partial file throws;
    /// no value falls back to a default in code.
    /// </summary>
    public static CaptureThresholdsFile LoadThresholds(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);

        var thresholds = JsonSerializer.Deserialize<CaptureValidationThresholds>(
                bytes,
                ThresholdsJsonOptions)
            ?? throw new JsonException("The thresholds file was empty.");

        if (!double.IsFinite(thresholds.MedianInterEventTolerancePercent) ||
            thresholds.MedianInterEventTolerancePercent <= 0 ||
            !double.IsFinite(thresholds.MaximumDroppedEventPercent) ||
            thresholds.MaximumDroppedEventPercent < 0 ||
            !double.IsFinite(thresholds.MaximumJitterP95Milliseconds) ||
            thresholds.MaximumJitterP95Milliseconds <= 0)
        {
            throw new JsonException(
                "Every capture threshold must be finite; the interval " +
                "tolerance and jitter limit must be positive and the dropped " +
                "event limit cannot be negative.");
        }

        return new CaptureThresholdsFile
        {
            Thresholds = thresholds,
            FileHash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            SourcePath = fullPath
        };
    }

    /// <summary>
    /// Builds a sample from the timestamps the Lab recorded. Each stored
    /// own-cursor sample is one pointer event, so consecutive timestamps give
    /// the real inter-event intervals rather than an idealised schedule.
    /// </summary>
    public static CaptureValidationSample FromEventTimestamps(
        IReadOnlyList<double> timestampsMilliseconds,
        double nominalPollingRateHz,
        int? expectedEventCount = null,
        CaptureLatencyMeasurement? latency = null)
    {
        ArgumentNullException.ThrowIfNull(timestampsMilliseconds);

        if (timestampsMilliseconds.Count < 2)
        {
            throw new ArgumentException(
                "At least two pointer timestamps are required.",
                nameof(timestampsMilliseconds));
        }

        var intervals = new List<double>(timestampsMilliseconds.Count - 1);

        for (var index = 1; index < timestampsMilliseconds.Count; index++)
        {
            var previous = timestampsMilliseconds[index - 1];
            var current = timestampsMilliseconds[index];

            if (!double.IsFinite(current) || current < previous)
            {
                throw new ArgumentException(
                    "Pointer timestamps must be finite and non-decreasing.",
                    nameof(timestampsMilliseconds));
            }

            intervals.Add(current - previous);
        }

        return new CaptureValidationSample
        {
            NominalPollingRateHz = nominalPollingRateHz,
            InterEventIntervalsMilliseconds = intervals,
            ExpectedEventCount =
                expectedEventCount ?? timestampsMilliseconds.Count,
            ObservedEventCount = timestampsMilliseconds.Count,
            Latency = latency
        };
    }

    /// <summary>
    /// Builds a sample from a canonical Lab document's stored capture payload
    /// (<c>capture.trajectories[].points[][2]</c>). This is the real feed from
    /// the canvas, without the research project referencing the UI.
    /// </summary>
    public static CaptureValidationSample FromLabDocument(
        string documentJson,
        double nominalPollingRateHz,
        CaptureLatencyMeasurement? latency = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentJson);

        using var document = JsonDocument.Parse(documentJson);

        var timestamps = new List<double>();

        if (document.RootElement.TryGetProperty("capture", out var capture) &&
            capture.ValueKind == JsonValueKind.Object &&
            capture.TryGetProperty("trajectories", out var trajectories) &&
            trajectories.ValueKind == JsonValueKind.Array)
        {
            foreach (var trajectory in trajectories.EnumerateArray())
            {
                if (!trajectory.TryGetProperty("points", out var points) ||
                    points.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var point in points.EnumerateArray())
                {
                    if (point.ValueKind == JsonValueKind.Array &&
                        point.GetArrayLength() >= 3)
                    {
                        timestamps.Add(point[2].GetDouble());
                    }
                }
            }
        }

        if (timestamps.Count == 0)
        {
            throw new ArgumentException(
                "The document stores no Lab trajectory timestamps.",
                nameof(documentJson));
        }

        return FromEventTimestamps(
            timestamps,
            nominalPollingRateHz,
            timestamps.Count,
            latency);
    }

    /// <summary>
    /// Computes the metrics and, when thresholds are supplied, the gates. With
    /// no thresholds the report is explicitly ungated and never claims a pass
    /// or a failure.
    /// </summary>
    public static CaptureValidationReport Evaluate(
        CaptureValidationSample sample,
        CaptureThresholdsFile? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(sample);

        if (!double.IsFinite(sample.NominalPollingRateHz) ||
            sample.NominalPollingRateHz <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sample),
                "The nominal polling rate must be finite and positive.");
        }

        var intervals = sample.InterEventIntervalsMilliseconds
            ?? throw new ArgumentException(
                "Inter-event intervals are required.",
                nameof(sample));

        if (intervals.Count == 0)
        {
            throw new ArgumentException(
                "At least one inter-event interval is required.",
                nameof(sample));
        }

        if (intervals.Any(x => !double.IsFinite(x) || x < 0))
        {
            throw new ArgumentException(
                "Inter-event intervals must be finite and non-negative.",
                nameof(sample));
        }

        var nominalInterval = 1000.0 / sample.NominalPollingRateHz;
        var median = Median(intervals.ToList());
        var deviationPercent = nominalInterval <= double.Epsilon
            ? 0
            : Math.Abs(median - nominalInterval) / nominalInterval * 100.0;

        var droppedPercent = sample.ExpectedEventCount <= 0
            ? 0
            : Math.Max(
                0,
                (sample.ExpectedEventCount - sample.ObservedEventCount) /
                (double)sample.ExpectedEventCount * 100.0);

        var jitter = JitterP95(intervals.ToList(), median);

        var gates = new List<CaptureGateResult>();
        var latency = sample.Latency;
        var latencyKnown = latency is not null &&
                           double.IsFinite(latency.Milliseconds) &&
                           latency.Milliseconds >= 0 &&
                           !string.IsNullOrWhiteSpace(latency.Method);

        if (thresholds is not null)
        {
            var limits = thresholds.Thresholds;

            gates.Add(new CaptureGateResult
            {
                Name = CaptureGateNames.MedianInterEventInterval,
                Measured = deviationPercent,
                Threshold = limits.MedianInterEventTolerancePercent,
                Passed = deviationPercent <=
                         limits.MedianInterEventTolerancePercent
            });

            gates.Add(new CaptureGateResult
            {
                Name = CaptureGateNames.DroppedEvents,
                Measured = droppedPercent,
                Threshold = limits.MaximumDroppedEventPercent,
                // "Maximum" is inclusive, consistently with the median gate.
                // A zero requirement therefore passes exactly zero drops.
                Passed = droppedPercent <= limits.MaximumDroppedEventPercent
            });

            gates.Add(new CaptureGateResult
            {
                Name = CaptureGateNames.Jitter,
                Measured = jitter,
                Threshold = limits.MaximumJitterP95Milliseconds,
                Passed = jitter <= limits.MaximumJitterP95Milliseconds
            });

            gates.Add(new CaptureGateResult
            {
                Name = CaptureGateNames.LatencyKnown,
                Measured = latencyKnown ? latency!.Milliseconds : null,
                Passed = latencyKnown
            });
        }

        return new CaptureValidationReport
        {
            NominalInterEventIntervalMilliseconds = nominalInterval,
            MedianInterEventIntervalMilliseconds = median,
            MedianDeviationPercent = deviationPercent,
            DroppedEventPercent = droppedPercent,
            JitterP95Milliseconds = jitter,
            LatencyMilliseconds = latency?.Milliseconds,
            LatencyMethod = latency?.Method,
            IsGated = thresholds is not null,
            ThresholdsFileHash = thresholds?.FileHash,
            ThresholdsSourcePath = thresholds?.SourcePath,
            Gates = gates
        };
    }

    private static double Median(List<double> values)
    {
        var ordered = values.Order().ToList();
        var middle = ordered.Count / 2;

        return ordered.Count % 2 == 1
            ? ordered[middle]
            : (ordered[middle - 1] + ordered[middle]) / 2.0;
    }

    /// <summary>
    /// 95th percentile of the absolute deviation of each interval from the
    /// median, using the nearest-rank definition.
    /// </summary>
    private static double JitterP95(List<double> intervals, double median)
    {
        var deviations = intervals
            .Select(x => Math.Abs(x - median))
            .Order()
            .ToList();

        var rank = (int)Math.Ceiling(0.95 * deviations.Count);

        return deviations[Math.Clamp(rank - 1, 0, deviations.Count - 1)];
    }
}
