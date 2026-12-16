using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Views.Pages;

public partial class SettingsView : UserControl
{
    // The counters move on the hook thread and a study session can start or end
    // on another page, so the page re-reads the transformation state while it
    // is open instead of asking the user to reload.
    private readonly DispatcherTimer _stateTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(750)
    };

    private SettingsViewModel? _scrollingViewModel;

    public SettingsView()
    {
        InitializeComponent();
        _stateTimer.Tick += (_, _) => ViewModel?.RefreshTransformationState();
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // A mode card can ask the page to scroll to the transformation card.
        // The scroll lives in the view, so the card raises an event.
        if (_scrollingViewModel is { } previous)
        {
            previous.TransformationControlsRequested -= OnTransformationControlsRequested;
        }

        _scrollingViewModel = ViewModel;

        if (_scrollingViewModel is not null)
        {
            _scrollingViewModel.TransformationControlsRequested +=
                OnTransformationControlsRequested;
        }

        // Show the current refusal immediately, not after the first tick.
        ViewModel?.RefreshTransformationState();
        _stateTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _stateTimer.Stop();

        if (_scrollingViewModel is { } viewModel)
        {
            viewModel.TransformationControlsRequested -= OnTransformationControlsRequested;
            _scrollingViewModel = null;
        }
    }

    private void OnTransformationControlsRequested(object? sender, EventArgs e)
    {
        TransformationCard.BringIntoView();
    }

    private void OnOpenTutorial(object? sender, RoutedEventArgs e)
    {
        if (global::Avalonia.Application.Current is UAM.Desktop.App app)
        {
            app.ShowTutorial();
            return;
        }

        if (TopLevel.GetTopLevel(this) is not Window owner ||
            owner.DataContext is not MainViewModel main)
        {
            return;
        }

        var databasePath = ViewModel?.DatabasePath ?? "uam.db";
        var window = new TutorialWindow(
            main,
            TutorialPreferences.ForDatabase(databasePath));

        window.Show(owner);
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    /// <summary>
    /// Copies the database path. Clipboard access lives in the view because the
    /// view models project deliberately has no Avalonia reference.
    /// </summary>
    private async void OnCopyDatabasePath(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                viewModel.ReportActionFailure(
                    "The clipboard is not available on this platform.");
                return;
            }

            await clipboard.SetTextAsync(viewModel.DatabasePath);
            viewModel.ReportStatus("Copied the database path.");
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Could not copy the database path: {exception.Message}");
        }
    }

    private void OnOpenDatabaseFolder(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = viewModel.DatabaseFolder,
                UseShellExecute = true
            });

            viewModel.ReportStatus("Opened the database folder.");
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Could not open the database folder: {exception.Message}");
        }
    }

    private const string ReleasesUrl =
        "https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/latest";

    /// <summary>
    /// Opens the releases page in the default browser. The app has no network
    /// client, so this only hands the URL to the operating system.
    /// </summary>
    private void OnCheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ReleasesUrl,
                UseShellExecute = true
            });

            viewModel.ReportStatus("Opened the releases page in your browser.");
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Could not open the releases page: {exception.Message}");
        }
    }

    private async void OnBackupDatabase(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        // The view model reports both the path and any failure itself.
        await viewModel.BackupDatabaseAsync();
    }

    /// <summary>
    /// Asks where the copy should go, then writes it there. The view model
    /// reports both the path and any failure itself.
    /// </summary>
    private async void OnExportData(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                viewModel.ReportActionFailure(
                    "File dialogs are not available on this platform, so " +
                    "choose a folder with Backup or Copy path instead.");
                return;
            }

            var file = await storage.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export UAM data",
                    SuggestedFileName =
                        $"uam-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db",
                    DefaultExtension = "db",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("UAM database")
                        {
                            Patterns = ["*.db"]
                        }
                    ]
                });

            if (file?.TryGetLocalPath() is not { } path)
            {
                return;
            }

            await viewModel.ExportDataAsync(path);
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Could not export your data: {exception.Message}");
        }
    }

    /// <summary>
    /// Asks which file to restore. The action replaces the live database, so a
    /// copy of the replaced file is kept by the service and named in the
    /// message, which is what makes the action safe without a second dialog.
    /// </summary>
    private async void OnRestoreData(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                viewModel.ReportActionFailure(
                    "File dialogs are not available on this platform.");
                return;
            }

            var files = await storage.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Restore UAM data from a backup",
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("UAM database")
                        {
                            Patterns = ["*.db"]
                        }
                    ]
                });

            if (files.Count == 0 ||
                files[0].TryGetLocalPath() is not { } path)
            {
                return;
            }

            await viewModel.RestoreDataAsync(path);
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Could not restore your data: {exception.Message}");
        }
    }

    /// <summary>
    /// Writes the bundle and copies its path, so a bug report can carry both.
    /// The clipboard lives in the view because the view models project has no
    /// Avalonia reference.
    /// </summary>
    private async void OnExportDiagnosticBundle(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var path = await viewModel.ExportDiagnosticBundleAsync(
            ThemeService.Instance.Current.Id);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                viewModel.ReportStatus(
                    $"Wrote the diagnostic bundle to {path}. The clipboard is " +
                    "not available, so copy the path by hand.");
                return;
            }

            await clipboard.SetTextAsync(path);
            viewModel.ReportStatus(
                $"Wrote the diagnostic bundle and copied its path: {path}");
        }
        catch (Exception exception)
        {
            viewModel.ReportActionFailure(
                $"Wrote the bundle, but could not copy its path: {exception.Message}");
        }
    }
}
