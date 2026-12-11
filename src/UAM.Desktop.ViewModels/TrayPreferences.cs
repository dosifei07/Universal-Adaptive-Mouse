using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The user's window and tray choice, stored as a small JSON file beside the
/// local database. The default is off: closing the window quits UAM, because a
/// desktop without a visible tray icon would otherwise leave the window out of
/// reach. A broken or missing file also leaves the choice off.
/// </summary>
public sealed class TrayPreferences
{
    public const string FileName = "uam.tray.json";

    private const string PropertyName = "keepRunningInTray";

    private string? _path;

    private TrayPreferences(bool keepRunningInTray)
    {
        KeepRunningInTray = keepRunningInTray;
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static TrayPreferences CreateInMemory() => new(keepRunningInTray: false);

    /// <summary>True when closing the window hides it to the tray instead of quitting.</summary>
    public bool KeepRunningInTray { get; private set; }

    public static TrayPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new TrayPreferences(keepRunningInTray: false);
        }

        var preferences = new TrayPreferences(keepRunningInTray: false)
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>
    /// Stores the choice. A file that cannot be written keeps the choice for
    /// this run only; it never blocks the user from changing it.
    /// </summary>
    public void SetKeepRunningInTray(bool keepRunningInTray)
    {
        if (KeepRunningInTray == keepRunningInTray)
        {
            return;
        }

        KeepRunningInTray = keepRunningInTray;
        Save();
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_path));

            KeepRunningInTray =
                document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(PropertyName, out var value) &&
                value.ValueKind == JsonValueKind.True;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable file leaves the choice off.
            KeepRunningInTray = false;
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        var temporaryPath = _path + ".tmp";

        try
        {
            var json = $$"""{"{{PropertyName}}": {{(KeepRunningInTray ? "true" : "false")}}}""";

            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // The choice still applies until the app closes.
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanup) when (
                cleanup is IOException or UnauthorizedAccessException)
            {
                // Nothing else to do with a stray temporary file.
            }
        }
    }
}
