using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using UAM.Application;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class IntegrationsView : UserControl
{
    public IntegrationsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // Tunnelling handlers run from the window down to the event source, so
        // this page sees a wheel event before the ScrollViewer that would
        // scroll it. The canvas alone cannot do this: it only sees events over
        // itself and does not own the page's scrolling.
        AddHandler(
            PointerWheelChangedEvent,
            OnPageWheel,
            RoutingStrategies.Tunnel);
        AddHandler(
            KeyDownEvent,
            OnPageKeyDown,
            RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateDisplayScale();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is IntegrationsViewModel viewModel)
        {
            LabCanvas.Lab = viewModel.Lab;
            UpdateDisplayScale();
        }
    }

    private LabViewModel? Lab =>
        (DataContext as IntegrationsViewModel)?.Lab;

    private async void OnChooseImportFile(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not IntegrationsViewModel viewModel ||
            TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Import a canonical training document",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Training JSON")
                    {
                        Patterns = ["*.json"]
                    }
                ]
            });

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();

        if (path is not null)
        {
            await viewModel.ImportFileAsync(path);
        }
    }

    private async void OnChooseTableFile(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not IntegrationsViewModel viewModel ||
            TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Choose a CSV or TSV table to import",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Delimited tables")
                    {
                        Patterns = ["*.csv", "*.tsv", "*.tab", "*.txt"]
                    }
                ]
            });

        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();

        if (path is not null)
        {
            await viewModel.LoadTableFileAsync(path);
        }
    }

    private void OnPageWheel(object? sender, PointerWheelEventArgs e)
    {
        // The page must not move under the canvas while a block runs.
        if (Lab?.IsScrollLocked == true)
        {
            e.Handled = true;
        }
    }

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        var lab = Lab;

        if (lab is null)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (AbortRunningSession())
            {
                e.Handled = true;
            }

            return;
        }

        if (lab.IsScrollLocked &&
            ScrollKeyFor(e.Key) is { } key &&
            LabScrollLockPolicy.ShouldSwallowScrollKey(true, key))
        {
            e.Handled = true;
        }
    }

    private bool AbortRunningSession()
    {
        if (DataContext is not IntegrationsViewModel viewModel)
        {
            return false;
        }

        // The study panel keeps its own status message, but both flows abort
        // through the same Lab method: the session is discarded without
        // importing and the pointer is released without an exclusion tag.
        if (viewModel.Study.IsRunning)
        {
            viewModel.Study.Abort();
            return true;
        }

        return viewModel.Lab.AbortSession();
    }

    private static LabScrollKey? ScrollKeyFor(Key key) => key switch
    {
        Key.Up => LabScrollKey.Up,
        Key.Down => LabScrollKey.Down,
        Key.PageUp => LabScrollKey.PageUp,
        Key.PageDown => LabScrollKey.PageDown,
        Key.Home => LabScrollKey.Home,
        Key.End => LabScrollKey.End,
        Key.Space => LabScrollKey.Space,
        _ => null
    };

    /// <summary>
    /// Records the canvas in physical pixels by keeping the display scale
    /// factor beside the fixed logical canvas size. The rendered size itself
    /// never follows the window.
    /// </summary>
    private void UpdateDisplayScale()
    {
        if (DataContext is IntegrationsViewModel viewModel &&
            TopLevel.GetTopLevel(this) is { } topLevel)
        {
            viewModel.Lab.DisplayScaleFactor = topLevel.RenderScaling;
        }
    }
}
