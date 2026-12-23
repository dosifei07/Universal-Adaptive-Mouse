using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Sidebar entry. Owns only presentation state; routing lives in
/// <see cref="MainViewModel"/>.
/// </summary>
public sealed class NavigationItemViewModel : ObservableObject
{
    private bool _isSelected;

    public NavigationItemViewModel(
        NavigationItem item,
        bool showSectionHeader = true)
    {
        Key = item.Key;
        Title = item.Title;
        Description = item.Description;
        Section = item.Section;
        IconKey = item.IconKey;
        ShowSectionHeader = showSectionHeader;
        Shortcut = NavigationCatalog.ShortcutFor(item.Key);
    }

    public PageKey Key { get; }

    public string Title { get; }

    public string Description { get; }

    /// <summary>The sidebar group heading this item belongs to.</summary>
    public string Section { get; }

    /// <summary>
    /// Plain resource key suffix for the sidebar icon. Kept as a string so the
    /// shared navigation model stays free of any Avalonia reference.
    /// </summary>
    public string IconKey { get; }

    /// <summary>
    /// True only for the first item in each section, so the sidebar shows one
    /// small caption above each group.
    /// </summary>
    public bool ShowSectionHeader { get; }

    /// <summary>The keyboard shortcut that opens this page, for example Ctrl+1.</summary>
    public string Shortcut { get; }

    /// <summary>Tooltip text: the description and the shortcut that opens the page.</summary>
    public string TooltipText => $"{Description} ({Shortcut})";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
