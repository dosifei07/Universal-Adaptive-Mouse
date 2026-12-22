using UAM.GameFeedback;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Session-only game feedback options shared between the Game Feedback page
/// and the transformation coordinator. Values are never saved anywhere: they
/// reset at every launch and after every transformation run.
/// </summary>
public sealed class GameFeedbackCaptureSettings
{
    /// <summary>Session opt-in for the experimental game feedback feature.</summary>
    public bool Enabled { get; set; }

    public string GameId { get; set; } = string.Empty;

    /// <summary>Game process name for per-process capture; empty is system-wide.</summary>
    public string ProcessName { get; set; } = string.Empty;

    public string SourceHint { get; set; } = string.Empty;

    public bool SystemAudioAcknowledged { get; set; }

    public GameFeedbackProfile? SelectedProfile { get; set; }

    /// <summary>Per-run opt-in; unchecked at every launch and after a run.</summary>
    public bool CaptureForRun { get; set; }

    /// <summary>True while the Game Feedback page samples audio for calibration.</summary>
    public bool IsCalibrating { get; set; }

    /// <summary>
    /// What the last foreground detection read (app id or process name), kept
    /// only for this run so the UI can show what was detected.
    /// </summary>
    public string? DetectedApplication { get; set; }

    /// <summary>The game id the last detection suggested, if any.</summary>
    public string? DetectedGameId { get; set; }

    /// <summary>
    /// True after a detection until the user confirms or corrects the guessed
    /// game id and process name for the first calibration session.
    /// </summary>
    public bool IsDetectionPendingConfirmation { get; set; }

    public GameFeedbackAudioRequest BuildRequest(GameFeedbackProfile? profile = null)
    {
        var sourceHint = string.IsNullOrWhiteSpace(SourceHint)
            ? null
            : SourceHint.Trim();

        if (profile is not null)
        {
            var boundary = string.IsNullOrWhiteSpace(profile.Boundary)
                ? ProcessName.Trim()
                : profile.Boundary.Trim();

            return new GameFeedbackAudioRequest
            {
                Kind = profile.AudioSourceKind,
                SourceHint = sourceHint,
                TargetProcessName = profile.AudioSourceKind ==
                    GameFeedbackAudioSourceKind.PerProcess
                    ? boundary
                    : null,
                SystemAudioAcknowledged =
                    SystemAudioAcknowledged || profile.SystemAudioAcknowledged
            };
        }

        var process = ProcessName.Trim();
        var perProcess = process.Length > 0;

        return new GameFeedbackAudioRequest
        {
            Kind = perProcess
                ? GameFeedbackAudioSourceKind.PerProcess
                : GameFeedbackAudioSourceKind.SystemWide,
            SourceHint = sourceHint,
            TargetProcessName = perProcess ? process : null,
            SystemAudioAcknowledged = SystemAudioAcknowledged
        };
    }
}
