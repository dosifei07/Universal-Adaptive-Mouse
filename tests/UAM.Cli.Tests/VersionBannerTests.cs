namespace UAM.Cli.Tests;

/// <summary>
/// The banner must never hold a copied version number: it reads the assembly,
/// which gets its version from Directory.Build.props. A hardcoded banner fails
/// this test as soon as the version moves.
/// </summary>
public sealed class VersionBannerTests
{
    [Fact]
    public void TheCliBannerPrintsTheAssemblyVersion()
    {
        var version = typeof(CliApplication).Assembly.GetName().Version!;

        Assert.Equal(
            $"UAM v{version.Major}.{version.Minor}.{version.Build}",
            CliApplication.Banner);
    }
}
