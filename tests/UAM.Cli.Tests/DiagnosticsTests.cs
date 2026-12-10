using UAM.Cli;

namespace UAM.Cli.Tests;

/// <summary>
/// The diagnostics command is the CLI half of the Settings bundle button, and
/// the transform command keeps the same typo guardrail as the desktop app.
/// </summary>
public sealed class DiagnosticsTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-diagnostics",
        Guid.NewGuid().ToString("N"));

    public DiagnosticsTests()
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
    public async Task DiagnosticsWritesABundleBesideTheDatabase()
    {
        var exitCode = await CliApplication.RunAsync(
        [
            "diagnostics",
            "--db", Path.Combine(_directory, "uam.db"),
            "--out", _directory
        ]);

        Assert.Equal(0, exitCode);

        var path = Assert.Single(
            Directory.GetFiles(_directory, "uam-diagnostics-*.txt"));
        var text = await File.ReadAllTextAsync(path);

        Assert.Contains("UAM diagnostic bundle", text);
        Assert.Contains("Database present: no", text);
        Assert.Contains("Input transformation: not running", text);
    }

    [Fact]
    public async Task DiagnosticsRedactsPathsOnRequest()
    {
        var exitCode = await CliApplication.RunAsync(
        [
            "diagnostics",
            "--db", Path.Combine(_directory, "uam.db"),
            "--out", _directory,
            "--redact"
        ]);

        Assert.Equal(0, exitCode);

        var path = Assert.Single(
            Directory.GetFiles(_directory, "uam-diagnostics-*.txt"));
        var text = await File.ReadAllTextAsync(path);

        Assert.Contains("Database path: uam.db", text);
        Assert.DoesNotContain(_directory, text);
    }

    [Fact]
    public async Task SectorGainsNeedEightValues()
    {
        var exitCode = await CliApplication.RunAsync(
        [
            "transform",
            "--boundary", "notepad.exe",
            "--sector-gains", "1,1.02,1",
            "--seconds", "1"
        ]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task AnExtremeGainIsRefusedWithoutTheFlag()
    {
        var exitCode = await CliApplication.RunAsync(
        [
            "transform",
            "--boundary", "notepad.exe",
            "--x-gain", "11.0",
            "--seconds", "1"
        ]);

        Assert.Equal(1, exitCode);
    }
}
