using UAM.Application;
using UAM.Desktop;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The production composition root must inject the fail-closed attempt rule.
/// A missing injection would otherwise let the study panel start sessions
/// without checking stored attempts.
/// </summary>
public sealed class CompositionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-composition-tests",
        Guid.NewGuid().ToString("N"));

    public CompositionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void AppComposition_InjectsTheStudyAttemptService()
    {
        var main = AppComposition.CreateMainViewModel(
            new UamApplicationOptions
            {
                DatabasePath = Path.Combine(_directory, "uam.db"),
                WatchImports = false
            });

        var integrations = Assert.IsType<IntegrationsViewModel>(
            main.GetPage(PageKey.Integrations));

        Assert.NotNull(integrations.Study.AttemptService);
        Assert.IsType<StudySessionAttemptService>(
            integrations.Study.AttemptService);
    }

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
}
