using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace UAM.Core.Models;

/// <summary>Well-known study identifiers recorded on study data.</summary>
public static class StudyIds
{
    /// <summary>The v0.4 directional and velocity sensitivity study.</summary>
    public const string UamV04 = "uam-v0.4";
}

/// <summary>
/// Stable session-level exclusion tags. A tag marks data for exclusion without
/// deleting it, so the report can show results with and without exclusions.
/// </summary>
public static class StudyExclusionReasons
{
    /// <summary>
    /// The OS pointer could not be captured and recentred inside the Lab
    /// canvas, for example on Wayland. The samples may be incomplete.
    /// </summary>
    public const string PointerConfinementUnavailable =
        "pointer-confinement-unavailable";

    /// <summary>The operator stopped the session before it followed the protocol.</summary>
    public const string OperatorInterrupted = "operator-interrupted";

    /// <summary>The mouse, sensor or connection failed during the session.</summary>
    public const string HardwareFault = "hardware-fault";

    /// <summary>The participant withdrew or asked to stop.</summary>
    public const string ParticipantWithdrew = "participant-withdrew";

    /// <summary>
    /// An input transformation was running at some point during the session, so
    /// the captured movement may have been scaled by the hook. The rows are kept
    /// and tagged; the session is not trusted as a physical-movement sample.
    /// </summary>
    public const string InputTransformationActive =
        "input-transformation-active";

    /// <summary>Every reason the audited exclusion command accepts.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        PointerConfinementUnavailable,
        OperatorInterrupted,
        HardwareFault,
        ParticipantWithdrew,
        InputTransformationActive
    ];

    public static bool IsDefined(string? reason)
    {
        return reason is not null && All.Contains(reason, StringComparer.Ordinal);
    }
}

/// <summary>
/// The conditions used by the v0.4 within-subject protocol. A is the original
/// sensitivity, B is directional only, C is speed only, D combines both, and N
/// is the sign-reversed negative control. A return to baseline is represented
/// by <see cref="TrainingObservation.IsReturnToBaseline"/> rather than by a
/// separate condition code.
/// </summary>
public enum StudyCondition
{
    A,
    B,
    C,
    D,
    N
}

/// <summary>Where an observation sits in the study schedule.</summary>
public enum StudyPhase
{
    InstrumentCheck,
    Calibration,
    Experimental
}

public static class StudyConditions
{
    /// <summary>Legacy documents are treated as baseline calibration data.</summary>
    public const StudyCondition Default = StudyCondition.A;

    public const StudyPhase DefaultPhase = StudyPhase.Calibration;

    public static bool IsAdjusted(StudyCondition condition)
    {
        return condition is StudyCondition.B
            or StudyCondition.C
            or StudyCondition.D
            or StudyCondition.N;
    }

    /// <summary>
    /// The only observations allowed to influence a PlayerModel or a
    /// recommendation: baseline condition during the calibration phase.
    /// </summary>
    public static bool IsModelFittingObservation(TrainingObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        return observation.Condition == StudyCondition.A
            && observation.StudyPhase == StudyPhase.Calibration;
    }

    public static string Label(
        StudyCondition condition,
        bool isReturnToBaseline)
    {
        return isReturnToBaseline
            ? $"{condition}'"
            : condition.ToString();
    }
}

/// <summary>
/// The frozen gains used for one block. This is a Lab-scoped value; it is not a
/// <see cref="GameProfile"/> and has no export or approval path.
/// </summary>
public sealed record LabGainSet
{
    public double GlobalGain { get; init; } = 1.0;

    public IReadOnlyDictionary<int, double> DirectionalGains { get; init; } =
        new Dictionary<int, double>();

    public IReadOnlyDictionary<SpeedBand, double> SpeedGains { get; init; } =
        new Dictionary<SpeedBand, double>();

