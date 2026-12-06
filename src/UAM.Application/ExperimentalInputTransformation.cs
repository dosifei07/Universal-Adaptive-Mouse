using UAM.Input;

namespace UAM.Application;

/// <summary>
/// The only path from Experimental Mode to a real input transformation. It
/// combines the user's experimental opt-in with <see cref="InputModePolicy"/>
/// and the platform adapter, so no caller can enable transformation by passing
/// a flag: experimental mode must be on, the user must have activated the
/// request, a named application boundary is required, and the adapter must
/// report that it can transform on this host.
/// </summary>
public sealed class ExperimentalInputTransformationService
{
    private readonly IExperimentalModeService _experimentalMode;
    private readonly IInputTransformationAdapter _adapter;

    public ExperimentalInputTransformationService(
        IExperimentalModeService experimentalMode,
        IInputTransformationAdapter adapter)
    {
        _experimentalMode = experimentalMode
            ?? throw new ArgumentNullException(nameof(experimentalMode));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    }

    /// <summary>What the platform adapter can do, for display and diagnostics.</summary>
    public InputTransformationStatus AdapterStatus => _adapter.Status;

    public bool IsExperimentalModeEnabled => _experimentalMode.Current.Enabled;

    /// <summary>
    /// Evaluates a request without changing anything. Refusals carry the
    /// reason, so the UI and CLI can state why transformation is unavailable.
    /// </summary>
    public InputModeEvaluation Evaluate(InputTransformationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        if (!_experimentalMode.Current.Enabled)
        {
            return new InputModeEvaluation
            {
                Decision = InputModeDecision
                    .TransformationRequiresExplicitActivation,
                ModifiesInput = false,
                Detail =
                    "Input transformation is part of Experimental Mode. Enable " +
                    "Experimental Mode in Settings before starting a session."
            };
        }

        return InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            UserActivatedTransformation = request.UserActivated,
            ApplicationBoundary = request.ApplicationBoundary,
            HasTransformationAdapter = _adapter.Status.IsAvailable
        });
    }

    /// <summary>
    /// Starts a transformation session. Throws
    /// <see cref="InputModeRefusedException"/> when the policy refuses and
    /// <see cref="InputTransformationUnavailableException"/> when the platform
    /// cannot transform.
    /// </summary>
    public async Task<IInputTransformationSession> StartAsync(
        InputTransformationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var evaluation = Evaluate(request);

        if (!evaluation.IsAllowed)
        {
            throw new InputModeRefusedException(evaluation);
        }

        return await _adapter
            .StartAsync(request, cancellationToken)
            .ConfigureAwait(false);
    }
}
