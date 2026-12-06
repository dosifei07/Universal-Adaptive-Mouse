using System.Buffers.Binary;

namespace UAM.Research.Aimlabs;

public sealed record AimlabsReplayDecodeOptions
{
    /// <summary>
    /// Largest logical record count accepted for one packed array. Replay
    /// arrays observed so far are below 4,000; the guard only stops random
    /// bytes from being expanded as enormous arrays.
    /// </summary>
    public int MaximumArrayCount { get; init; } = 100_000;

    /// <summary>Largest number of float32 values accepted for one array.</summary>
    public int MaximumArrayValues { get; init; } = 2_000_000;

    /// <summary>Maximum plausible replay duration in seconds.</summary>
    public double MaximumTimelineSeconds { get; init; } = 3_600;

    /// <summary>Run the endpoint track-fit search when enough tracks exist.</summary>
    public bool RunTrackFit { get; init; } = true;
}

/// <summary>
/// Structural decoder for Aimlabs <c>.avro</c> replays. The files are not
/// treated as a complete Avro container: the decoder searches for the packed
/// float32 array shape observed at the start of every replay and then groups
/// adjacent (time[], value[]) arrays. This is deliberately a field-boundary
/// tool, so unrecognised bytes are reported rather than guessed at.
/// </summary>
public static class AimlabsReplayDecoder
{
    private const int MinimumTimelineCount = 2;

    public static AimlabsReplayReport ReadFile(
        string path,
        AimlabsSessionMetadata? metadata = null,
        AimlabsReplayDecodeOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var data = File.ReadAllBytes(path);
        return Decode(data, Path.GetFullPath(path), metadata, options);
    }

