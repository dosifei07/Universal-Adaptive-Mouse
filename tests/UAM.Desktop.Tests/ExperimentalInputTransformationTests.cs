using UAM.Application;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// The Experimental Mode gate is the only path to a real transformation. These
/// tests pin every condition: the opt-in, explicit activation, a named
/// boundary and an adapter that can actually transform on this host.
/// </summary>
public sealed class ExperimentalInputTransformationTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(
        Path.GetTempPath(),
        $"uam-experimental-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_settingsPath))
        {
            File.Delete(_settingsPath);
        }
    }

    [Fact]
    public async Task ExperimentalModeOffRefusesTransformation()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: false),
            new FakeAdapter(available: true));

        var evaluation = service.Evaluate(Request());

        Assert.False(evaluation.IsAllowed);
        Assert.False(evaluation.ModifiesInput);
        Assert.Contains("Experimental Mode", evaluation.Detail);
    }

    [Fact]
    public async Task EnabledExperimentalModeStillRequiresExplicitActivation()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            new FakeAdapter(available: true));

        var evaluation = service.Evaluate(Request() with { UserActivated = false });

        Assert.Equal(
            InputModeDecision.TransformationRequiresExplicitActivation,
            evaluation.Decision);
        Assert.False(evaluation.ModifiesInput);
    }

    [Fact]
    public async Task EnabledModeWithoutAnAdapterIsRefused()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            new FakeAdapter(available: false));

        var evaluation = service.Evaluate(Request());

        Assert.Equal(
            InputModeDecision.TransformationRequiresAdapter,
            evaluation.Decision);
        Assert.False(evaluation.ModifiesInput);
    }

    [Fact]
    public async Task ABoundaryIsAlwaysRequired()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            new FakeAdapter(available: true));

        Assert.Throws<ArgumentException>(() => service.Evaluate(Request("  ")));
    }

    [Fact]
    public async Task EnabledModeWithBoundaryAndAdapterStartsASession()
    {
        var adapter = new FakeAdapter(available: true);
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            adapter);

        var request = Request();

        var evaluation = service.Evaluate(request);

        Assert.True(evaluation.IsAllowed);
        Assert.True(evaluation.ModifiesInput);
        Assert.Contains("notepad.exe", evaluation.Detail);

        await using var session = await service.StartAsync(request);

        Assert.NotNull(adapter.Started);
        Assert.Equal("notepad.exe", adapter.Started!.ApplicationBoundary);
        Assert.True(adapter.Started.UserActivated);
        Assert.Equal(1.2, adapter.Started.HorizontalGain);
        Assert.Equal(1.2, session.HorizontalGain);
        Assert.True(session.IsActive);
    }

    [Fact]
    public async Task RefusedStartThrowsThePolicyEvaluation()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            new FakeAdapter(available: false));

        var exception = await Assert.ThrowsAsync<InputModeRefusedException>(
            () => service.StartAsync(Request()));

        Assert.Equal(
            InputModeDecision.TransformationRequiresAdapter,
            exception.Evaluation.Decision);
    }

    [Fact]
    public async Task GainsOutsideTheAllowedRangeAreRejected()
    {
        var service = new ExperimentalInputTransformationService(
            await CreateModeAsync(enabled: true),
            new FakeAdapter(available: true));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => service.Evaluate(Request() with { HorizontalGain = 0 }));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => service.Evaluate(Request() with { VerticalGain = 25 }));
    }

    [Fact]
    public async Task UnavailableAdapterRefusesToStart()
    {
        var adapter = new UnavailableInputTransformationAdapter(
            "test",
            "No adapter here.");

        Assert.False(adapter.Status.IsAvailable);

        await Assert.ThrowsAsync<InputTransformationUnavailableException>(
            () => adapter.StartAsync(Request()));
    }

    private static InputTransformationRequest Request(
        string boundary = "notepad.exe")
    {
        return new InputTransformationRequest
        {
            ApplicationBoundary = boundary,
            HorizontalGain = 1.2,
            VerticalGain = 1.0,
            UserActivated = true
        };
    }

    private async Task<IExperimentalModeService> CreateModeAsync(bool enabled)
    {
        var mode = new FileExperimentalModeService(_settingsPath);
        await mode.LoadAsync();

        if (enabled)
        {
            await mode.SetEnabledAsync(
                enabled: true,
                acknowledgement: "test acknowledgement",
                utcNow: DateTime.UtcNow);
        }

        return mode;
    }

    private sealed class FakeAdapter(bool available) : IInputTransformationAdapter
    {
        public InputTransformationStatus Status { get; } = new()
        {
            Platform = "test",
            IsAvailable = available,
            Detail = available ? "Test adapter available." : "No test adapter."
        };

        public InputTransformationRequest? Started { get; private set; }

        public Task<IInputTransformationSession> StartAsync(
            InputTransformationRequest request,
            CancellationToken cancellationToken = default)
        {
            Started = request;

            return Task.FromResult<IInputTransformationSession>(
                new FakeSession(request));
        }
    }

    private sealed class FakeSession(InputTransformationRequest request) :
        IInputTransformationSession
    {
        public string ApplicationBoundary => request.ApplicationBoundary;

        public string Platform => "test";

        public double HorizontalGain => request.HorizontalGain;

        public double VerticalGain => request.VerticalGain;

        public bool IsActive { get; private set; } = true;

        public long TransformedEvents => 0;

        public long PassedThroughEvents => 0;

        public InputTransformationDiagnostics Diagnostics => new()
        {
            BoundaryMatched = false,
            GainModeDescription = InputTransformationRequest.SimpleGainModeDescription,
            IsBypassed = false,
            TransformedEvents = 0,
            PassedThroughEvents = 0
        };

        public void Panic()
        {
        }

        public void Resume()
        {
        }

        public ValueTask DisposeAsync()
        {
            IsActive = false;
            return ValueTask.CompletedTask;
        }
    }
}
