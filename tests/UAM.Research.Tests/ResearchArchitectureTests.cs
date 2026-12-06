using System.Xml.Linq;

namespace UAM.Research.Tests;

/// <summary>
/// Protocol section 14: research code must stay outside the shipped product.
/// No production project may reference UAM.Research, and UAM.Research may only
/// reference the domain, analytics, data and application layers. It must never
/// reach the adaptive engine directly, a UI or the CLI.
///
/// UAM.Application is allowed for one reason: the <c>freeze-gains</c> command
/// must call <see cref="UAM.Application.LabGainFreezer"/> and
/// <see cref="UAM.Application.LabGainFiles"/> rather than re-implementing the
/// fit, so a CLI freeze and the app are the same audited computation (protocol
/// section 14.8). The engine stays forbidden: the freezer reaches it.
/// </summary>
public sealed class ResearchArchitectureTests
{
    private static readonly string[] ForbiddenReferences =
    [
        "UAM.AdaptiveEngine",
        "UAM.Desktop",
        "UAM.Desktop.Shared",
        "UAM.Desktop.ViewModels",
        "UAM.Input",
        "UAM.Cli"
    ];

    [Fact]
    public void NoProductionProjectReferencesResearch()
    {
        var root = RepositoryRoot();

        var offenders = Directory
            .EnumerateFiles(
                Path.Combine(root, "src"),
                "*.csproj",
                SearchOption.AllDirectories)
            .Where(path =>
                !string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    "UAM.Research",
                    StringComparison.Ordinal))
            .Where(path => ProjectReferences(path)
                .Any(x => x.Contains("UAM.Research", StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void ResearchReferencesOnlyTheLayersItUses()
    {
        var references = ProjectReferences(ResearchProjectPath());

        Assert.Equal(
            [
                "UAM.AimlabsExperimental",
                "UAM.Analytics",
                "UAM.Application",
                "UAM.Core",
                "UAM.Data"
            ],
            references.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ResearchAssemblyDoesNotLoadForbiddenAssemblies()
    {
        var names = typeof(ResearchApplication).Assembly
            .GetReferencedAssemblies()
            .Select(x => x.Name ?? string.Empty)
            .ToList();

        foreach (var forbidden in ForbiddenReferences)
        {
            Assert.DoesNotContain(forbidden, names);
        }

        Assert.Contains("UAM.Core", names);
        Assert.Contains("UAM.Analytics", names);
        Assert.Contains("UAM.Data", names);
    }

    private static IReadOnlyList<string> ProjectReferences(string projectPath)
    {
        var document = XDocument.Load(projectPath);

        return document
            .Descendants("ProjectReference")
            .Select(x => (string?)x.Attribute("Include") ?? string.Empty)
            .Select(x => Path.GetFileNameWithoutExtension(
                x.Replace('\\', Path.DirectorySeparatorChar)))
            .ToList();
    }

    private static string ResearchProjectPath()
    {
        return Path.Combine(
            RepositoryRoot(),
            "src",
            "UAM.Research",
            "UAM.Research.csproj");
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
}
