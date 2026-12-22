namespace UAM.Input;

/// <summary>
/// A platform-specific source of physical mouse samples. Implementations live
/// outside this assembly; the core input layer never calls an OS hook itself.
/// </summary>
public interface IMouseInputSource
{
    IAsyncEnumerable<PhysicalMouseSample> ReadAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A deterministic in-memory source used by UAM Lab calibration and tests.
/// </summary>
public sealed class InMemoryMouseInputSource : IMouseInputSource
{
    private readonly IReadOnlyList<PhysicalMouseSample> _samples;

    public InMemoryMouseInputSource(IEnumerable<PhysicalMouseSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        _samples = samples.ToList();
    }

    public async IAsyncEnumerable<PhysicalMouseSample> ReadAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken = default)
    {
        foreach (var sample in _samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return sample;
            await Task.Yield();
        }
    }
}

/// <summary>
/// Optional transformation stage. In this build there is no OS adapter; the
/// interface exists so a future, explicitly activated adapter can be tested
/// against the same boundary without changing the input layer's contract.
/// </summary>
public interface IInputTransformer
{
    NormalizedInputSample Transform(NormalizedInputSample sample);
}

public sealed record InputSessionOptions
{
    public required InputModeConfiguration Mode { get; init; }

    public InputNormalizationOptions Normalization { get; init; } = new();

    /// <summary>
    /// When true, telemetry is sent to the sink after the last sample. It is
    /// on by default because passive monitoring exists to record telemetry.
    /// </summary>
    public bool EmitTelemetry { get; init; } = true;
}

public sealed record InputSessionResult
{
    public required InputModeEvaluation Mode { get; init; }

    public required IReadOnlyList<NormalizedInputSample> Observations { get; init; }

    public InputTelemetrySnapshot? Telemetry { get; init; }

    /// <summary>
    /// True only when a transformation adapter actually ran. It is false in
    /// passive and calibration modes even if a transformer was supplied.
    /// </summary>
    public bool TransformationApplied { get; init; }
}

/// <summary>
/// Reads a physical source, normalizes each sample, records telemetry and
/// forwards normalized observations to a sink. This is the only place the
/// input layer composes its pieces, and it never references the adaptive
/// engine, a data store, or a UI.
/// </summary>
public sealed class InputSessionRunner
{
    public async Task<InputSessionResult> RunAsync(
        IMouseInputSource source,
        IInputObservationSink sink,
        InputSessionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(options);

        var evaluation = InputModePolicy.Evaluate(options.Mode);

        if (!evaluation.IsAllowed)
        {
            throw new InputModeRefusedException(evaluation);
        }

        var normalizer = new InputNormalizer(options.Normalization);
        var observations = new List<NormalizedInputSample>();

        await foreach (var raw in source.ReadAsync(cancellationToken))
        {
            var normalized = normalizer.Normalize(raw, options.Mode.Mode);
            observations.Add(normalized);
            await sink.OnObservationAsync(normalized, cancellationToken);
        }

        InputTelemetrySnapshot? telemetry = null;

        if (options.EmitTelemetry)
        {
            telemetry = InputTelemetryProcessor.Summarize(
                observations,
                options.Mode.Mode);
            await sink.OnTelemetryAsync(telemetry, cancellationToken);
        }

        return new InputSessionResult
        {
            Mode = evaluation,
            Observations = observations,
            Telemetry = telemetry,
            TransformationApplied = false
        };
    }

    /// <summary>
    /// Runs a passive monitoring session until the source ends or the
    /// cancellation token is cancelled. It never transforms anything: every
    /// normalized sample is marked with PassiveMonitoring mode and forwarded
    /// to the sink unchanged. Stopping is the normal end of a monitoring
    /// session, so the aggregate telemetry is still summarized and returned
    /// after cancellation instead of throwing it away.
    /// </summary>
    public async Task<InputTelemetrySnapshot> RunPassiveAsync(
        IMouseInputSource source,
        IInputObservationSink sink,
        InputSessionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(options);

        if (options.Mode.Mode != InputOperatingMode.PassiveMonitoring)
        {
            throw new ArgumentException(
                "RunPassiveAsync only accepts the PassiveMonitoring mode.",
                nameof(options));
        }

        var evaluation = InputModePolicy.Evaluate(options.Mode);

        if (!evaluation.IsAllowed)
        {
            throw new InputModeRefusedException(evaluation);
        }

        var normalizer = new InputNormalizer(options.Normalization);
        var accumulator = new InputTelemetryProcessor.Accumulator(
            InputOperatingMode.PassiveMonitoring);

        try
        {
            await foreach (var raw in source.ReadAsync(cancellationToken))
            {
                var normalized = normalizer.Normalize(
                    raw,
                    InputOperatingMode.PassiveMonitoring);
                accumulator.Add(normalized);
                await sink.OnObservationAsync(normalized, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The user stopped monitoring; summarize what was recorded.
        }

        var telemetry = accumulator.Build();

        if (options.EmitTelemetry)
        {
            await sink.OnTelemetryAsync(telemetry, CancellationToken.None);
        }

        return telemetry;
    }

    /// <summary>
    /// Runs an explicitly activated transformation. A caller must supply both
    /// the policy configuration and a transformer; the method refuses every
    /// mode that is not a permitted transformation. It returns the proposed
    /// transformed observations but does not send them to an OS, because no
    /// adapter ships in this build.
    /// </summary>
    public async Task<InputSessionResult> RunTransformationAsync(
        IMouseInputSource source,
        IInputTransformer transformer,
        InputSessionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(transformer);
        ArgumentNullException.ThrowIfNull(options);

        if (options.Mode.Mode != InputOperatingMode.InputTransformation)
        {
            throw new ArgumentException(
                "RunTransformationAsync only accepts the InputTransformation " +
                "mode.",
                nameof(options));
        }

        var evaluation = InputModePolicy.Evaluate(options.Mode);

        if (!evaluation.IsAllowed)
        {
            throw new InputModeRefusedException(evaluation);
        }

        var normalizer = new InputNormalizer(options.Normalization);
        var observations = new List<NormalizedInputSample>();

        await foreach (var raw in source.ReadAsync(cancellationToken))
        {
            var normalized = normalizer.Normalize(
                raw,
                InputOperatingMode.InputTransformation);
            var transformed = transformer.Transform(normalized);
            var changed =
                transformed.DeltaXPixels != normalized.DeltaXPixels ||
                transformed.DeltaYPixels != normalized.DeltaYPixels;

            observations.Add(transformed with { WasTransformed = changed });
        }

        return new InputSessionResult
        {
            Mode = evaluation,
            Observations = observations,
            TransformationApplied = true
        };
    }
}
