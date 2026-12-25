using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;

namespace UAM.Desktop.ViewModels;

/// <summary>One stored training session in the history table.</summary>
public sealed class SessionRowViewModel
{
    public SessionRowViewModel(
        TrainingSessionSummary session,
        double? errorChangeRatio = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        Session = session;
        Duration = session.LastObservationUtc - session.FirstObservationUtc;
        ErrorChangeRatio = errorChangeRatio;
    }

    public TrainingSessionSummary Session { get; }

    public string SessionId => Session.SessionId;

    public string GameId => Session.GameId;

    public string ScenarioId => Session.ScenarioId;

    public DateTime StartedUtc => Session.FirstObservationUtc;

    public DateTime EndedUtc => Session.LastObservationUtc;

    public TimeSpan Duration { get; }

    public string StartedText => UamFormat.Date(Session.FirstObservationUtc);

    // A session with one timestamp has no measurable duration. Show a dash
    // instead of a value that looks like measured time.
    public string DurationText => Duration <= TimeSpan.Zero
        ? "—"
        : UamFormat.Duration(Duration);

    public int ObservationCount => Session.ObservationCount;

    public string ObservationCountText => UamFormat.Count(Session.ObservationCount);

    public int ExcludedObservationCount => Session.ExcludedObservationCount;

    public bool IsExcluded => Session.IsExcluded;

    /// <summary>
    /// Change of the mean absolute error against the session before it. Null
    /// when the session is the first one or has no scored trial.
    /// </summary>
    public double? ErrorChangeRatio { get; }

    public bool HasErrorChangeRatio => ErrorChangeRatio is not null;

    public string ErrorChangeText => ErrorChangeRatio is { } ratio
        ? UamFormat.Delta(ratio)
        : "—";

    public string ExclusionStatusText => Session.IsExcluded
        ? "Excluded"
        : Session.HasExclusions
            ? $"Partly excluded ({Session.ExcludedObservationCount})"
            : "Included";
}
