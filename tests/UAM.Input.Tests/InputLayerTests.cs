using UAM.Input;

namespace UAM.Input.Tests;

public sealed class InputNormalizationTests
{
    private static readonly DateTime Start =
        new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ScreenDownSourceIsInvertedToUamDirection()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.ScreenDown
        };
        var normalizer = new InputNormalizer();
        normalizer.Normalize(Sample(0, 0, 0, device), InputOperatingMode.PassiveMonitoring);

        var up = normalizer.Normalize(
            Sample(0.01, 0, -10, device),
            InputOperatingMode.PassiveMonitoring);

        Assert.Equal(10, up.DistancePixels, 9);
        Assert.Equal(90, up.DirectionDegrees, 6);
        Assert.Equal(1000, up.SpeedPixelsPerSecond, 6);
        Assert.False(up.WasTransformed);
    }

    [Fact]
    public void CartesianSourceKeepsItsYDirection()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var normalizer = new InputNormalizer();
        normalizer.Normalize(Sample(0, 0, 0, device), InputOperatingMode.PassiveMonitoring);

        var up = normalizer.Normalize(
            Sample(0.01, 0, 10, device),
            InputOperatingMode.PassiveMonitoring);

        Assert.Equal(90, up.DirectionDegrees, 6);
    }

    [Fact]
    public void FirstSampleHasNoInventedInterval()
    {
        var normalizer = new InputNormalizer();

        var first = normalizer.Normalize(
            Sample(0, 3, 4, InputDeviceInfo.Unknown),
            InputOperatingMode.PassiveMonitoring);

        Assert.Equal(0, first.DeltaSeconds);
        Assert.Equal(0, first.SpeedPixelsPerSecond);
        Assert.Equal(5, first.DistancePixels, 9);
    }

    internal static PhysicalMouseSample Sample(
        double seconds,
        double deltaX,
        double deltaY,
        InputDeviceInfo device)
    {
        return new PhysicalMouseSample
        {
            TimestampUtc = Start.AddSeconds(seconds),
            DeltaX = deltaX,
            DeltaY = deltaY,
            Device = device
        };
    }
}

public sealed class InputTelemetryTests
{
    private static IReadOnlyList<NormalizedInputSample> StraightRight()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var normalizer = new InputNormalizer();
        var samples = new List<NormalizedInputSample>();

        foreach (var index in Enumerable.Range(0, 5))
        {
            samples.Add(normalizer.Normalize(
                InputNormalizationTests.Sample(index * 0.01, 10, 0, device),
                InputOperatingMode.PassiveMonitoring));
        }

        return samples;
    }

    [Fact]
    public void StraightMovementIsEfficientAndConsistent()
    {
        var telemetry = InputTelemetryProcessor.Summarize(
            StraightRight(),
            InputOperatingMode.PassiveMonitoring);

        Assert.Equal(5, telemetry.SampleCount);
        Assert.Equal(50, telemetry.TotalPathPixels, 6);
        Assert.Equal(50, telemetry.NetDisplacementPixels, 6);
        Assert.Equal(1, telemetry.PathEfficiency, 6);
        Assert.Equal(1, telemetry.DirectionConsistency, 6);
        Assert.Equal(1, telemetry.Smoothness, 6);
        Assert.Equal(1000, telemetry.MeanSpeedPixelsPerSecond, 6);
    }

    [Fact]
    public void AlternatingMovementHasLowEfficiencyAndConsistency()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var normalizer = new InputNormalizer();
        var samples = new List<NormalizedInputSample>();

        for (var index = 0; index < 6; index++)
        {
            var delta = index % 2 == 0 ? 10 : -10;
            samples.Add(normalizer.Normalize(
                InputNormalizationTests.Sample(index * 0.01, delta, 0, device),
                InputOperatingMode.PassiveMonitoring));
        }

        var telemetry = InputTelemetryProcessor.Summarize(
            samples,
            InputOperatingMode.PassiveMonitoring);

        Assert.True(telemetry.PathEfficiency < 0.2);
        Assert.True(telemetry.DirectionConsistency < 0.2);
        Assert.True(telemetry.Smoothness < 0.1);
    }

    [Fact]
    public void EmptyInputProducesHonestZeros()
    {
        var telemetry = InputTelemetryProcessor.Summarize(
            [],
            InputOperatingMode.ControlledCalibration);

        Assert.Equal(0, telemetry.SampleCount);
        Assert.Equal(0, telemetry.TotalPathPixels);
        Assert.Equal(InputOperatingMode.ControlledCalibration, telemetry.Mode);
    }
}

