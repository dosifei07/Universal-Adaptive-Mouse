using System.Text.Json;

namespace UAM.Research.Aimlabs;

/// <summary>
/// One packed little-endian float array found in an Aimlabs replay:
/// a zig-zag varint element count, <c>count * stride</c> float32 values, then a
/// single zero terminator byte. Stride is the number of floats per logical
/// record (1 for a timeline or scalar series, 3 for a vec3 stream).
/// </summary>
public sealed record AimlabsPackedArray
{
    /// <summary>Offset of the encoded element count.</summary>
    public required int Offset { get; init; }

    /// <summary>Offset of the first float32 value.</summary>
    public required int DataOffset { get; init; }

    public required int Count { get; init; }

    /// <summary>Floats per logical record.</summary>
    public required int Stride { get; init; }

    /// <summary>Offset of the zero byte that terminates the array.</summary>
    public required int TerminatorOffset { get; init; }

    /// <summary>Flat row-major values, <c>Count * Stride</c> long.</summary>
    public required IReadOnlyList<float> Values { get; init; }

    public float Get(int record, int component)
    {
        return Values[record * Stride + component];
    }

    public IEnumerable<float> Component(int component)
    {
        for (var record = 0; record < Count; record++)
        {
            yield return Get(record, component);
        }
    }

    public (double Minimum, double Maximum) Range(int component)
    {
        if (Count == 0)
        {
            return (0, 0);
        }

        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;

        foreach (var value in Component(component))
        {
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }

        return (minimum, maximum);
    }

    /// <summary>First and last byte owned by the array, excluding its terminator.</summary>
    public int Start => Offset;

    public int EndExclusive => TerminatorOffset;

    public int Length => TerminatorOffset - Offset;

    public bool IsContiguousWith(AimlabsPackedArray next)
    {
        return next.Offset == TerminatorOffset + 1;
    }
}

/// <summary>
/// A timeline immediately followed by a same-length value array. This is the
/// repeated (time[], vecN[]) shape the replay uses for camera orientation,
/// target tracks and scalar progress series.
/// </summary>
public sealed record AimlabsSeries
{
    public required AimlabsPackedArray Time { get; init; }

    public required AimlabsPackedArray Values { get; init; }

    public int Count => Time.Count;

    public AimlabsSeriesKind Kind { get; init; } = AimlabsSeriesKind.Unknown;

    public bool IsContiguous =>
        Values.Offset == Time.TerminatorOffset + 1 &&
        Values.Count == Time.Count;
}

public enum AimlabsSeriesKind
{
    Unknown,
    Camera,
    TargetTrack,
    Scalar
}

public sealed record AimlabsRange(int Start, int Length)
{
    public int EndExclusive => Start + Length;
}

public sealed record AimlabsCameraCandidate
{
    public required int TimeOffset { get; init; }

    public required int ValueOffset { get; init; }

    public required int Count { get; init; }

    public required IReadOnlyList<AimlabsComponentSummary> Components { get; init; }

    public bool Selected { get; init; }
}

public sealed record AimlabsCameraSelection
{
    public required int TimeOffset { get; init; }

    public required int ValueOffset { get; init; }

    public required int Count { get; init; }

    /// <summary>
    /// True while camera identity rests on the structural shape and length
    /// rather than an independently validated marker.
    /// </summary>
    public required bool IsHeuristic { get; init; }

    public required string Reason { get; init; }

    public required IReadOnlyList<AimlabsCameraCandidate> Candidates { get; init; }
}

public sealed record AimlabsArraySummary
{
    public required int Offset { get; init; }

    public required int Count { get; init; }

    public required int Stride { get; init; }

    public required int TerminatorOffset { get; init; }

    public required IReadOnlyList<AimlabsComponentSummary> Components { get; init; }
}

public sealed record AimlabsComponentSummary
{
    public required int Component { get; init; }

    public required double Minimum { get; init; }

    public required double Maximum { get; init; }

    public bool IsIntegerValued { get; init; }
}

public sealed record AimlabsSeriesSummary
{
    public required int TimeOffset { get; init; }

    public required int ValueOffset { get; init; }

    public required int Count { get; init; }

    public required int Stride { get; init; }

