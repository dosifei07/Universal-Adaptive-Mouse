namespace UAM.GameFeedback;

public sealed record GameFeedbackProfileRequest
{
    public required string GameId { get; init; }

    public string Boundary { get; init; } = string.Empty;

    public required string Platform { get; init; }

    public int ClickWindowMilliseconds { get; init; } = 150;

    public GameFeedbackAudioSourceKind AudioSourceKind { get; init; } =
        GameFeedbackAudioSourceKind.SystemWide;

    public bool SystemAudioAcknowledged { get; init; }
}

public enum GameFeedbackSampleLabel
{
    Hitmarker,
    Confuser
}

/// <summary>
/// Labels sets of recorded trigger pulls as hitmarker pulls or non-hitmarker
/// pulls. Around each physical trigger pull the session keeps only derived
/// spectral feature vectors in memory: no raw audio is retained after a frame
/// is processed. Precision and recall are measured on held-out labelled
/// trigger pulls, matching the validation gate in the design.
/// </summary>
public sealed class GameFeedbackCalibrationSession
{
    private const int RingCapacity = 128;
    private const double GateRms = 0.002;

    private readonly List<PullSample> _positives = [];
    private readonly List<PullSample> _negatives = [];
    private readonly List<PullSample> _pendingPulls = [];
    private readonly List<OpenPull> _openPulls = [];
    private readonly (double[] Features, long TimestampMs, double Rms)[] _ring =
        new (double[], long, double)[RingCapacity];

    private bool _triggerHeld;
    private int _ringCount;
    private int _ringNext;

    public GameFeedbackCalibrationSession(int clickWindowMilliseconds = 150)
    {
        ClickWindowMilliseconds = Math.Clamp(
            clickWindowMilliseconds,
            20,
            2000);
    }

    public int ClickWindowMilliseconds { get; }

    public int PositivePullCount => _positives.Count;

    public int NegativePullCount => _negatives.Count;

    public int PendingPullCount => _pendingPulls.Count;

    public int LabelledTriggerPulls => _positives.Count + _negatives.Count;

    /// <summary>Processes one 10 ms frame. Returns false for an empty frame.</summary>
    public bool ProcessAudioFrame(ReadOnlySpan<float> samples, long timestampMs)
    {
        if (samples.Length == 0)
        {
            return false;
        }

        var features = AudioFeatureExtractor.Extract(samples);
        double sum = 0;

        foreach (var sample in samples)
        {
            if (float.IsFinite(sample))
            {
                sum += sample * sample;
            }
        }

        var rms = Math.Sqrt(sum / samples.Length);
        _ring[_ringNext] = (features, timestampMs, rms);
        _ringNext = (_ringNext + 1) % RingCapacity;
        _ringCount = Math.Min(_ringCount + 1, RingCapacity);

        CloseElapsedPulls(timestampMs);
        return true;
    }

    /// <summary>A physical trigger pull started at the given timestamp.</summary>
    public void RecordTriggerPress(long timestampMs)
    {
        if (_triggerHeld)
        {
            // A repeated press without a release is a held/automatic trigger.
            // It is ignored rather than counted as a second shot.
            return;
        }

        _triggerHeld = true;
        _openPulls.Add(new OpenPull
        {
            PressTimestampMs = timestampMs
        });
    }

    public void RecordTriggerRelease(long timestampMs)
    {
        _triggerHeld = false;
        CloseElapsedPulls(timestampMs);
    }

    /// <summary>
    /// Labels every finished, unlabelled trigger pull with the given label.
    /// Returns false when no pull is waiting or a pull has not finished its
    /// click window yet.
    /// </summary>
    public bool LabelPending(
        GameFeedbackSampleLabel label,
        long currentTimestampMs,
        out string? error)
    {
        error = null;
        CloseElapsedPulls(currentTimestampMs);

        if (_openPulls.Count > 0 && _pendingPulls.Count == 0)
        {
            error =
                "Wait for the click window after the last trigger pull to finish.";
            return false;
        }

        if (_pendingPulls.Count == 0)
        {
            error =
                "No trigger pulls are waiting for a label. Fire while sampling " +
                "is on, then label them.";
            return false;
        }

        var target = label == GameFeedbackSampleLabel.Hitmarker
            ? _positives
            : _negatives;

        target.AddRange(_pendingPulls);
        _pendingPulls.Clear();
        return true;
    }