    public static AimlabsReplayReport Decode(
        ReadOnlySpan<byte> data,
        string filePath,
        AimlabsSessionMetadata? metadata = null,
        AimlabsReplayDecodeOptions? options = null)
    {
        var settings = options ?? new AimlabsReplayDecodeOptions();
        var gameplay = AimlabsGameplayReader.TryRead(data, out var gameplayError);
        var arrays = ScanArrays(data, settings);
        var series = FindSeries(arrays, settings, data.Length);
        var warnings = new List<string>();

        var camera = FindCamera(series, warnings, out var cameraSelection);
        var targets = FindTargetTracks(series, camera, warnings);
        var scalars = series
            .Where(x => x.Kind == AimlabsSeriesKind.Scalar)
            .ToList();
        var unknownRanges = FindUnknownRanges(arrays, data.Length);

        if (unknownRanges.Count > 0)
        {
            warnings.Add(
                $"{unknownRanges.Sum(x => x.Length)} byte(s) in " +
                $"{unknownRanges.Count} range(s) remain unmapped; their field " +
                "meanings are not inferred.");
        }

        AimlabsTrackFitResult? fit = null;

        if (settings.RunTrackFit && camera is not null && targets.Count >= 5)
        {
            fit = AimlabsTrackFit.Fit(
                TimeValues(camera.Time),
                Values(camera.Values),
                targets.Select(x => new AimlabsTrack(
                    TimeValues(x.Time),
                    Values(x.Values))).ToList());
        }
        else if (settings.RunTrackFit && camera is not null && targets.Count < 5)
        {
            warnings.Add(
                $"Only {targets.Count} candidate target track(s) found; " +
                "track fit needs at least 5.");
        }

        var yawColumn = fit?.YawColumn ?? 0;
        IReadOnlyList<AimlabsMovementSample> movement;
        IReadOnlyList<AimlabsDerivedTrial> trainingTrials;

        if (gameplay is not null)
        {
            // The declared schema gives camera, target and event semantics
            // directly. Prefer it over shape-based interpretation: hit/miss
            // outcomes then come from recorded events, not a heuristic.
            warnings.RemoveAll(x =>
                x.StartsWith("Only ", StringComparison.Ordinal) &&
                x.Contains("candidate target track", StringComparison.Ordinal));
            warnings.RemoveAll(x =>
                x.StartsWith(
                    "No (time[], vec3[]) target tracks",
                    StringComparison.Ordinal));
            warnings.Add(
                $"Schema v{gameplay.SchemaVersion} gameplay record decoded: " +
                $"{gameplay.Targets.Count} target(s), " +
                $"{gameplay.Events.Count} event(s), " +
                $"{gameplay.Player.Rotation.Keys.Count} camera sample(s). " +
                "Camera, target and event meanings come from the declared " +
                "record fields, not from byte-shape inference.");

            movement = AimlabsGameplayMovement.Extract(gameplay.Player.Rotation);

            trainingTrials = AimlabsGameplayTrainingDeriver.Derive(
                gameplay,
                warnings);
        }
        else
        {
            movement = camera is null
                ? []
                : ExtractMovement(camera, yawColumn);

            trainingTrials = [];

            if (settings.RunTrackFit && camera is not null && fit is not null)
            {
                trainingTrials = AimlabsReplayTrainingDeriver.Derive(
                    camera,
                    targets,
                    fit,
                    warnings);
            }

            if (gameplayError is not null)
            {
                warnings.Add(
                    "The declared Aimlabs gameplay schema did not decode (" +
                    gameplayError +
                    "); fell back to the structural scanner.");
            }
        }

        var cameraOffset = camera?.Time.Offset;
        var targetOffsets = targets
            .Select(x => x.Time.Offset)
            .ToHashSet();

        var report = new AimlabsReplayReport
        {
            FilePath = filePath,
            FileSize = data.Length,
            ArrayCount = arrays.Count,
            Arrays = arrays.Select(SummarizeArray).ToList(),
            Series = series
                .Select(x => SummarizeSeries(x with
                {
                    Kind = x.Time.Offset == cameraOffset
                        ? AimlabsSeriesKind.Camera
                        : targetOffsets.Contains(x.Time.Offset)
                            ? AimlabsSeriesKind.TargetTrack
                            : x.Kind
                }))
                .ToList(),
            Camera = camera is null ? null : SummarizeSeries(camera),
            CameraSelection = cameraSelection,
            TargetTracks = targets.Select(SummarizeSeries).ToList(),
            ScalarSeries = scalars.Select(SummarizeSeries).ToList(),
            UnknownRanges = unknownRanges,
            TrackFit = fit,
            Gameplay = gameplay,
            Metadata = metadata,
            Movement = movement,
            TrainingTrials = trainingTrials,
            Warnings = warnings
        };

        return report;
    }

    /// <summary>Decodes an Avro/zig-zag variable-length integer.</summary>
    public static bool TryReadVarint(
        ReadOnlySpan<byte> data,
        int offset,
        out long value,
        out int nextOffset)
    {
        value = 0;
        nextOffset = offset;
        ulong raw = 0;
        var shift = 0;

        while (offset < data.Length && shift < 64)
        {
            var current = data[offset++];

            raw |= (ulong)(current & 0x7F) << shift;

            if ((current & 0x80) == 0)
            {
                value = (long)(raw >> 1) ^ -(long)(raw & 1);
                nextOffset = offset;
                return true;
            }

            shift += 7;
        }

        return false;
    }

    private static List<AimlabsPackedArray> ScanArrays(
        ReadOnlySpan<byte> data,
        AimlabsReplayDecodeOptions options)
    {
        var arrays = new List<AimlabsPackedArray>();

        for (var offset = 0; offset < data.Length; offset++)
        {
            for (var stride = 1; stride <= 4; stride++)
            {
                if (TryReadArray(data, offset, stride, options, out var array))
                {
                    arrays.Add(array);
                }
            }
        }

        arrays.Sort((left, right) =>
        {
            var byOffset = left.Offset.CompareTo(right.Offset);
            return byOffset != 0 ? byOffset : left.Stride.CompareTo(right.Stride);
        });

        return arrays;
    }

