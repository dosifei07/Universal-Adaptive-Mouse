using Avalonia.Controls;
using Avalonia.Interactivity;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class AssistantView : UserControl
{
    public AssistantView()
    {
        InitializeComponent();
    }

    private void OnVoiceFolderLostFocus(object? sender, RoutedEventArgs e)
    {
        (DataContext as AssistantViewModel)?.SavePreferences();
    }
}
