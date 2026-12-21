using UAM.Input;

namespace UAM.GameFeedback;

public sealed record GameFeedbackRunContext
{
    public required string Id { get; init; }

    public string? TransformationRunId { get; init; }

    public required string GameId { get; init; }

    public required string Platform { get; init; }

    public required DateTime StartedAtUtc { get; init; }

    public GameFeedbackAudioSourceKind AudioSourceKind { get; init; } =
        GameFeedbackAudioSourceKind.SystemWide;

    public string AudioSourceDescription { get; init; } = string.Empty;
}

/// <summary>
/// Aggregate-only collector for one opted-in feedback run. It pairs physical
/// trigger pulls with hitmarker candidates from the in-memory detector. It
/// never stores raw audio, event timestamps or game outcomes, and a capture
/// fault only marks the record: the transformation never depends on it.
/// </summary>
public sealed class GameFeedbackRunCollector : IGameFeedbackTriggerObserver
{
    private const int MaximumTriggerPulls = 1_000_000;
    private const long AutomaticFireHoldMilliseconds = 400;

    private readonly GameFeedbackProfile _profile;
    private readonly GameFeedbackRunContext _context;
    private readonly HitmarkerDetector _detector;
    private readonly Func<long> _clock;
    private readonly object _gate = new();
    private readonly List<OpenPull> _openPulls = [];

    private bool _boundaryMatched;
    private bool _bypass;
    private bool _triggerHeld;
    private long _triggerDownAt;
    private long _triggerPulls;
    private long _triggerPullsWithHit;
    private long _hitmarkerEvents;
    private long _multiHitTriggerPulls;
    private long _ambiguousEvents;
    private long _audioFramesProcessed;
    private long _audioGapMilliseconds;
    private GameFeedbackQualityFlag _flags;
    private bool _audioUnavailable;
    private bool _captureFailed;
    private bool _capReached;
    private GameFeedbackRunSummary? _finalized;

    public GameFeedbackRunCollector(
        GameFeedbackProfile profile,
        GameFeedbackRunContext context,
        Func<long>? clockMilliseconds = null)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _clock = clockMilliseconds ?? (() => Environment.TickCount64);
        _detector = new HitmarkerDetector(
            profile.FeatureVector,
            profile.DetectionThreshold);

        if (context.AudioSourceKind == GameFeedbackAudioSourceKind.SystemWide)
        {
            _flags |= GameFeedbackQualityFlag.SourceSystemWide;
        }