    private static bool TryReadArray(
        ReadOnlySpan<byte> data,
        int offset,
        int stride,
        AimlabsReplayDecodeOptions options,
        out AimlabsPackedArray array)
    {
        array = null!;

        if (!TryReadVarint(data, offset, out var count, out var dataOffset) ||
            count < 1 ||
            count > options.MaximumArrayCount)
        {
            return false;
        }

        var valueCount = (int)(count * stride);

        if (valueCount > options.MaximumArrayValues)
        {
            return false;
        }

        var byteCount = valueCount * sizeof(float);
        var terminator = dataOffset + byteCount;

        if (terminator >= data.Length || data[terminator] != 0)
        {
            return false;
        }

        var values = new float[valueCount];

        for (var index = 0; index < valueCount; index++)
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(
                data.Slice(dataOffset + index * sizeof(float), sizeof(float)));

            if (!float.IsFinite(value) || Math.Abs(value) > 1_000_000f)
            {
                return false;
            }

            values[index] = value;
        }

        array = new AimlabsPackedArray
        {
            Offset = offset,
            DataOffset = dataOffset,
            Count = (int)count,
            Stride = stride,
            TerminatorOffset = terminator,
            Values = values
        };

        return true;
    }

    private static List<AimlabsSeries> FindSeries(
        IReadOnlyList<AimlabsPackedArray> arrays,
        AimlabsReplayDecodeOptions options,
        int fileLength)
    {
        var byOffset = arrays
            .GroupBy(x => x.Offset)
            .ToDictionary(
                x => x.Key,
                x => x.OrderBy(a => a.Stride).ToList());

        var series = new List<AimlabsSeries>();
        var seen = new HashSet<(int Time, int Value)>();
        var usedValueOffsets = new HashSet<int>();

        foreach (var time in arrays.Where(x => x.Stride == 1))
        {
            if (usedValueOffsets.Contains(time.Offset) ||
                !IsTimeline(time, options))
            {
                continue;
            }

            var nextOffset = time.TerminatorOffset + 1;

            if (!byOffset.TryGetValue(nextOffset, out var candidates))
            {
                continue;
            }

            var values = candidates
                .Where(x => x.Count == time.Count && x.Stride is >= 1 and <= 4)
                .OrderByDescending(x => HasFollowingField(
                    x,
                    byOffset,
                    fileLength))
                .ThenBy(x => x.Stride)
                .FirstOrDefault();

            if (values is null || !seen.Add((time.Offset, values.Offset)))
            {
                continue;
            }

            usedValueOffsets.Add(values.Offset);
            series.Add(new AimlabsSeries
            {
                Time = time,
                Values = values,
                Kind = values.Stride == 1
                    ? AimlabsSeriesKind.Scalar
                    : AimlabsSeriesKind.Unknown
            });
        }

        return series;
    }

    private static bool HasFollowingField(
        AimlabsPackedArray candidate,
        IReadOnlyDictionary<int, List<AimlabsPackedArray>> byOffset,
        int fileLength)
    {
        var next = candidate.TerminatorOffset + 1;

        return next == fileLength || byOffset.ContainsKey(next);
    }

    private static bool IsTimeline(
        AimlabsPackedArray array,
        AimlabsReplayDecodeOptions options)
    {
        if (array.Count < MinimumTimelineCount || array.Stride != 1)
        {
            return false;
        }

        var previous = double.NegativeInfinity;

        for (var index = 0; index < array.Count; index++)
        {
            var value = array.Values[index];

            if (!double.IsFinite(value) ||
                value < -0.01 ||
                value > options.MaximumTimelineSeconds ||
                value < previous - 1e-6)
            {
                return false;
            }

            previous = value;
        }

        return true;
    }

    private static AimlabsSeries? FindCamera(
        IReadOnlyList<AimlabsSeries> series,
        List<string> warnings,
        out AimlabsCameraSelection? selection)
    {
        var candidates = series
            .Where(x =>
                x.Values.Stride == 3 &&
                IsTimeline(x.Time, new AimlabsReplayDecodeOptions()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Time.Offset)
            .ToList();

        selection = null;

        if (candidates.Count == 0)
        {
            warnings.Add("No (time[], vec3[]) camera-like pair was found.");
            return null;
        }

        var camera = candidates[0] with { Kind = AimlabsSeriesKind.Camera };
        var runnerUp = candidates.Count > 1 ? candidates[1] : null;

        var reason = candidates.Count == 1
            ? $"Only (time[], vec3[]) pair found ({camera.Count} samples at " +
              $"offset {camera.Time.Offset}); camera identity remains a " +
              "structural assumption."
            : $"Selected the longest (time[], vec3[]) pair ({camera.Count} " +
              $"samples at offset {camera.Time.Offset}) from " +
              $"{candidates.Count} candidates; the next longest has " +
              $"{runnerUp!.Count} samples at offset {runnerUp.Time.Offset}. " +
              "Length is a heuristic and does not prove camera identity.";

        selection = new AimlabsCameraSelection
        {
            TimeOffset = camera.Time.Offset,
            ValueOffset = camera.Values.Offset,
            Count = camera.Count,
            IsHeuristic = true,
            Reason = reason,
            Candidates = candidates
                .Select(candidate => new AimlabsCameraCandidate
                {
                    TimeOffset = candidate.Time.Offset,
                    ValueOffset = candidate.Values.Offset,
                    Count = candidate.Count,
                    Components = Enumerable.Range(0, candidate.Values.Stride)
                        .Select(component => SummarizeComponent(
                            candidate.Values,
                            component))
                        .ToList(),
                    Selected = candidate.Time.Offset == camera.Time.Offset
                })
                .ToList()
        };

        warnings.Add($"Camera selection is heuristic: {reason}");

        return camera;
    }

    private static List<AimlabsSeries> FindTargetTracks(
        IReadOnlyList<AimlabsSeries> series,
        AimlabsSeries? camera,
        List<string> warnings)
    {
        var targets = new List<AimlabsSeries>();

        foreach (var candidate in series)
        {
            if (candidate.Values.Stride != 3 ||
                ReferenceEquals(candidate, camera) ||
                (camera is not null &&
                 candidate.Time.Offset == camera.Time.Offset) ||
                candidate.Count is < 3 or > 3000)
            {
                continue;
            }

            var x = candidate.Values.Range(0);
            var y = candidate.Values.Range(1);
            var z = candidate.Values.Range(2);

            if (Math.Abs(x.Minimum) > 1000 ||
                Math.Abs(x.Maximum) > 1000 ||
                Math.Abs(y.Minimum) > 1000 ||
                Math.Abs(y.Maximum) > 1000 ||
                Math.Abs(z.Minimum) > 1000 ||
                Math.Abs(z.Maximum) > 1000)
            {
                continue;
            }

            // Same guard as the research script: broad x/y pairs with maxima
            // above 200/100 are more likely a camera-like stream than a target.
            if (x.Maximum > 200 && y.Maximum > 100)
            {
                continue;
            }

            targets.Add(candidate with { Kind = AimlabsSeriesKind.TargetTrack });
        }

        if (targets.Count == 0)
        {
            warnings.Add("No (time[], vec3[]) target tracks were classified.");
        }

        return targets;
    }

    private static IReadOnlyList<AimlabsMovementSample> ExtractMovement(
        AimlabsSeries camera,
        int yawColumn)
    {
        var pitchColumn = yawColumn == 0 ? 1 : 0;
        var samples = new List<AimlabsMovementSample>(camera.Count);

        for (var index = 1; index < camera.Count; index++)
        {
            var previousTime = camera.Time.Values[index - 1];
            var time = camera.Time.Values[index];
            var deltaSeconds = time - previousTime;

            if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            {
                continue;
            }

            var yawDelta = ShortestDeltaDegrees(
                camera.Values.Get(index - 1, yawColumn),
                camera.Values.Get(index, yawColumn));

            var pitchDelta = ShortestDeltaDegrees(
                camera.Values.Get(index - 1, pitchColumn),
                camera.Values.Get(index, pitchColumn));

            var direction = Math.Atan2(pitchDelta, yawDelta) * 180 / Math.PI;

            if (direction < 0)
            {
                direction += 360;
            }

            var angularSpeed = Math.Sqrt(
                yawDelta * yawDelta + pitchDelta * pitchDelta) / deltaSeconds;

            samples.Add(new AimlabsMovementSample
            {
                TimeSeconds = time,
                DeltaSeconds = deltaSeconds,
                YawDeltaDegrees = yawDelta,
                PitchDeltaDegrees = pitchDelta,
                DirectionDegrees = direction,
                AngularSpeedDegreesPerSecond = angularSpeed
            });
        }

        return samples;
    }

    internal static double ShortestDeltaDegrees(double previous, double current)
    {
        var delta = (current - previous) % 360;

        if (delta > 180)
        {
            delta -= 360;
        }
        else if (delta < -180)
        {
            delta += 360;
        }

        return delta;
    }

    internal static double[] TimeValues(AimlabsPackedArray array)
    {
        var values = new double[array.Count];

        for (var index = 0; index < array.Count; index++)
        {
            values[index] = array.Values[index];
        }

        return values;
    }

    internal static double[,] Values(AimlabsPackedArray array)
    {
        var values = new double[array.Count, array.Stride];

        for (var record = 0; record < array.Count; record++)
        {
            for (var component = 0; component < array.Stride; component++)
            {
                values[record, component] = array.Get(record, component);
            }
        }

        return values;
    }

    private static AimlabsArraySummary SummarizeArray(AimlabsPackedArray array)
    {
        return new AimlabsArraySummary
        {
            Offset = array.Offset,
            Count = array.Count,
            Stride = array.Stride,
            TerminatorOffset = array.TerminatorOffset,
            Components = Enumerable.Range(0, array.Stride)
                .Select(component => SummarizeComponent(array, component))
                .ToList()
        };
    }

    private static AimlabsComponentSummary SummarizeComponent(
        AimlabsPackedArray array,
        int component)
    {
        var range = array.Range(component);
        var isInteger = true;

        foreach (var value in array.Component(component))
        {
            if (Math.Abs(value - Math.Round(value)) > 1e-5)
            {
                isInteger = false;
                break;
            }
        }

        return new AimlabsComponentSummary
        {
            Component = component,
            Minimum = range.Minimum,
            Maximum = range.Maximum,
            IsIntegerValued = isInteger
        };
    }

    private static AimlabsSeriesSummary SummarizeSeries(AimlabsSeries series)
    {
        var times = series.Time.Values;
        var isNonDecreasing = true;

        for (var index = 1; index < times.Count; index++)
        {
            if (times[index] < times[index - 1] - 1e-6)
            {
                isNonDecreasing = false;
                break;
            }
        }

        return new AimlabsSeriesSummary
        {
            TimeOffset = series.Time.Offset,
            ValueOffset = series.Values.Offset,
            Count = series.Count,
            Stride = series.Values.Stride,
            Kind = series.Kind,
            StartSeconds = times.Count == 0 ? 0 : times[0],
            EndSeconds = times.Count == 0 ? 0 : times[^1],
            Components = Enumerable.Range(0, series.Values.Stride)
                .Select(component => SummarizeComponent(
                    series.Values,
                    component))
                .ToList(),
            IsNonDecreasingTime = isNonDecreasing
        };
    }

    private static IReadOnlyList<AimlabsRange> FindUnknownRanges(
        IReadOnlyList<AimlabsPackedArray> arrays,
        int fileLength)
    {
        if (fileLength == 0)
        {
            return [];
        }

        var spans = arrays
            .Select(x => (Start: x.Offset, End: x.TerminatorOffset + 1))
            .Where(x => x.End > x.Start)
            .OrderBy(x => x.Start)
            .ThenBy(x => x.End)
            .ToList();

        var unknown = new List<AimlabsRange>();
        var cursor = 0;

        foreach (var span in spans)
        {
            if (span.Start > cursor)
            {
                unknown.Add(new AimlabsRange(cursor, span.Start - cursor));
            }

            cursor = Math.Max(cursor, span.End);
        }

        if (cursor < fileLength)
        {
            unknown.Add(new AimlabsRange(cursor, fileLength - cursor));
        }

        return unknown;
    }
}
