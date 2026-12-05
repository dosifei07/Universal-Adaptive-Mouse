namespace UAM.Input;

public sealed record InputModeConfiguration
{
    public required InputOperatingMode Mode { get; init; }

    /// <summary>
    /// Required for <see cref="InputOperatingMode.InputTransformation"/>: the
    /// user must switch transformation on explicitly. It is ignored by the
    /// passive and calibration modes.
    /// </summary>
    public bool UserActivatedTransformation { get; init; }

    /// <summary>
    /// Required for transformation: the named applications or exercises the
    /// transformation may run in. Empty means no boundary and no permission.
    /// </summary>
    public string? ApplicationBoundary { get; init; }

    /// <summary>
    /// True only when a platform adapter that can apply the transformation was
    /// loaded. This build ships none.
    /// </summary>
    public bool HasTransformationAdapter { get; init; }
}

public enum InputModeDecision
{
    Allowed,
    TransformationRequiresExplicitActivation,
    TransformationRequiresApplicationBoundary,
    TransformationRequiresAdapter
}

public sealed record InputModeEvaluation
{
    public required InputModeDecision Decision { get; init; }

    /// <summary>True only when the mode may modify movement.</summary>
    public required bool ModifiesInput { get; init; }

    public required string Detail { get; init; }

    public bool IsAllowed => Decision == InputModeDecision.Allowed;
}

/// <summary>
/// Enforces the three-mode contract. Passive monitoring and controlled
/// calibration never modify input. Transformation is refused unless the user
/// activated it, named an application boundary, and a platform adapter exists;
/// there is no automatic or silent path to modification.
/// </summary>
public static class InputModePolicy
{
    public static InputModeEvaluation Evaluate(InputModeConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.Mode is InputOperatingMode.PassiveMonitoring or
            InputOperatingMode.ControlledCalibration)
        {
            return new InputModeEvaluation
            {
                Decision = InputModeDecision.Allowed,
                ModifiesInput = false,
                Detail = configuration.Mode ==
                         InputOperatingMode.PassiveMonitoring
                    ? "Passive monitoring records normalized observations and " +
                      "never alters mouse behavior."
                    : "Controlled calibration records normalized observations " +
                      "and compares them with the UAM Lab target; it never " +
                      "alters mouse behavior."
            };
        }

        if (!configuration.UserActivatedTransformation)
        {
            return Refuse(
                InputModeDecision.TransformationRequiresExplicitActivation,
                "Input transformation is off until the user activates it " +
                "explicitly. UAM never enables it automatically.");
        }

        if (string.IsNullOrWhiteSpace(configuration.ApplicationBoundary))
        {
            return Refuse(
                InputModeDecision.TransformationRequiresApplicationBoundary,
                "Input transformation needs an explicit application boundary. " +
                "A transformation that applies everywhere is not permitted.");
        }

        if (!configuration.HasTransformationAdapter)
        {
            return Refuse(
                InputModeDecision.TransformationRequiresAdapter,
                "No transformation adapter is loaded in this build, so no " +
                "movement can be modified.");
        }

        return new InputModeEvaluation
        {
            Decision = InputModeDecision.Allowed,
            ModifiesInput = true,
            Detail =
                $"Transformation is limited to '{configuration.ApplicationBoundary}' " +
                "and was explicitly activated by the user."
        };
    }

    private static InputModeEvaluation Refuse(
        InputModeDecision decision,
        string detail)
    {
        return new InputModeEvaluation
        {
            Decision = decision,
            ModifiesInput = false,
            Detail = detail
        };
    }
}

/// <summary>Thrown when a requested input mode is not permitted.</summary>
public sealed class InputModeRefusedException : InvalidOperationException
{
    public InputModeRefusedException(InputModeEvaluation evaluation)
        : base(evaluation.Detail)
    {
        Evaluation = evaluation;
    }

    public InputModeEvaluation Evaluation { get; }
}