    public static LabGainSet Neutral() => new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, _ => 1.0),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, _ => 1.0)
    };

    public static LabGainSet Uniform(double gain) => new()
    {
        GlobalGain = gain,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, _ => 1.0),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, _ => 1.0)
    };

    /// <summary>
    /// True when every recorded gain is exactly the neutral 1.0. Baseline
    /// calibration blocks must satisfy this; an adjusted value there would
    /// mean the model was fitted from data the participant did not produce
    /// under their original sensitivity.
    /// </summary>
    public bool IsNeutral()
    {
        return GlobalGain == 1.0
            && DirectionalGains.Values.All(x => x == 1.0)
            && SpeedGains.Values.All(x => x == 1.0);
    }

    /// <summary>
    /// Reverses the sign of every gain deviation from neutral while preserving
    /// its magnitude. This is condition N.
    /// </summary>
    public LabGainSet AsNegativeControl()
    {
        static double Invert(double gain) => 2.0 - gain;

        return new LabGainSet
        {
            GlobalGain = Invert(GlobalGain),
            DirectionalGains = DirectionalGains.ToDictionary(
                x => x.Key,
                x => Invert(x.Value)),
            SpeedGains = SpeedGains.ToDictionary(
                x => x.Key,
                x => Invert(x.Value))
        };
    }

    /// <summary>
    /// Stable SHA-256 over the sorted gain values. Dictionary insertion order
    /// and JSON formatting cannot change the hash.
    /// </summary>
    public string ComputeHash()
    {
        var builder = new StringBuilder();
        builder.Append("global=");
        builder.Append(GlobalGain.ToString("R", CultureInfo.InvariantCulture));

        foreach (var pair in DirectionalGains.OrderBy(x => x.Key))
        {
            builder.Append(";d");
            builder.Append(pair.Key.ToString(CultureInfo.InvariantCulture));
            builder.Append('=');
            builder.Append(pair.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        foreach (var pair in SpeedGains.OrderBy(x => x.Key))
        {
            builder.Append(";s");
            builder.Append(pair.Key);
            builder.Append('=');
            builder.Append(pair.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexStringLower(bytes);
    }
}

/// <summary>
/// The observed OS pointer-acceleration state. Unknown is recorded explicitly
/// rather than assumed off; only Enabled excludes a session.
/// </summary>
public enum PointerAccelerationState
{
    Unknown,
    Disabled,
    Enabled
}

/// <summary>
/// How Lab pointer deltas were obtained. Protocol section 5 records
/// ui-pointer-position: positions delivered by the UI toolkit, not raw device
/// counts.
/// </summary>
public static class InputSources
{
    public const string UiPointerPosition = "ui-pointer-position";
}

/// <summary>
/// The participant's recorded confirmation that OS pointer acceleration is
/// off, required when the probe cannot determine the state. The wording and
/// time are stored so the exception to the session exclusion is auditable.
/// </summary>
public sealed record AccelerationAttestation
{
    public required string Wording { get; init; }

    public required DateTime AttestedAtUtc { get; init; }

    public string? ParticipantId { get; init; }
}

/// <summary>Per-session hardware metadata required by protocol section 5.</summary>
public sealed record HardwareMetadata
{
    public string? MouseModel { get; init; }

    public double? Dpi { get; init; }

    public double? PollingRateHz { get; init; }

    public string? SensorType { get; init; }

    public string? Surface { get; init; }

    public string? MousePad { get; init; }

    public string? OperatingSystem { get; init; }

    public string? OperatingSystemVersion { get; init; }

    public string? ApplicationVersion { get; init; }

    public string? CommitHash { get; init; }

    /// <summary>Must be false. Sessions with acceleration enabled are excluded.</summary>
    public bool PointerAccelerationEnabled { get; init; }

    /// <summary>The state reported by the platform probe, recorded per session.</summary>
    public PointerAccelerationState? PointerAcceleration { get; init; }

    /// <summary>Required when <see cref="PointerAcceleration"/> is Unknown.</summary>
    public AccelerationAttestation? AccelerationAttestation { get; init; }

    /// <summary>The recorded input stream (protocol section 5).</summary>
    public string InputSource { get; init; } = InputSources.UiPointerPosition;

    public string? Handedness { get; init; }

    public string? GripStyle { get; init; }
}

/// <summary>Per-session display metadata required by protocol section 5.</summary>
public sealed record DisplayMetadata
{
    public int? ResolutionWidth { get; init; }

    public int? ResolutionHeight { get; init; }

    public double? RefreshRateHz { get; init; }

    public double? CanvasWidthPixels { get; init; }

    public double? CanvasHeightPixels { get; init; }
}
