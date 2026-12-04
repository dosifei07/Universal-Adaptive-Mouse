using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Presentation guard for participant-facing Lab screens. During the
/// experimental phase the participant must not see condition labels, gain
/// values or recommendations; only neutral progress information is shown.
/// </summary>
public static class LabParticipantDisplay
{
    public static bool CanShowCondition(StudyPhase phase)
    {
        return phase != StudyPhase.Experimental;
    }

    public static bool CanShowGains(StudyPhase phase)
    {
        return phase != StudyPhase.Experimental;
    }

    public static bool CanShowRecommendation(StudyPhase phase)
    {
        return phase != StudyPhase.Experimental;
    }

    /// <summary>
    /// A safe status string for the participant. It never mentions a condition
    /// code or a gain value.
    /// </summary>
    public static string StatusText(StudyPhase phase, int completed, int total)
    {
        if (total <= 0)
        {
            return "Not started";
        }

        var bounded = Math.Clamp(completed, 0, total);

        return phase == StudyPhase.Experimental
            ? $"{bounded} / {total} trials"
            : $"{bounded} / {total} trials";
    }
}
