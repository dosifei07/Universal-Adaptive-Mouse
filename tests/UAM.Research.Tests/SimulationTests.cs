using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 15: the simulation runs the committed analysis over many
/// seeds and reports, for every planted effect (multiples of the smallest
/// effect), the probability that the 95% interval excludes zero, the
/// probability of a positive conclusion per 9.5, and the probability of
/// equivalence per 9.5.
/// </summary>
public sealed class SimulationTests : IDisposable
{
    private static readonly double[] Multipliers = [0, 0.5, 1, 1.5, 2];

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

    private (int ExitCode, string Stdout, string Stderr) Run(
        string output,
        string config,
        params string[] extra)
    {
        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("research/analysis/simulate.py");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(config);
        start.ArgumentList.Add("--output");
        start.ArgumentList.Add(output);

        foreach (var argument in extra)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("python3 did not start.");

        process.WaitForExit(120_000);

        return (
            process.ExitCode,
            process.StandardOutput.ReadToEnd(),
            process.StandardError.ReadToEnd());
    }

    private string Simulate()
    {
        var output = Path.Combine(_directory, "report.json");
        var (exitCode, stdout, stderr) = Run(
            output,
            Path.Combine(
                RepositoryRoot(),
                "research",
                "analysis",
                "config.example.json"),
            "--participants", "1,3",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--bootstrap-iterations", "50");

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");
        Assert.True(File.Exists(output), "simulate.py wrote no report.");

        return File.ReadAllText(output);
    }

    [Fact]
    public void Simulation_ReportsThreeRatesForEveryPlantedEffect()
    {
        using var report = JsonDocument.Parse(Simulate());
        var root = report.RootElement;

        Assert.Equal("simulate", root.GetProperty("command").GetString());
        Assert.Equal(2, root.GetProperty("seeds").GetInt32());
        Assert.Equal(50, root.GetProperty("bootstrapIterations").GetInt32());

        var cells = root.GetProperty("results").EnumerateArray().ToList();

        Assert.Equal(2, cells.Count);
        Assert.Contains(cells, cell =>
            cell.GetProperty("participantCount").GetInt32() == 1);

        foreach (var cell in cells)
        {
            Assert.Equal(16, cell.GetProperty("trialsPerBlock").GetInt32());

            var effects = cell.GetProperty("byEffectMultiple")
                .EnumerateArray()
                .ToList();

            Assert.Equal(Multipliers.Length, effects.Count);

            for (var index = 0; index < Multipliers.Length; index++)
            {
                Assert.Equal(
                    Multipliers[index],
                    effects[index].GetProperty("effectMultiple").GetDouble(),
                    9);
                Assert.Equal(2, effects[index].GetProperty("runs").GetInt32());

                foreach (var key in new[]
                         {
                             "p95ExcludesZero",
                             "pPositive",
                             "pEquivalence"
                         })
                {
                    Assert.InRange(
                        effects[index].GetProperty(key).GetDouble(),
                        0,
                        1);
                }
            }
        }

        Assert.Equal(
            3,
            root.GetProperty("criteria").EnumerateObject().Count());
    }

    [Fact]
    public void Simulation_RequiresTheNoiseConfigValues()
    {
        var config = Path.Combine(_directory, "config.json");
        var source = JsonNode.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "config.example.json")))!.AsObject();

        source.Remove("simulationParticipantNoiseSd");
        File.WriteAllText(config, source.ToJsonString());

        var output = Path.Combine(_directory, "missing-noise.json");
        var (exitCode, _, stderr) = Run(
            output,
            config,
            "--participants", "1",
            "--trials-per-block", "16",
            "--seeds", "1",
            "--bootstrap-iterations", "10");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("simulationParticipantNoiseSd", stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Simulation_IsIdenticalForAnyJobCount()
    {
        var output = Path.Combine(_directory, "jobs.json");
        var config = Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "config.example.json");
        var common = new[]
        {
            "--participants", "1,3",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--bootstrap-iterations", "50"
        };

        var single = string.Join(
            "|",
            common.Concat(new[] { "--jobs", "1" }));
        var parallel = string.Join(
            "|",
            common.Concat(new[] { "--jobs", "3" }));

        var first = Path.Combine(_directory, "jobs-1.json");
        var second = Path.Combine(_directory, "jobs-3.json");

        Assert.Equal(
            0,
            Run(first, config, single.Split('|')).ExitCode);
        Assert.Equal(
            0,
            Run(second, config, parallel.Split('|')).ExitCode);

        using var a = JsonDocument.Parse(File.ReadAllText(first));
        using var b = JsonDocument.Parse(File.ReadAllText(second));

        Assert.Equal(
            a.RootElement.GetProperty("results").GetRawText(),
            b.RootElement.GetProperty("results").GetRawText());
    }

    [Fact]
    public void Simulation_IsDeterministicForTheSameSeeds()
    {
        using var first = JsonDocument.Parse(Simulate());
        using var second = JsonDocument.Parse(Simulate());

        Assert.Equal(
            first.RootElement.GetProperty("results").GetRawText(),
            second.RootElement.GetProperty("results").GetRawText());
    }

    [Fact]
    public void Config_MarksTheNoiseValuesAsPlaceholders()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "config.example.json")));

        Assert.True(
            config.RootElement
                .GetProperty("simulationNoisePlaceholders")
                .GetBoolean());

        var note = config.RootElement
            .GetProperty("simulationNoiseNote")
            .GetString()!;

        Assert.Contains("placeholder", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not measured", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Documentation_GivesTheFinalRunCommand()
    {
        var text = File.ReadAllText(Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "README.md"));

        Assert.Contains("simulate.py", text);
        Assert.Contains("--participants 1,3,6,9,12", text);
        Assert.Contains("--trials-per-block 48,96,192", text);
        Assert.Contains("--seeds 1000", text);
        Assert.Contains("--bootstrap-iterations 2000", text);
        Assert.Contains("runtime", text, StringComparison.OrdinalIgnoreCase);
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
