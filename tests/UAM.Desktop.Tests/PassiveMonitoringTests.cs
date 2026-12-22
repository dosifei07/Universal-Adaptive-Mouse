using System.Runtime.CompilerServices;
using UAM.Desktop.ViewModels;
using UAM.Input;

namespace UAM.Desktop.Tests;

public sealed class PassiveMonitoringTests
{
    [Fact]
    public async Task CoordinatorRecordsSamplesThroughReadOnlySourceAndStops()
    {
        var source = new BlockingSource();
        var factory = new FakePassiveFactory(source);
        var coordinator = new PassiveMonitoringCoordinator(factory);

        Assert.True(coordinator.IsAvailable);
        Assert.False(coordinator.IsMonitoring);
        Assert.Equal("fake", coordinator.Platform);

        var started = await coordinator.StartAsync();

        Assert.True(started);
        Assert.True(coordinator.IsMonitoring);
        Assert.Equal(1, factory.Created);

        await WaitUntilAsync(() => coordinator.SampleCount >= 2);

        await coordinator.StopAsync();

        Assert.False(coordinator.IsMonitoring);
        Assert.True(source.Disposed);
        Assert.NotNull(coordinator.LastTelemetry);
        Assert.Equal(2, coordinator.LastTelemetry!.SampleCount);
        Assert.Contains("sample", coordinator.TelemetryText, StringComparison.OrdinalIgnoreCase);
        Assert.Null(coordinator.LastError);
    }

    [Fact]
    public async Task UnavailableFactoryReportsDetailAndNeverCreatesASource()
    {
        var factory = new UnavailablePassiveMouseSourceFactory(
            "other",
            "No read-only source on this host.");
        var coordinator = new PassiveMonitoringCoordinator(factory);

        Assert.False(coordinator.IsAvailable);
        Assert.False(coordinator.IsMonitoring);

        var started = await coordinator.StartAsync();

        Assert.False(started);
        Assert.False(coordinator.IsMonitoring);
        Assert.Equal("No read-only source on this host.", coordinator.LastError);
        Assert.Equal("No read-only source on this host.", coordinator.PlatformDetail);
    }

    [Fact]
    public async Task CoordinatorWithoutFactoryIsNotConfigured()
    {
        var coordinator = new PassiveMonitoringCoordinator();

        Assert.False(coordinator.IsConfigured);
        Assert.False(coordinator.IsAvailable);
        Assert.False(await coordinator.StartAsync());
        Assert.NotEmpty(coordinator.PlatformDetail);
    }

    [Fact]
    public async Task CoordinatorReportsSourceFailureInsteadOfPretendingToMonitor()
    {
        var factory = new ThrowingPassiveFactory();
        var coordinator = new PassiveMonitoringCoordinator(factory);

        Assert.False(await coordinator.StartAsync());
        Assert.False(coordinator.IsMonitoring);
        Assert.Equal("The read-only source refused to open.", coordinator.LastError);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The passive source did not deliver samples.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakePassiveFactory(IMouseInputSource source)
        : IPassiveMouseSourceFactory
    {
        public PassiveInputSourceStatus Status { get; } = new()
        {
            Platform = "fake",
            IsAvailable = true,
            Detail = "Read-only fake source."
        };

        public int Created { get; private set; }

        public IMouseInputSource Create()
        {
            Created++;
            return source;
        }
    }

    private sealed class ThrowingPassiveFactory : IPassiveMouseSourceFactory
    {
        public PassiveInputSourceStatus Status { get; } = new()
        {
            Platform = "fake",
            IsAvailable = true,
            Detail = "Claims to be available."
        };

        public IMouseInputSource Create()
        {
            throw new InvalidOperationException(
                "The read-only source refused to open.");
        }
    }

    /// <summary>
    /// Produces two movement samples and then waits for cancellation, like a
    /// live platform source that is stopped by the user.
    /// </summary>
    private sealed class BlockingSource : IMouseInputSource, IAsyncDisposable
    {
        private static readonly InputDeviceInfo Device = new()
        {
            DeviceId = "fake-mouse",
            CoordinateSystem = InputCoordinateSystem.ScreenDown
        };

        public bool Disposed { get; private set; }

        public async IAsyncEnumerable<PhysicalMouseSample> ReadAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new PhysicalMouseSample
            {
                TimestampUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                DeltaX = 4,
                DeltaY = 0,
                Device = Device,
                Sequence = 1
            };
            yield return new PhysicalMouseSample
            {
                TimestampUtc = new DateTime(2026, 1, 1, 0, 0, 0, 20, DateTimeKind.Utc),
                DeltaX = 6,
                DeltaY = 0,
                Device = Device,
                Sequence = 2
            };

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
