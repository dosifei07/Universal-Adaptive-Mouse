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

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is IntegrationsViewModel viewModel)
        {
            LabCanvas.Lab = viewModel.Lab;
        }
    }
}
