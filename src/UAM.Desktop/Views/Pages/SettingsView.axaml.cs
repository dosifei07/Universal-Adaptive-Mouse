using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using UAM.Desktop.Shared;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        NoticesText.Text = ThirdPartyNotices.Text;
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
