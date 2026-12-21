using UAM.Input;

namespace UAM.GameFeedback;

public sealed record GameFeedbackAudioRequest
{
    /// <summary>Per-process capture is preferred; system-wide needs the warning.</summary>
    public GameFeedbackAudioSourceKind Kind { get; init; } =
        GameFeedbackAudioSourceKind.SystemWide;

    /// <summary>Optional device or monitor source name for system-wide capture.</summary>
    public string? SourceHint { get; init; }

    /// <summary>Process image name or process name for per-process capture.</summary>
    public string? TargetProcessName { get; init; }

    /// <summary>
    /// True only when the user accepted that system-wide capture includes
    /// other audio such as voice chat or music.
    /// </summary>
    public bool SystemAudioAcknowledged { get; init; }
}

public sealed record GameFeedbackAudioSourceInfo
{
    public required bool IsAvailable { get; init; }

    public required string Description { get; init; }

    public required GameFeedbackAudioSourceKind Kind { get; init; }

    public string UnavailableReason { get; init; } = string.Empty;
}

/// <summary>
/// One platform audio input, already normalized to 48 kHz mono float frames.
/// Raw samples live only in the small in-memory detector buffer and are never
/// written to disk, logs or crash reports.
/// </summary>
public interface IGameFeedbackAudioSource : IAsyncDisposable
{
    GameFeedbackAudioSourceInfo Info { get; }

    /// <summary>
    /// Starts capture. Each call receives one short mono 48 kHz frame. A
    /// capture failure is reported through <see cref="Failed"/> and never
    /// throws into the transformation.
    /// </summary>
    Task StartAsync(
        Action<ReadOnlyMemory<float>> onFrame,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>The audio source or device changed during capture.</summary>
    event Action? SourceChanged;

    /// <summary>Audio packets were lost or the stream halted briefly.</summary>
    event Action<long>? Gap;

    /// <summary>Capture failed and cannot continue.</summary>
    event Action<string>? Failed;
}

/// <summary>
/// The optional platform module. A disabled implementation keeps the feature
/// removable: it opens no audio source and exposes no capture.
/// </summary>
public interface IGameFeedbackModule
{
    string Platform { get; }

    bool IsSupported { get; }

    GameFeedbackAudioSourceInfo GetSourceInfo(GameFeedbackAudioRequest request);

    IGameFeedbackAudioSource CreateAudioSource(GameFeedbackAudioRequest request);

    /// <summary>
    /// A physical left-button source for calibration, or null when the host
    /// cannot read physical buttons.
    /// </summary>
    IPhysicalTriggerSource? CreateTriggerSource();
}

/// <summary>Replaceable module used when a host has no audio capture.</summary>
public sealed class DisabledGameFeedbackModule : IGameFeedbackModule
{
    private readonly string _reason;

    public DisabledGameFeedbackModule(string platform = "unknown", string? reason = null)
    {
        Platform = platform;
        _reason = string.IsNullOrWhiteSpace(reason)
            ? "Game feedback audio capture is not available in this build."
            : reason;
    }

    public string Platform { get; }

    public bool IsSupported => false;

    public GameFeedbackAudioSourceInfo GetSourceInfo(
        GameFeedbackAudioRequest request) => new()
    {
        IsAvailable = false,
        Description = "Unavailable",
        Kind = request.Kind,
        UnavailableReason = _reason
    };

    public IGameFeedbackAudioSource CreateAudioSource(
        GameFeedbackAudioRequest request) =>
        new DisabledAudioSource(GetSourceInfo(request));

    public IPhysicalTriggerSource? CreateTriggerSource() => null;

    private sealed class DisabledAudioSource : IGameFeedbackAudioSource
    {
        public DisabledAudioSource(GameFeedbackAudioSourceInfo info)
        {
            Info = info;
        }

        public GameFeedbackAudioSourceInfo Info { get; }

        public event Action? SourceChanged
        {
            add { }
            remove { }
        }

        public event Action<long>? Gap
        {
            add { }
            remove { }
        }

        public event Action<string>? Failed
        {
            add { }
            remove { }
        }

        public Task StartAsync(
            Action<ReadOnlyMemory<float>> onFrame,
            CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException(Info.UnavailableReason));

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
