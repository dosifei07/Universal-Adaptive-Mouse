using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Heatmap and speed-band tints come from a value converter, so they
        // only pick up a new palette when the view is rebuilt. Rebuild the page
        // content with the same view model: data and input state survive, only
        // the visuals are recreated. A running Lab session is left alone
        // because recreating its canvas would disturb pointer capture.
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
    }

    private void OnOpenTutorial(object? sender, RoutedEventArgs e)
    {
        if (global::Avalonia.Application.Current is App app)
        {
            app.ShowTutorial();
        }
    }

    private void OnThemeChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is MainViewModel { CurrentPage: IntegrationsViewModel integration } &&
            integration.Lab.IsRunning)
        {
            return;
        }

        // Settings paints only through DynamicResource brushes and hosts the
        // theme editor itself, so it repaints without a rebuild. Rebuilding it
        // would close the editor's expander and drop the "Saved …" status the
        // user just produced, so leave the open page alone.
        if (DataContext is MainViewModel { CurrentPage: SettingsViewModel })
        {
            return;
        }

        var content = PageHost.Content;

        PageHost.Content = null;
        PageHost.Content = content;
    }
}
