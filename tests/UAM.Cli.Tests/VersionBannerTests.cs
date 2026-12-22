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

    [Fact]
    public async Task VersionFlagPrintsTheBannerAndExitsSuccessfully()
    {
        var original = Console.Out;
        using var writer = new StringWriter();
        Console.SetOut(writer);

        try
        {
            var exit = await CliApplication.RunAsync(["--version"]);

            Assert.Equal(0, exit);
            Assert.Contains(CliApplication.Banner, writer.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
