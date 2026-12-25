using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.Tutorial;

/// <summary>One page of the short getting-started tour.</summary>
public sealed record TutorialStep(
    string Title,
    string Body,
    string Hint,
    PageKey? OpenPage = null);

/// <summary>
/// The tour shown once on a fresh install and replayable from Settings. It
/// follows the same order as the sidebar: data first, then analysis,
/// recommendation, approval and profiles, then appearance.
/// </summary>
public static class TutorialContent
{
    public static IReadOnlyList<TutorialStep> Steps { get; } =
    [
        new(
            "1 · Welcome to Universal Adaptive Mouse",
            "UAM is an evidence-first aim analysis tool. It learns your " +
            "directional and speed bias from training sessions, proposes a " +
            "conservative adjustment, and waits for you to approve it.\n\n" +
            "Everything runs locally. UAM does not read game telemetry and " +
            "does not modify mouse input unless you explicitly turn on the " +
            "optional transformation.",
            "You can reopen this tour from Settings → Getting started."),
        new(
            "2 · Bring in training data",
            "Open Integrations to import a canonical training JSON document, " +
            "or run a short session on the UAM Lab grid. Dropping a document " +
            "into the imports folder also imports it automatically, and " +
            "re-importing the same content creates no duplicate observations.",
            "The Lab grid measures flick accuracy without changing your mouse.",
            PageKey.Integrations),
        new(
            "3 · See where you miss",
            "Aim Analysis shows global and per-game directional bias plus " +
            "speed bands. Each bucket carries a confidence gate: a direction " +
            "with too few samples is reported as insufficient rather than " +
            "presented as a real weakness.",
            "Use the game selector to compare one game with the global baseline.",
            PageKey.Analysis),
        new(
            "4 · Generate a recommendation",
            "On Optimization, choose a game and select Generate recommendation. " +
            "The proposal shows the before/after gains and the size of every " +
            "change. Generating one changes nothing on its own.",
            "Nothing is applied, imported or saved as a profile at this stage.",
            PageKey.Optimization),
        new(
            "5 · Approve explicitly",
            "Select a pending recommendation, choose Begin approval, then " +
            "Confirm approval. Only the confirmation creates a game profile. " +
            "Reject leaves your data and profiles untouched, and Escape cancels " +
            "the confirmation before it commits.",
            "The Confirm button only becomes active while a recommendation is " +
            "pending, which prevents accidental approvals.",
            PageKey.Optimization),
        new(
            "6 · Use and export profiles",
            "Game Profiles lists only approved profiles. Select one to inspect " +
            "its directional gains, edit it, compare revisions, or export it as " +
            "JSON or CSV for your own records.",
            "A profile without an explicit approval never appears here.",
            PageKey.Profiles),
        new(
            "7 · Make it yours",
            "Settings holds the appearance controls, the optional system tray, " +
            "the off-by-default Experimental Mode opt-in, diagnostics and your " +
            "identity. Under Appearance you can pick a built-in theme or save a " +
            "custom palette with your own accent, background and text colours.\n\n" +
            "Data & Backup holds database backup, export, restore, health and " +
            "maintenance, and data management. Input and Game Feedback have " +
            "their own pages for the optional experimental features.\n\n" +
            "Shortcuts: Ctrl+R refreshes the open page; Escape cancels an " +
            "approval prompt.",
            "Your theme choice and custom palettes are remembered between launches.",
            PageKey.Settings)
    ];
}