        if (!profile.IsValidated)
        {
            _flags |= GameFeedbackQualityFlag.ProfileUnvalidated;
        }
    }

    public void SetBoundaryMatched(bool matched)
    {
        lock (_gate)
        {
            _boundaryMatched = matched;
        }
    }

    public void SetBypass(bool bypassed)
    {
        lock (_gate)
        {
            _bypass = bypassed;
        }
    }

    public void RecordPhysicalTriggerPress()
    {
        lock (_gate)
        {
            if (!CanCapture())
            {
                return;
            }

            ExpirePulls(_clock());

            if (_triggerPulls >= MaximumTriggerPulls)
            {
                _capReached = true;
                _flags |= GameFeedbackQualityFlag.Truncated;
                return;
            }

            if (_triggerHeld)
            {
                // Repeated press events without a release are automatic fire
                // or a synthetic repeat. Counts stop growing and the rate is
                // hidden rather than guessed.
                _flags |= GameFeedbackQualityFlag.AutomaticFireUnsupported;
                return;
            }

            var now = _clock();
            _triggerHeld = true;
            _triggerDownAt = now;
            _triggerPulls++;
            _openPulls.Add(new OpenPull(now));
        }
    }

    public void RecordPhysicalTriggerRelease()
    {
        lock (_gate)
        {
            if (!_triggerHeld)
            {
                return;
            }

            var held = _clock() - _triggerDownAt;
            _triggerHeld = false;

            if (held >= AutomaticFireHoldMilliseconds)
            {
                _flags |= GameFeedbackQualityFlag.AutomaticFireUnsupported;
            }
        }
    }

    /// <summary>Processes one 10 ms frame of 48 kHz mono audio.</summary>
    public void ProcessAudioFrame(
        ReadOnlySpan<float> samples,
        long? timestampMilliseconds = null)
    {
        lock (_gate)
        {
            if (_finalized is not null || !CanCapture())
            {
                return;
            }

            _audioFramesProcessed++;
            var now = timestampMilliseconds ?? _clock();
            ExpirePulls(now);

            if (!_detector.IsCandidate(samples, now))
            {
                return;
            }

            OpenPull? match = null;
            var matches = 0;

            foreach (var pull in _openPulls)
            {
                if (now >= pull.TimestampMs &&
                    now <= pull.TimestampMs + _profile.ClickWindowMilliseconds)
                {
                    matches++;
                    match = pull;
                }
            }

            if (matches == 0)
            {
                return;
            }

            if (matches > 1)
            {
                // Overlapping trigger windows: mark the sound ambiguous
                // instead of assigning it to one pull.
                _ambiguousEvents++;
                return;
            }

            var target = match!;
            target.Hits++;
            _hitmarkerEvents++;

            if (target.Hits == 1)
            {
                _triggerPullsWithHit++;
            }
            else if (target.Hits == 2)
            {
                _multiHitTriggerPulls++;
            }
        }
    }

    public void MarkAudioGap(long milliseconds)
    {
        lock (_gate)
        {
            _audioGapMilliseconds += Math.Max(0, milliseconds);
            _flags |= GameFeedbackQualityFlag.AudioGap;
        }
    }

    public void MarkPacketLoss()
    {
        lock (_gate)
        {
            _flags |= GameFeedbackQualityFlag.PacketLoss;
        }
    }

    public void MarkAudioSourceChanged()
    {
        lock (_gate)
        {
            _flags |= GameFeedbackQualityFlag.AudioSourceChanged;
        }
    }

    public void MarkAudioUnavailable()
    {
        lock (_gate)
        {
            _audioUnavailable = true;
            _flags |= GameFeedbackQualityFlag.RunIncomplete;
        }
    }

    public void MarkCaptureFailed()
    {
        lock (_gate)
        {
            _captureFailed = true;
            _flags |= GameFeedbackQualityFlag.RunIncomplete;
        }
    }

    public GameFeedbackRunSummary Complete(
        GameFeedbackRunStatus requestedStatus = GameFeedbackRunStatus.Completed)
    {
        lock (_gate)
        {
            if (_finalized is not null)
            {
                return _finalized;
            }

            if (_triggerHeld)
            {
                var held = _clock() - _triggerDownAt;
                _triggerHeld = false;

                if (held >= AutomaticFireHoldMilliseconds)
                {
                    _flags |= GameFeedbackQualityFlag.AutomaticFireUnsupported;
                }
            }

            var status = requestedStatus;
            var partial = false;

            if (!_profile.IsValidated)
            {
                status = GameFeedbackRunStatus.ProfileInvalid;
                _flags |= GameFeedbackQualityFlag.ProfileUnvalidated;
                partial = true;
            }
            else if (_captureFailed)
            {
                status = GameFeedbackRunStatus.CaptureFailed;
                partial = true;
            }
            else if (_audioUnavailable)
            {
                status = GameFeedbackRunStatus.AudioUnavailable;
                partial = true;
            }
            else if (_capReached)
            {
                status = GameFeedbackRunStatus.Truncated;
                partial = true;
            }

            if (requestedStatus == GameFeedbackRunStatus.Interrupted)
            {
                status = GameFeedbackRunStatus.Interrupted;
                partial = true;
                _flags |= GameFeedbackQualityFlag.RunIncomplete;
            }

            if (status == GameFeedbackRunStatus.CaptureFailed ||
                status == GameFeedbackRunStatus.AudioUnavailable)
            {
                _flags |= GameFeedbackQualityFlag.RunIncomplete;
            }

            if ((_flags & (GameFeedbackQualityFlag.AudioSourceChanged |
                           GameFeedbackQualityFlag.PacketLoss |
                           GameFeedbackQualityFlag.AudioGap)) != 0)
            {
                partial = true;
                _flags |= GameFeedbackQualityFlag.RunIncomplete;
            }

            if (status == GameFeedbackRunStatus.Completed &&
                (_flags & GameFeedbackQualityFlag.AutomaticFireUnsupported) != 0)
            {
                status = GameFeedbackRunStatus.AutomaticFireUnsupported;
            }

            var endedAt = DateTime.UtcNow;
            var startedAt = NormalizeUtc(_context.StartedAtUtc);

            if (endedAt < startedAt)
            {
                endedAt = startedAt;
            }

            _finalized = new GameFeedbackRunSummary
            {
                SchemaVersion = GameFeedbackFormat.CurrentSchemaVersion,
                Id = Text(_context.Id, 64, "gfr_" + Guid.NewGuid().ToString("N")),
                TransformationRunId = _context.TransformationRunId,
                ProfileId = Text(_profile.Id, 64, "gfp_unknown"),
                GameId = Text(_profile.GameId, 200, "unknown"),
                ProfileVersion = _profile.ProfileVersion,
                StartedAtUtc = startedAt,
                EndedAtUtc = endedAt,
                Platform = Text(_context.Platform, 40, "unknown"),
                AudioSourceKind = _context.AudioSourceKind,
                AudioSourceDescription = Text(
                    _context.AudioSourceDescription,
                    200,
                    "audio source"),
                Status = status,
                TriggerPulls = _triggerPulls,
                TriggerPullsWithHit = _triggerPullsWithHit,
                HitmarkerEvents = _hitmarkerEvents,
                MultiHitTriggerPulls = _multiHitTriggerPulls,
                AmbiguousEvents = _ambiguousEvents,
                AudioFramesProcessed = _audioFramesProcessed,
                AudioGapMilliseconds = _audioGapMilliseconds,
                ValidationTriggerPullsSnapshot = _profile.ValidationTriggerPulls,
                ValidationPrecisionSnapshot = _profile.ValidationPrecision,
                ValidationRecallSnapshot = _profile.ValidationRecall,
                QualityFlags = _flags,
                IsPartial = partial
            };

            return _finalized;
        }
    }

    public static GameFeedbackRunSummary CreateUnrecorded(
        GameFeedbackProfile profile,
        GameFeedbackRunContext context,
        GameFeedbackRunStatus status)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(context);

        var startedAt = NormalizeUtc(context.StartedAtUtc);
        var endedAt = DateTime.UtcNow;

        if (endedAt < startedAt)
        {
            endedAt = startedAt;
        }

        return new GameFeedbackRunSummary
        {
            SchemaVersion = GameFeedbackFormat.CurrentSchemaVersion,
            Id = Text(context.Id, 64, "gfr_" + Guid.NewGuid().ToString("N")),
            TransformationRunId = context.TransformationRunId,
            ProfileId = Text(profile.Id, 64, "gfp_unknown"),
            GameId = Text(profile.GameId, 200, "unknown"),
            ProfileVersion = profile.ProfileVersion,
            StartedAtUtc = startedAt,
            EndedAtUtc = endedAt,
            Platform = Text(context.Platform, 40, "unknown"),
            AudioSourceKind = context.AudioSourceKind,
            AudioSourceDescription = Text(
                context.AudioSourceDescription,
                200,
                "audio source"),
            Status = status,
            ValidationTriggerPullsSnapshot = profile.ValidationTriggerPulls,
            ValidationPrecisionSnapshot = profile.ValidationPrecision,
            ValidationRecallSnapshot = profile.ValidationRecall,
            QualityFlags = GameFeedbackQualityFlag.RunIncomplete |
                (context.AudioSourceKind == GameFeedbackAudioSourceKind.SystemWide
                    ? GameFeedbackQualityFlag.SourceSystemWide
                    : GameFeedbackQualityFlag.None),
            IsPartial = true
        };
    }

    private bool CanCapture()
    {
        return _boundaryMatched && !_bypass && _profile.IsValidated;
    }

    private void ExpirePulls(long now)
    {
        for (var index = _openPulls.Count - 1; index >= 0; index--)
        {
            if (now > _openPulls[index].TimestampMs +
                _profile.ClickWindowMilliseconds)
            {
                _openPulls.RemoveAt(index);
            }
        }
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

    private sealed class OpenPull
    {
        public OpenPull(long timestampMs)
        {
            TimestampMs = timestampMs;
        }

        public long TimestampMs { get; }

        public int Hits { get; set; }
    }
}
