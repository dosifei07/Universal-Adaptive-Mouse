using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UAM.Application;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// The menu reorganisation: the new pages sit under section headings in the
/// sidebar and each opens with its key controls present. These are headless
/// view checks; the action logic lives in the page view-model tests.
/// </summary>
public sealed class PageReorganizationTests
{
    private static IEnumerable<T> Descendants<T>(Control root)
        where T : Control => root.GetLogicalDescendants().OfType<T>();

    private static Window ShowInWindow(Control content)
    {
        var window = new Window
        {
            Width = 1200,
            Height = 1800,
            Content = content
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [Fact]
    public void Catalog_PutsTheNewPagesUnderInputAndAppSections()
    {
        var keys = NavigationCatalog.Items.Select(x => x.Key).ToList();

        Assert.Equal(13, keys.Count);
        Assert.Equal(
            [
                PageKey.Dashboard,
                PageKey.Analysis,
                PageKey.Optimization,
                PageKey.Profiles,
                PageKey.History,
                PageKey.TransformationRuns,
                PageKey.Integrations,
                PageKey.Crosshair,
                PageKey.Assistant,
                PageKey.Input,
                PageKey.GameFeedback,
                PageKey.Data,
                PageKey.Settings
            ],
            keys);
        Assert.Equal("Input", NavigationCatalog.Get(PageKey.Input).Title);
        Assert.Equal("Game Feedback", NavigationCatalog.Get(PageKey.GameFeedback).Title);
        Assert.Equal("Data & Backup", NavigationCatalog.Get(PageKey.Data).Title);
        Assert.Equal("Settings", NavigationCatalog.Get(PageKey.Settings).Title);
        Assert.Equal("Input", NavigationCatalog.Get(PageKey.Input).Section);
        Assert.Equal("Input", NavigationCatalog.Get(PageKey.GameFeedback).Section);
        Assert.Equal("App", NavigationCatalog.Get(PageKey.Data).Section);
        Assert.Equal("App", NavigationCatalog.Get(PageKey.Settings).Section);
        Assert.Equal("Practice", NavigationCatalog.Get(PageKey.Assistant).Section);
        Assert.Equal("Analyze", NavigationCatalog.Get(PageKey.TransformationRuns).Section);
    }

    [AvaloniaFact]
    public void Sidebar_RendersSectionHeadingsAndThirteenDestinations()
    {
        var main = new MainViewModel(StubPage.All());
        var window = new MainWindow { DataContext = main };

        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(13, main.NavigationItems.Count);
            Assert.Equal(
                ["Analyze", "Practice", "Input", "App"],
                main.NavigationItems
                    .Where(x => x.ShowSectionHeader)
                    .Select(x => x.Section)
                    .ToArray());

            var captions = Descendants<TextBlock>(window)
                .Where(x => x.IsVisible &&
                    x.Text is "Analyze" or "Practice" or "Input" or "App")
                .Select(x => x.Text)
                .ToList();

            Assert.Contains("Analyze", captions);
            Assert.Contains("Practice", captions);
            Assert.Contains("Input", captions);
            Assert.Contains("App", captions);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void InputPage_ShowsModesTransformationControlsAndGate()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-input-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            var mode = new FileExperimentalModeService(
                Path.Combine(folder, "uam-experimental.json"));
            var vm = new InputViewModel(
                new TransformationCoordinator(),
                mode);
            var view = new InputView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var buttons = Descendants<Button>(view)
                    .Where(x => x.IsVisible)
                    .Select(x => x.Content as string)
                    .ToList();

                Assert.Contains("Start transformation", buttons);
                Assert.Contains("Stop transformation", buttons);
                Assert.Contains("Instant restore (1.0x)", buttons);
                Assert.Contains("Resume gains", buttons);
                Assert.Contains("Open UAM Lab", buttons);
                Assert.Contains("Open Settings", buttons);

                Assert.NotNull(view.FindControl<Border>("TransformationCard"));
                var boundary = Descendants<TextBox>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Transformation boundary");
                Assert.NotNull(boundary);

                // Experimental Mode is off, so the gate button asks for Settings.
                PageKey? requested = null;
                vm.NavigationRequested += (_, key) => requested = key;
                vm.OpenSettingsCommand.Execute(null);
                Assert.Equal(PageKey.Settings, requested);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [AvaloniaFact]
    public void GameFeedbackPage_ShowsCalibrationAndPerRunCaptureControls()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-feedback-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            var mode = new FileExperimentalModeService(
                Path.Combine(folder, "uam-experimental.json"));
            var vm = new GameFeedbackViewModel(
                new TransformationCoordinator(),
                mode);
            var view = new GameFeedbackView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var enable = Descendants<CheckBox>(view).Single(x =>
                    AutomationProperties.GetName(x) ==
                        "Enable experimental game feedback");
                Assert.NotNull(enable);

                // The calibration and run capture controls appear once the
                // session-only feature is on.
                vm.GameFeedbackEnabled = true;
                Dispatcher.UIThread.RunJobs();

                var boxes = Descendants<CheckBox>(view)
                    .Where(x => x.IsVisible)
                    .Select(x => AutomationProperties.GetName(x))
                    .ToList();
                Assert.Contains("Accept system audio warning", boxes);
                Assert.Contains("Capture inferred feedback for this run", boxes);

                var buttons = Descendants<Button>(view)
                    .Where(x => x.IsVisible)
                    .Select(x => x.Content as string)
                    .ToList();
                Assert.Contains("Start calibration", buttons);
                Assert.Contains("Stop and save profile", buttons);
                Assert.Contains("Delete this profile", buttons);
                Assert.Contains("Open Settings", buttons);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [AvaloniaFact]
    public void DataPage_ShowsBackupHealthAndManagementControls()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-data-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var databasePath = Path.Combine(folder, "uam.db");

        try
        {
            var options = new UamApplicationOptions { DatabasePath = databasePath };
            var vm = new DataViewModel(
                options,
                new FakeDashboardService(),
                new DatabaseMaintenanceService(options),
                new DataManagementService(new TrainingStoreFactory(databasePath)));
            var view = new DataView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var buttons = Descendants<Button>(view)
                    .Where(x => x.IsVisible)
                    .Select(x => x.Content as string)
                    .ToList();

                Assert.Contains("Back up database", buttons);
                Assert.Contains("Export my data...", buttons);
                Assert.Contains("Restore from a file...", buttons);
                Assert.Contains("Checkpoint WAL", buttons);
                Assert.Contains("Analyze", buttons);
                Assert.Contains("Vacuum", buttons);
                Assert.Contains("Optimize + vacuum", buttons);
                Assert.Contains("Exclude listed sessions...", buttons);
                Assert.Contains("Archive old sessions...", buttons);
                Assert.NotNull(view.FindControl<Border>("HealthCard"));
                Assert.NotNull(view.FindControl<Border>("DataManagementCard"));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [AvaloniaFact]
    public void SettingsPage_KeepsOnlyAppPreferences()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-settings-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            var options = new UamApplicationOptions
            {
                DatabasePath = Path.Combine(folder, "uam.db")
            };
            var mode = new FileExperimentalModeService(
                Path.Combine(folder, "uam-experimental.json"));
            var vm = new SettingsViewModel(
                options,
                new FakeDashboardService(),
                mode);
            var view = new SettingsView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var buttons = Descendants<Button>(view)
                    .Where(x => x.IsVisible)
                    .Select(x => x.Content as string)
                    .ToList();

                Assert.Contains("Open tutorial", buttons);
                Assert.Contains("Quit UAM", buttons);
                Assert.Contains("Enable experimental mode", buttons);
                Assert.Contains("Check for updates", buttons);
                Assert.Contains("Copy / export diagnostic bundle", buttons);

                Assert.DoesNotContain("Start transformation", buttons);
                Assert.DoesNotContain("Start calibration", buttons);
                Assert.DoesNotContain("Back up database", buttons);
                Assert.DoesNotContain("Exclude listed sessions...", buttons);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
