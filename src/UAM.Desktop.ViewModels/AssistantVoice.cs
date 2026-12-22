namespace UAM.Desktop.ViewModels;

/// <summary>Result of a local voice bank readiness check.</summary>
public sealed record AssistantVoiceStatus(
    bool IsReady,
    string Summary,
    string Detail);

/// <summary>Result of one attempt to play a line.</summary>
public sealed record AssistantVoiceResult(bool Spoken, string Message);

/// <summary>
/// Local playback for the optional assistant. The desktop plays the matching
/// WAV file from the pre-recorded voice bank with a local audio player; tests
/// supply a fake. Nothing here runs a model, uses the network or changes input.
/// </summary>
public interface IAssistantVoiceService : IDisposable
{
    AssistantVoiceStatus CheckStatus(string voiceFolder);

    Task<AssistantVoiceResult> PlayLineAsync(
        string lineId,
        string voiceFolder,
        CancellationToken cancellationToken = default,
        AssistantVoiceStatus? validatedStatus = null);

    void Stop();
}
