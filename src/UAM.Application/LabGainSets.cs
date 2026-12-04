using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Builds the Lab-scoped gain sets for the v0.4 conditions from the frozen
/// calibration gains. These values never leave UAM Lab and are never written
/// into an exportable <see cref="GameProfile"/>.
/// </summary>
public static class LabGainSets
{
    /// <summary>
    /// A and A' are the original sensitivity. B applies only the directional
    /// gains, C only the speed gains, D both, and N the sign-reversed D gains.
    /// </summary>
    public static LabGainSet ForCondition(
        StudyCondition condition,
        LabGainSet? calibrationGains)
    {
        if (!StudyConditions.IsAdjusted(condition))
        {
            return LabGainSet.Neutral();
        }

        if (calibrationGains is null)
        {
            throw new ArgumentNullException(
                nameof(calibrationGains),
                "Adjusted conditions require the frozen calibration gains.");
        }

        var neutral = LabGainSet.Neutral();

        var useDirectional = condition is StudyCondition.B
            or StudyCondition.D
            or StudyCondition.N;

        var useSpeed = condition is StudyCondition.C
            or StudyCondition.D
            or StudyCondition.N;

        var gains = new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = useDirectional
                ? new Dictionary<int, double>(calibrationGains.DirectionalGains)
                : new Dictionary<int, double>(neutral.DirectionalGains),
            SpeedGains = useSpeed
                ? new Dictionary<SpeedBand, double>(calibrationGains.SpeedGains)
                : new Dictionary<SpeedBand, double>(neutral.SpeedGains)
        };

        return condition == StudyCondition.N
            ? gains.AsNegativeControl()
            : gains;
    }
}
