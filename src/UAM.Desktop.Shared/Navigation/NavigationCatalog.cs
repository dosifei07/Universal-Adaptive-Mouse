namespace UAM.Desktop.Shared.Navigation;

/// <summary>
/// The top-level destinations. The first seven were required by the v0.2
/// interface; Transformation runs is the separate, descriptive review page.
/// Input, Game Feedback and Data hold the former Settings cards, so Settings
/// keeps app preferences only.
/// </summary>
public enum PageKey
{
    Dashboard,
    Analysis,
    Optimization,
    Profiles,
    History,
    TransformationRuns,
    Integrations,
    Crosshair,
    Assistant,
    Input,
    GameFeedback,
    Data,
    Settings
}

public sealed record NavigationItem(
    PageKey Key,
    string Title,
    string Description,
    string Section,
    string IconKey);

public static class NavigationCatalog
{
    public const string AnalyzeSection = "Analyze";

    public const string PracticeSection = "Practice";

    public const string InputSection = "Input";

    public const string AppSection = "App";

    public static IReadOnlyList<NavigationItem> Items { get; } =
    [
        new(
            PageKey.Dashboard,
            "Dashboard",
            "Your aiming performance overview.",
            AnalyzeSection,
            "Dashboard"),
        new(
            PageKey.Analysis,
            "Aim Analysis",
            "Directional and speed weaknesses with confidence.",
            AnalyzeSection,
            "Analysis"),
        new(
            PageKey.Optimization,
            "Optimization",
            "Proposed adjustments and the approval workflow.",
            AnalyzeSection,
            "Optimization"),
        new(
            PageKey.Profiles,
            "Game Profiles",
            "Per-game configurations and approved exports.",
            AnalyzeSection,
            "Profiles"),
        new(
            PageKey.History,
            "Training History",
            "Stored sessions, scenarios, and trends.",
            AnalyzeSection,
            "History"),
        new(
            PageKey.TransformationRuns,
            "Transformation runs",
            "Private, opt-in summaries of transformation runs.",
            AnalyzeSection,
            "TransformationRuns"),
        new(
            PageKey.Integrations,
            "Integrations",
            "Aimlabs research and future training providers.",
            PracticeSection,
            "Integrations"),
        new(
            PageKey.Crosshair,
            "Crosshair",
            "Design the crosshair used on the UAM Lab 2D flick grid.",
            PracticeSection,
            "Crosshair"),
        new(
            PageKey.Assistant,
            "Assistant",
            "Optional voice assistant that reads tips and comments on your games.",
            PracticeSection,
            "Assistant"),
        new(
            PageKey.Input,
            "Input",
            "Input modes and the optional input transformation.",
            InputSection,
            "Input"),
        new(
            PageKey.GameFeedback,
            "Game Feedback",
            "Experimental game feedback calibration and per-run capture.",
            InputSection,
            "GameFeedback"),
        new(
            PageKey.Data,
            "Data & Backup",
            "Local database, backup, health and data management.",
            AppSection,
            "Data"),
        new(
            PageKey.Settings,
            "Settings",
            "Appearance, tray, experimental mode, diagnostics and identity.",
            AppSection,
            "Settings")
    ];

    public static NavigationItem Get(PageKey key)
    {
        return Items.First(item => item.Key == key);
    }

    /// <summary>
    /// The keyboard shortcut for a page: Ctrl+1 to Ctrl+9 for the first nine
    /// destinations, then Ctrl+Shift+1 to Ctrl+Shift+4 for the rest. Every
    /// page has its own shortcut, and the sidebar tooltip names it.
    /// </summary>
    public static string ShortcutFor(PageKey key)
    {
        var index = 0;

        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Key == key)
            {
                index = i;
                break;
            }
        }

        return index < 9
            ? $"Ctrl+{index + 1}"
            : $"Ctrl+Shift+{index - 8}";
    }
}