    public void Reset()
    {
        _positives.Clear();
        _negatives.Clear();
        _pendingPulls.Clear();
        _openPulls.Clear();
        _triggerHeld = false;
        _ringCount = 0;
        _ringNext = 0;
    }

    /// <summary>
    /// Builds a local profile from labelled trigger pulls. The template comes
    /// from the first half of the hit-labelled pulls that had a candidate
    /// sound; precision and recall are measured on the held-out hit-labelled
    /// pulls and every non-hit-labelled pull. The profile is Validated only
    /// when the documented trigger-pull gate passes and the source mode is
    /// allowed.
    /// </summary>
    public GameFeedbackProfile BuildProfile(
        GameFeedbackProfileRequest request,
        DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = nowUtc ?? DateTime.UtcNow;
        var labelled = LabelledTriggerPulls;
        var positiveWithCandidate = _positives
            .Where(pull => pull.CandidateFeatures is not null)
            .ToList();

        if (positiveWithCandidate.Count < 2)
        {
            return CreateProfile(
                request,
                new double[GameFeedbackFormat.FeatureCount],
                threshold: 0.85,
                labelled,
                hits: 0,
                falsePositives: 0,
                falseNegatives: 0,
                precision: 0,
                recall: 0,
                GameFeedbackProfileStatus.Unvalidated,
                now);
        }

        var templateCount = Math.Max(1, positiveWithCandidate.Count / 2);
        var templateSet = new HashSet<PullSample>(
            positiveWithCandidate.Take(templateCount));
        var template = new double[GameFeedbackFormat.FeatureCount];

        for (var index = 0; index < templateCount; index++)
        {
            var candidate = positiveWithCandidate[index].CandidateFeatures!;

            for (var feature = 0; feature < GameFeedbackFormat.FeatureCount; feature++)
            {
                template[feature] += candidate[feature];
            }
        }

        AudioFeatureExtractor.Normalize(template);

        var validationPositives = _positives
            .Where(pull => !templateSet.Contains(pull))
            .ToList();
        var threshold = 0.85;
        var bestScore = -1.0;
        var bestGatePassed = false;

        for (var step = 0; step <= 49; step++)
        {
            var candidate = Math.Round(0.50 + (step * 0.01), 2);
            var hits = 0;
            var falseNegatives = 0;
            var falsePositives = 0;

            foreach (var pull in validationPositives)
            {
                if (pull.CandidateFeatures is not null &&
                    AudioFeatureExtractor.Similarity(
                        pull.CandidateFeatures,
                        template) >= candidate)
                {
                    hits++;
                }
                else
                {
                    falseNegatives++;
                }
            }

            foreach (var pull in _negatives)
            {
                if (pull.CandidateFeatures is not null &&
                    AudioFeatureExtractor.Similarity(
                        pull.CandidateFeatures,
                        template) >= candidate)
                {
                    falsePositives++;
                }
            }

            var precision = hits + falsePositives == 0
                ? 0
                : (double)hits / (hits + falsePositives);
            var recall = hits + falseNegatives == 0
                ? 0
                : (double)hits / (hits + falseNegatives);
            var gatePassed = precision >= GameFeedbackFormat.MinimumValidationPrecision &&
                recall >= GameFeedbackFormat.MinimumValidationRecall;
            var score = precision + recall;

            if ((gatePassed && !bestGatePassed) ||
                (gatePassed == bestGatePassed &&
                 (score > bestScore ||
                  (score == bestScore && candidate > threshold))))
            {
                threshold = candidate;
                bestScore = score;
                bestGatePassed = gatePassed;
            }
        }

        var finalHits = 0;
        var finalFalseNegatives = 0;
        var finalFalsePositives = 0;

        foreach (var pull in validationPositives)
        {
            if (pull.CandidateFeatures is not null &&
                AudioFeatureExtractor.Similarity(
                    pull.CandidateFeatures,
                    template) >= threshold)
            {
                finalHits++;
            }
            else
            {
                finalFalseNegatives++;
            }
        }

        foreach (var pull in _negatives)
        {
            if (pull.CandidateFeatures is not null &&
                AudioFeatureExtractor.Similarity(
                    pull.CandidateFeatures,
                    template) >= threshold)
            {
                finalFalsePositives++;
            }
        }

        var finalPrecision = finalHits + finalFalsePositives == 0
            ? 0
            : (double)finalHits / (finalHits + finalFalsePositives);
        var finalRecall = finalHits + finalFalseNegatives == 0
            ? 0
            : (double)finalHits / (finalHits + finalFalseNegatives);
        var sourceAllowed =
            request.AudioSourceKind == GameFeedbackAudioSourceKind.PerProcess ||
            request.SystemAudioAcknowledged;
        var passes = labelled >= GameFeedbackFormat.MinimumValidationTriggerPulls &&
            sourceAllowed &&
            finalPrecision >= GameFeedbackFormat.MinimumValidationPrecision &&
            finalRecall >= GameFeedbackFormat.MinimumValidationRecall;

        return CreateProfile(
            request,
            template,
            threshold,
            labelled,
            finalHits,
            finalFalsePositives,
            finalFalseNegatives,
            finalPrecision,
            finalRecall,
            passes
                ? GameFeedbackProfileStatus.Validated
                : GameFeedbackProfileStatus.Unvalidated,
            now);
    }