    public required AimlabsSeriesKind Kind { get; init; }

    public required double StartSeconds { get; init; }

    public required double EndSeconds { get; init; }

    public required IReadOnlyList<AimlabsComponentSummary> Components { get; init; }

    public bool IsNonDecreasingTime { get; init; }

    /// <summary>
    /// What the shape alone establishes. Scalar series stay explicitly
    /// unidentified until evidence links them to a gameplay quantity.
    /// </summary>
    public string Interpretation => Kind switch
    {
        AimlabsSeriesKind.Camera =>
            "camera candidate; identity is heuristic until independently validated",
        AimlabsSeriesKind.TargetTrack =>
            "target-track candidate; classification is structural, not semantic",
        AimlabsSeriesKind.Scalar =>
            "unidentified scalar series; no gameplay meaning established",
        _ => "unclassified time/value pair"
    };
}

public sealed record AimlabsMovementSample
{
    public required double TimeSeconds { get; init; }

    public required double DeltaSeconds { get; init; }

    public required double YawDeltaDegrees { get; init; }

    public required double PitchDeltaDegrees { get; init; }

    /// <summary>
    /// Direction of view movement in degrees, counter-clockwise from screen
    /// right. Derived from the yaw/pitch deltas, not from mouse pixels.
    /// </summary>
    public required double DirectionDegrees { get; init; }

    /// <summary>View-rotation speed in degrees per second, not pixels per second.</summary>
    public required double AngularSpeedDegreesPerSecond { get; init; }
}

/// <summary>
/// Fit of target-track endpoints against the camera orientation stream. This
/// is the same hypothesis tested by the research track_fit.py script: at the
/// last sample of a target track the camera should point at that target.
/// </summary>
public sealed record AimlabsTrackFitResult
{
    public required int TargetCount { get; init; }

    public required int YawColumn { get; init; }

    public required int PitchColumn { get; init; }

    public required int PitchSign { get; init; }

    public required double CameraX { get; init; }

    public required double CameraY { get; init; }

    public required double CameraZ { get; init; }

    public required double MedianAngularErrorDegrees { get; init; }

    public required double FractionWithin3Degrees { get; init; }

    public required double FractionWithin6Degrees { get; init; }

    public required IReadOnlyList<double> TargetEndAngularErrors { get; init; }

    /// <summary>
    /// True when the fit is good enough to support the target/camera reading:
    /// median under 3 degrees and at least three quarters of tracks within 6.
    /// </summary>
    public bool IsPlausible =>
        MedianAngularErrorDegrees < 3 &&
        FractionWithin6Degrees >= 0.75;

    public string Interpretation =>
        MedianAngularErrorDegrees < 3
            ? "Target tracks and camera axes are consistent with the endpoint hypothesis."
            : MedianAngularErrorDegrees < 10
                ? "Weak fit. The endpoint hypothesis or an axis convention may be wrong."
                : "Poor fit. The last target sample is probably not a kill/end-of-track aim point.";
}

/// <summary>
/// One experimental training trial. With a decoded gameplay schema it comes
/// from a recorded hit/miss outcome event and carries that hit flag. Without
/// one it falls back to a target-track endpoint from a plausible track fit, in
/// which case hit is an angular-error heuristic; <see cref="TrialSource"/>
/// records which path was used.
/// </summary>
public sealed record AimlabsDerivedTrial
{
    public required int TargetIndex { get; init; }

    /// <summary>
    /// Decoded target id when the trial came from a schema event, otherwise
    /// null. Never fabricated for structural tracks.
    /// </summary>
    public int? TargetId { get; init; }

    /// <summary>
    /// Where the trial came from. Event-backed values name the decoded event;
    /// structural fallbacks say so explicitly.
    /// </summary>
    public string TrialSource { get; init; } = "target-track-endpoint";

    public required double StartTimeSeconds { get; init; }

    public required double EndTimeSeconds { get; init; }

    /// <summary>Movement direction at the endpoint, degrees counter-clockwise from +X.</summary>
    public required double DirectionDegrees { get; init; }

    public required double AngularSpeedDegreesPerSecond { get; init; }

    /// <summary>Signed angular endpoint error; positive means overshoot.</summary>
    public required double SignedEndpointErrorDegrees { get; init; }

