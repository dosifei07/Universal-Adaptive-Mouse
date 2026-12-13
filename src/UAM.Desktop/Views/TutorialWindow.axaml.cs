using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using UAM.Desktop.Tutorial;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views;

/// <summary>
/// The small getting-started tour. It is shown once on a fresh install and can
/// be reopened from Settings. The tour only reads the navigation model; it
/// never triggers imports, generation or approval.
/// </summary>
public partial class TutorialWindow : Window
{
    private readonly MainViewModel? _main;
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

        // Opening the tour is enough: the next launch goes to the Dashboard.
        preferences.MarkSeen();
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

    private void ShowStep(int index)
    {
        _index = Math.Clamp(index, 0, TutorialContent.Steps.Count - 1);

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
            Close();
            return;
        }

        ShowStep(_index + 1);
    }

    private void OnOpenPage(object? sender, RoutedEventArgs e)
    {
        var target = TutorialContent.Steps[_index].OpenPage;

        Close();

        if (target is not null && _main is not null)
        {
            _ = _main.NavigateAsync(target.Value);
        }
    }

    private void OnSkip(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