public sealed class InputModePolicyTests
{
    [Theory]
    [InlineData(InputOperatingMode.PassiveMonitoring)]
    [InlineData(InputOperatingMode.ControlledCalibration)]
    public void RecordingModesNeverModifyInput(InputOperatingMode mode)
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = mode
        });

        Assert.True(evaluation.IsAllowed);
        Assert.False(evaluation.ModifiesInput);
    }

    [Fact]
    public void TransformationIsRefusedWithoutExplicitActivation()
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            ApplicationBoundary = "uam-lab"
        });

        Assert.False(evaluation.IsAllowed);
        Assert.Equal(
            InputModeDecision.TransformationRequiresExplicitActivation,
            evaluation.Decision);
        Assert.False(evaluation.ModifiesInput);
    }

    [Fact]
    public void TransformationRequiresANamedApplicationBoundary()
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            UserActivatedTransformation = true,
            HasTransformationAdapter = true
        });

        Assert.False(evaluation.IsAllowed);
        Assert.Equal(
            InputModeDecision.TransformationRequiresApplicationBoundary,
            evaluation.Decision);
    }

    [Fact]
    public void TransformationRequiresALoadedAdapter()
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            UserActivatedTransformation = true,
            ApplicationBoundary = "uam-lab"
        });

        Assert.False(evaluation.IsAllowed);
        Assert.Equal(
            InputModeDecision.TransformationRequiresAdapter,
            evaluation.Decision);
    }

    [Fact]
    public void FullyActivatedTransformationIsScopedAndExplicit()
    {
        var evaluation = InputModePolicy.Evaluate(new InputModeConfiguration
        {
            Mode = InputOperatingMode.InputTransformation,
            UserActivatedTransformation = true,
            ApplicationBoundary = "uam-lab",
            HasTransformationAdapter = true
        });

        Assert.True(evaluation.IsAllowed);
        Assert.True(evaluation.ModifiesInput);
        Assert.Contains("uam-lab", evaluation.Detail);
    }
}

public sealed class InputSessionRunnerTests
{
    private static readonly InputSessionOptions Passive = new()
    {
        Mode = new InputModeConfiguration
        {
            Mode = InputOperatingMode.PassiveMonitoring
        }
    };