    public required double AbsoluteEndpointErrorDegrees { get; init; }

    /// <summary>
    /// Angular radius of the target body at the endpoint, from its decoded
    /// scaling. Zero when the target size is unknown. It is reported so a
    /// reader can see whether the recorded outcome agrees with the geometry;
    /// it is not used to invent a hit or miss.
    /// </summary>
    public double TargetAngularRadiusDegrees { get; init; }

    /// <summary>Target angular distance at the start of its track, used to normalise error.</summary>
    public required double InitialAngularDistanceDegrees { get; init; }

    public required double AcquisitionTimeMs { get; init; }

    /// <summary>Heuristic: absolute endpoint error within the hit tolerance.</summary>
    public required bool IsHit { get; init; }

    /// <summary>
    /// Signed endpoint error divided by the initial target angular distance,
    /// clamped to the canonical validator's range.
    /// </summary>
    public double SignedErrorRatio =>
        InitialAngularDistanceDegrees <= 0
            ? 0
            : Math.Clamp(
                SignedEndpointErrorDegrees / InitialAngularDistanceDegrees,
                -2,
                2);
}

public sealed record AimlabsSessionMetadata
{
    /// <summary>The complete companion JSON, preserved unchanged.</summary>
    public required JsonElement Raw { get; init; }

    /// <summary>String properties found anywhere in the companion JSON.</summary>
    public required IReadOnlyDictionary<string, string> Text { get; init; }

    /// <summary>Numeric properties found anywhere in the companion JSON.</summary>
    public required IReadOnlyDictionary<string, double> Numbers { get; init; }

    public string? TaskName => FindText("task", "taskname", "scenario");

    public double? DurationSeconds => FindNumber(
        "duration",
        "taskduration",
        "taskdurationsec",
        "taskdurationseconds");

    /// <summary>
    /// Session start decoded from the companion <c>startedAt</c> epoch
    /// milliseconds, when the manifest provides it.
    /// </summary>
    public DateTimeOffset? StartedAtUtc
    {
        get
        {
            if (!Numbers.TryGetValue(Normalize("startedAt"), out var value) ||
                !double.IsFinite(value) ||
                value <= 0 ||
                value > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                return null;
            }

            return DateTimeOffset.FromUnixTimeMilliseconds((long)value);
        }
    }

    public double? Accuracy => FindNumber(
        "accuracy",
        "acctotal",
        "accuracytotal");

    public double? Shots => FindNumber(
        "shots",
        "shotstotal",
        "recordedshotsstatistic",
        "recordedshots");

    public double? Hits => FindNumber(
        "hits",
        "hitstotal",
        "recordedhitsstatistic",
        "recordedhits");

    public double? Kills => FindNumber("kills");

    public double? Misses => FindNumber(
        "misses",
        "missestotal",
        "recordedmissesstatistic",
        "recordedmisses");

    public double? Targets => FindNumber(
        "targets",
        "targetstotal",
        "targetcount",
        "totaltargets",
        "totaltargetsstatistic");

    public double? Damage => FindNumber("damage", "totaldamage");

    public double? TimePerKill => FindNumber(
        "timeperkill",
        "timeperkillseconds",
        "timeperkillstatistic");

    public double? Bodyshots => FindNumber("bodyshots", "bodyshot");

    public double? Headshots => FindNumber("headshots", "headshot");

    /// <summary>
    /// True when at least one gameplay statistic was found. This is separate
    /// from <see cref="Raw"/> being present: a companion file may carry only a
    /// task name and no performance block.
    /// </summary>
    public bool HasPerformanceData =>
        Shots is not null ||
        Hits is not null ||
        Misses is not null ||
        Accuracy is not null ||
        Kills is not null ||
        Targets is not null ||
        Damage is not null ||
        TimePerKill is not null ||
        Bodyshots is not null ||
        Headshots is not null;

