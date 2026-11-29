using System.Diagnostics;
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
        var root = RepositoryRoot();
        var output = Path.Combine(
            _directory,
            Path.GetFileNameWithoutExtension(fixtureName) + "-report.json");

        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("research/analysis/analyze.py");
        start.ArgumentList.Add("--input");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "fixtures", fixtureName));
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "config.example.json"));
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(output);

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
