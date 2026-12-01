using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 15: the analysis code is written and run against synthetic
/// data with a known effect, with zero effect and with a failing negative
/// control before any real data exists. The script is executed as it would be
/// after collection, not reimplemented in C#.
/// </summary>
public sealed class AnalysisScriptTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-analysis-script-tests",
        Guid.NewGuid().ToString("N"));

    public AnalysisScriptTests()
    {
        Directory.CreateDirectory(_directory);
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

    private JsonDocument Analyze(string fixtureName)
    {
        return AnalyzeFile(
            Path.Combine(
                RepositoryRoot(),
                "research",
                "analysis",
                "fixtures",
                fixtureName),
            Path.GetFileNameWithoutExtension(fixtureName) + "-report.json");
    }

    private JsonDocument AnalyzeFile(
        string input,
        string outputName,
        params string[] extra)
    {
        var root = RepositoryRoot();
        var output = Path.Combine(_directory, outputName);

        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("research/analysis/analyze.py");
        start.ArgumentList.Add("--input");
        start.ArgumentList.Add(input);
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "config.example.json"));
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(output);
        start.ArgumentList.Add("--allow-unverified");

        foreach (var argument in extra)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("python3 did not start.");

        process.WaitForExit(120_000);

        var stderr = process.StandardError.ReadToEnd();
        var stdout = process.StandardOutput.ReadToEnd();

        Assert.True(
            process.ExitCode == 0,
            $"analyze.py failed ({process.ExitCode}): {stderr}{stdout}");

        Assert.True(File.Exists(output), "analyze.py wrote no report.");

        return JsonDocument.Parse(File.ReadAllText(output));
    }

    private static string Sha256(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private string WriteMarker(
        string analysisScriptHash,
        string configHash,
        Dictionary<string, string> fixtures,
        string? protocolHash = null)
    {
        var marker = Path.Combine(_directory, "v0.4-registration.json");
        var dummy = new string('a', 64);

        File.WriteAllText(
            marker,
            JsonSerializer.Serialize(new
            {
                studyId = "uam-v0.4",
                registeredAtUtc = "2026-11-01T00:00:00Z",
                protocolSha256 = protocolHash ?? dummy,
                thresholdsSha256 = dummy,
                analysisScriptSha256 = analysisScriptHash,
                analysisConfigSha256 = configHash,
                fixturesSha256 = fixtures
            }));

        return marker;
    }

    [Fact]
    public void FixturesWithoutAMarker_AreReportedUnverified()
    {
        using var report = Analyze("known_effect.json");

        Assert.Equal(
            "UNVERIFIED",
            report.RootElement
                .GetProperty("verification")
                .GetProperty("status")
                .GetString());
        Assert.Equal(
            "UNVERIFIED",
            report.RootElement.GetProperty("verificationStatus").GetString());
    }

    [Fact]
    public void WithoutMarkerOrAllowUnverified_IsRefused()
    {
        var fixture = Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "fixtures",
            "known_effect.json");
        var output = Path.Combine(_directory, "unverified-refused.json");

        var (exitCode, _, stderr) = RunAnalyze(
            fixture,
            output,
            allowUnverified: false);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("allow-unverified", stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void MatchingMarker_VerifiesScriptConfigAndFixtures()
    {
        var root = RepositoryRoot();
        var script = Path.Combine(root, "research", "analysis", "analyze.py");
        var config = Path.Combine(
            root, "research", "analysis", "config.example.json");
        var fixtures = Path.Combine(root, "research", "analysis", "fixtures");
        var hashes = new Dictionary<string, string>();

        foreach (var name in new[]
                 {
                     "known_effect.json",
                     "zero_effect.json",
                     "negative_control.json"
                 })
        {
            var path = Path.Combine(fixtures, name);
            hashes[path] = Sha256(path);
        }

        var marker = WriteMarker(Sha256(script), Sha256(config), hashes);
        var input = Path.Combine(fixtures, "known_effect.json");

        using var report = AnalyzeFile(
            input,
            "verified.json",
            "--marker",
            marker);

        var verification = report.RootElement.GetProperty("verification");

        Assert.Equal("verified", verification.GetProperty("status").GetString());
        Assert.Equal(
            "verified",
            report.RootElement.GetProperty("verificationStatus").GetString());
        Assert.True(
            verification.GetProperty("checks")
                .EnumerateArray()
                .All(x => x.GetProperty("ok").GetBoolean()));
        Assert.Equal(
            5,
            verification.GetProperty("checks").GetArrayLength());
    }

    [Fact]
    public void ChangedFixtureHash_IsRefused()
    {
        var root = RepositoryRoot();
        var script = Path.Combine(root, "research", "analysis", "analyze.py");
        var config = Path.Combine(
            root, "research", "analysis", "config.example.json");
        var fixture = Path.Combine(
            root, "research", "analysis", "fixtures", "known_effect.json");
        var marker = WriteMarker(
            Sha256(script),
            Sha256(config),
            new Dictionary<string, string>
            {
                [fixture] = new string('0', 64)
            });
        var output = Path.Combine(_directory, "refused.json");

        var (exitCode, _, stderr) = RunAnalyze(
            fixture,
            output,
            allowUnverified: true,
            "--marker",
            marker);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("fixture", stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void ChangedConfigHash_IsRefused()
    {
        var root = RepositoryRoot();
        var script = Path.Combine(root, "research", "analysis", "analyze.py");
        var fixture = Path.Combine(
            root, "research", "analysis", "fixtures", "known_effect.json");
        var marker = WriteMarker(
            Sha256(script),
            new string('0', 64),
            new Dictionary<string, string> { [fixture] = Sha256(fixture) });
        var output = Path.Combine(_directory, "config-refused.json");

        var (exitCode, _, stderr) = RunAnalyze(
            fixture,
            output,
            allowUnverified: true,
            "--marker",
            marker);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("config", stderr);
        Assert.False(File.Exists(output));
    }

    private (int ExitCode, string Stdout, string Stderr) RunAnalyze(
        string input,
        string output,
        bool allowUnverified = true,
        params string[] extra)
    {
        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("research/analysis/analyze.py");
        start.ArgumentList.Add("--input");
        start.ArgumentList.Add(input);
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "config.example.json"));
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(output);

        if (allowUnverified)
        {
            start.ArgumentList.Add("--allow-unverified");
        }

        foreach (var argument in extra)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit(120_000);

        return (
            process.ExitCode,
            process.StandardOutput.ReadToEnd(),
            process.StandardError.ReadToEnd());
    }

    private static double RelativeChange(JsonDocument report)
    {
        return report.RootElement
            .GetProperty("section9")
            .GetProperty("primaryComparison")
            .GetProperty("meanRelativeChange")
            .GetDouble();
    }

    [Fact]
    public void KnownEffect_IsReportedAsPositive()
    {
        using var report = Analyze("known_effect.json");
        var root = report.RootElement;

        Assert.Equal(
            "positive",
            root.GetProperty("section9").GetProperty("conclusion").GetString());

        Assert.True(RelativeChange(report) > 0.03);

        var sections = root.GetProperty("sections")
            .EnumerateArray()
            .Select(x => x.GetInt32())
            .ToArray();

        Assert.Equal([8, 9, 15], sections);

        Assert.NotEmpty(
            root.GetProperty("section8")
                .GetProperty("directionalConsistency")
                .GetProperty("buckets")
                .EnumerateArray());

        Assert.Equal(
            3,
            root.GetProperty("section15")
                .GetProperty("participants")
                .GetArrayLength());
    }

    [Fact]
    public void PrimaryComparison_UsesTheRegisteredHierarchicalBootstrap()
    {
        using var report = Analyze("known_effect.json");
        var primary = report.RootElement
            .GetProperty("section9")
            .GetProperty("primaryComparison");

        var effects = primary.GetProperty("participantEffects")
            .EnumerateArray()
            .Select(x => x.GetProperty("meanThroughputDelta").GetDouble())
            .ToArray();

        Assert.Equal(3, effects.Length);
        Assert.Equal(
            effects.Average(),
            primary.GetProperty("meanThroughputDelta").GetDouble(),
            9);

        var resampling = primary.GetProperty("resampling");

        Assert.Equal(3, resampling.GetProperty("participantCount").GetInt32());
        Assert.Equal(2000, resampling.GetProperty("iterations").GetInt32());
        Assert.Equal(20261128, resampling.GetProperty("seed").GetInt32());
        Assert.Equal(
            "participants then sessions within participant",
            resampling.GetProperty("method").GetString());

        var low95 = primary
            .GetProperty("relativeConfidenceInterval95")[0]
            .GetDouble();
        var high95 = primary
            .GetProperty("relativeConfidenceInterval95")[1]
            .GetDouble();
        var low90 = primary
            .GetProperty("relativeConfidenceInterval90")[0]
            .GetDouble();
        var high90 = primary
            .GetProperty("relativeConfidenceInterval90")[1]
            .GetDouble();

        Assert.True(low95 <= low90);
        Assert.True(high90 <= high95);
        Assert.Equal(
            JsonValueKind.Null,
            primary.GetProperty("nOfOne").ValueKind);
    }

    [Fact]
    public void SingleParticipant_IsReportedAsDescriptiveNOfOne()
    {
        var root = RepositoryRoot();
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "research",
            "analysis",
            "fixtures",
            "known_effect.json")));

        var observations = fixture.RootElement
            .GetProperty("observations")
            .EnumerateArray()
            .Where(x => x.GetProperty("participantId").GetString() == "p1")
            .Select(x => x.Clone())
            .ToArray();

        var input = Path.Combine(_directory, "n-of-one.json");
        File.WriteAllText(
            input,
            JsonSerializer.Serialize(new { observations }));

        using var report = AnalyzeFile(input, "n-of-one-report.json");
        var primary = report.RootElement
            .GetProperty("section9")
            .GetProperty("primaryComparison");

        Assert.Equal(1, primary.GetProperty("participantCount").GetInt32());

        var nOfOne = primary.GetProperty("nOfOne");

        Assert.Equal(
            "sessions then trials within blocks",
            nOfOne.GetProperty("method").GetString());
        Assert.True(nOfOne.GetProperty("descriptiveOnly").GetBoolean());
        Assert.Equal(
            2,
            nOfOne.GetProperty("confidenceInterval95").GetArrayLength());
        Assert.Equal(
            2,
            nOfOne.GetProperty("confidenceInterval90").GetArrayLength());
    }

    [Fact]
    public void TaggedDocuments_AreExcludedFromTheAnalysis()
    {
        var root = RepositoryRoot();
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "research",
            "analysis",
            "fixtures",
            "known_effect.json")));

        var observations = fixture.RootElement
            .GetProperty("observations")
            .GetRawText();
        var expected = fixture.RootElement
            .GetProperty("observations")
            .GetArrayLength();

        var input = Path.Combine(_directory, "exclusion-input");
        Directory.CreateDirectory(input);

        File.WriteAllText(
            Path.Combine(input, "included.json"),
            $$"""{"observations":{{observations}}}""");
        File.WriteAllText(
            Path.Combine(input, "tagged.json"),
            $$"""
            {
              "exclusionReason": "pointer-confinement-unavailable",
              "observations": {{observations}}
            }
            """);

        using var report = AnalyzeFile(input, "exclusion-report.json");
        var section15 = report.RootElement.GetProperty("section15");

        Assert.Equal(1, section15.GetProperty("documentsExcluded").GetInt32());
        Assert.Equal(expected, section15.GetProperty("observationsRead").GetInt32());
    }

    [Fact]
    public void ZeroEffect_IsReportedAsANegativeResult()
    {
        using var report = Analyze("zero_effect.json");

        Assert.Equal(
            "negative",
            report.RootElement
                .GetProperty("section9")
                .GetProperty("conclusion")
                .GetString());

        Assert.InRange(RelativeChange(report), -0.03, 0.03);
    }

    [Fact]
    public void FailedNegativeControl_IsReportedAsHarmful()
    {
        using var report = Analyze("negative_control.json");
        var root = report.RootElement;

        Assert.Equal(
            "harmful",
            root.GetProperty("section9").GetProperty("conclusion").GetString());

        Assert.True(
            root.GetProperty("section9")
                .GetProperty("negativeControl")
                .GetProperty("meanRelativeChange")
                .GetDouble() > 0.03);
    }

    [Fact]
    public void MissingConfigDecision_IsRejected()
    {
        var root = RepositoryRoot();
        var config = Path.Combine(_directory, "incomplete.json");
        File.WriteAllText(config, """{ "warmUpTrialsPerBlock": 16 }""");

        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("research/analysis/analyze.py");
        start.ArgumentList.Add("--input");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "fixtures", "known_effect.json"));
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(config);
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(Path.Combine(_directory, "no-report.json"));

        using var process = Process.Start(start)!;
        process.WaitForExit(120_000);

        Assert.NotEqual(0, process.ExitCode);
        Assert.False(File.Exists(Path.Combine(_directory, "no-report.json")));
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
