using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class CrosshairView : UserControl
{
    public CrosshairView()
    {
        InitializeComponent();
    }

    private CrosshairViewModel? ViewModel => DataContext as CrosshairViewModel;

    /// <summary>
    /// Asks where the PNG should go, then writes it there. The view model
    /// reports both the path and any failure itself.
    /// </summary>
    private async void OnExportPng(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            {
                viewModel.ReportExportFailure(
                    "File dialogs are not available on this platform, so PNG " +
                    "export is unavailable.");
                return;
            }

            var file = await storage.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export crosshair as PNG",
                    SuggestedFileName = viewModel.SuggestedExportFileName,
                    DefaultExtension = "png",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("PNG image")
                        {
                            Patterns = ["*.png"]
                        }
                    ]
                });

            if (file?.TryGetLocalPath() is not { } path)
            {
                return;
            }

            viewModel.ExportPng(path);
        }
        catch (Exception exception)
        {
            viewModel.ReportExportFailure(
                "Could not export the crosshair: " + exception.Message);
        }
    }
}
