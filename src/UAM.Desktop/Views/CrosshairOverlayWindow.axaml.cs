using Avalonia;
using Avalonia.Controls;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views;

/// <summary>
/// The always-on-top, transparent overlay window. It covers the primary
/// screen, draws the current crosshair at the centre and is made click-through
/// by the platform helper before it is used. A window that cannot be made
/// click-through is closed at once.
/// </summary>
public partial class CrosshairOverlayWindow : Window
{
    public CrosshairOverlayWindow()
    {
        InitializeComponent();
    }

    public CrosshairSettings? Crosshair
    {
        get => OverlayControl.Crosshair;
        set => OverlayControl.Crosshair = value;
    }

    /// <summary>Stretches the window over the primary screen, in DIPs.</summary>
    public void FitToPrimaryScreen()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();

        if (screen is null)
        {
            return;
        }

        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;

        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / scale;
        Height = screen.Bounds.Height / scale;
    }
}
