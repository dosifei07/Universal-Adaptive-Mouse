using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using UAM.Desktop.Controls;

namespace UAM.Desktop.Tests;

/// <summary>
/// Drives the hand-built colour picker through real pointer events on the
/// headless platform, covering the hit-testing bug the Xvfb pass found.
/// </summary>
public sealed class ColorPickerHeadlessTests
{
    private static (Window Window, ColorPickerControl Picker) ShowPicker()
    {
        var picker = new ColorPickerControl();
        var window = new Window
        {
            Width = 260,
            Height = 280,
            Content = picker
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        return (window, picker);
    }

    [AvaloniaFact]
    public void DraggingInsideSquare_ChangesHexAndRaisesColorChanged()
    {
        var (window, picker) = ShowPicker();

        try
        {
            var initial = picker.Hex;
            var raised = 0;
            picker.ColorChanged += (_, _) => raised++;

            window.MouseDown(new Point(118, 75), MouseButton.Left);
            window.MouseMove(new Point(177, 45));
            window.MouseUp(new Point(177, 45), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(initial, picker.Hex);
            Assert.True(raised > 0, "The picker did not raise ColorChanged.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DraggingHueStrip_ChangesHueAndPreview()
    {
        var (window, picker) = ShowPicker();

        try
        {
            picker.SetColor(Avalonia.Media.Colors.Red, notify: false);
            var initial = picker.Hex;

            // The hue strip sits below the 150 px square with an 8 px gap.
            window.MouseDown(new Point(118, 167), MouseButton.Left);
            window.MouseMove(new Point(177, 167));
            window.MouseUp(new Point(177, 167), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(initial, picker.Hex);
            Assert.True(picker.Color.G > 100, picker.Hex);
        }
        finally
        {
            window.Close();
        }
    }
}
