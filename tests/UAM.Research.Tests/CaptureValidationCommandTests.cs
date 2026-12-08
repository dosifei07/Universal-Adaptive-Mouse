using System.Security.Cryptography;
using System.Text.Json;
using UAM.Application;
using UAM.Core.Serialization;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 11: capture validation runs on the timestamps the Lab
/// actually stored. The executable offers a documented command that reads a
/// canonical Lab document (or a plain timestamp list) and applies thresholds
/// only from the supplied file.
/// </summary>
public sealed class CaptureValidationCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-capture-command-tests",
        Guid.NewGuid().ToString("N"));

    public CaptureValidationCommandTests()
    {
        Directory.CreateDirectory(_directory);
    }

    // An explicit path that does not exist means "no marker". Passing it keeps
    // these tests independent of the repository's own registration marker.
    private string NoMarkerPath =>
        Path.Combine(_directory, "no-marker", "v0.4-registration.json");

    private string WriteLabDocument(params double[] timestamps)
    {
        var trial = new LabTrial
        {
            Target = new LabTarget
            {
                Index = 0,
                X = 100,
                Y = 100,
                Radius = 20
            },
            Start = new LabPoint(50, 50),
            End = new LabPoint(100, 100),
            StartMilliseconds = 0,
            EndMilliseconds = timestamps[^1],
            Hit = true,
            TrialIndex = 0,
            BlockIndex = 1,
            Trajectory = timestamps
                .Select(x => new LabTrajectoryPoint(0, 0, x, 0, 0))
                .ToList()
        };

        var capture = new LabSessionCapture
        {
            SessionId = "telemetry-session",
            StartedUtc = new DateTime(
                2026, 11, 28, 12, 0, 0, DateTimeKind.Utc),
            Trials = [trial]
        };

        var document = new LabSessionEngine().BuildDocument(capture);
        var path = Path.Combine(_directory, $"document-{Guid.NewGuid():N}.json");

        File.WriteAllText(path, TrainingDocumentJson.Serialize(document));
        return path;
    }

    private string WriteThresholds(double tolerancePercent = 5)
    {
        var path = Path.Combine(
            _directory,
            $"thresholds-{Guid.NewGuid():N}.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "medianInterEventTolerancePercent": {{tolerancePercent}},
              "maximumDroppedEventPercent": 1,
              "maximumJitterP95Milliseconds": 2
            }
            """);

        return path;
    }

    [Fact]
    public void FromEventTimestamps_ComputesTheIntervals()
    {
        var sample = CaptureValidation.FromEventTimestamps(
            [0, 10, 20, 30],
            nominalPollingRateHz: 100,
            latency: new CaptureLatencyMeasurement
            {
                Milliseconds = 2,
                Method = "external camera"
            });

        Assert.Equal(100, sample.NominalPollingRateHz);
        Assert.Equal(3, sample.InterEventIntervalsMilliseconds.Count);
        Assert.All(
            sample.InterEventIntervalsMilliseconds,
            interval => Assert.Equal(10, interval, 10));
        Assert.Equal(4, sample.ObservedEventCount);
        Assert.Equal("external camera", sample.Latency!.Method);

        var report = CaptureValidation.Evaluate(sample);

        Assert.False(report.IsGated);
        Assert.Equal(
            10,
            report.MedianInterEventIntervalMilliseconds,
            10);
    }

    [Fact]
    public void FromLabDocument_UsesTheStoredTrajectoryTimestamps()
    {
        var path = WriteLabDocument(0, 10, 20, 30, 40);

        var sample = CaptureValidation.FromLabDocument(
            File.ReadAllText(path),
            nominalPollingRateHz: 100,
            latency: new CaptureLatencyMeasurement
            {
                Milliseconds = 2,
                Method = "external camera"
            });

        Assert.Equal(4, sample.InterEventIntervalsMilliseconds.Count);
        Assert.All(
            sample.InterEventIntervalsMilliseconds,
            interval => Assert.Equal(10, interval, 10));

        var report = CaptureValidation.Evaluate(
            sample,
            CaptureValidation.LoadThresholds(WriteThresholds()));

        Assert.True(report.IsGated);
        Assert.True(report.Passed);
    }

    [Fact]
    public async Task ValidateCommand_ReadsADocumentAndAppliesThresholds()
    {
        var document = WriteLabDocument(0, 10, 20, 30, 40);
        var output = Path.Combine(_directory, "report.json");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--allow-unverified",
            "--marker", NoMarkerPath,
            "--document", document,
            "--nominal-hz", "100",
            "--thresholds", WriteThresholds(),
            "--latency-ms", "1.5",
            "--latency-method", "external high-speed camera",
            "--out", output
        ]);

        Assert.Equal(0, exitCode);

        using var report = JsonDocument.Parse(File.ReadAllText(output));
        var root = report.RootElement;

        Assert.True(root.GetProperty("isGated").GetBoolean());
        Assert.True(root.GetProperty("passed").GetBoolean());
        Assert.Equal(4, root.GetProperty("gates").GetArrayLength());
        Assert.Equal(
            64,
            root.GetProperty("thresholdsFileHash").GetString()!.Length);
        Assert.Equal(
            "external high-speed camera",
            root.GetProperty("latencyMethod").GetString());
        Assert.Contains(
            "software",
            root.GetProperty("limitation").GetString());
    }

    [Fact]
    public async Task ValidateCommand_WithoutThresholdsIsUngated()
    {
        var document = WriteLabDocument(0, 10, 20, 30);
        var output = Path.Combine(_directory, "ungated.json");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--allow-unverified",
            "--document", document,
            "--nominal-hz", "100",
            "--out", output
        ]);

        Assert.Equal(0, exitCode);

        using var report = JsonDocument.Parse(File.ReadAllText(output));

                Assert.False(
            report.RootElement.GetProperty("isGated").GetBoolean());
        Assert.Empty(
            report.RootElement.GetProperty("gates").EnumerateArray());
        Assert.Equal(
            "UNVERIFIED",
            report.RootElement.GetProperty("verification").GetString());
        Assert.Equal(
            JsonValueKind.Null,
            report.RootElement.GetProperty("thresholdsFileHash").ValueKind);
    }

    [Fact]
    public async Task ValidateCommand_ReturnsTwoWhenAGateFails()
    {
        // 13 ms intervals at a nominal 10 ms is a 30% deviation.
        var document = WriteLabDocument(0, 13, 26, 39);
        var output = Path.Combine(_directory, "failed.json");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--allow-unverified",
            "--marker", NoMarkerPath,
            "--document", document,
            "--nominal-hz", "100",
            "--thresholds", WriteThresholds(),
            "--latency-ms", "1.5",
            "--latency-method", "external camera",
            "--out", output
        ]);

        Assert.Equal(2, exitCode);

        using var report = JsonDocument.Parse(File.ReadAllText(output));

        Assert.False(report.RootElement.GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task ValidateCommand_AcceptsAPlainTimestampFile()
    {
        var timestamps = Path.Combine(_directory, "timestamps.txt");
        await File.WriteAllLinesAsync(timestamps, ["0", "10", "20", "30"]);

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--allow-unverified",
            "--marker", NoMarkerPath,
            "--timestamps", timestamps,
            "--nominal-hz", "100",
            "--thresholds", WriteThresholds(),
            "--latency-ms", "2",
            "--latency-method", "external camera"
        ]);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task ValidateCommand_RejectsIncompleteUsage()
    {
        Assert.Equal(
            1,
            await ResearchApplication.RunAsync(["validate-capture"]));

        Assert.Equal(
            1,
            await ResearchApplication.RunAsync(
            [
                "validate-capture",
                "--document", WriteLabDocument(0, 10),
                "--thresholds", WriteThresholds()
            ]));

        Assert.Equal(
            1,
            await ResearchApplication.RunAsync(
            [
                "validate-capture",
                "--timestamps", "missing.txt",
                "--nominal-hz", "100"
            ]));
    }

    [Fact]
    public void Documentation_DescribesTheCaptureValidationCommand()
    {
        var root = RepositoryRoot();
        var readme = Path.Combine(
            root,
            "docs",
            "research",
            "README.md");

        Assert.True(File.Exists(readme), "docs/research/README.md is missing.");

        var text = File.ReadAllText(readme);

        Assert.Contains("validate-capture", text);
        Assert.Contains("--thresholds", text);
        Assert.Contains("--allow-unverified", text);
        Assert.Contains("v0.4-registration.json", text);
    }

    [Fact]
    public async Task ValidateCommand_RequiresAllowUnverifiedWithoutAMarker()
    {
        var document = WriteLabDocument(0, 10, 20, 30);
        var output = Path.Combine(_directory, "refused.json");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--marker", NoMarkerPath,
            "--document", document,
            "--nominal-hz", "100",
            "--thresholds", WriteThresholds(),
            "--latency-ms", "1.5",
            "--latency-method", "external camera",
            "--out", output
        ]);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task ValidateCommand_VerifiesTheThresholdsHash()
    {
        var document = WriteLabDocument(0, 10, 20, 30, 40);
        var thresholds = WriteThresholds();
        var marker = WriteMarker(Sha256(thresholds));
        var output = Path.Combine(_directory, "verified.json");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--document", document,
            "--nominal-hz", "100",
            "--thresholds", thresholds,
            "--marker", marker,
            "--latency-ms", "1.5",
            "--latency-method", "external camera",
            "--out", output
        ]);

        Assert.Equal(0, exitCode);

        using var report = JsonDocument.Parse(File.ReadAllText(output));

        Assert.Equal(
            "verified",
            report.RootElement.GetProperty("verification").GetString());
        Assert.Equal(
            Path.GetFullPath(marker),
            report.RootElement.GetProperty("verificationMarkerPath").GetString());
    }

    [Fact]
    public async Task ValidateCommand_RefusesAChangedThresholdsFile()
    {
        var document = WriteLabDocument(0, 10, 20, 30, 40);
        var thresholds = WriteThresholds();
        var marker = WriteMarker(Sha256(thresholds));
        var output = Path.Combine(_directory, "changed.json");

        await File.AppendAllTextAsync(thresholds, "\n");

        var exitCode = await ResearchApplication.RunAsync(
        [
            "validate-capture",
            "--document", document,
            "--nominal-hz", "100",
            "--thresholds", thresholds,
            "--marker", marker,
            "--latency-ms", "1.5",
            "--latency-method", "external camera",
            "--out", output
        ]);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(output));
    }

    private static string Sha256(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private string WriteMarker(string thresholdsHash)
    {
        var path = Path.Combine(
            _directory,
            $"marker-{Guid.NewGuid():N}.json");
        var dummy = new string('a', 64);

        File.WriteAllText(
            path,
            JsonSerializer.Serialize(new
            {
                studyId = "uam-v0.4",
                registeredAtUtc = "2026-11-01T00:00:00Z",
                protocolSha256 = dummy,
                thresholdsSha256 = thresholdsHash,
                analysisScriptSha256 = dummy,
                analysisConfigSha256 = dummy,
                fixturesSha256 = new Dictionary<string, string>
                {
                    ["fixtures/a.json"] = dummy
                }
            }));

        return path;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UAM.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate the repository root (UAM.slnx).");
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
