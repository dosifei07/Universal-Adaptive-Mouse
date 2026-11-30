using Avalonia;
using Avalonia.Controls;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class IntegrationsView : UserControl
{
    public IntegrationsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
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
