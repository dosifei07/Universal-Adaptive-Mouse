using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Remembers whether the short getting-started tour has been shown. It is a
/// small JSON file beside the local database, so a fresh install opens the tour
/// once and every later launch goes straight to the Dashboard. A broken or
/// missing file simply shows the tour again; the choice never affects data.
/// </summary>
public sealed class TutorialPreferences
{
    public const string FileName = "uam.tutorial.json";

    private const string PropertyName = "hasSeenTutorial";

    private string? _path;

    private TutorialPreferences(bool hasSeenTutorial)
    {
        HasSeenTutorial = hasSeenTutorial;
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static TutorialPreferences CreateInMemory(bool hasSeenTutorial = false) =>
        new(hasSeenTutorial);

    public bool HasSeenTutorial { get; private set; }

    public static TutorialPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new TutorialPreferences(hasSeenTutorial: false);
        }

        var preferences = new TutorialPreferences(hasSeenTutorial: false)
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>
    /// Stores that the tour has been shown. A file that cannot be written
    /// only means the tour opens again next launch; it never blocks the app.
    /// </summary>
    public void MarkSeen()
    {
        if (HasSeenTutorial)
        {
            return;
        }

        HasSeenTutorial = true;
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

            HasSeenTutorial =
                document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(PropertyName, out var value) &&
                value.ValueKind == JsonValueKind.True;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            HasSeenTutorial = false;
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
            File.WriteAllText(
                temporaryPath,
                $$"""{"{{PropertyName}}": true}""");
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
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
