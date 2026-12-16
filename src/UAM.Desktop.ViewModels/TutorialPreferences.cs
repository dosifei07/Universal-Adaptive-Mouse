using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Remembers whether the short getting-started tour has been finished or
/// skipped, and which step it was on. It is a small JSON file beside the local
/// database, so a fresh install opens the tour once and every later launch
/// goes straight to the Dashboard. A broken or missing file simply shows the
/// tour again; the choice never affects data.
/// </summary>
public sealed class TutorialPreferences
{
    public const string FileName = "uam.tutorial.json";

    private const string SeenPropertyName = "hasSeenTutorial";
    private const string StepPropertyName = "lastStepIndex";

    private string? _path;

    private TutorialPreferences(bool hasSeenTutorial, int lastStepIndex)
    {
        HasSeenTutorial = hasSeenTutorial;
        LastStepIndex = lastStepIndex;
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static TutorialPreferences CreateInMemory(bool hasSeenTutorial = false) =>
        new(hasSeenTutorial, 0);

    public bool HasSeenTutorial { get; private set; }

    /// <summary>
    /// The step the tour last showed, so reopening it resumes where the user
    /// left off. Zero when no step has been recorded or the file is unreadable.
    /// </summary>
    public int LastStepIndex { get; private set; }

    public static TutorialPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new TutorialPreferences(
                hasSeenTutorial: false,
                lastStepIndex: 0);
        }

        var preferences = new TutorialPreferences(
            hasSeenTutorial: false,
            lastStepIndex: 0)
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>
    /// Stores the current step so a closed and reopened tour resumes there.
    /// The index is clamped to zero; the window clamps it to the step count.
    /// </summary>
    public void RecordStep(int index)
    {
        var step = Math.Max(0, index);

        if (LastStepIndex == step)
        {
            return;
        }

        LastStepIndex = step;
        Save();
    }

    /// <summary>
    /// Stores that the tour was finished or explicitly skipped. A file that
    /// cannot be written only means the tour opens again next launch; it never
    /// blocks the app.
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

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            HasSeenTutorial =
                document.RootElement.TryGetProperty(SeenPropertyName, out var seen) &&
                seen.ValueKind == JsonValueKind.True;

            if (document.RootElement.TryGetProperty(
                    StepPropertyName,
                    out var step) &&
                step.ValueKind == JsonValueKind.Number &&
                step.TryGetInt32(out var index) &&
                index >= 0)
            {
                LastStepIndex = index;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            HasSeenTutorial = false;
            LastStepIndex = 0;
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
                $$"""{"{{SeenPropertyName}}": {{(HasSeenTutorial ? "true" : "false")}}, "{{StepPropertyName}}": {{LastStepIndex}}}""");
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
