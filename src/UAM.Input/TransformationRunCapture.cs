using UAM.Core.Models;

namespace UAM.Input;

/// <summary>
/// Optional receiver for aggregate run description on a transformation
/// session. Sessions call it only when the user opted in to a run summary;
/// with no observer every call site is skipped, so the hook path does no
/// extra work and allocates nothing.
/// </summary>
public interface ITransformationRunObserver
{
    /// <summary>The boundary match state changed.</summary>
    void RecordBoundary(bool matched);

    /// <summary>
    /// One physical movement was actually transformed. <paramref name="deltaX"/>
    /// is positive right and <paramref name="deltaY"/> is positive down
    /// (screen coordinates); only the coarse sector and size band are kept.
    /// </summary>
    void RecordTransformed(double deltaX, double deltaY);

    /// <summary>One physical movement passed through unchanged.</summary>
    void RecordPassedThrough();

    /// <summary>Instant restore started.</summary>
    void RecordPanic();

    /// <summary>Instant restore ended and the gains apply again.</summary>
    void RecordResume();

    /// <summary>An injected movement could not be delivered.</summary>
    void RecordInjectionFailure();

    /// <summary>
    /// The platform could not report the foreground window, so the boundary
    /// ran in global mode.
    /// </summary>
    void RecordBoundaryProbeUnavailable();
}

/// <summary>
/// Fixed metadata for one opted-in transformation run. It carries no movement
/// and is also the small marker kept on disk while a run is active, so an
/// interrupted run can be reported honestly at the next start.
/// </summary>
public sealed record TransformationRunCaptureContext
{
    public required string Id { get; init; }

    public required DateTime StartedAtUtc { get; init; }

    public required string AppVersion { get; init; }

    public required string Platform { get; init; }

    public required string ApplicationBoundary { get; init; }

    public required string GainModeDescription { get; init; }

    public double HorizontalGain { get; init; } = 1.0;

    public double VerticalGain { get; init; } = 1.0;

    public required string AdapterDescription { get; init; }
}

/// <summary>Documented limits of the aggregate collection.</summary>
public static class TransformationRunCaptureLimits
{
    /// <summary>
    /// How many transformed movements are classified into the coarse sector
    /// and magnitude buckets in one run. The total counter still counts every
    /// event after the limit; the record then reports Truncated and partial.
    /// </summary>
    public const int DefaultMaximumTrackedEvents = 10_000_000;
}

/// <summary>
/// Aggregate-only collector for an opted-in transformation run. Updates from
/// the hook or evdev thread use fixed arrays and interlocked counters: no I/O,
/// no allocation and no lock on the per-event transformed path. State
/// transitions (boundary change, panic, resume, finalize) take a short lock.
/// It never sees or stores raw movement, coordinates or per-event times.
/// </summary>
public sealed class TransformationRunCollector : ITransformationRunObserver
{
    private readonly TransformationRunCaptureContext _context;
    private readonly int _maximumTrackedEvents;
    private readonly object _stateGate = new();

    private readonly long[] _directionSectors =
        new long[TransformationRunBuckets.DirectionSectorCount];

    private readonly long[] _magnitudeBuckets =
        new long[TransformationRunBuckets.MagnitudeBucketCount];

    private bool _boundaryMatched;
    private long _stateSinceMilliseconds;
    private long _matchedMilliseconds;
    private long _waitingMilliseconds;
    private int _boundaryMatchCount;

    private bool _bypassActive;
    private long _bypassStartedMilliseconds;
    private long _bypassMilliseconds;

    private long _transformedEvents;
    private long _passedThroughEvents;
    private int _panicActivations;
    private int _resumeActivations;
    private long _injectionFailures;
    private int _boundaryProbeUnavailable;
    private int _capReached;

    private TransformationRunSummary? _finalized;

