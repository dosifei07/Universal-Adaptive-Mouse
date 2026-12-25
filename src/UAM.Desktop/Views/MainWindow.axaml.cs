using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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

    /// <summary>
    /// The sidebar list can need a scrollbar on a short window. Wheel steps
    /// stop at the top of each destination (which includes its section
    /// heading), so a scrolled heading is never cut in half.
    /// </summary>
    private void OnNavPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroll || Math.Abs(e.Delta.Y) < 0.01)
        {
            return;
        }

        e.Handled = true;

        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var current = scroll.Offset.Y;
        var stops = new List<double> { 0, max };

        for (var index = 0; index < NavList.ItemCount; index++)
        {
            if (NavList.ContainerFromIndex(index) is Control container &&
                container.Bounds.Height > 0)
            {
                stops.Add(container.Bounds.Top);
            }
        }

        stops.Sort();

        double target;

        if (e.Delta.Y > 0)
        {
            target = 0;

            foreach (var stop in stops)
            {
                if (stop < current - 0.5)
                {
                    target = stop;
                }
            }
        }
        else
        {
            target = max;

            foreach (var stop in stops)
            {
                if (stop > current + 0.5)
                {
                    target = stop;
                    break;
                }
            }
        }

        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(target, 0, max));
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
