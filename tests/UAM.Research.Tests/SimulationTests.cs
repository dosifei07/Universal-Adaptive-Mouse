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
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--methods", "bootstrap,permutation,tInterval",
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

        var criteria = root.GetProperty("criteria");

        foreach (var key in new[]
                 {
                     "p95ExcludesZero",
                     "pPositive",
                     "pEquivalence"
                 })
        {
            Assert.True(criteria.TryGetProperty(key, out _));
        }
    }

    [Fact]
    public void Simulation_ReportsAllThreeMethodsOnTheSameGrid()
    {
        using var report = JsonDocument.Parse(Simulate());

        foreach (var cell in report.RootElement
                     .GetProperty("results")
                     .EnumerateArray())
        {
            foreach (var effect in cell.GetProperty("byEffectMultiple")
                         .EnumerateArray())
            {
                var methods = effect.GetProperty("methods");

                Assert.Equal(3, methods.EnumerateObject().Count());

                foreach (var name in new[]
                         {
                             "bootstrap",
                             "permutation",
                             "tInterval"
                         })
                {
                    var method = methods.GetProperty(name);

                    foreach (var key in new[]
                             {
                                 "p95ExcludesZero",
                                 "pPositive",
                                 "pEquivalence"
                             })
                    {
                        Assert.InRange(
                            method.GetProperty(key).GetDouble(),
                            0,
                            1);
                    }
                }

                Assert.Equal(
                    effect.GetProperty("p95ExcludesZero").GetDouble(),
                    methods.GetProperty("bootstrap")
                        .GetProperty("p95ExcludesZero")
                        .GetDouble(),
                    12);
            }
        }
    }

    private (string Report, string Stdout) SimulateWithOutput(
        Action<JsonObject> mutate,
        params string[] extra)
    {
        var config = WriteConfig(mutate);
        var output = Path.Combine(
            _directory,
            $"custom-{Guid.NewGuid():N}.json");

        var (exitCode, stdout, stderr) = Run(output, config, extra);

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");

        return (File.ReadAllText(output), stdout);
    }

    private string SimulateWith(Action<JsonObject> mutate, params string[] extra)
    {
        return SimulateWithOutput(mutate, extra).Report;
    }

    [Fact]
    public void Console_PrintsOneLinePerMethodAndCell()
    {
        var (_, stdout) = SimulateWithOutput(
            config =>
            {
                config["participantEffectSd"] = 0.2;
                config["sessionConditionNoiseSd"] = 0.0;
                config["blockNoiseSd"] = 0.0;
                config["driftAprimeRelativeChange"] = 0.0;
            },
            "--participants", "1,3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--methods", "bootstrap,permutation,tInterval",
            "--bootstrap-iterations", "20",
            "--jobs", "1");

        var lines = stdout.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(6, lines.Length);

        foreach (var line in lines)
        {
            Assert.Matches(
                @"^participants=\d+ sessions=4 trials=16 "
                + @"(bootstrap|permutation|tInterval) "
                + @"p95_0x=\d\.\d{3}\+/-0\.\d{3} "
                + @"p95_1x=\d\.\d{3}\+/-0\.\d{3} "
                + @"eq_0x=\d\.\d{3}\+/-0\.\d{3} "
                + @"eq_1x=\d\.\d{3}\+/-0\.\d{3}",
                line);
        }

        var nOfOneLines = lines
            .Where(line => line.StartsWith("participants=1 "))
            .ToList();
        var groupLines = lines
            .Where(line => line.StartsWith("participants=3 "))
            .ToList();

        Assert.Equal(3, nOfOneLines.Count);
        Assert.Equal(3, groupLines.Count);
        Assert.All(
            nOfOneLines,
            line => Assert.DoesNotContain("participantCorrectSign", line));
        Assert.All(groupLines, line =>
        {
            Assert.Contains("participantCorrectSign_0x=", line);
            Assert.Contains("participantCorrectSign_1x=", line);
        });
    }

    [Fact]
    public void NOfOne_IsScoredAgainstItsOwnTrueEffect()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            config =>
            {
                config["participantEffectSd"] = 0.2;
                config["sessionConditionNoiseSd"] = 0.0;
                config["blockNoiseSd"] = 0.0;
                config["driftAprimeRelativeChange"] = 0.0;
            },
            "--participants", "1",
            "--sessions-per-participant", "4",
            "--trials-per-block", "48",
            "--seeds", "10",
            "--methods", "bootstrap,permutation,tInterval",
            "--bootstrap-iterations", "200",
            "--jobs", "1"));

        var effects = report.RootElement.GetProperty("results")[0]
            .GetProperty("byEffectMultiple")
            .EnumerateArray()
            .ToList();

        Assert.All(effects, effect =>
        {
            var nOfOne = effect.GetProperty("nOfOne");

            Assert.NotEqual(JsonValueKind.Null, nOfOne.ValueKind);
            Assert.True(nOfOne.GetProperty("trueEffectSd").GetDouble() > 0);

            foreach (var name in new[]
                     {
                         "bootstrap",
                         "permutation",
                         "tInterval"
                     })
            {
                var method = nOfOne.GetProperty("byMethod")
                    .GetProperty(name);

                Assert.InRange(
                    method.GetProperty("coverage").GetDouble(), 0, 1);
                Assert.InRange(
                    method.GetProperty("coverageStandardError").GetDouble(),
                    0,
                    0.5);
                Assert.InRange(
                    method.GetProperty("correctSign").GetDouble(), 0, 1);
                Assert.InRange(
                    method.GetProperty("correctSignStandardError").GetDouble(),
                    0,
                    0.5);
            }
        });
    }

    [Fact]
    public void NGreaterThanOne_ReportsPerParticipantCorrectSign()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            config =>
            {
                config["participantEffectSd"] = 0.2;
                config["sessionConditionNoiseSd"] = 0.0;
                config["blockNoiseSd"] = 0.0;
                config["driftAprimeRelativeChange"] = 0.0;
            },
            "--participants", "3,12",
            "--sessions-per-participant", "4",
            "--trials-per-block", "48",
            "--seeds", "6",
            "--methods", "bootstrap,permutation,tInterval",
            "--bootstrap-iterations", "100",
            "--jobs", "1"));

        foreach (var effect in report.RootElement.GetProperty("results")
                     .EnumerateArray()
                     .SelectMany(cell => cell
                         .GetProperty("byEffectMultiple")
                         .EnumerateArray()))
        {
            var signal = effect.GetProperty("participantCorrectSign");

            Assert.True(
                signal.GetProperty("eligibleParticipants").GetInt32() > 0);

            foreach (var name in new[]
                     {
                         "bootstrap",
                         "permutation",
                         "tInterval"
                     })
            {
                var method = signal.GetProperty("byMethod").GetProperty(name);

                Assert.InRange(method.GetProperty("rate").GetDouble(), 0, 1);
                Assert.InRange(
                    method.GetProperty("standardError").GetDouble(),
                    0,
                    0.5);
            }
        }
    }

    [Fact]
    public void EveryRate_HasAMonteCarloStandardError()
    {
        using var report = JsonDocument.Parse(Simulate());

        foreach (var effect in report.RootElement.GetProperty("results")
                     .EnumerateArray()
                     .SelectMany(cell => cell
                         .GetProperty("byEffectMultiple")
                         .EnumerateArray()))
        {
            foreach (var name in new[]
                     {
                         "bootstrap",
                         "permutation",
                         "tInterval"
                     })
            {
                var method = effect.GetProperty("methods").GetProperty(name);

                foreach (var key in new[]
                         {
                             "p95ExcludesZero",
                             "pPositive",
                             "pEquivalence"
                         })
                {
                    Assert.True(method.TryGetProperty(
                        key + "StandardError", out var error));
                    Assert.InRange(error.GetDouble(), 0, 0.5);
                }
            }
        }
    }

    [Fact]
    public void DefaultGrid_KeepsTheTrialCounts()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            _ => { },
            "--seeds", "1",
            "--bootstrap-iterations", "10",
            "--jobs", "1"));

        var cells = report.RootElement.GetProperty("results")
            .EnumerateArray()
            .ToList();

        Assert.Equal(
            [1, 3, 6, 9, 12],
            cells.Select(x => x.GetProperty("participantCount").GetInt32())
                .Distinct()
                .Order());
        Assert.Equal(
            [48, 96, 192],
            cells.Select(x => x.GetProperty("trialsPerBlock").GetInt32())
                .Distinct()
                .Order());
        Assert.Equal(
            [4, 6, 8, 12],
            cells.Select(x => x.GetProperty("sessionsPerParticipant").GetInt32())
                .Distinct()
                .Order());
    }

    [Fact]
    public void NOfOneFourSessions_CannotExcludeZeroUnderPermutation()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            _ => { },
            "--participants", "1",
            "--sessions-per-participant", "4",
            "--trials-per-block", "48",
            "--seeds", "5",
            "--bootstrap-iterations", "50",
            "--jobs", "1"));

        foreach (var effect in report.RootElement.GetProperty("results")[0]
                     .GetProperty("byEffectMultiple")
                     .EnumerateArray())
        {
            var permutation = effect.GetProperty("methods")
                .GetProperty("permutation");

            Assert.Equal(0.0, permutation
                .GetProperty("p95ExcludesZero")
                .GetDouble(), 12);
        }

        Assert.Equal(
            0.125,
            report.RootElement.GetProperty("results")[0]
                .GetProperty("minimumAttainableP")
                .GetDouble(),
            12);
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
            "--sessions-per-participant", "4",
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

    private static JsonObject LoadConfig() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "config.example.json")))!.AsObject();

    private string WriteConfig(Action<JsonObject> mutate)
    {
        var config = LoadConfig();
        mutate(config);

        var path = Path.Combine(
            _directory,
            $"config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, config.ToJsonString());
        return path;
    }

    [Fact]
    public void ZeroExtraTerms_ReproduceThePreviousResults()
    {
        // With no exactly-zero participants (the fraction at 0) every number
        // must equal the pre-multiplicity simulation exactly.
        // Pin the three simulation noise terms to the values this baseline
        // matrix was computed under; the committed config now carries the
        // measured pilot values, which would otherwise change the matrix.
        var config = WriteConfig(node =>
        {
            node["simulationParticipantNoiseSd"] = 0.05;
            node["simulationSessionNoiseSd"] = 0.03;
            node["simulationTrialNoiseSd"] = 0.10;
            node["participantEffectSd"] = 0.0;
            node["sessionConditionNoiseSd"] = 0.0;
            node["blockNoiseSd"] = 0.0;
            node["driftAprimeRelativeChange"] = 0.0;
            node["zeroEffectParticipantFraction"] = 0.0;
        });
        var output = Path.Combine(_directory, "baseline.json");

        var (exitCode, stdout, stderr) = Run(
            output,
            config,
            "--participants", "1,3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "3",
            "--methods", "bootstrap,permutation,tInterval",
            "--bootstrap-iterations", "100",
            "--jobs", "1");

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");

        using var report = JsonDocument.Parse(File.ReadAllText(output));
        var expected = new Dictionary<int, double[][]>
        {
            [1] =
            [
                [0, 0, 1.0 / 3],
                [1.0 / 3, 0, 2.0 / 3],
                [1.0 / 3, 1.0 / 3, 0],
                [2.0 / 3, 2.0 / 3, 0],
                [1, 1, 0]
            ],
            [3] =
            [
                [1.0 / 3, 0, 2.0 / 3],
                [0, 0, 1],
                [1.0 / 3, 0, 1.0 / 3],
                [1, 1, 0],
                [1, 1, 0]
            ]
        };

        foreach (var cell in report.RootElement
                     .GetProperty("results")
                     .EnumerateArray())
        {
            var participantCount = cell
                .GetProperty("participantCount")
                .GetInt32();
            var effects = cell.GetProperty("byEffectMultiple")
                .EnumerateArray()
                .ToList();

            for (var index = 0; index < effects.Count; index++)
            {
                Assert.Equal(
                    expected[participantCount][index][0],
                    effects[index].GetProperty("p95ExcludesZero").GetDouble(),
                    12);
                Assert.Equal(
                    expected[participantCount][index][1],
                    effects[index].GetProperty("pPositive").GetDouble(),
                    12);
                Assert.Equal(
                    expected[participantCount][index][2],
                    effects[index].GetProperty("pEquivalence").GetDouble(),
                    12);
            }
        }
    }

    [Fact]
    public void ParticipantEffect_LowersPowerAsShrinksN()
    {
        var config = WriteConfig(node =>
        {
            node["participantEffectSd"] = 0.08;
            node["sessionConditionNoiseSd"] = 0.0;
            node["blockNoiseSd"] = 0.0;
            node["driftAprimeRelativeChange"] = 0.0;
        });
        var output = Path.Combine(_directory, "power.json");

        var (exitCode, stdout, stderr) = Run(
            output,
            config,
            "--participants", "3,12",
            "--sessions-per-participant", "4",
            "--trials-per-block", "48",
            "--seeds", "40",
            "--methods", "bootstrap,permutation,tInterval",
            "--bootstrap-iterations", "200",
            "--jobs", "1");

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");

        using var report = JsonDocument.Parse(File.ReadAllText(output));
        var powers = report.RootElement.GetProperty("results")
            .EnumerateArray()
            .ToDictionary(
                cell => cell.GetProperty("participantCount").GetInt32(),
                cell => cell.GetProperty("byEffectMultiple")
                    .EnumerateArray()
                    .Single(effect => effect
                        .GetProperty("effectMultiple")
                        .GetDouble() == 1.0)
                    .GetProperty("pPositive")
                    .GetDouble());

        Assert.True(
            powers[3] < powers[12],
            $"power at N=3 ({powers[3]}) should be below N=12 ({powers[12]})");
    }

    [Fact]
    public void Simulation_RequiresTheZeroEffectFraction()
    {
        var config = WriteConfig(
            node => node.Remove("zeroEffectParticipantFraction"));
        var output = Path.Combine(_directory, "missing-zero-fraction.json");

        var (exitCode, _, stderr) = Run(
            output,
            config,
            "--participants", "1",
            "--trials-per-block", "16",
            "--seeds", "1",
            "--bootstrap-iterations", "10");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("zeroEffectParticipantFraction", stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void ZeroEffectFraction_AtZeroReportsNoExactlyZeroParticipant()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            node =>
            {
                node["zeroEffectParticipantFraction"] = 0.0;
                // Keep a non-zero participant-effect SD so the zero-effect
                // multiplier does not itself make every participant exactly
                // zero; this test is about the explicit zero fraction.
                node["participantEffectSd"] = 0.05;
            },
            "--participants", "3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--bootstrap-iterations", "20",
            "--jobs", "1"));

        Assert.Equal(
            0.0,
            report.RootElement
                .GetProperty("zeroEffectParticipantFraction")
                .GetDouble(),
            12);

        foreach (var (_, method) in MethodsOf(report))
        {
            Assert.Equal(
                0,
                method.GetProperty("zeroEffectParticipantCount").GetInt32());
            Assert.Equal(
                JsonValueKind.Null,
                method.GetProperty("zeroEffectPerPersonFalseClaimRate")
                    .ValueKind);
        }
    }

    [Fact]
    public void ZeroEffectFraction_AtOneMakesEveryParticipantExactlyZero()
    {
        using var report = JsonDocument.Parse(SimulateWith(
            node => node["zeroEffectParticipantFraction"] = 1.0,
            "--participants", "3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--bootstrap-iterations", "20",
            "--jobs", "1"));

        foreach (var (name, method) in MethodsOf(report))
        {
            // 3 participants over 2 seeds at every planted effect.
            Assert.Equal(
                6,
                method.GetProperty("zeroEffectParticipantCount").GetInt32());

            var rate = method
                .GetProperty("zeroEffectPerPersonFalseClaimRate")
                .GetDouble();
            var holm = method
                .GetProperty("zeroEffectHolmPerPersonFalseClaimRate")
                .GetDouble();
            var anyRun = method
                .GetProperty("zeroEffectAnyFalseClaimRunShare")
                .GetDouble();

            Assert.InRange(rate, 0, 1);
            Assert.InRange(holm, 0, 1);
            Assert.InRange(anyRun, 0, 1);

            if (name == "tInterval")
            {
                Assert.True(
                    holm <= rate + 1e-12,
                    $"Holm rate {holm} should not exceed {rate} for {name}");
            }
        }
    }

    private static IEnumerable<(string Name, JsonElement method)> MethodsOf(
        JsonDocument report)
    {
        foreach (var effect in report.RootElement
                     .GetProperty("results")
                     .EnumerateArray()
                     .SelectMany(cell => cell
                         .GetProperty("byEffectMultiple")
                         .EnumerateArray()))
        {
            foreach (var method in effect
                         .GetProperty("methods")
                         .EnumerateObject())
            {
                yield return (method.Name, method.Value);
            }
        }
    }

    [Fact]
    public void Simulation_RequiresTheExtendedConfigValues()
    {
        var config = WriteConfig(node => node.Remove("participantEffectSd"));
        var output = Path.Combine(_directory, "missing-effect.json");

        var (exitCode, _, stderr) = Run(
            output,
            config,
            "--participants", "1",
            "--trials-per-block", "16",
            "--seeds", "1",
            "--bootstrap-iterations", "10");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("participantEffectSd", stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Drift_IsAppliedToTheReturnToBaselineBlock()
    {
        var script = $"""
            import sys
            sys.path.insert(0, 'research/analysis')
            import simulate
            rows = simulate.generate(1, 1, 8, 0.0, 16, (0.0, 0.0, 0.0), 0.0, 0.0, 0.0, 0.2)
            baseline = [r for r in rows if r['condition'] == 'a' and not r['isReturnToBaseline']]
            drift = [r for r in rows if r['isReturnToBaseline']]
            assert len(drift) == len(baseline)
            for before, after in zip(baseline, drift):
                assert abs(after['acquisitionTimeMs'] - before['acquisitionTimeMs'] * 1.2) < 1e-9
            print('ok')
            """;

        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);

        using var process = Process.Start(start)!;
        process.WaitForExit(60_000);
        var stderr = process.StandardError.ReadToEnd();

        Assert.True(process.ExitCode == 0, stderr);
        Assert.Equal("ok", process.StandardOutput.ReadToEnd().Trim());
    }

    [Fact]
    public void Config_RecordsMeasuredPilotNoise()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "config.example.json")));

        Assert.False(
            config.RootElement
                .GetProperty("simulationNoisePlaceholders")
                .GetBoolean());

        var note = config.RootElement
            .GetProperty("simulationNoiseNote")
            .GetString()!;

        Assert.Contains("pilot", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.061", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.327", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Methods_DefaultSkipsBootstrapAndNeedsNoIterationCount()
    {
        var output = Path.Combine(_directory, "default-methods.json");

        var (exitCode, stdout, stderr) = Run(
            output,
            Path.Combine(
                RepositoryRoot(),
                "research",
                "analysis",
                "config.example.json"),
            "--participants", "3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "2",
            "--jobs", "1");

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");

        using var report = JsonDocument.Parse(File.ReadAllText(output));
        var root = report.RootElement;

        Assert.Equal(
            ["permutation", "tInterval"],
            root.GetProperty("methods")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .ToList());
        Assert.Equal(
            JsonValueKind.Null,
            root.GetProperty("bootstrapIterations").ValueKind);

        var effect = root.GetProperty("results")[0]
            .GetProperty("byEffectMultiple")[0];

        Assert.Equal(
            2,
            effect.GetProperty("methods").EnumerateObject().Count());
        Assert.Equal(
            JsonValueKind.Null,
            effect.GetProperty("p95ExcludesZero").ValueKind);
    }

    [Fact]
    public void Methods_SelectedMethodsAreIdenticalWithAndWithoutBootstrap()
    {
        var common = new[]
        {
            "--participants", "3",
            "--sessions-per-participant", "4",
            "--trials-per-block", "16",
            "--seeds", "3",
            "--jobs", "1"
        };

        using var withBootstrap = JsonDocument.Parse(SimulateWith(
            _ => { },
            common.Concat(new[]
            {
                "--methods", "bootstrap,permutation,tInterval",
                "--bootstrap-iterations", "40"
            }).ToArray()));
        using var withoutBootstrap = JsonDocument.Parse(SimulateWith(
            _ => { },
            common.Concat(new[] { "--methods", "tInterval,permutation" })
                .ToArray()));

        var first = withBootstrap.RootElement.GetProperty("results")
            .EnumerateArray()
            .ToList();
        var second = withoutBootstrap.RootElement.GetProperty("results")
            .EnumerateArray()
            .ToList();

        Assert.Equal(first.Count, second.Count);

        for (var cell = 0; cell < first.Count; cell++)
        {
            var a = first[cell].GetProperty("byEffectMultiple")
                .EnumerateArray()
                .ToList();
            var b = second[cell].GetProperty("byEffectMultiple")
                .EnumerateArray()
                .ToList();

            Assert.Equal(a.Count, b.Count);

            for (var effect = 0; effect < a.Count; effect++)
            {
                foreach (var name in new[] { "permutation", "tInterval" })
                {
                    Assert.Equal(
                        a[effect].GetProperty("methods")
                            .GetProperty(name)
                            .GetRawText(),
                        b[effect].GetProperty("methods")
                            .GetProperty(name)
                            .GetRawText());
                }
            }
        }
    }

    [Fact]
    public void Methods_RejectAnUnknownName()
    {
        var output = Path.Combine(_directory, "unknown-method.json");

        var (exitCode, _, stderr) = Run(
            output,
            Path.Combine(
                RepositoryRoot(),
                "research",
                "analysis",
                "config.example.json"),
            "--participants", "1",
            "--trials-per-block", "16",
            "--seeds", "1",
            "--methods", "bootstrap,holm");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("holm", stderr);
        Assert.False(File.Exists(output));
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
        Assert.Contains("--participants 1", text);
        Assert.Contains("--sessions-per-participant 12", text);
        Assert.Contains("--trials-per-block 80", text);
        Assert.Contains("--seeds 1000", text);
        Assert.Contains("--methods tInterval,permutation,bootstrap", text);
        Assert.Contains("--bootstrap-iterations 2000", text);
        Assert.Contains("--jobs 12", text);
        Assert.Contains("runtime", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Simulation_AcceptsACustomEffectGridForThePowerCurve()
    {
        var output = Path.Combine(_directory, "power-curve.json");
        var (exitCode, stdout, stderr) = Run(
            output,
            Path.Combine(
                RepositoryRoot(),
                "research",
                "analysis",
                "config.example.json"),
            "--participants", "1",
            "--sessions-per-participant", "12",
            "--trials-per-block", "16",
            "--seeds", "1",
            "--methods", "tInterval",
            "--effect-multiples", "0,1.6666667,2.6666667");

        Assert.True(exitCode == 0, $"simulate.py failed: {stderr}{stdout}");

        using var report = JsonDocument.Parse(File.ReadAllText(output));
        var multipliers = report.RootElement
            .GetProperty("effectMultipliers")
            .EnumerateArray()
            .Select(x => x.GetDouble())
            .ToArray();

        Assert.Equal([0.0, 1.6666667, 2.6666667], multipliers);
        Assert.Equal(
            3,
            report.RootElement
                .GetProperty("results")[0]
                .GetProperty("byEffectMultiple")
                .GetArrayLength());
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
