using System.Diagnostics;

namespace UAM.Research.Tests;

/// <summary>
/// The research script, its fixtures and the protocol are line-ending
/// sensitive: their SHA-256 hashes are recorded in the registration marker.
/// They must be stored and checked out with LF on every platform.
/// </summary>
public sealed class RepositoryLineEndingTests
{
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

    [Fact]
    public void GitAttributes_DeclareLfForResearchAndFixtures()
    {
        var path = Path.Combine(RepositoryRoot(), ".gitattributes");

        Assert.True(File.Exists(path), ".gitattributes is missing.");

        var text = File.ReadAllText(path);

        Assert.Contains("research/** text eol=lf", text);
        Assert.Contains("docs/research/** text eol=lf", text);
        Assert.Contains("**/fixtures/** text eol=lf", text);
    }

    [Fact]
    public void GitAttributes_ApplyToResearchFiles()
    {
        var paths = new[]
        {
            "research/analysis/analyze.py",
            "research/analysis/simulate.py",
            "research/analysis/fixtures/known_effect.json",
            "docs/research/v0.4-protocol.md",
            "docs/research/capture-thresholds.example.json"
        };

        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add("check-attr");
        start.ArgumentList.Add("eol");

        foreach (var path in paths)
        {
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(path);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("git did not start.");

        process.WaitForExit(30_000);

        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();

        Assert.True(process.ExitCode == 0, error);

        foreach (var path in paths)
        {
            var line = output
                .Split('\n')
                .Select(x => x.Trim())
                .SingleOrDefault(x => x.StartsWith(
                    path + ":",
                    StringComparison.Ordinal));

            Assert.NotNull(line);
            Assert.EndsWith("eol: lf", line, StringComparison.Ordinal);
        }
    }
}
