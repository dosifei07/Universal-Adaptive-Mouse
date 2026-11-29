using System.Diagnostics;
using System.Text.Json;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 15: before registration, a simulation over many seeds on
/// the committed analysis script reports the false-positive rate on zero-effect
/// data and the power at the smallest effect of interest for candidate N and
/// trials per block.
/// </summary>
public sealed class SimulationTests : IDisposable
{
    private static readonly string[] RequiredKeys =
    [
        "zeroEffectFalsePositiveRate",
        "zeroEffectEquivalenceRate",
        "powerAtSmallestEffect"
    ];

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-simulation-tests",
        Guid.NewGuid().ToString("N"));

    public SimulationTests()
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

    private string Simulate(string outputName)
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

        start.ArgumentList.Add("research/analysis/simulate.py");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(
            Path.Combine("research", "analysis", "config.example.json"));
        start.ArgumentList.Add("--participants");
        start.ArgumentList.Add("3");
        start.ArgumentList.Add("--trials-per-block");
        start.ArgumentList.Add("16");
        start.ArgumentList.Add("--seeds");
        start.ArgumentList.Add("6");
        start.ArgumentList.Add("--bootstrap-iterations");
        start.ArgumentList.Add("100");
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(output);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("python3 did not start.");

        process.WaitForExit(120_000);

        var stderr = process.StandardError.ReadToEnd();
        var stdout = process.StandardOutput.ReadToEnd();

        Assert.True(
            process.ExitCode == 0,
            $"simulate.py failed ({process.ExitCode}): {stderr}{stdout}");

        Assert.True(File.Exists(output), "simulate.py wrote no report.");

        return File.ReadAllText(output);
    }

    [Fact]
    public void Simulation_ReportsFalsePositiveRateAndPower()
    {
        using var report = JsonDocument.Parse(Simulate("report.json"));
        var root = report.RootElement;

        Assert.Equal("simulate", root.GetProperty("command").GetString());
        Assert.Equal(6, root.GetProperty("seeds").GetInt32());
        Assert.Equal(100, root.GetProperty("bootstrapIterations").GetInt32());

        var result = Assert.Single(
            root.GetProperty("results").EnumerateArray());

        Assert.Equal(3, result.GetProperty("participantCount").GetInt32());
        Assert.Equal(16, result.GetProperty("trialsPerBlock").GetInt32());

        foreach (var key in RequiredKeys)
        {
            var rate = result.GetProperty(key).GetDouble();

            Assert.InRange(rate, 0, 1);
        }

        Assert.NotEmpty(
            root.GetProperty("criteria")
                .GetProperty("falsePositive")
                .GetString()!);
    }

    [Fact]
    public void Simulation_IsDeterministicForTheSameSeeds()
    {
        using var first = JsonDocument.Parse(Simulate("first.json"));
        using var second = JsonDocument.Parse(Simulate("second.json"));

        Assert.Equal(
            first.RootElement.GetProperty("results").GetRawText(),
            second.RootElement.GetProperty("results").GetRawText());
    }

    [Fact]
    public void Documentation_DescribesTheSimulationCommand()
    {
        var readme = Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "README.md");

        var text = File.ReadAllText(readme);

        Assert.Contains("simulate.py", text);
        Assert.Contains("--participants", text);
        Assert.Contains("--seeds", text);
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
