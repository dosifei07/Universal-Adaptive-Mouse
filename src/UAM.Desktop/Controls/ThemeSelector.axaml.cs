using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    private readonly IDataTemplate _compactItemTemplate;
    private readonly IDataTemplate _compactSelectionTemplate;

    public ThemeSelector()
    {
        InitializeComponent();

        _fullItemTemplate = ThemeBox.ItemTemplate;
        _fullSelectionTemplate = ThemeBox.SelectionBoxItemTemplate;
        _compactItemTemplate = CompactTemplate();
        _compactSelectionTemplate = CompactTemplate();

        ThemeBox.ItemsSource = ThemeService.Instance.Themes;
        ThemeBox.SelectedItem = ThemeService.Instance.Current;
        ThemeBox.SelectionChanged += OnSelectionChanged;
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The editor can add or delete a saved palette while this selector is
        // alive, and another selector can change the active theme.
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
        OnThemeChanged(this, EventArgs.Empty);
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ThemeService.Instance.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        // Let the picker that raised the change finish its own selection
        // pass first. Updating SelectedItem inside that event leaves the
        // closed combo showing the previous palette.
        Dispatcher.UIThread.Post(SyncSelection, DispatcherPriority.Background);
    }

    private void SyncSelection()
    {
        var current = ThemeService.Instance.Current;

        if (!Equals(ThemeBox.SelectedItem, current))
        {
            ThemeBox.SelectedItem = current;
        }
    }

    /// <summary>
    /// Names only. The text is bound, not copied, so a recycled selection box
    /// control shows the newly selected palette instead of the old name.
    /// </summary>
    private static IDataTemplate CompactTemplate()
    {
        return new FuncDataTemplate<UamTheme>(
            (_, _) => new TextBlock
            {
                [!TextBlock.TextProperty] =
                    new Avalonia.Data.Binding(nameof(UamTheme.Name)),
                VerticalAlignment = VerticalAlignment.Center
            },
            supportsRecycling: true);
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
            ? _compactItemTemplate
            : _fullItemTemplate;

        ThemeBox.SelectionBoxItemTemplate = Compact
            ? _compactSelectionTemplate
            : _fullSelectionTemplate;

        // The sidebar has a fixed width; a bounded popup keeps the list from
        // growing past the window on a short viewport.
        ThemeBox.MaxDropDownHeight = Compact ? 260 : double.PositiveInfinity;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedItem is not UamTheme theme)
        {
            return;
        }

        // Apply after the combo has settled its own selection. Applying from
        // inside this event makes Avalonia leave the closed box on the
        // previous palette.
        Dispatcher.UIThread.Post(
            () => ThemeService.Instance.Apply(theme),
            DispatcherPriority.Background);
    }
}
