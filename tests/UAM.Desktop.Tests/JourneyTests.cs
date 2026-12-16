using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 6: headless end-to-end journeys beyond the approval workflow. Each
/// test drives the production view models and services against a real SQLite
/// file in a temporary folder.
/// </summary>
public sealed class JourneyTests : IDisposable
{
    private static readonly DateTime Start =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-journey-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public JourneyTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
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

    private static TrainingObservation Observation(string sessionId, int index) => new()
    {
        SessionId = sessionId,
        GameId = "valorant",
        ScenarioId = "gridshot",
        ParticipantId = "journey-participant",
        TimestampUtc = Start.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.25,
        AcquisitionTimeMs = 320,
        Hit = false,
        MovementKind = MovementKind.Flick
    };

    private async Task SeedAsync(string sessionId, int count)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();
        await store.SaveObservationsAsync(
            Enumerable.Range(0, count).Select(i => Observation(sessionId, i)).ToList());
    }

    [Fact]
    public async Task BackupAndRestore_JourneyKeepsAndReplacesData()
    {
        await SeedAsync("session-before", 4);
        var options = new UamApplicationOptions { DatabasePath = _databasePath };
        var vm = new SettingsViewModel(
            options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(options));
        var backup = Path.Combine(_directory, "journey-backup.db");

        await vm.ExportDataAsync(backup);
        Assert.False(vm.HasError);
        Assert.True(File.Exists(backup));
        Assert.Contains("Exported your data", vm.StatusMessage);

        await SeedAsync("session-after", 2);
        var before = await new DataManagementService(
            new TrainingStoreFactory(_databasePath)).GetSessionsAsync();
        Assert.Equal(2, before.Count);

        await vm.RestoreDataAsync(backup);

        Assert.False(vm.HasError);
        Assert.Contains("Restored your data", vm.StatusMessage);
        var after = await new DataManagementService(
            new TrainingStoreFactory(_databasePath)).GetSessionsAsync();
        var restored = Assert.Single(after);
        Assert.Equal("session-before", restored.SessionId);
        Assert.Equal(4, restored.ObservationCount);
    }

    [Fact]
    public async Task SeededDatabase_EveryPageNavigatesWithoutErrorsAndShowsData()
    {
        await SeedAsync("session-nav", 40);
        var main = AppComposition.CreateMainViewModel(new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            WatchImports = false
        });

        Assert.True(await main.NavigateAsync(PageKey.Dashboard));
        Assert.NotNull(main.CurrentPage);
        Assert.False(((DashboardViewModel)main.GetPage(PageKey.Dashboard)).HasError);

        foreach (var item in main.NavigationItems)
        {
            Assert.True(await main.NavigateAsync(item.Key), item.Key.ToString());
            var page = main.GetPage(item.Key);
            Assert.Equal(item.Key, main.CurrentKey);
            Assert.False(string.IsNullOrWhiteSpace(page.Title));
        }

        var history = (HistoryViewModel)main.GetPage(PageKey.History);
        Assert.NotEmpty(history.Sessions);
        Assert.Equal("session-nav", history.Sessions[0].SessionId);
        var dashboard = (DashboardViewModel)main.GetPage(PageKey.Dashboard);
        Assert.True(dashboard.HasData);
        Assert.False(main.HasError);
    }

    [AvaloniaFact]
    public void TourOpenedOnFirstRun_WritesMarkerAndIsSkippedOnNextLaunch()
    {
        var main = AppComposition.CreateMainViewModel(new UamApplicationOptions
        {
            DatabasePath = _databasePath,
            WatchImports = false
        });

        var first = TutorialPreferences.ForDatabase(_databasePath);
        Assert.False(first.HasSeenTutorial);

        var window = new TutorialWindow(main, first);
        try
        {
            Dispatcher.UIThread.RunJobs();
            // Opening the tour is not finishing it: the next launch keeps
            // offering it until the user finishes or skips.
            Assert.False(first.HasSeenTutorial);
            Assert.False(File.Exists(
                Path.Combine(_directory, TutorialPreferences.FileName)));

            window.SkipTour();
        }
        finally
        {
            window.Close();
        }

        var second = TutorialPreferences.ForDatabase(_databasePath);
        Assert.True(second.HasSeenTutorial);
    }

    [Fact]
    public void TourRemembersTheStepAndOnlyMarksSeenOnFinish()
    {
        var preferences = TutorialPreferences.ForDatabase(_databasePath);
        preferences.RecordStep(3);

        var reopened = TutorialPreferences.ForDatabase(_databasePath);
        Assert.False(reopened.HasSeenTutorial);
        Assert.Equal(3, reopened.LastStepIndex);

        reopened.MarkSeen();
        Assert.True(
            TutorialPreferences.ForDatabase(_databasePath).HasSeenTutorial);
        Assert.Equal(
            3,
            TutorialPreferences.ForDatabase(_databasePath).LastStepIndex);
    }

    [AvaloniaFact]
    public void ThemeChoice_SurvivesARestart()
    {
        var databasePath = Path.Combine(
            _directory, "theme-restore", "uam.db");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        ThemeService.Instance.Initialize(databasePath);
        var builtIn = ThemeService.Instance.Themes[0];
        ThemeService.Instance.Apply(builtIn.Id);
        var custom = builtIn with
        {
            Id = "custom-journey",
            Name = "Journey palette",
            IsCustom = true,
            Accent = "#0E7490"
        };

        try
        {
            Assert.True(ThemeService.Instance.SaveCustomTheme(custom));
            Assert.Equal("custom-journey", ThemeService.Instance.Current.Id);

            // Simulate restarting the application against the same folder.
            ThemeService.Instance.Initialize(databasePath);

            Assert.Equal("custom-journey", ThemeService.Instance.Current.Id);
            Assert.Equal("#0E7490", ThemeService.Instance.Current.Accent);
            var preferences = ThemePreferences.ForDatabase(databasePath);
            Assert.Equal("custom-journey", preferences.CurrentId);
            Assert.Contains(
                preferences.CustomThemes,
                x => x.Id == "custom-journey" && x.Accent == "#0E7490");
        }
        finally
        {
            if (ThemeService.Instance.Current.IsCustom)
            {
                ThemeService.Instance.DeleteCustomTheme(
                    ThemeService.Instance.Current.Id);
            }
            ThemeService.Instance.Apply(builtIn.Id);
        }
    }
}
