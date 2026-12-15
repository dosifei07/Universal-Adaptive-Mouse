using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using UAM.Desktop.Controls;
using UAM.Desktop.Theming;

namespace UAM.Desktop.Tests;

/// <summary>
/// Drives the theme editor on the headless platform: a palette saves and is
/// written to disk, the live preview follows an edit, and a low-contrast pair
/// shows the advisory warning.
/// </summary>
public sealed class ThemeEditorHeadlessTests
{
    private static Button ButtonNamed(ThemeEditor editor, string content) =>
        editor.GetLogicalDescendants()
            .OfType<Button>()
            .Single(x => string.Equals(x.Content as string, content));

    private static Window ShowEditor(ThemeEditor editor) =>
        new()
        {
            Width = 1000,
            Height = 1800,
            Content = new ScrollViewer { Content = editor }
        };

    [AvaloniaFact]
    public void EditUpdatesLivePreview()
    {
        var editor = new ThemeEditor();
        var window = ShowEditor(editor);
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var accent = editor.FindControl<ColorField>("FldAccent")!;
            var preview = editor.FindControl<Border>("PreviewAccent")!;

            accent.Value = "#123456";
            Dispatcher.UIThread.RunJobs();

            var brush = Assert.IsType<SolidColorBrush>(preview.Background);
            Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56), brush.Color);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LowContrastInputLabelShowsAdvisoryWarning()
    {
        var editor = new ThemeEditor();
        var window = ShowEditor(editor);
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var contrast = editor.FindControl<TextBlock>("ContrastText")!;
            var label = editor.FindControl<ColorField>("FldInputLabel")!;
            var card = editor.FindControl<ColorField>("FldCard")!;

            // Same colour as the card: the ratio is 1.0:1, well under 4.5:1.
            label.Value = card.Value;
            Dispatcher.UIThread.RunJobs();

            Assert.True(contrast.IsVisible);
            Assert.Contains("Low contrast", contrast.Text);
            Assert.Contains("Input labels on cards: 1.0:1", contrast.Text);
            Assert.Contains("needs 4.5:1", contrast.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SaveWritesCustomThemeAndANewEditorReloadsIt()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-headless-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var databasePath = Path.Combine(folder, "uam.db");

        ThemeService.Instance.Initialize(databasePath);

        var editor = new ThemeEditor();
        var window = ShowEditor(editor);
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var name = editor.FindControl<TextBox>("NameBox")!;
            var label = editor.FindControl<ColorField>("FldInputLabel")!;
            var status = editor.FindControl<TextBlock>("StatusText")!;

            name.Text = "Headless palette";
            label.Value = "#0E7490";
            Dispatcher.UIThread.RunJobs();

            ButtonNamed(editor, "Save and apply")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Headless palette", ThemeService.Instance.Current.Name);
            Assert.True(status.IsVisible);
            Assert.Contains("Saved", status.Text);

            var reloaded = ThemePreferences.ForDatabase(databasePath);
            Assert.Equal(ThemeService.Instance.Current.Id, reloaded.CurrentId);
            var stored = Assert.Single(reloaded.CustomThemes);
            Assert.Equal("Headless palette", stored.Name);
            Assert.Equal("#0E7490", stored.InputLabel);

            var secondEditor = new ThemeEditor();
            Assert.Equal(
                "Headless palette",
                secondEditor.FindControl<TextBox>("NameBox")!.Text);
            Assert.Equal(
                "#0E7490",
                secondEditor.FindControl<ColorField>("FldInputLabel")!.Value);
        }
        finally
        {
            window.Close();

            var current = ThemeService.Instance.Current;

            if (current.IsCustom)
            {
                ThemeService.Instance.DeleteCustomTheme(current.Id);
            }

            ThemeService.Instance.Apply(ThemeService.Instance.Themes[0].Id);

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
