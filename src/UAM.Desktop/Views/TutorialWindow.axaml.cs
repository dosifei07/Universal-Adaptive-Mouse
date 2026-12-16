using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using UAM.Desktop.Tutorial;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views;

/// <summary>
/// The small getting-started tour. It is shown once on a fresh install and can
/// be reopened from Settings or the shell header. The tour only reads the
/// navigation model; it never triggers imports, generation or approval.
/// </summary>
public partial class TutorialWindow : Window
{
    private readonly MainViewModel? _main;
    private readonly TutorialPreferences? _preferences;
    private int _index;

    /// <summary>Used by the XAML loader; the tour is opened with a view model.</summary>
    public TutorialWindow()
    {
        InitializeComponent();

        StepProgress.Maximum = TutorialContent.Steps.Count;
        ShowStep(0);
    }

    public TutorialWindow(
        MainViewModel main,
        TutorialPreferences preferences)
        : this()
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(preferences);

        _main = main;
        _preferences = preferences;

        // Opening the tour is not finishing it: a dismissed window must not
        // silently count as seen. Resume at the step the user left off.
        ShowStep(preferences.LastStepIndex);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    /// <summary>
    /// Finishes the tour for good: remembers it as seen and starts a later
    /// replay from the first step.
    /// </summary>
    public void FinishTour()
    {
        _preferences?.RecordStep(0);
        _preferences?.MarkSeen();
        Close();
    }

    /// <summary>
    /// Skips the tour: remembers that it should not open automatically again,
    /// while keeping the last step for a manual replay.
    /// </summary>
    public void SkipTour()
    {
        _preferences?.MarkSeen();
        Close();
    }

    /// <summary>
    /// Navigates the main window to the page this step describes. The tour
    /// stays open so the user can read the step, look at the page and return
    /// without hunting for Settings → Open tutorial.
    /// </summary>
    public void OpenPageForCurrentStep()
    {
        var target = TutorialContent.Steps[_index].OpenPage;

        if (target is not null && _main is not null)
        {
            _ = _main.NavigateAsync(target.Value);
        }
    }

    private void ShowStep(int index)
    {
        _index = Math.Clamp(index, 0, TutorialContent.Steps.Count - 1);
        _preferences?.RecordStep(_index);

        var step = TutorialContent.Steps[_index];

        StepText.Text = $"Step {_index + 1} of {TutorialContent.Steps.Count}";
        StepProgress.Value = _index + 1;
        TitleText.Text = step.Title;
        BodyText.Text = step.Body;
        HintText.Text = step.Hint;

        BackButton.IsEnabled = _index > 0;
        OpenPageButton.IsVisible = step.OpenPage is not null;
        NextButton.Content = _index == TutorialContent.Steps.Count - 1
            ? "Finish"
            : "Next";
    }

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        ShowStep(_index - 1);
    }

    private void OnNext(object? sender, RoutedEventArgs e)
    {
        if (_index >= TutorialContent.Steps.Count - 1)
        {
            FinishTour();
            return;
        }

        ShowStep(_index + 1);
    }

    private void OnOpenPage(object? sender, RoutedEventArgs e)
    {
        OpenPageForCurrentStep();
    }

    private void OnSkip(object? sender, RoutedEventArgs e)
    {
        SkipTour();
    }
}
