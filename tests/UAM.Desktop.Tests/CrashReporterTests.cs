using UAM.Desktop.Shared.Diagnostics;

namespace UAM.Desktop.Tests;

/// <summary>
/// The crash reporter writes a small file for an exception the app did not
/// handle. These tests drive <see cref="CrashReporter.Report(Exception?, string, string)"/>
/// directly rather than crashing the test host.
/// </summary>
public sealed class CrashReporterTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-crash-tests",
        Guid.NewGuid().ToString("N"));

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
    public void AnUnhandledExceptionWritesASmallReport()
    {
        var path = CrashReporter.Report(
            new InvalidOperationException("the database went away"),
            "unhandled exception",
            _directory);

        Assert.True(File.Exists(path));

        var text = File.ReadAllText(path);

        Assert.Contains("UAM desktop crash report", text);
        Assert.Contains("Source: unhandled exception", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("the database went away", text);
        Assert.Contains(path, text);
        Assert.Contains("Runtime:", text);
    }

    [Fact]
    public void ALongStackTraceIsTruncated()
    {
        var exception = new InvalidOperationException(
            new string('x', CrashReporter.MaximumExceptionCharacters * 2));

        var path = CrashReporter.Report(exception, "unhandled exception", _directory);
        var text = File.ReadAllText(path);

        Assert.Contains("[truncated]", text);
        Assert.True(text.Length < CrashReporter.MaximumExceptionCharacters * 2);
    }

    [Fact]
    public void AMissingExceptionStillWritesAReport()
    {
        var path = CrashReporter.Report(null, "unhandled exception", _directory);

        Assert.Contains(
            "No exception object was provided.",
            File.ReadAllText(path));
    }

    [Fact]
    public void AnUnwritableFolderIsReportedInsteadOfThrown()
    {
        var file = Path.Combine(_directory, "not-a-folder");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(file, "blocking file");

        var path = CrashReporter.Report(
            new InvalidOperationException("boom"),
            "unhandled exception",
            Path.Combine(file, "crash"));

        Assert.Equal(string.Empty, path);
        Assert.Null(CrashReporter.PendingReportPath(Path.Combine(file, "crash")));
    }

    [Fact]
    public void AReportIsReachableOnTheNextLaunchUntilDismissed()
    {
        var path = CrashReporter.Report(
            new InvalidOperationException("boom"),
            "unhandled exception",
            _directory);

        Assert.Equal(path, CrashReporter.PendingReportPath(_directory));

        CrashReporter.DismissPendingReport(_directory);

        Assert.Null(CrashReporter.PendingReportPath(_directory));
    }

    [Fact]
    public void AMarkerWhoseReportIsGoneIsCleared()
    {
        Directory.CreateDirectory(_directory);

        var marker = Path.Combine(_directory, CrashReporter.PendingFileName);
        File.WriteAllText(marker, Path.Combine(_directory, "deleted-report.txt"));

        Assert.Null(CrashReporter.PendingReportPath(_directory));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void AFolderWithoutAMarkerHasNoPendingReport()
    {
        Assert.Null(CrashReporter.PendingReportPath(_directory));
    }

    [Fact]
    public void InstallIsIdempotentAndUninstallable()
    {
        CrashReporter.Install();

        try
        {
            CrashReporter.Install();

            Assert.True(CrashReporter.IsInstalled);

            CrashReporter.Uninstall();

            Assert.False(CrashReporter.IsInstalled);
        }
        finally
        {
            CrashReporter.Uninstall();
        }
    }
}