    [Fact]
    public async Task PassiveSessionRecordsObservationsAndTelemetry()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 0, 0, device),
            InputNormalizationTests.Sample(0.01, 5, 0, device),
            InputNormalizationTests.Sample(0.02, 5, 0, device)
        ]);
        var sink = new CollectingInputObservationSink();
        var runner = new InputSessionRunner();

        var result = await runner.RunAsync(source, sink, Passive);

        Assert.Equal(3, result.Observations.Count);
        Assert.Equal(3, sink.Samples.Count);
        Assert.NotNull(sink.Telemetry);
        Assert.Equal(10, sink.Telemetry!.NetDisplacementPixels, 6);
        Assert.False(result.TransformationApplied);
        Assert.All(result.Observations, x => Assert.False(x.WasTransformed));
    }

    [Fact]
    public async Task TransformationRunIsRefusedUntilFullyActivated()
    {
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 1, 0, InputDeviceInfo.Unknown)
        ]);
        var runner = new InputSessionRunner();
        var options = Passive with
        {
            Mode = new InputModeConfiguration
            {
                Mode = InputOperatingMode.InputTransformation
            }
        };

        var exception = await Assert.ThrowsAsync<InputModeRefusedException>(
            () => runner.RunTransformationAsync(
                source,
                new DoublingTransformer(),
                options));

        Assert.Equal(
            InputModeDecision.TransformationRequiresExplicitActivation,
            exception.Evaluation.Decision);
    }

    [Fact]
    public async Task ExplicitlyActivatedTransformationMarksChangedSamples()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 0, 0, device),
            InputNormalizationTests.Sample(0.01, 4, 0, device)
        ]);
        var runner = new InputSessionRunner();
        var options = Passive with
        {
            Mode = new InputModeConfiguration
            {
                Mode = InputOperatingMode.InputTransformation,
                UserActivatedTransformation = true,
                ApplicationBoundary = "uam-lab",
                HasTransformationAdapter = true
            }
        };

        var result = await runner.RunTransformationAsync(
            source,
            new DoublingTransformer(),
            options);

        Assert.True(result.TransformationApplied);
        Assert.Equal(8, result.Observations[1].DeltaXPixels, 6);
        Assert.True(result.Observations[1].WasTransformed);
        Assert.False(result.Observations[0].WasTransformed);
    }

    [Fact]
    public async Task PassiveRunRecordsObservationsAndReturnsAggregateTelemetry()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 0, 0, device),
            InputNormalizationTests.Sample(0.01, 5, 0, device),
            InputNormalizationTests.Sample(0.02, 5, 0, device)
        ]);
        var sink = new CollectingInputObservationSink();
        var runner = new InputSessionRunner();

        var telemetry = await runner.RunPassiveAsync(source, sink, Passive);

        Assert.Equal(3, sink.Samples.Count);
        Assert.NotNull(sink.Telemetry);
        Assert.Same(telemetry, sink.Telemetry);
        Assert.Equal(3, telemetry.SampleCount);
        Assert.Equal(10, telemetry.NetDisplacementPixels, 6);
        Assert.Equal(InputOperatingMode.PassiveMonitoring, telemetry.Mode);
        Assert.All(sink.Samples, x =>
        {
            Assert.False(x.WasTransformed);
            Assert.Equal(InputOperatingMode.PassiveMonitoring, x.Mode);
        });
    }

    [Fact]
    public async Task PassiveRunSummarizesWhatWasRecordedWhenItIsCancelled()
    {
        var device = new InputDeviceInfo
        {
            DeviceId = "mouse-1",
            CoordinateSystem = InputCoordinateSystem.CartesianUp
        };
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 0, 0, device),
            InputNormalizationTests.Sample(0.01, 5, 0, device),
            InputNormalizationTests.Sample(0.02, 5, 0, device)
        ]);
        var sink = new CancellingSink();
        var runner = new InputSessionRunner();

        var telemetry = await runner.RunPassiveAsync(
            source,
            sink,
            Passive,
            sink.Token);

        Assert.Equal(InputOperatingMode.PassiveMonitoring, telemetry.Mode);
        Assert.Equal(sink.Inner.Samples.Count, telemetry.SampleCount);
        Assert.NotNull(sink.Inner.Telemetry);
    }

    private sealed class CancellingSink : IInputObservationSink, IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private int _seen;

        public CollectingInputObservationSink Inner { get; } = new();

        public CancellationToken Token => _cancellation.Token;

        public ValueTask OnObservationAsync(
            NormalizedInputSample sample,
            CancellationToken cancellationToken = default)
        {
            Inner.OnObservationAsync(sample, cancellationToken);

            if (++_seen == 2)
            {
                _cancellation.Cancel();
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask OnTelemetryAsync(
            InputTelemetrySnapshot telemetry,
            CancellationToken cancellationToken = default)
        {
            return Inner.OnTelemetryAsync(telemetry, cancellationToken);
        }

        public void Dispose() => _cancellation.Dispose();
    }

    [Fact]
    public async Task PassiveRunRefusesAnyModeOtherThanPassiveMonitoring()
    {
        var source = new InMemoryMouseInputSource(
        [
            InputNormalizationTests.Sample(0, 1, 0, InputDeviceInfo.Unknown)
        ]);
        var runner = new InputSessionRunner();
        var options = Passive with
        {
            Mode = new InputModeConfiguration
            {
                Mode = InputOperatingMode.ControlledCalibration
            }
        };

        await Assert.ThrowsAsync<ArgumentException>(
            () => runner.RunPassiveAsync(
                source,
                new CollectingInputObservationSink(),
                options));
    }

    [Fact]
    public void UnavailablePassiveFactoryReportsItsDetailInsteadOfCreatingASource()
    {
        var factory = new UnavailablePassiveMouseSourceFactory(
            "other",
            "No read-only source.");

        Assert.False(factory.Status.IsAvailable);
        Assert.Equal("No read-only source.", factory.Status.Detail);
        var exception = Assert.Throws<InvalidOperationException>(
            () => factory.Create());
        Assert.Equal("No read-only source.", exception.Message);
    }

    [Fact]
    public void InputLayerDoesNotReferenceTheAdaptiveEngineOrDataLayer()
    {
        var references = typeof(InputSessionRunner).Assembly
            .GetReferencedAssemblies()
            .Select(x => x.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain("UAM.AdaptiveEngine", references);
        Assert.DoesNotContain("UAM.Analytics", references);
        Assert.DoesNotContain("UAM.Data", references);
        Assert.DoesNotContain("UAM.Application", references);
    }

    private sealed class DoublingTransformer : IInputTransformer
    {
        public NormalizedInputSample Transform(NormalizedInputSample sample)
        {
            return sample with
            {
                DeltaXPixels = sample.DeltaXPixels * 2,
                DeltaYPixels = sample.DeltaYPixels * 2,
                DistancePixels = sample.DistancePixels * 2
            };
        }
    }
}
