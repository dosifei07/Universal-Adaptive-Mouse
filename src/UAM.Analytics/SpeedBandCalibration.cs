using System.Globalization;
using UAM.Core.Models;
using UAM.Core.Validation;

namespace UAM.Analytics;

/// <summary>
/// Fits the slow/medium/fast speed boundaries from one player's own valid,
/// model-fitting observations. The three bands are tertiles of that player's
/// speed distribution: a third of their trials are slow, a third medium and a
/// third fast. When there is too little data to fit stable tertiles, the
/// global defaults from <see cref="AnalyticsOptions"/> are used and
/// <see cref="Note"/> says so.
/// </summary>
public sealed record SpeedBandCalibration
{
    public const double DefaultSlowSpeedUpperBound =
        AnalyticsOptions.DefaultSlowSpeedUpperBound;

    public const double DefaultFastSpeedLowerBound =
        AnalyticsOptions.DefaultFastSpeedLowerBound;

    /// <summary>At least this many valid model-fitting observations are needed.</summary>
    public const int MinimumObservations = 60;

    /// <summary>And they must come from at least this many sessions.</summary>
    public const int MinimumSessions = 2;

    /// <summary>True when the bounds below were fitted from the player's data.</summary>
    public bool IsCalibrated { get; init; }

    public double SlowSpeedUpperBound { get; init; } = DefaultSlowSpeedUpperBound;

    public double FastSpeedLowerBound { get; init; } = DefaultFastSpeedLowerBound;

    /// <summary>How many valid model-fitting observations were used (or found).</summary>
    public int ObservationCount { get; init; }

    /// <summary>How many distinct sessions those observations span.</summary>
    public int SessionCount { get; init; }

    /// <summary>
    /// A sentence that says either that the bands were calibrated from the
    /// player's data or that the defaults are in use and why. Shown in the UI
    /// and printed by the CLI so the fallback is never silent.
    /// </summary>
    public required string Note { get; init; }

    /// <summary>The defaults with their explanation, for an empty data set.</summary>
    public static SpeedBandCalibration Defaults { get; } = CreateDefault(
        observationCount: 0,
        sessionCount: 0);

    /// <summary>
    /// Fits the two boundaries from the tertiles of the supplied observations.
    /// Only valid observations that the analyzer would also accept for model
    /// fitting are counted, so excluded, experimental and instrument-check
    /// rows cannot move the bands.
    /// </summary>
    public static SpeedBandCalibration Fit(
        IEnumerable<TrainingObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);

        var validator = new ObservationValidator();
        var eligible = observations
            .Where(StudyConditions.IsModelFittingObservation)
            .Where(observation => validator.Validate(observation).IsValid)
            .ToList();

        var speeds = eligible
            .Select(x => x.SpeedPixelsPerSecond)
            .Where(double.IsFinite)
            .OrderBy(x => x)
            .ToList();

        var sessionCount = eligible
            .Select(x => x.SessionId)
            .Distinct(StringComparer.Ordinal)
            .Count();

        if (speeds.Count < MinimumObservations ||
            sessionCount < MinimumSessions)
        {
            return CreateDefault(speeds.Count, sessionCount);
        }

        var slowUpper = Quantile(speeds, 1.0 / 3.0);
        var fastLower = Quantile(speeds, 2.0 / 3.0);

        if (!(slowUpper > 0) || !(fastLower > slowUpper) ||
            !double.IsFinite(slowUpper) || !double.IsFinite(fastLower))
        {
            return new SpeedBandCalibration
            {
                IsCalibrated = false,
                SlowSpeedUpperBound = DefaultSlowSpeedUpperBound,
                FastSpeedLowerBound = DefaultFastSpeedLowerBound,
                ObservationCount = speeds.Count,
                SessionCount = sessionCount,
                Note = Format(
                    "Speed bands use the global defaults: slow below {0} px/s, " +
                    "medium {0}-{1} px/s, fast from {1} px/s. Your stored " +
                    "trials do not cover a wide enough range of speeds to " +
                    "calibrate them yet.",
                    DefaultSlowSpeedUpperBound,
                    DefaultFastSpeedLowerBound)
            };
        }

        // One decimal place keeps the values readable without moving them
        // across each other; the ordering guard above has already passed.
        var slow = Math.Round(slowUpper, 1, MidpointRounding.AwayFromZero);
        var fast = Math.Round(fastLower, 1, MidpointRounding.AwayFromZero);

        if (!(slow > 0) || !(fast > slow))
        {
            slow = slowUpper;
            fast = fastLower;
        }

        return new SpeedBandCalibration
        {
            IsCalibrated = true,
            SlowSpeedUpperBound = slow,
            FastSpeedLowerBound = fast,
            ObservationCount = speeds.Count,
            SessionCount = sessionCount,
            Note = Format(
                "Speed bands calibrated from your own data ({2} trials in " +
                "{3} sessions): slow below {0} px/s, medium {0}-{1} px/s, " +
                "fast from {1} px/s.",
                slow,
                fast,
                speeds.Count.ToString(CultureInfo.InvariantCulture),
                sessionCount.ToString(CultureInfo.InvariantCulture))
        };
    }

    /// <summary>The analyzer options with these bands applied.</summary>
    public AnalyticsOptions Apply(AnalyticsOptions? options = null)
    {
        return (options ?? new AnalyticsOptions()) with
        {
            SlowSpeedUpperBound = SlowSpeedUpperBound,
            FastSpeedLowerBound = FastSpeedLowerBound
        };
    }

    private static SpeedBandCalibration CreateDefault(
        int observationCount,
        int sessionCount)
    {
        var observationProgress = observationCount < MinimumObservations
            ? $"needs {MinimumObservations} valid trials, found {observationCount}"
            : $"has {observationCount} valid trials";
        var sessionProgress = sessionCount < MinimumSessions
            ? $"needs {MinimumSessions} sessions, found {sessionCount}"
            : $"has {sessionCount} sessions";

        return new SpeedBandCalibration
        {
            IsCalibrated = false,
            SlowSpeedUpperBound = DefaultSlowSpeedUpperBound,
            FastSpeedLowerBound = DefaultFastSpeedLowerBound,
            ObservationCount = observationCount,
            SessionCount = sessionCount,
            Note = Format(
                "Speed bands use the global defaults: slow below {0} px/s, " +
                "medium {0}-{1} px/s, fast from {1} px/s. Not enough of your " +
                "own data to calibrate them yet ({2}; {3}).",
                DefaultSlowSpeedUpperBound,
                DefaultFastSpeedLowerBound,
                observationProgress,
                sessionProgress)
        };
    }

    private static string Format(string template, params object[] values)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            template,
            values);
    }

    /// <summary>
    /// Linear-interpolation quantile (the "type 7" definition used by R and
    /// NumPy's default). The input must be sorted ascending and non-empty.
    /// </summary>
    private static double Quantile(IReadOnlyList<double> sorted, double p)
    {
        var position = (sorted.Count - 1) * p;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);

        if (lower == upper)
        {
            return sorted[lower];
        }

        var fraction = position - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * fraction;
    }
}
