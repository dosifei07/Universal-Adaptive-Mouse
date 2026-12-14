using UAM.Application;

namespace UAM.Desktop.Tests;

/// <summary>
/// Where local state lives: a fresh install goes to the per-user data folder,
/// while an existing working-directory install keeps its files in place.
/// </summary>
public sealed class UamDataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "uam-paths-tests",
        Guid.NewGuid().ToString("N"));

    public UamDataPathsTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void AFreshInstallUsesThePerUserFolder()
    {
        var cwd = Path.Combine(_root, "cwd");
        var perUser = Path.Combine(_root, "data");
        Directory.CreateDirectory(cwd);

        var resolved = UamDataPaths.ResolveDirectory(cwd, perUser);

        Assert.Equal(Path.GetFullPath(perUser), resolved);
    }

    [Fact]
    public void AnExistingDatabaseInTheWorkingDirectoryKeepsTheLegacyFolder()
    {
        var cwd = Path.Combine(_root, "cwd");
        var perUser = Path.Combine(_root, "data");
        Directory.CreateDirectory(cwd);
        File.WriteAllText(Path.Combine(cwd, "uam.db"), "legacy");

        var resolved = UamDataPaths.ResolveDirectory(cwd, perUser);

        Assert.Equal(Path.GetFullPath(cwd), resolved);
    }

    [Fact]
    public void AnExistingImportsFolderAlsoKeepsTheLegacyFolder()
    {
        var cwd = Path.Combine(_root, "cwd");
        var perUser = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(cwd, "imports"));

        var resolved = UamDataPaths.ResolveDirectory(cwd, perUser);

        Assert.Equal(Path.GetFullPath(cwd), resolved);
    }

    [Fact]
    public void TheOverrideWinsEvenWhenLegacyFilesExist()
    {
        var cwd = Path.Combine(_root, "cwd");
        var perUser = Path.Combine(_root, "data");
        var overrideDir = Path.Combine(_root, "override");
        Directory.CreateDirectory(cwd);
        File.WriteAllText(Path.Combine(cwd, "uam.db"), "legacy");

        var resolved = UamDataPaths.ResolveDirectory(cwd, perUser, overrideDir);

        Assert.Equal(Path.GetFullPath(overrideDir), resolved);
    }

    [Fact]
    public void ForCurrentUserCreatesTheFolderAndPlacesAllStateTogether()
    {
        var cwd = Path.Combine(_root, "cwd");
        var perUser = Path.Combine(_root, "data", "UAM");
        Directory.CreateDirectory(cwd);

        var options = UamDataPaths.ForCurrentUser(cwd, perUser);

        Assert.True(Directory.Exists(perUser));
        Assert.Equal(Path.Combine(perUser, "uam.db"), options.DatabasePath);
        Assert.Equal(Path.Combine(perUser, "imports"), options.ImportFolderPath);
    }
}
