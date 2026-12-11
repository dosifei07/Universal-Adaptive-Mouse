namespace UAM.Research.Tests;

/// <summary>
/// The transformation path is deliberately separate from the study path: it may
/// never reach the frozen or pilot gain files, the gain gate, or the registration
/// marker. A hook that loaded study gains would make an experimental condition
/// depend on data it has no business reading. This is a repository-level check
/// of the files that implement the transform command and the hook.
/// </summary>
public sealed class TransformPathGainFileIsolationTests
{
    private static readonly string[] TransformPathFiles =
    [
        Path.Combine("src", "UAM.Cli", "CliApplication.cs"),
        Path.Combine("src", "UAM.Application", "ExperimentalInputTransformation.cs"),
        Path.Combine("src", "UAM.Application", "ExperimentalModeService.cs")
    ];

    private static readonly string[] ForbiddenTokens =
    [
        "frozen-gains",
        "pilot-gains",
        "v0.4-frozen",
        "v0.4-pilot",
        "FrozenLabGains",
        "PilotLabGains",
        "LabGainFreezer",
        "StudyGainGate",
        "StudyRegistration",
        "uam-v0.4"
    ];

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

    private static IEnumerable<string> Files()
    {
        var root = RepositoryRoot();

        foreach (var relative in TransformPathFiles)
        {
            yield return Path.Combine(root, relative);
        }

        foreach (var project in new[]
                 {
                     "UAM.Input",
                     "UAM.Input.Windows",
                     "UAM.Input.Linux"
                 })
        {
            foreach (var file in Directory.EnumerateFiles(
                         Path.Combine(root, "src", project),
                         "*.cs",
                         SearchOption.TopDirectoryOnly))
            {
                yield return file;
            }
        }
    }

    [Fact]
    public void TheTransformPathNeverMentionsTheStudyGainFiles()
    {
        var offenders = new List<string>();

        foreach (var file in Files())
        {
            var text = File.ReadAllText(file);

            foreach (var token in ForbiddenTokens)
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    offenders.Add(
                        $"{Path.GetFileName(file)} contains '{token}'");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheTransformCommandHasNoGainFileOption()
    {
        var source = File.ReadAllText(
            Path.Combine(
                RepositoryRoot(),
                "src",
                "UAM.Cli",
                "CliApplication.cs"));

        var line = source
            .Split('\n')
            .Select(x => x.Trim())
            .FirstOrDefault(x => x.StartsWith(
                "[\"boundary\", \"x-gain\"",
                StringComparison.Ordinal));

        Assert.NotNull(line);
        Assert.DoesNotContain("frozen", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pilot", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gain-file", line, StringComparison.OrdinalIgnoreCase);
    }
}
