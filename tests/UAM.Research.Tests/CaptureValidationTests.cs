using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 11: capture validation reports its metrics and applies
/// gates only from a thresholds file. Thresholds are never embedded in code; a
/// missing file means the metrics are reported ungated. The externally measured
/// latency and its method are recorded, and the software-only latency
/// limitation is always stated.
/// </summary>
public sealed class CaptureValidationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-capture-validation-tests",
        Guid.NewGuid().ToString("N"));

    public CaptureValidationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private static CaptureValidationSample Sample(
        IEnumerable<double>? intervals = null,
        int expected = 100,
        int observed = 100,
        CaptureLatencyMeasurement? latency = null) => new()
    {
        NominalPollingRateHz = 1000,
        InterEventIntervalsMilliseconds = intervals?.ToList() ??
            Enumerable.Repeat(1.0, 100).ToList(),
        ExpectedEventCount = expected,
        ObservedEventCount = observed,
        Latency = latency ?? new CaptureLatencyMeasurement
        {
            Milliseconds = 2.5,
            Method = "external high-speed camera"
        }
    };

    private string WriteThresholds(string json)
    {
        var path = Path.Combine(_directory, $"thresholds-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string ValidThresholdsJson => """

        {
          "medianInterEventTolerancePercent": 5,
          "maximumDroppedEventPercent": 1,
          "maximumJitterP95Milliseconds": 2
        }

        """;

    [Fact]
    public void Evaluate_WithoutAThresholdsFile_ReportsMetricsUngated()
    {
        var report = CaptureValidation.Evaluate(Sample());

        Assert.False(report.IsGated);
        Assert.Empty(report.Gates);
        Assert.Null(report.ThresholdsFileHash);
        Assert.Null(report.ThresholdsSourcePath);
        Assert.True(report.Passed);

        Assert.Equal(1.0, report.NominalInterEventIntervalMilliseconds, 10);
        Assert.Equal(1.0, report.MedianInterEventIntervalMilliseconds, 10);
        Assert.Equal(0, report.MedianDeviationPercent, 10);
        Assert.Equal(0, report.DroppedEventPercent, 10);
        Assert.Equal(0, report.JitterP95Milliseconds, 10);
        Assert.Equal(2.5, report.LatencyMilliseconds);
        Assert.Equal("external high-speed camera", report.LatencyMethod);

        Assert.Contains("software", report.Limitation);
        Assert.Contains("latency", report.Limitation);
    }

    [Fact]
    public void Evaluate_WithAThresholdsFile_AppliesEveryGateAndRecordsItsHash()
    {
        var path = WriteThresholds(ValidThresholdsJson);
        var file = CaptureValidation.LoadThresholds(path);

        var expectedHash = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(path)));

        var report = CaptureValidation.Evaluate(Sample(), file);

        Assert.True(report.IsGated);
        Assert.Equal(expectedHash, report.ThresholdsFileHash);
        Assert.Equal(Path.GetFullPath(path), report.ThresholdsSourcePath);
        Assert.Equal(4, report.Gates.Count);
        Assert.All(report.Gates, gate => Assert.True(gate.Passed, gate.Name));
        Assert.True(report.Passed);
    }

    [Fact]
    public void Evaluate_FailsWhenTheMedianIntervalDeviatesTooFar()
    {
        var file = CaptureValidation.LoadThresholds(
            WriteThresholds(ValidThresholdsJson));

        // 1.1 ms median at a nominal 1 ms is a 10% deviation.
        var report = CaptureValidation.Evaluate(
            Sample(Enumerable.Repeat(1.1, 100)),
            file);

        var gate = Assert.Single(
            report.Gates,
            x => x.Name == CaptureGateNames.MedianInterEventInterval);

        Assert.False(gate.Passed);
        Assert.False(report.Passed);
        Assert.Equal(10, report.MedianDeviationPercent, 10);
    }

    [Fact]
    public void Evaluate_FailsWhenTooManyEventsAreDropped()
    {
        var file = CaptureValidation.LoadThresholds(
            WriteThresholds(ValidThresholdsJson));

        var report = CaptureValidation.Evaluate(
            Sample(expected: 100, observed: 95),
            file);

        var gate = Assert.Single(
            report.Gates,
            x => x.Name == CaptureGateNames.DroppedEvents);

        Assert.False(gate.Passed);
        Assert.Equal(5, report.DroppedEventPercent, 10);
    }

    [Fact]
    public void Evaluate_ZeroThresholds_AreInclusive()
    {
        var file = CaptureValidation.LoadThresholds(
            WriteThresholds(
                """
                {
                  "medianInterEventTolerancePercent": 5,
                  "maximumDroppedEventPercent": 0,
                  "maximumJitterP95Milliseconds": 2
                }
                """));

        var perfect = CaptureValidation.Evaluate(Sample(), file);
        var oneDrop = CaptureValidation.Evaluate(
            Sample(expected: 100, observed: 99),
            file);

        Assert.True(perfect.Passed);
        Assert.All(perfect.Gates, gate => Assert.True(gate.Passed, gate.Name));

        Assert.False(oneDrop.Passed);
        Assert.False(
            Assert.Single(
                oneDrop.Gates,
                x => x.Name == CaptureGateNames.DroppedEvents).Passed);
    }

    [Fact]
    public void Evaluate_FailsWhenJitterIsTooHigh()
    {
        var file = CaptureValidation.LoadThresholds(
            WriteThresholds(ValidThresholdsJson));

        var intervals = Enumerable.Repeat(1.0, 90)
            .Concat(Enumerable.Repeat(5.0, 10))
            .ToList();

        var report = CaptureValidation.Evaluate(
            Sample(intervals, expected: 100, observed: 100),
            file);

        var gate = Assert.Single(
            report.Gates,
            x => x.Name == CaptureGateNames.Jitter);

        Assert.False(gate.Passed);
        Assert.True(report.JitterP95Milliseconds > 2);
    }

    [Fact]
    public void Evaluate_FailsWhenLatencyIsNotMeasured()
    {
        var file = CaptureValidation.LoadThresholds(
            WriteThresholds(ValidThresholdsJson));

        var sample = Sample() with { Latency = null };
        var report = CaptureValidation.Evaluate(sample, file);

        var gate = Assert.Single(
            report.Gates,
            x => x.Name == CaptureGateNames.LatencyKnown);

        Assert.False(gate.Passed);
        Assert.Null(report.LatencyMilliseconds);
    }

    [Fact]
    public void LoadThresholds_HasNoDefaultsAndRejectsIncompleteFiles()
    {
        Assert.Throws<JsonException>(() =>
            CaptureValidation.LoadThresholds(
                WriteThresholds("{}")));

        Assert.Throws<JsonException>(() =>
            CaptureValidation.LoadThresholds(
                WriteThresholds(
                    """
                    {
                      "medianInterEventTolerancePercent": 5,
                      "maximumDroppedEventPercent": 1
                    }
                    """)));

        Assert.Throws<JsonException>(() =>
            CaptureValidation.LoadThresholds(
                WriteThresholds(
                    """
                    {
                      "medianInterEventTolerancePercent": -5,
                      "maximumDroppedEventPercent": 1,
                      "maximumJitterP95Milliseconds": 2
                    }
                    """)));
    }

    [Fact]
    public void Thresholds_HaveNoEmbeddedDefaultInstance()
    {
        var fields = typeof(CaptureValidation).GetFields(
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.NonPublic);

        Assert.DoesNotContain(
            fields,
            field => typeof(CaptureValidationThresholds)
                .IsAssignableFrom(field.FieldType));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp output is disposable.
        }
    }
}
