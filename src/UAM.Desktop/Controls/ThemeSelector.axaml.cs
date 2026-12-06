using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using UAM.Desktop.Theming;

namespace UAM.Desktop.Controls;

/// <summary>
/// Theme picker. Applies the selection immediately and does not touch page
/// state, so it is safe to use while a Lab session is running.
///
/// <see cref="Compact"/> is used by the sidebar, where listing every theme's
/// description would crowd the status block beneath it; the Settings page keeps
/// the full list.
/// </summary>
public partial class ThemeSelector : UserControl
{
    public static readonly StyledProperty<bool> CompactProperty =
        AvaloniaProperty.Register<ThemeSelector, bool>(nameof(Compact));

    private readonly IDataTemplate? _fullItemTemplate;
    private readonly IDataTemplate? _fullSelectionTemplate;

    public ThemeSelector()
    {
        InitializeComponent();

        _fullItemTemplate = ThemeBox.ItemTemplate;
        _fullSelectionTemplate = ThemeBox.SelectionBoxItemTemplate;

        ThemeBox.ItemsSource = ThemeService.Instance.Themes;
        ThemeBox.SelectedItem = ThemeService.Instance.Current;
        ThemeBox.SelectionChanged += OnSelectionChanged;
    }

    /// <summary>Lists theme names only, with no descriptions.</summary>
    public bool Compact
    {
        get => GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == CompactProperty && ThemeBox is not null)
        {
            ApplyCompactness();
        }
    }

    private void ApplyCompactness()
    {
        ThemeBox.ItemTemplate = Compact
            ? new FuncDataTemplate<UamTheme>(
                (theme, _) => new TextBlock
                {
                    Text = theme.Name,
                    VerticalAlignment = VerticalAlignment.Center
                },
                supportsRecycling: true)
            : _fullItemTemplate;

        ThemeBox.SelectionBoxItemTemplate = Compact
            ? null
            : _fullSelectionTemplate;

        // The sidebar has a fixed width; a bounded popup keeps the list from
        // growing past the window on a short viewport.
        ThemeBox.MaxDropDownHeight = Compact ? 260 : double.PositiveInfinity;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedItem is UamTheme theme)
        {
            ThemeService.Instance.Apply(theme);
        }
    }
}