    public TransformationRunCollector(
        TransformationRunCaptureContext context,
        int? maximumTrackedEvents = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        var maximum = maximumTrackedEvents ??
            TransformationRunCaptureLimits.DefaultMaximumTrackedEvents;

        if (maximum < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumTrackedEvents),
                "The tracked-event limit must be positive.");
        }

        _maximumTrackedEvents = maximum;
        _stateSinceMilliseconds = Environment.TickCount64;
    }

    public void RecordBoundary(bool matched)
    {
        lock (_stateGate)
        {
            if (_boundaryMatched == matched)
            {
                return;
            }

            var now = Environment.TickCount64;
            CloseBoundarySegment(now);

            if (!_boundaryMatched && matched)
            {
                _boundaryMatchCount++;
            }

            _boundaryMatched = matched;
        }
    }

    public void RecordTransformed(double deltaX, double deltaY)
    {
        if (!double.IsFinite(deltaX) || !double.IsFinite(deltaY))
        {
            return;
        }

        if (deltaX == 0 && deltaY == 0)
        {
            return;
        }

        var order = Interlocked.Increment(ref _transformedEvents);

        if (order > _maximumTrackedEvents)
        {
            Interlocked.Exchange(ref _capReached, 1);
            return;
        }

        var sector = ClassifyDirectionSector(deltaX, deltaY);
        var bucket = ClassifyMagnitudeBucket(deltaX, deltaY);

        Interlocked.Increment(ref _directionSectors[sector]);
        Interlocked.Increment(ref _magnitudeBuckets[bucket]);
    }

    public void RecordPassedThrough()
    {
        Interlocked.Increment(ref _passedThroughEvents);
    }

    public void RecordPanic()
    {
        lock (_stateGate)
        {
            if (_bypassActive)
            {
                return;
            }

            _bypassActive = true;
            _panicActivations++;
            _bypassStartedMilliseconds = Environment.TickCount64;
        }
    }

    public void RecordResume()
    {
        lock (_stateGate)
        {
            if (!_bypassActive)
            {
                return;
            }

            var now = Environment.TickCount64;
            _bypassMilliseconds += Math.Max(0, now - _bypassStartedMilliseconds);
            _bypassActive = false;
            _resumeActivations++;
        }
    }

    public void RecordInjectionFailure()
    {
        Interlocked.Increment(ref _injectionFailures);
    }

    public void RecordBoundaryProbeUnavailable()
    {
        Interlocked.Exchange(ref _boundaryProbeUnavailable, 1);
    }

    /// <summary>
    /// Finalizes the run once and returns its aggregate summary. A later call
    /// returns the same summary. A cap reached turns a normal stop into
    /// Truncated and marks the record partial.
    /// </summary>
    public TransformationRunSummary Complete(
        TransformationRunStatus status = TransformationRunStatus.Completed)
    {
        lock (_stateGate)
        {
            if (_finalized is not null)
            {
                return _finalized;
            }

            var now = Environment.TickCount64;
            CloseBoundarySegment(now);

            if (_bypassActive)
            {
                _bypassMilliseconds +=
                    Math.Max(0, now - _bypassStartedMilliseconds);
                _bypassActive = false;
            }

            var capReached = Volatile.Read(ref _capReached) != 0;
            var effectiveStatus = status;
            var partial = status == TransformationRunStatus.Interrupted;

            if (capReached)
            {
                partial = true;

                if (status == TransformationRunStatus.Completed)
                {
                    effectiveStatus = TransformationRunStatus.Truncated;
                }
            }

            var endedAt = DateTime.UtcNow;
            var startedAt = NormalizeUtc(_context.StartedAtUtc);

            if (endedAt < startedAt)
            {
                endedAt = startedAt;
            }

            _finalized = Build(
                _context,
                effectiveStatus,
                startedAt,
                endedAt,
                _matchedMilliseconds,
                _waitingMilliseconds,
                _boundaryMatchCount,
                Interlocked.Read(ref _transformedEvents),
                Interlocked.Read(ref _passedThroughEvents),
                _panicActivations,
                _resumeActivations,
                _bypassMilliseconds,
                copySectors: _directionSectors,
                copyMagnitudes: _magnitudeBuckets,
                Volatile.Read(ref _boundaryProbeUnavailable) != 0,
                Interlocked.Read(ref _injectionFailures),
                capReached,
                partial);

            return _finalized;
        }
    }

    /// <summary>
    /// Builds a partial record for a run that did not finalize cleanly. Only
    /// the run metadata survives, so every count is zero and the record says
    /// it is partial.
    /// </summary>
    public static TransformationRunSummary CreateInterrupted(
        TransformationRunCaptureContext context,
        DateTime? endedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var startedAt = NormalizeUtc(context.StartedAtUtc);
        var endedAt = endedAtUtc is { } value
            ? NormalizeUtc(value)
            : startedAt;

        if (endedAt < startedAt)
        {
            endedAt = startedAt;
        }

        return Build(
            context,
            TransformationRunStatus.Interrupted,
            startedAt,
            endedAt,
            matchedMilliseconds: 0,
            waitingMilliseconds: 0,
            boundaryMatchCount: 0,
            transformedEvents: 0,
            passedThroughEvents: 0,
            panicActivations: 0,
            resumeActivations: 0,
            bypassMilliseconds: 0,
            copySectors: null,
            copyMagnitudes: null,
            boundaryProbeUnavailable: false,
            injectionFailures: 0,
            capReached: false,
            isPartial: true);
    }

    /// <summary>
    /// Builds the honest record used when the collector could not finalize
    /// its aggregates but the run metadata is still known.
    /// </summary>
    public static TransformationRunSummary CreateCaptureFailed(
        TransformationRunCaptureContext context,
        DateTime? endedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var startedAt = NormalizeUtc(context.StartedAtUtc);
        var endedAt = endedAtUtc is { } value
            ? NormalizeUtc(value)
            : DateTime.UtcNow;

        if (endedAt < startedAt)
        {
            endedAt = startedAt;
        }

        return Build(
            context,
            TransformationRunStatus.CaptureFailed,
            startedAt,
            endedAt,
            matchedMilliseconds: 0,
            waitingMilliseconds: 0,
            boundaryMatchCount: 0,
            transformedEvents: 0,
            passedThroughEvents: 0,
            panicActivations: 0,
            resumeActivations: 0,
            bypassMilliseconds: 0,
            copySectors: null,
            copyMagnitudes: null,
            boundaryProbeUnavailable: false,
            injectionFailures: 0,
            capReached: false,
            isPartial: true);
    }

    private static int ClassifyDirectionSector(double deltaX, double deltaY)
    {
        // Screen Y grows down; UAM direction grows counter-clockwise from
        // screen right, so the vertical axis is flipped before the angle.
        var degrees = Math.Atan2(-deltaY, deltaX) * (180.0 / Math.PI);
        var normalized = ((degrees % 360.0) + 360.0) % 360.0;
        var sectorWidth = 360.0 / TransformationRunBuckets.DirectionSectorCount;

        return (int)Math.Floor(
            (normalized + (sectorWidth / 2.0)) / sectorWidth) %
            TransformationRunBuckets.DirectionSectorCount;
    }

    private static int ClassifyMagnitudeBucket(double deltaX, double deltaY)
    {
        var magnitude = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));

        if (magnitude < 1.0)
        {
            return 0;
        }

        if (magnitude < 5.0)
        {
            return 1;
        }

        if (magnitude < 16.0)
        {
            return 2;
        }

        if (magnitude < 51.0)
        {
            return 3;
        }

        return magnitude <= 150.0 ? 4 : 5;
    }

    private void CloseBoundarySegment(long now)
    {
        var elapsed = Math.Max(0, now - _stateSinceMilliseconds);

        if (_boundaryMatched)
        {
            _matchedMilliseconds += elapsed;
        }
        else
        {
            _waitingMilliseconds += elapsed;
        }

        _stateSinceMilliseconds = now;
    }

    private static TransformationRunSummary Build(
        TransformationRunCaptureContext context,
        TransformationRunStatus status,
        DateTime startedAtUtc,
        DateTime endedAtUtc,
        long matchedMilliseconds,
        long waitingMilliseconds,
        int boundaryMatchCount,
        long transformedEvents,
        long passedThroughEvents,
        int panicActivations,
        int resumeActivations,
        long bypassMilliseconds,
        long[]? copySectors,
        long[]? copyMagnitudes,
        bool boundaryProbeUnavailable,
        long injectionFailures,
        bool capReached,
        bool isPartial)
    {
        var sectors = new long[TransformationRunBuckets.DirectionSectorCount];
        var magnitudes = new long[TransformationRunBuckets.MagnitudeBucketCount];

        if (copySectors is not null)
        {
            Array.Copy(copySectors, sectors, Math.Min(copySectors.Length, sectors.Length));
        }

        if (copyMagnitudes is not null)
        {
            Array.Copy(
                copyMagnitudes,
                magnitudes,
                Math.Min(copyMagnitudes.Length, magnitudes.Length));
        }

        return new TransformationRunSummary
        {
            SchemaVersion = TransformationRunFormat.CurrentSchemaVersion,
            Id = Text(context.Id, 64, "run_" + Guid.NewGuid().ToString("N")),
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = endedAtUtc,
            AppVersion = Text(context.AppVersion, 40, "unknown"),
            Platform = Text(context.Platform, 40, "unknown"),
            ApplicationBoundary = Text(context.ApplicationBoundary, 500, "unknown"),
            GainModeDescription = Text(
                context.GainModeDescription,
                200,
                "unspecified gains"),
            HorizontalGain = double.IsFinite(context.HorizontalGain)
                ? context.HorizontalGain
                : 1.0,
            VerticalGain = double.IsFinite(context.VerticalGain)
                ? context.VerticalGain
                : 1.0,
            AdapterDescription = Text(
                context.AdapterDescription,
                500,
                "platform adapter"),
            Status = status,
            BoundaryMatchedMilliseconds = matchedMilliseconds,
            BoundaryWaitingMilliseconds = waitingMilliseconds,
            BoundaryMatchCount = boundaryMatchCount,
            TransformedEvents = transformedEvents,
            PassedThroughEvents = passedThroughEvents,
            PanicActivations = panicActivations,
            ResumeActivations = resumeActivations,
            BypassMilliseconds = bypassMilliseconds,
            DirectionSectorCounts = sectors,
            MagnitudeBucketCounts = magnitudes,
            BoundaryProbeUnavailable = boundaryProbeUnavailable,
            InjectionFailureCount = injectionFailures,
            CapReached = capReached,
            IsPartial = isPartial
        };
    }

    private static string Text(string? value, int maximumLength, string fallback)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return fallback;
        }

        return trimmed.Length <= maximumLength
            ? trimmed
            : trimmed[..maximumLength];
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }
}
