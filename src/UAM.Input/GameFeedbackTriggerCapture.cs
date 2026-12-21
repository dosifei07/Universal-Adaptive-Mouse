namespace UAM.Input;

/// <summary>
/// Optional receiver for physical trigger pulls and session state for the
/// experimental game feedback capture. It is passed only when the user opted
/// in for that run; with no receiver the session does no trigger work. A
/// receiver must never block, throw or change the transformed input.
/// </summary>
public interface IGameFeedbackTriggerObserver
{
    /// <summary>The boundary match state changed.</summary>
    void SetBoundaryMatched(bool matched);

    /// <summary>Panic bypass started or ended.</summary>
    void SetBypass(bool bypassed);

    /// <summary>A physical left-button press was observed.</summary>
    void RecordPhysicalTriggerPress();

    /// <summary>The physical left button was released.</summary>
    void RecordPhysicalTriggerRelease();
}
