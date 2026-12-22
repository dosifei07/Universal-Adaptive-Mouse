using System.Globalization;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Item 4: owns one passive monitoring session. It reads a platform's
/// read-only <see cref="IMouseInputSource"/> through the shared
/// <see cref="InputSessionRunner"/> in PassiveMonitoring mode, counts samples
/// and keeps the final aggregate telemetry. It never creates a transformation,
/// never asks for Experimental Mode and never writes observations to disk:
/// passive monitoring records movement telemetry without altering input.
/// </summary>
public sealed class PassiveMonitoringCoordinator
{
    private readonly IPassiveMouseSourceFactory? _factory;
    private CancellationTokenSource? _cancellation;
    private Task? _runTask;
    private long _runId;
    private long _sampleCount;
    private InputTelemetrySnapshot? _lastTelemetry;
    private volatile bool _isMonitoring;
    private string? _lastError;

    public PassiveMonitoringCoordinator(IPassiveMouseSourceFactory? factory = null)
    {
        _factory = factory;
    }

    public bool IsConfigured => _factory is not null;

    public bool IsAvailable => _factory?.Status.IsAvailable == true;

    public string Platform => _factory?.Status.Platform ?? "none";

    public string PlatformDetail =>
        _factory?.Status.Detail
        ?? "Passive monitoring is not configured in this build.";

    public bool IsMonitoring => _isMonitoring;

    public long SampleCount => Interlocked.Read(ref _sampleCount);

    public InputTelemetrySnapshot? LastTelemetry => _lastTelemetry;

    public string? LastError => _lastError;

    public string SampleCountText =>
        $"{SampleCount.ToString("N0", CultureInfo.InvariantCulture)} movement sample(s) recorded";

    public string TelemetryText
    {
        get
        {
            if (_lastTelemetry is not { } telemetry || telemetry.SampleCount == 0)
            {
                return "No passive session has finished yet.";
            }

            return
                $"Last passive session: {telemetry.SampleCount:N0} sample(s) over " +
                $"{telemetry.DurationSeconds:0.0} s, " +
                $"path {telemetry.TotalPathPixels:N0} px, " +
                $"mean {telemetry.MeanSpeedPixelsPerSecond:N0} px/s, " +
                $"peak {telemetry.PeakSpeedPixelsPerSecond:N0} px/s, " +
                $"smoothness {telemetry.Smoothness:0.00}.";
        }
    }

    /// <summary>
    /// Starts reading the platform source. Returns false with
    /// <see cref="LastError"/> set when the host has no source or the source
    /// could not start. The read loop runs on a background task until
    /// <see cref="StopAsync"/> is called.
    /// </summary>
    public Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_isMonitoring)
        {
            return Task.FromResult(true);
        }

        if (_factory is null || !_factory.Status.IsAvailable)
        {
            _lastError = PlatformDetail;
            return Task.FromResult(false);
        }

        if (_runTask is { IsCompleted: false })
        {
            _lastError =
                "The previous passive monitoring session is still stopping; " +
                "try again once it has finished.";
            return Task.FromResult(false);
        }

        IMouseInputSource source;

        try
        {
            source = _factory.Create();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NotSupportedException or
            IOException or UnauthorizedAccessException)
        {
            _lastError = exception.Message;
            return Task.FromResult(false);
        }

        _sampleCount = 0;
        _lastTelemetry = null;
        _lastError = null;
        _isMonitoring = true;

        var runId = Interlocked.Increment(ref _runId);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = linked;
        var token = linked.Token;
        var sink = new PassiveSink(
            () =>
            {
                if (Interlocked.Read(ref _runId) == runId)
                {
                    Interlocked.Increment(ref _sampleCount);
                }
            },
            telemetry =>
            {
                if (Interlocked.Read(ref _runId) == runId)
                {
                    _lastTelemetry = telemetry;
                }
            });

        var task = Task.Run(async () =>
        {
            try
            {
                var runner = new InputSessionRunner();
                var options = new InputSessionOptions
                {
                    Mode = new InputModeConfiguration
                    {
                        Mode = InputOperatingMode.PassiveMonitoring
                    },
                    EmitTelemetry = true
                };

                var telemetry = await runner
                    .RunPassiveAsync(source, sink, options, token)
                    .ConfigureAwait(false);

                if (Interlocked.Read(ref _runId) == runId)
                {
                    _lastTelemetry = telemetry;
                }
            }
            catch (OperationCanceledException)
            {
                // A user stop is the normal end of a passive session.
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or NotSupportedException or
                IOException or UnauthorizedAccessException)
            {
                if (Interlocked.Read(ref _runId) == runId)
                {
                    _lastError = exception.Message;
                }
            }
            finally
            {
                if (source is IAsyncDisposable disposable)
                {
                    try
                    {
                        await disposable.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception exception) when (
                        exception is InvalidOperationException or
                        NotSupportedException or IOException or
                        UnauthorizedAccessException)
                    {
                    }
                }

                // The run owns its token source: a timed-out stop returns to
                // the UI while the source is still winding down, so disposing
                // here avoids pulling the token source out from under it.
                linked.Dispose();

                if (Interlocked.Read(ref _runId) == runId)
                {
                    _cancellation = null;
                    _runTask = null;
                    _isMonitoring = false;
                }
            }
        });

        _runTask = task;
        return Task.FromResult(true);
    }

    /// <summary>
    /// Stops monitoring and waits briefly for the platform hook or reader to
    /// be released. Safe to call when nothing is running.
    /// </summary>
    public async Task StopAsync()
    {
        var cancellation = _cancellation;
        var task = _runTask;

        if (cancellation is null)
        {
            _isMonitoring = false;
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The source ended on its own just before StopAsync ran.
            _isMonitoring = false;
            return;
        }

        if (task is not null)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The source is still winding down in the background; the UI
                // must stay responsive and the hook is released in its finally.
                // Leave the run state in place (and the token source alive)
                // until that task completes; StartAsync refuses to overlap a
                // second source with the one still stopping.
                _isMonitoring = false;
                return;
            }
        }

        _cancellation = null;
        _runTask = null;
        _isMonitoring = false;
    }

    private sealed class PassiveSink(
        Action onSample,
        Action<InputTelemetrySnapshot> onTelemetry) : IInputObservationSink
    {
        public ValueTask OnObservationAsync(
            NormalizedInputSample sample,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sample);
            onSample();
            return ValueTask.CompletedTask;
        }

        public ValueTask OnTelemetryAsync(
            InputTelemetrySnapshot telemetry,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(telemetry);
            onTelemetry(telemetry);
            return ValueTask.CompletedTask;
        }
    }
}
