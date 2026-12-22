using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The optional voice assistant settings, stored as a small JSON file beside
/// the local database. The assistant is off by default. A missing or broken
/// file leaves it off. The file never affects analysis, profiles or input.
/// </summary>
public sealed class AssistantPreferences
{
    public const string FileName = "uam.assistant.json";

    /// <summary>
    /// Empty by default. The user enters the folder that holds the voice bank.
    /// </summary>
    public const string DefaultVoiceFolder = "";

    private const int MaximumFolderLength = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private string? _path;

    private AssistantPreferences()
    {
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static AssistantPreferences CreateInMemory() => new();

    /// <summary>True only when the user turned the optional assistant on.</summary>
    public bool Enabled { get; private set; }

    /// <summary>Folder that holds the pre-recorded voice bank.</summary>
    public string VoiceFolder { get; private set; } = DefaultVoiceFolder;

    /// <summary>Raised after the settings change.</summary>
    public event EventHandler? Changed;

    public static AssistantPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new AssistantPreferences();
        }

        var preferences = new AssistantPreferences
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>Stores the assistant switch and the voice folder.</summary>
    public void Save(bool enabled, string? voiceFolder)
    {
        var normalized = NormalizeFolder(voiceFolder);

        if (Enabled == enabled &&
            string.Equals(VoiceFolder, normalized, StringComparison.Ordinal))
        {
            return;
        }

        Enabled = enabled;
        VoiceFolder = normalized;

        Write();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string NormalizeFolder(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;

        return trimmed.Length <= MaximumFolderLength
            ? trimmed
            : trimmed[..MaximumFolderLength];
    }

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredAssistant>(
                File.ReadAllText(_path),
                JsonOptions);

            if (stored is null)
            {
                return;
            }

            Enabled = stored.Enabled;
            VoiceFolder = string.IsNullOrWhiteSpace(stored.VoiceFolder)
                ? DefaultVoiceFolder
                : NormalizeFolder(stored.VoiceFolder);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken file leaves the assistant off with the default folder.
            Enabled = false;
            VoiceFolder = DefaultVoiceFolder;
        }
    }

    private void Write()
    {
        if (_path is null)
        {
            return;
        }

        var temporaryPath = _path + ".tmp";

        try
        {
            var stored = new StoredAssistant
            {
                Enabled = Enabled,
                VoiceFolder = VoiceFolder
            };

            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(stored, JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // The setting still applies until the app closes.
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

    private sealed class StoredAssistant
    {
        public bool Enabled { get; set; }

        public string? VoiceFolder { get; set; } = DefaultVoiceFolder;
    }
}
