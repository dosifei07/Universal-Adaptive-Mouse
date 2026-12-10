using UAM.Application;

namespace UAM.Desktop.Tests;

/// <summary>
/// The diagnostic bundle is the troubleshooting aid a bug report can carry, so
/// these tests pin what it contains and that redaction keeps paths out.
/// </summary>
public sealed class DiagnosticBundleTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-diagnostics-tests",
        Guid.NewGuid().ToString("N"));

    public DiagnosticBundleTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A locked temp file must not fail the test run.
        }
    }

    [Fact]
    public void TheBundleHoldsTheHostAndTheSuppliedFacts()
    {
        var bundle = new DiagnosticBundleService().Build(
            [
                new("Version", "1.0.2"),
                new("Theme", "Graphite"),
                new("Database status", "Connected")
            ],
            redact: false,
            traceFilePath: Path.Combine(_directory, "missing.log"),
            crashDirectory: Path.Combine(_directory, "missing-crash"));

        Assert.Contains("UAM diagnostic bundle", bundle);
        Assert.Contains("== Host ==", bundle);
        Assert.Contains("Version: 1.0.2", bundle);
        Assert.Contains("Theme: Graphite", bundle);
        Assert.Contains("None recorded.", bundle);
        Assert.Contains("No trace file exists.", bundle);
    }

    [Fact]
    public void RedactionHidesTheHomeFolderAndFullPaths()
    {
        var databasePath = Path.Combine(_directory, "uam.db");
        var service = new DiagnosticBundleService();
        var facts = new List<KeyValuePair<string, string>>
        {
            new("Database path", databasePath)
        };

        var plain = service.Build(facts, redact: false);
        var redacted = service.Build(facts, redact: true);

        Assert.Contains(databasePath, plain);
        Assert.DoesNotContain(databasePath, redacted);
        Assert.Contains("Database path: uam.db", redacted);

        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(home))
        {
            Assert.DoesNotContain(home, redacted);
        }
    }

    [Fact]
    public async Task ItWritesAFileIntoTheDestinationFolder()
    {
        var crashDirectory = Path.Combine(_directory, "crash");
        Directory.CreateDirectory(crashDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(crashDirectory, "uam-crash-20260101-000000-000.txt"),
            "UAM desktop crash report\nSource: test\n");

        var tracePath = Path.Combine(_directory, "trace.log");
        await File.WriteAllLinesAsync(
            tracePath,
            Enumerable.Range(1, 100).Select(i => $"line {i}"));

        var path = await new DiagnosticBundleService().ExportAsync(
            Path.Combine(_directory, "out"),
            [new("Version", "1.0.2")],
            redact: false,
            traceFilePath: tracePath,
            crashDirectory: crashDirectory);

        Assert.True(File.Exists(path));
        Assert.StartsWith("uam-diagnostics-", Path.GetFileName(path));

        var text = await File.ReadAllTextAsync(path);

        Assert.Contains("uam-crash-20260101-000000-000.txt", text);
        Assert.Contains("line 100", text);

        // The tail is cut, so the oldest lines are not carried into a report.
        Assert.DoesNotContain("line 1\n", text);
    }
}