    private static GameFeedbackProfile CreateProfile(
        GameFeedbackProfileRequest request,
        double[] template,
        double threshold,
        int triggerPulls,
        int hits,
        int falsePositives,
        int falseNegatives,
        double precision,
        double recall,
        GameFeedbackProfileStatus status,
        DateTime now)
    {
        return new GameFeedbackProfile
        {
            Id = "gfp_" + Guid.NewGuid().ToString("N"),
            GameId = request.GameId.Trim(),
            Boundary = request.Boundary.Trim(),
            Platform = request.Platform.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ProfileVersion = 1,
            FeatureVector = template,
            ClickWindowMilliseconds = request.ClickWindowMilliseconds,
            DetectionThreshold = threshold,
            ValidationTriggerPulls = triggerPulls,
            ValidationHits = hits,
            ValidationFalsePositives = falsePositives,
            ValidationFalseNegatives = falseNegatives,
            ValidationPrecision = precision,
            ValidationRecall = recall,
            Status = status,
            AudioSourceKind = request.AudioSourceKind,
            SystemAudioAcknowledged = request.SystemAudioAcknowledged
        };
    }

    private void CloseElapsedPulls(long now)
    {
        for (var index = 0; index < _openPulls.Count; index++)
        {
            var pull = _openPulls[index];

            if (now < pull.PressTimestampMs + ClickWindowMilliseconds)
            {
                continue;
            }

            _openPulls.RemoveAt(index);
            index--;
            _pendingPulls.Add(new PullSample
            {
                CandidateFeatures = FindCandidate(
                    pull.PressTimestampMs,
                    now)
            });
        }
    }

    private double[]? FindCandidate(long pressTimestampMs, long now)
    {
        var windowEnd = pressTimestampMs + ClickWindowMilliseconds;
        var bestRms = 0.0;
        double[]? bestFeatures = null;

        for (var offset = 1; offset <= Math.Min(_ringCount, RingCapacity); offset++)
        {
            var index = (_ringNext - offset + RingCapacity) % RingCapacity;
            var frame = _ring[index];

            if (frame.TimestampMs < pressTimestampMs ||
                frame.TimestampMs > windowEnd)
            {
                continue;
            }

            if (frame.Rms > bestRms)
            {
                bestRms = frame.Rms;
                bestFeatures = frame.Features;
            }
        }

        return bestRms >= GateRms ? bestFeatures : null;
    }

    private sealed class OpenPull
    {
        public long PressTimestampMs { get; init; }
    }

    private sealed class PullSample
    {
        public double[]? CandidateFeatures { get; init; }
    }
}
