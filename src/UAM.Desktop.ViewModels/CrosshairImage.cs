namespace UAM.Desktop.ViewModels;

/// <summary>
/// Writes the current crosshair to a transparent PNG. The desktop implements
/// this with the Avalonia renderer; tests supply a fake or a temporary path.
/// The export is local and changes no input or game.
/// </summary>
public interface ICrosshairImageWriter
{
    void WritePng(CrosshairSettings settings, string destinationPath);
}