    /// <summary>
    /// Inconsistencies observed in the source statistics. The source values
    /// are never reconciled or rewritten; these strings only make the apparent
    /// disagreement visible to a reader.
    /// </summary>
    public IReadOnlyList<string> ConsistencyWarnings
    {
        get
        {
            var warnings = new List<string>();

            if (Shots is { } shots &&
                Hits is { } hits &&
                Misses is { } misses &&
                Math.Abs(shots - (hits + misses)) > 0.5)
            {
                warnings.Add(
                    $"shots ({shots:0.###}) does not equal hits + misses " +
                    $"({hits:0.###} + {misses:0.###} = {hits + misses:0.###}); " +
                    "source values preserved unchanged.");
            }

            if (Hits is { } hitCount &&
                Bodyshots is { } body &&
                Headshots is { } head &&
                Math.Abs(hitCount - (body + head)) > 0.5)
            {
                warnings.Add(
                    $"hits ({hitCount:0.###}) does not equal bodyshots + " +
                    $"headshots ({body:0.###} + {head:0.###} = " +
                    $"{body + head:0.###}); source values preserved unchanged.");
            }
            else if (Hits is { } hitsOnly &&
                     Bodyshots is { } bodyOnly &&
                     bodyOnly > hitsOnly)
            {
                warnings.Add(
                    $"bodyshots ({bodyOnly:0.###}) exceeds hits " +
                    $"({hitsOnly:0.###}); the fields may use different " +
                    "definitions. Source values preserved unchanged.");
            }

            return warnings;
        }
    }

