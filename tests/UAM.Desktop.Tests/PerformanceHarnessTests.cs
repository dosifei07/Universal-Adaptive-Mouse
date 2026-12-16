using System.Diagnostics;
using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 3: repeatable benchmark harness over the deterministic 150k
/// observation synthetic dataset. Normal CI test runs exclude
/// Category=Performance; the scheduled/manual performance workflow sets
/// UAM_PERF_RUN=1. Results are written as JSON lines when UAM_PERF_OUT is set.
/// </summary>
public sealed class PerformanceHarnessTests : IDisposable
{
    private const int ObservationCount = 150_000;
    private const int SessionCount = 30;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-performance-harness",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static void Record(string name, double milliseconds, string? note = null)
    {
        var line = JsonSerializer.Serialize(new
        {
            name,
            milliseconds = Math.Round(milliseconds, 2),
            note,
            machine = Environment.MachineName,
            processors = Environment.ProcessorCount,
            atUtc = DateTime.UtcNow
        });

        Console.WriteLine("PERF " + line);
        if (Environment.GetEnvironmentVariable("UAM_PERF_OUT") is { Length: > 0 } path)
        {
            File.AppendAllText(path, line + Environment.NewLine);
        }
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task Synthetic150k_ColdWarmImportAnalysisAndFilterHarness()
    {
        if (Environment.GetEnvironmentVariable("UAM_PERF_RUN") != "1")
        {
            return;
        }

        Directory.CreateDirectory(_directory);
        var databasePath = Path.Combine(_directory, "uam.db");
        var options = new UamApplicationOptions
        {
            DatabasePath = databasePath,
            WatchImports = false
        };

        // 1. Deterministic dataset generation.
        var stopwatch = Stopwatch.StartNew();
        var dataset = SyntheticDatasetGenerator.Generate(new SyntheticDatasetOptions
        {
            ObservationCount = ObservationCount,
            SessionCount = SessionCount,
            Seed = 0x55414D2026313234UL
        });
        stopwatch.Stop();
        Assert.Equal(ObservationCount, dataset.ObservationCount);
        Record("synthetic-generate", stopwatch.Elapsed.TotalMilliseconds);

        // 2. Import every session document through the normal provenance path.
        var factory = new TrainingStoreFactory(databasePath);
        var importService = new ImportService(factory);
        var importDirectory = Path.Combine(_directory, "imports");
        Directory.CreateDirectory(importDirectory);
        var paths = new List<string>();
        foreach (var group in dataset.Observations.GroupBy(x => x.SessionId))
        {
            var rows = group.ToList();
            var document = new TrainingDocument
            {
                Provider = ProviderRegistry.CanonicalJson,
                CaptureMethod = "performance-harness",
                SourceSessionId = group.Key,
                ParticipantId = rows[0].ParticipantId,
                Observations = rows
            };
            var path = Path.Combine(importDirectory, group.Key + ".json");
            await File.WriteAllTextAsync(path, TrainingDocumentJson.Serialize(document));
            paths.Add(path);
        }

        stopwatch.Restart();
        foreach (var path in paths)
        {
            var result = await importService.ImportFileAsync(path);
            Assert.Equal(ImportOutcome.Imported, result.Outcome);
        }
        stopwatch.Stop();
        Record("import-150k", stopwatch.Elapsed.TotalMilliseconds,
            $"{paths.Count} documents");

        // 3. Startup: build the composition root against the warm database.
        stopwatch.Restart();
        var main = AppComposition.CreateMainViewModel(options);
        stopwatch.Stop();
        Record("startup-composition", stopwatch.Elapsed.TotalMilliseconds);
        Assert.NotNull(main);

        // 4. Cold and warm page activation across the main read pages.
        foreach (var key in new[]
        {
            UAM.Desktop.Shared.Navigation.PageKey.Dashboard,
            UAM.Desktop.Shared.Navigation.PageKey.Analysis,
            UAM.Desktop.Shared.Navigation.PageKey.Optimization,
            UAM.Desktop.Shared.Navigation.PageKey.History
        })
        {
            var page = main.GetPage(key);
            stopwatch.Restart();
            var activation = page.OnActivatedAsync();
            var callMs = stopwatch.Elapsed.TotalMilliseconds;
            await activation;
            stopwatch.Stop();
            Assert.True(callMs < 250,
                $"{key} cold activation blocked caller {callMs:0.0} ms.");
            Record($"cold-activation-{key}", stopwatch.Elapsed.TotalMilliseconds,
                $"callBlockedMs={callMs:0.0}");

            stopwatch.Restart();
            await page.OnActivatedAsync();
            stopwatch.Stop();
            Record($"warm-activation-{key}", stopwatch.Elapsed.TotalMilliseconds);
        }

        // 5. Analysis over all 150k observations.
        var analysisService = new AnalysisService(factory, options);
        stopwatch.Restart();
        var analysisTask = analysisService.AnalyzeAsync("valorant");
        var analysisCallMs = stopwatch.Elapsed.TotalMilliseconds;
        var analysis = await analysisTask;
        stopwatch.Stop();
        Assert.True(analysisCallMs < 250,
            $"AnalyzeAsync blocked the caller {analysisCallMs:0.0} ms.");
        Assert.True(analysis.HasData);
        Record("analysis-150k", stopwatch.Elapsed.TotalMilliseconds,
            $"callBlockedMs={analysisCallMs:0.0}");

        // 6. Search/filter: history game and scenario filters.
        var history = new HistoryService(factory);
        stopwatch.Restart();
        var sessions = await history.GetSessionsAsync("valorant", "synthetic-gridshot");
        stopwatch.Stop();
        Assert.Equal(SessionCount, sessions.Count);
        Record("filter-history", stopwatch.Elapsed.TotalMilliseconds);

        // A missing game is a real empty search, not a cached unfiltered list.
        stopwatch.Restart();
        var empty = await history.GetSessionsAsync("not-a-game", null);
        stopwatch.Stop();
        Assert.Empty(empty);
        Record("filter-history-empty", stopwatch.Elapsed.TotalMilliseconds);

        // 7. Recommendation generation over the same rows.
        var optimization = new OptimizationService(factory, analysisService, options);
        stopwatch.Restart();
        var generateTask = optimization.GenerateAsync("valorant");
        var generateCallMs = stopwatch.Elapsed.TotalMilliseconds;
        var recommendation = await generateTask;
        stopwatch.Stop();
        Assert.True(generateCallMs < 250,
            $"GenerateAsync blocked caller {generateCallMs:0.0} ms.");
        Assert.NotNull(recommendation.Recommendation.Evidence);
        Record("recommendation-generate", stopwatch.Elapsed.TotalMilliseconds,
            $"callBlockedMs={generateCallMs:0.0}");
    }
}
