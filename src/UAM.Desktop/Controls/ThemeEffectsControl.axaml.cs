using Avalonia;
using Avalonia.Controls;
using UAM.Desktop.Theming;

namespace UAM.Desktop.Controls;

/// <summary>
/// The two Liquid Glass effect switches: solid surfaces and reduced motion.
/// Both are persisted in <c>uam.themes.json</c> by <see cref="ThemeService"/>
/// and apply immediately to every open page through dynamic resources.
/// </summary>
public partial class ThemeEffectsControl : UserControl
{
    private bool _loading;

    public ThemeEffectsControl()
    {
        InitializeComponent();
        LoadState();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
        LoadState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Instance.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, System.EventArgs e) => LoadState();

    private void LoadState()
    {
        _loading = true;

        try
        {
            SolidSurfacesBox.IsChecked = ThemeService.Instance.SolidSurfaces;
            ReducedMotionBox.IsChecked = ThemeService.Instance.ReducedMotion;
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnEffectChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        ThemeService.Instance.SetSolidSurfaces(SolidSurfacesBox.IsChecked == true);
        ThemeService.Instance.SetReducedMotion(ReducedMotionBox.IsChecked == true);
    }
}