    public static AimlabsSessionMetadata FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var document = JsonDocument.Parse(json);
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal);

        Walk(document.RootElement, text, numbers);

        return new AimlabsSessionMetadata
        {
            Raw = document.RootElement.Clone(),
            Text = text,
            Numbers = numbers
        };
    }

    private static void Walk(
        JsonElement element,
        Dictionary<string, string> text,
        Dictionary<string, double> numbers)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    WalkValue(
                        property.Name,
                        property.Value,
                        text,
                        numbers,
                        IsPerformanceData(property.Name));
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, text, numbers);
                }

                break;
        }
    }

    private static void WalkValue(
        string name,
        JsonElement value,
        Dictionary<string, string> text,
        Dictionary<string, double> numbers,
        bool preferOverExisting = false)
    {
        var key = Normalize(name);

        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetDouble(out var number):
                AddNumber(numbers, key, number, preferOverExisting);
                break;

            case JsonValueKind.String when value.GetString() is { } stringValue:
                text.TryAdd(key, stringValue);
                break;

            case JsonValueKind.Object:
            case JsonValueKind.Array:
                // Recurse, but keep a meaningful parent name for nested
                // scalar wrappers such as {"recordedShotsStatistic":{"value":5999}}.
                if (value.ValueKind == JsonValueKind.Object)
                {
                    // Companion files also express statistics as named
                    // entries, for example {"name":"Shots","value":5999}.
                    // Record that metric under its label before recursing.
                    var isNamedMetric = TryReadNamedMetric(value, out var label,
                        out var metricValue);

                    if (isNamedMetric)
                    {
                        AddNumber(
                            numbers,
                            Normalize(label),
                            metricValue,
                            preferOverExisting);
                    }

                    foreach (var property in value.EnumerateObject())
                    {
                        if (isNamedMetric && IsGenericKey(property.Name))
                        {
                            continue;
                        }

                        var childName = IsGenericKey(property.Name)
                            ? name
                            : property.Name;

                        WalkValue(
                            childName,
                            property.Value,
                            text,
                            numbers,
                            preferOverExisting ||
                            IsPerformanceData(property.Name));
                    }
                }
                else
                {
                    foreach (var item in value.EnumerateArray())
                    {
                        if (TryReadNamedPair(item, out var pairLabel,
                                out var pairValue))
                        {
                            AddNumber(
                                numbers,
                                Normalize(pairLabel),
                                pairValue,
                                preferOverExisting);
                            continue;
                        }

                        WalkValue(
                            name,
                            item,
                            text,
                            numbers,
                            preferOverExisting);
                    }
                }

                break;
        }
    }

    private static bool IsPerformanceData(string name)
    {
        return Normalize(name) == "performancedata";
    }

    private static void AddNumber(
        Dictionary<string, double> numbers,
        string key,
        double value,
        bool preferOverExisting)
    {
        if (preferOverExisting)
        {
            numbers[key] = value;
        }
        else
        {
            numbers.TryAdd(key, value);
        }
    }

    private static bool TryReadNamedPair(
        JsonElement element,
        out string label,
        out double value)
    {
        label = string.Empty;
        value = 0;

        if (element.ValueKind != JsonValueKind.Array ||
            element.GetArrayLength() != 2)
        {
            return false;
        }

        var first = element[0];
        var second = element[1];

        if (first.ValueKind != JsonValueKind.String ||
            first.GetString() is not { Length: > 0 } text)
        {
            return false;
        }

        if (second.ValueKind == JsonValueKind.Number &&
            second.TryGetDouble(out value))
        {
            label = text;
            return true;
        }

        if (second.ValueKind == JsonValueKind.String &&
            double.TryParse(
                second.GetString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out value))
        {
            label = text;
            return true;
        }

        return false;
    }

    private static bool TryReadNamedMetric(
        JsonElement element,
        out string label,
        out double value)
    {
        label = string.Empty;
        value = 0;

        string? candidateLabel = null;

        foreach (var property in element.EnumerateObject())
        {
            var key = Normalize(property.Name);

            if (key is ("name" or "label" or "key" or "id" or "metric"
                    or "metricname" or "stat" or "statisticname"
                    or "displayname" or "field" or "fieldname" or "title") &&
                property.Value.ValueKind == JsonValueKind.String &&
                property.Value.GetString() is { Length: > 0 } text)
            {
                candidateLabel = text;
                break;
            }
        }

        if (candidateLabel is null)
        {
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!IsGenericKey(property.Name))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Number &&
                property.Value.TryGetDouble(out var number))
            {
                label = candidateLabel;
                value = number;
                return true;
            }

            if (property.Value.ValueKind == JsonValueKind.String &&
                double.TryParse(
                    property.Value.GetString(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsed))
            {
                label = candidateLabel;
                value = parsed;
                return true;
            }
        }

        return false;
    }

    private static bool IsGenericKey(string name)
    {
        return Normalize(name) is "value" or "count" or "total" or "stat"
            or "statistic" or "amount" or "number" or "val";
    }

    private static string Normalize(string name)
    {
        return new string(name
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private string? FindText(params string[] names)
    {
        foreach (var name in names)
        {
            if (Text.TryGetValue(Normalize(name), out var value))
            {
                return value;
            }
        }

        return null;
    }

    private double? FindNumber(params string[] names)
    {
        foreach (var name in names)
        {
            if (Numbers.TryGetValue(Normalize(name), out var value))
            {
                return value;
            }
        }

        return null;
    }
}

public sealed record AimlabsReplayReport
{
    public required string FilePath { get; init; }

    public required int FileSize { get; init; }

    public required int ArrayCount { get; init; }

    public required IReadOnlyList<AimlabsArraySummary> Arrays { get; init; }

    public required IReadOnlyList<AimlabsSeriesSummary> Series { get; init; }

    public AimlabsSeriesSummary? Camera { get; init; }

    public AimlabsCameraSelection? CameraSelection { get; init; }

    public required IReadOnlyList<AimlabsSeriesSummary> TargetTracks { get; init; }

    public required IReadOnlyList<AimlabsSeriesSummary> ScalarSeries { get; init; }

    /// <summary>Byte ranges not owned by any recognised packed array.</summary>
    public required IReadOnlyList<AimlabsRange> UnknownRanges { get; init; }

    public AimlabsTrackFitResult? TrackFit { get; init; }

    /// <summary>
    /// Semantic gameplay record when the replay decoded against the declared
    /// schema. Null when only the structural scan succeeded.
    /// </summary>
    public AimlabsGameplayData? Gameplay { get; init; }

    public AimlabsSessionMetadata? Metadata { get; init; }

    public required IReadOnlyList<AimlabsMovementSample> Movement { get; init; }

    /// <summary>
    /// Experimental trials derived from decoded outcome events, or from a
    /// plausible track fit when the schema did not decode. Empty when the
    /// replay does not support an honest reconstruction.
    /// </summary>
    public IReadOnlyList<AimlabsDerivedTrial> TrainingTrials { get; init; } = [];

    public required IReadOnlyList<string> Warnings { get; init; }
}
