using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Which check decided whether a gain set may be used. The refusal names the
/// failing check so the session panel can say what is missing.
/// </summary>
public enum StudyGainCheck
{
    Passed,

    /// <summary>No stored gain set is loaded for this mode.</summary>
    NoGainSet,

    /// <summary>
    /// No registration marker, or a gain set that does not record one, so
    /// there is no post-registration boundary to trust (protocol 13.1).
    /// </summary>
    NoRegistrationMarker,

    /// <summary>The marker on disk is not the one the gains were frozen under.</summary>
    RegistrationMarkerMismatch,

    /// <summary>Pilot rehearsal is no longer reachable because a marker exists.</summary>
    PilotNotAllowed
}

/// <summary>The outcome of the check, with the message the panel shows.</summary>
public sealed record StudyGainDecision
{
    public required StudyGainCheck Check { get; init; }

    public required string Message { get; init; }

    public LabGainSet? Gains { get; init; }

    public bool IsPilot { get; init; }

    /// <summary>
    /// The marker the gains were verified against. Always null for pilot
    /// gains, which never satisfy the study hash check.
    /// </summary>
    public string? RegistrationFileHash { get; init; }

    public bool IsAllowed => Check == StudyGainCheck.Passed;

    /// <summary>Panel text: the refusal, or which gains the session will use.</summary>
    public string Label
    {
        get
        {
            if (!IsAllowed)
            {
                return Message;
            }

            return IsPilot
                ? $"pilot gains {Short(Gains!.ComputeHash())} " +
                  $"({PilotLabGains.UnfrozenLabel})"
                : $"frozen gains {Short(Gains!.ComputeHash())}";
        }
    }

    internal static string Short(string hash)
    {
        return hash.Length >= 8 ? hash[..8] : hash;
    }
}

/// <summary>
/// Protocol sections 13.1, 14.8 and 16.1: an experimental session starts only
/// with the freezer's stored output and only while the registration marker hash
/// recorded in that output still matches the marker on disk. Pilot rehearsal is
/// a separate path that exists only before a marker does, and its gains carry no
/// marker hash.
/// </summary>
public static class StudyGainGate
{
    public static StudyGainDecision ForStudy(
        FrozenLabGains? frozen,
        StudyRegistration? marker)
    {
        if (frozen is null)
        {
            return Refuse(
                StudyGainCheck.NoGainSet,
                $"No frozen gain set is loaded from " +
                $"'{LabGainFiles.FrozenRelativePath}', so an experimental " +
                "session cannot start. Freeze the calibration gains after " +
                "registration.");
        }

        var recorded = frozen.Inputs.RegistrationFileHash;

        if (string.IsNullOrWhiteSpace(recorded))
        {
            return Refuse(
                StudyGainCheck.NoRegistrationMarker,
                "No registration marker hash: this gain set does not record " +
                "the registration marker it was computed under, so it is not " +
                "study output. Only LabGainFreezer.Freeze writes study gains.");
        }

        if (marker is null)
        {
            return Refuse(
                StudyGainCheck.NoRegistrationMarker,
                $"No registration marker: " +
                $"'{StudyRegistrationFile.DefaultRelativePath}' was not " +
                "found, so an experimental session cannot start. Pilot mode " +
                "rehearses without it.");
        }

        if (!string.Equals(
                recorded,
                marker.FileHash,
                StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(
                StudyGainCheck.RegistrationMarkerMismatch,
                $"Registration marker hash mismatch: the frozen gain set was " +
                $"computed under marker {StudyGainDecision.Short(recorded)} " +
                $"but the marker on disk is " +
                $"{StudyGainDecision.Short(marker.FileHash)}. Re-freeze the " +
                "gains; post-registration changes go through the amendment " +
                "log.");
        }

        return new StudyGainDecision
        {
            Check = StudyGainCheck.Passed,
            Message = string.Empty,
            Gains = frozen.Gains,
            RegistrationFileHash = marker.FileHash
        };
    }

    /// <summary>
    /// Pilot rehearsal. It is refused outright once a registration marker
    /// exists, so a registered study can only take the hash check, and the
    /// pilot gains it returns never carry a marker hash.
    /// </summary>
    public static StudyGainDecision ForPilot(
        PilotLabGains? pilot,
        StudyRegistration? marker)
    {
        if (marker is not null)
        {
            return Refuse(
                StudyGainCheck.PilotNotAllowed,
                $"Pilot mode is unavailable: a registration marker exists at " +
                $"'{marker.SourcePath}', so experimental sessions go through " +
                "the frozen gain check only.");
        }

        if (pilot is null)
        {
            return Refuse(
                StudyGainCheck.NoGainSet,
                $"No pilot gain set is loaded from " +
                $"'{LabGainFiles.PilotRelativePath}', so pilot mode cannot " +
                "start. Freeze pilot gains from calibration data with " +
                "LabGainFreezer.FreezePilot.");
        }

        return new StudyGainDecision
        {
            Check = StudyGainCheck.Passed,
            Message = string.Empty,
            Gains = pilot.Gains,
            IsPilot = true
        };
    }

    private static StudyGainDecision Refuse(
        StudyGainCheck check,
        string message)
    {
        return new StudyGainDecision
        {
            Check = check,
            Message = message
        };
    }
}
