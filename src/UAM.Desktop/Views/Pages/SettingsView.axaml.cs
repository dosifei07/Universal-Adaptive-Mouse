using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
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

    private async void OnBackupDatabase(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        // The view model reports both the path and any failure itself.
        await viewModel.BackupDatabaseAsync();
    }
}
