using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UAM.Application;
using UAM.Desktop.Controls;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 10: headless checks that the colour picker, theme editor, mixing card,
/// settings and lab controls are keyboard reachable and expose stable
/// automation names.
/// </summary>
public sealed class AccessibilityHeadlessTests
{
    private static IEnumerable<T> Descendants<T>(Control root)
        where T : Control => root.GetLogicalDescendants().OfType<T>();

    [AvaloniaFact]
    public void ColorPicker_IsKeyboardFocusableAndArrowKeysChangeColour()
    {
        var picker = new ColorPickerControl();
        var window = new Window
        {
            Width = 260,
            Height = 280,
            Content = picker
        };

        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            picker.SetColor(Avalonia.Media.Colors.Red, notify: false);
            var raised = 0;
            picker.ColorChanged += (_, _) => raised++;
            var initial = picker.Hex;

            var satVal = Descendants<Canvas>(picker).Single(x =>
                AutomationProperties.GetName(x) == "Saturation and brightness");
            var hue = Descendants<Canvas>(picker).Single(x =>
                AutomationProperties.GetName(x) == "Hue strip");

            Assert.True(satVal.Focusable);
            Assert.True(hue.Focusable);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(satVal)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(hue)));
            Assert.Equal(
                AutomationLiveSetting.Polite,
                AutomationProperties.GetLiveSetting(
                    Descendants<TextBlock>(picker).Single(x =>
                        AutomationProperties.GetName(x) == "Current colour hex value")));

            satVal.Focus();
            Assert.True(satVal.IsFocused);
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(raised > 0);
            Assert.NotEqual(initial, picker.Hex);

            var beforeHue = picker.Hex;
            hue.Focus();
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(beforeHue, picker.Hex);

            var readout = Descendants<TextBlock>(picker).Single(x =>
                AutomationProperties.GetName(x) == "Current colour hex value");
            Assert.Equal(picker.Hex, readout.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ThemeEditor_ButtonsAndFieldsExposeAccessibleNames()
    {
        var editor = new ThemeEditor();
        var window = new Window
        {
            Width = 1000,
            Height = 1800,
            Content = new ScrollViewer { Content = editor }
        };

        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            foreach (var button in Descendants<Button>(editor))
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)),
                    $"Button '{button.Content}' has no automation name.");
            }

            var expander = Descendants<Expander>(editor).Single();
            Assert.Equal(
                "Heatmap colours (advanced)",
                AutomationProperties.GetName(expander));

            var fields = Descendants<ColorField>(editor).ToList();
            Assert.NotEmpty(fields);
            Assert.All(fields, field =>
            {
                var box = Descendants<TextBox>(field).Single();
                Assert.False(string.IsNullOrWhiteSpace(
                    AutomationProperties.GetName(box)));
                var swatch = Descendants<Button>(field).Single();
                Assert.False(string.IsNullOrWhiteSpace(
                    AutomationProperties.GetName(swatch)));
            });

            var contrast = editor.FindControl<TextBlock>("ContrastText")!;
            Assert.Equal(
                AutomationLiveSetting.Polite,
                AutomationProperties.GetLiveSetting(contrast));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Settings_Integrations_And_Profiles_ExposeAccessibleNames()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-a11y-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var databasePath = Path.Combine(folder, "uam.db");

        try
        {
            var options = new UamApplicationOptions { DatabasePath = databasePath };
            var settings = new SettingsViewModel(
                options,
                new FakeDashboardService());
            var data = new DataViewModel(
                options,
                new FakeDashboardService(),
                maintenance: new DatabaseMaintenanceService(options),
                dataManagement: new DataManagementService(
                    new TrainingStoreFactory(databasePath)));
            var integrations = new IntegrationsViewModel(
                null,
                null,
                new StubStudySessionAttemptService());

            var window = new Window
            {
                Width = 1400,
                Height = 1600,
                Content = new StackPanel
                {
                    Children =
                    {
                        new SettingsView { DataContext = settings },
                        new DataView { DataContext = data },
                        new IntegrationsView { DataContext = integrations }
                    }
                }
            };

            window.Show();

            try
            {
                Dispatcher.UIThread.RunJobs();

                var buttons = Descendants<Button>(window)
                    .Where(x => x.IsVisible)
                    .ToList();
                Assert.NotEmpty(buttons);
                Assert.All(buttons, button =>
                {
                    var label = button.Content as string;
                    var hasName = !string.IsNullOrWhiteSpace(
                        AutomationProperties.GetName(button));
                    Assert.True(
                        hasName || !string.IsNullOrWhiteSpace(label),
                        $"Button '{button.Content}' has no accessible name.");
                });

                var start = buttons.Single(x =>
                    string.Equals(x.Content as string, "Start session"));
                Assert.Equal("Start Lab session", AutomationProperties.GetName(start));

                var confirm = buttons.Single(x =>
                    string.Equals(x.Content as string, "Exclude listed sessions..."));
                Assert.Equal(
                    "Exclude listed sessions",
                    AutomationProperties.GetName(confirm));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [AvaloniaFact]
    public void ProfileMixControls_AreNamedAndKeyboardReachable()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-a11y-profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var databasePath = Path.Combine(folder, "uam.db");

        try
        {
            var factory = new TrainingStoreFactory(databasePath);
            var service = new ProfileService(
                factory,
                new UamApplicationOptions { DatabasePath = databasePath });
            var vm = new ProfilesViewModel(service, Path.Combine(folder, "exports"));
            var view = new ProfilesView { DataContext = vm };
            var window = new Window
            {
                Width = 1200,
                Height = 1000,
                Content = view
            };

            window.Show();

            try
            {
                Dispatcher.UIThread.RunJobs();

                var mix = Descendants<Button>(view).Single(x =>
                    string.Equals(x.Content as string, "Mix profiles"));
                Assert.Equal(
                    "Mix the selected profiles",
                    AutomationProperties.GetName(mix));
                Assert.False(string.IsNullOrWhiteSpace(
                    AutomationProperties.GetHelpText(mix)));
                Assert.True(mix.Focusable);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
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
