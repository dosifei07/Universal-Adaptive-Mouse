using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;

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
        // Default to "no marker" so tests do not depend on the repository's
        // own registration marker. An explicit --marker in extra wins.
        start.ArgumentList.Add("--marker");
        start.ArgumentList.Add(
            Path.Combine(_directory, "no-marker", "v0.4-registration.json"));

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

        // Default to "no marker" so tests do not depend on the repository's
        // own registration marker. An explicit --marker in extra wins.
        start.ArgumentList.Add("--marker");
        start.ArgumentList.Add(
            Path.Combine(_directory, "no-marker", "v0.4-registration.json"));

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
    public void PrimaryComparison_ReportsTheRegisteredSensitivityAnalyses()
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

        Assert.Equal(
            "sessions",
            primary.GetProperty("decisionUnit").GetString());
        Assert.Equal(
            2,
            primary.GetProperty("decisionInterval95").GetArrayLength());
        Assert.Equal(
            2,
            primary.GetProperty("decisionInterval90").GetArrayLength());
        Assert.Equal(
            2,
            primary.GetProperty("relativeDecisionInterval90").GetArrayLength());

        var sensitivity = report.RootElement
            .GetProperty("section9")
            .GetProperty("sensitivityAnalyses");

        Assert.True(
            sensitivity.GetProperty("tInterval")
                .GetProperty("governsConclusion")
                .GetBoolean());
        Assert.False(
            sensitivity.GetProperty("bootstrap")
                .GetProperty("governsConclusion")
                .GetBoolean());
        Assert.True(
            sensitivity.GetProperty("bootstrap")
                .GetProperty("descriptiveOnly")
                .GetBoolean());
        Assert.False(
            sensitivity.GetProperty("permutation")
                .GetProperty("governsConclusion")
                .GetBoolean());
        Assert.Equal(
            "session-level t interval",
            report.RootElement
                .GetProperty("section9")
                .GetProperty("conclusionInterval")
                .GetString());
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

    [Theory]
    [InlineData("missing-participant.json", "participantId")]
    [InlineData("missing-session.json", "sessionId")]
    [InlineData("missing-direction.json", "directionDegrees")]
    public void MissingRequiredObservationField_IsRefused(
        string fixtureName,
        string field)
    {
        var input = Path.Combine(
            RepositoryRoot(),
            "research",
            "analysis",
            "fixtures",
            "invalid",
            fixtureName);
        var output = Path.Combine(_directory, $"invalid-{field}.json");

        var (exitCode, _, stderr) = RunAnalyze(input, output);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(field, stderr);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void SectorCoverage_ReportsAllSectorsWithoutWarnings()
    {
        using var report = Analyze("known_effect.json");
        var coverage = report.RootElement
            .GetProperty("section9")
            .GetProperty("sectorCoverage");

        Assert.Equal(8, coverage.GetProperty("requiredSectorCount").GetInt32());
        Assert.Equal(0, coverage.GetProperty("warnings").GetArrayLength());
        Assert.All(
            coverage.GetProperty("groups").EnumerateArray(),
            group => Assert.Equal(
                8,
                group.GetProperty("sectorCount").GetInt32()));
    }

    [Fact]
    public void SectorCoverage_WarnsWhenAParticipantConditionMissesASector()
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
            .Where(x => !(
                x.GetProperty("participantId").GetString() == "p1" &&
                x.GetProperty("condition").GetString() == "d" &&
                x.GetProperty("directionDegrees").GetDouble() == 0.0))
            .Select(x => x.Clone())
            .ToArray();

        var input = Path.Combine(_directory, "coverage.json");
        File.WriteAllText(
            input,
            JsonSerializer.Serialize(new { observations }));

        using var report = AnalyzeFile(input, "coverage-report.json");
        var coverage = report.RootElement
            .GetProperty("section9")
            .GetProperty("sectorCoverage");

        var warning = Assert.Single(
            coverage.GetProperty("warnings").EnumerateArray(),
            x => x.GetProperty("participantId").GetString() == "p1" &&
                 x.GetProperty("condition").GetString() == "d");

        Assert.Equal(7, warning.GetProperty("sectorCount").GetInt32());
        Assert.Equal(
            0,
            warning.GetProperty("missingSectors")[0].GetInt32());
    }

    [Fact]
    public async Task ExportedBlocks_MatchBlockMetricsPerBlock()
    {
        var database = Path.Combine(_directory, "parity.db");
        var blocksDirectory = Path.Combine(_directory, "parity-blocks");
        var start = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        await using (var store = new TrainingStore(database))
        {
            await store.InitializeAsync();

            var rows = new List<TrainingObservation>();

            foreach (var condition in new[]
                     {
                         StudyCondition.A,
                         StudyCondition.D
                     })
            {
                for (var trial = 0; trial < 24; trial++)
                {
                    rows.Add(new TrainingObservation
                    {
                        SessionId = "parity-session",
                        GameId = "uam-lab",
                        ScenarioId = "2d-flick-grid",
                        ParticipantId = "parity-participant",
                        TimestampUtc = start.AddSeconds(trial),
                        DirectionDegrees = (trial % 8) * 45.0,
                        SpeedPixelsPerSecond = 650,
                        SignedErrorRatio = 0.04 + (trial % 3) * 0.01,
                        AcquisitionTimeMs = 280 + (trial % 5) * 10,
                        Hit = trial % 4 != 0,
                        MovementKind = MovementKind.Flick,
                        Condition = condition,
                        StudyPhase = StudyPhase.Experimental,
                        BlockIndex = 1,
                        TrialIndex = trial,
                        StudyId = StudyIds.UamV04,
                        GainWindowMilliseconds = 40,
                        TargetDistancePixels = 120 + (trial % 2) * 30,
                        TargetDiameterPixels = 20,
                        AppliedGains = condition == StudyCondition.D
                            ? new LabGainSet
                            {
                                GlobalGain = 1.0,
                                DirectionalGains = Enumerable.Range(0, 8)
                                    .ToDictionary(x => x, _ => 1.01),
                                SpeedGains = Enum.GetValues<SpeedBand>()
                                    .ToDictionary(x => x, _ => 0.99)
                            }
                            : null
                    });
                }
            }

            await store.SaveObservationsAsync(rows);
        }

        var export = await ResearchApplication.ExportBlocksAsync(
            database,
            blocksDirectory);

        Assert.Equal(2, export.Files.Count);

        var expected = export.Files
            .Select(path => TrainingDocumentJson.Deserialize(
                File.ReadAllText(path)))
            .Select(document => BlockMetrics.Compute(document.Observations))
            .ToList();

        using var report = AnalyzeFile(blocksDirectory, "parity-report.json");
        var actual = report.RootElement
            .GetProperty("section9")
            .GetProperty("blocks")
            .EnumerateArray()
            .ToList();

        Assert.Equal(expected.Count, actual.Count);

        foreach (var block in expected)
        {
            var row = Assert.Single(actual, x =>
                x.GetProperty("participantId").GetString() ==
                    block.ParticipantId &&
                x.GetProperty("sessionId").GetString() == block.SessionId &&
                x.GetProperty("blockIndex").GetInt32() == block.BlockIndex &&
                x.GetProperty("condition").GetString() ==
                    block.Condition.ToString().ToLowerInvariant() &&
                x.GetProperty("isReturnToBaseline").GetBoolean() ==
                    block.IsReturnToBaseline);

            Assert.Equal(
                block.TrialCount,
                row.GetProperty("trialCount").GetInt32());
            Assert.Equal(
                block.ScoredCount,
                row.GetProperty("scoredCount").GetInt32());
            Assert.Equal(
                block.HitRate,
                row.GetProperty("hitRate").GetDouble(),
                9);
            Assert.Equal(
                block.ThroughputBitsPerSecond,
                row.GetProperty("throughput").GetDouble(),
                9);
        }
    }

    [Fact]
    public async Task TwelveSessionExport_IsPairedAndAnalysedPerSession()
    {
        var database = Path.Combine(_directory, "twelve.db");
        var blocksDirectory = Path.Combine(_directory, "twelve-blocks");
        var start = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
        var adjusted = new LabGainSet
        {
            GlobalGain = 1.0,
            DirectionalGains = Enumerable.Range(0, 8)
                .ToDictionary(x => x, _ => 1.01),
            SpeedGains = Enum.GetValues<SpeedBand>()
                .ToDictionary(x => x, _ => 0.99)
        };

        await using (var store = new TrainingStore(database))
        {
            await store.InitializeAsync();

            var rows = new List<TrainingObservation>();

            for (var session = 1; session <= 12; session++)
            {
                var sessionId = $"1-experimental-{session}";

                foreach (var condition in new[]
                         {
                             StudyCondition.A,
                             StudyCondition.D
                         })
                {
                    for (var trial = 0; trial < 96; trial++)
                    {
                        rows.Add(new TrainingObservation
                        {
                            SessionId = sessionId,
                            GameId = "uam-lab",
                            ScenarioId = "2d-flick-grid",
                            ParticipantId = "1",
                            TimestampUtc = start
                                .AddDays(session - 1)
                                .AddSeconds(trial),
                            DirectionDegrees = (trial % 8) * 45.0,
                            SpeedPixelsPerSecond = 650,
                            SignedErrorRatio = 0.04 + (trial % 3) * 0.01,
                            AcquisitionTimeMs = condition == StudyCondition.D
                                ? 340 + (trial % 5) * 10
                                : 400 + (trial % 5) * 10,
                            Hit = trial % 4 != 0,
                            MovementKind = MovementKind.Flick,
                            Condition = condition,
                            StudyPhase = StudyPhase.Experimental,
                            BlockIndex = condition == StudyCondition.A ? 1 : 2,
                            TrialIndex = trial,
                            StudyId = StudyIds.UamV04,
                            GainWindowMilliseconds = 40,
                            TargetDistancePixels = 120 + (trial % 2) * 30,
                            TargetDiameterPixels = 20,
                            AppliedGains = condition == StudyCondition.D
                                ? adjusted
                                : null
                        });
                    }
                }
            }

            await store.SaveObservationsAsync(rows);
        }

        var export = await ResearchApplication.ExportBlocksAsync(
            database,
            blocksDirectory);

        Assert.Equal(24, export.Files.Count);
        Assert.All(
            Enumerable.Range(1, 12),
            session => Assert.Contains(
                export.Files,
                path => Path.GetFileName(path).StartsWith(
                    $"1-experimental-{session}-block-",
                    StringComparison.Ordinal)));

        using var report = AnalyzeFile(blocksDirectory, "twelve-report.json");
        var primary = report.RootElement
            .GetProperty("section9")
            .GetProperty("primaryComparison");

        Assert.Equal(12, primary.GetProperty("pairCount").GetInt32());
        Assert.Equal(12, primary.GetProperty("sessionCount").GetInt32());
        Assert.Equal(1, primary.GetProperty("participantCount").GetInt32());
        Assert.Equal(
            "sessions",
            primary.GetProperty("decisionUnit").GetString());
        Assert.Equal(
            12,
            primary.GetProperty("decisionUnitCount").GetInt32());
        Assert.True(
            primary.GetProperty("meanRelativeChange").GetDouble() > 0,
            "The planted D speed-up should give a positive effect.");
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
