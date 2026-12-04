using Avalonia.Controls;
using UAM.Desktop.Theming;

namespace UAM.Desktop.Controls;

/// <summary>
/// Theme picker. Applies the selection immediately and does not touch page
/// state, so it is safe to use while a Lab session is running.
/// </summary>
public partial class ThemeSelector : UserControl
{
    public ThemeSelector()
    {
        InitializeComponent();

        ThemeBox.ItemsSource = ThemeService.Instance.Themes;
        ThemeBox.SelectedItem = ThemeService.Instance.Current;
        ThemeBox.SelectionChanged += OnSelectionChanged;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedItem is UamTheme theme)
        {
            ThemeService.Instance.Apply(theme);
        }
    }
}
