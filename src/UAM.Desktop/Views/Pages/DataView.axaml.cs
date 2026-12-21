using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class DataView : UserControl
{
    public DataView()
    {
        InitializeComponent();
    }

    private DataViewModel? ViewModel => DataContext as DataViewModel;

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
}
