using System.Text.Json;
using Avalonia.Media;

namespace UAM.Desktop.Theming;

/// <summary>
/// The selected theme and the user's saved palettes, stored as a small JSON
/// file beside the local database. A missing or unreadable file leaves the
/// built-in defaults in place; a theme is presentation only and never touches
/// analysis, estimates or stored profiles.
/// </summary>
public sealed class ThemePreferences
{
    public const string FileName = "uam.themes.json";

    private string? _path;

    private ThemePreferences()
    {
    }

    /// <summary>Used by tests and by a build with no persisted themes.</summary>
    public static ThemePreferences CreateInMemory() => new();

    /// <summary>The id of the last applied theme, if one was stored.</summary>
    public string? CurrentId { get; private set; }

    public IReadOnlyList<UamTheme> CustomThemes => _customThemes;

    private readonly List<UamTheme> _customThemes = [];

    public static ThemePreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new ThemePreferences();
        }

        var preferences = new ThemePreferences
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>Replaces the stored selection and custom palettes.</summary>
    public void Save(string? currentId, IEnumerable<UamTheme> customThemes)
    {
        CurrentId = string.IsNullOrWhiteSpace(currentId) ? null : currentId;

        _customThemes.Clear();

        foreach (var theme in customThemes)
        {
            if (IsUsable(theme))
            {
                _customThemes.Add(theme);
            }
        }

        Write();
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
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("currentId", out var current) &&
                current.ValueKind == JsonValueKind.String)
            {
                CurrentId = current.GetString();
            }

            if (!root.TryGetProperty("customThemes", out var themes) ||
                themes.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var element in themes.EnumerateArray())
            {
                var theme = element.Deserialize<UamTheme>(ThemeJson.Options);

                if (theme is not null && IsUsable(theme))
                {
                    _customThemes.Add(theme with { IsCustom = true });
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken file leaves the built-in defaults in place.
            CurrentId = null;
            _customThemes.Clear();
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
            var document = new StoredThemes
            {
                CurrentId = CurrentId,
                CustomThemes = [.. _customThemes]
            };

            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(document, ThemeJson.Options));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // The selection still applies until the app closes.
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

    /// <summary>
    /// A stored theme must have an id, a name and a parseable colour in every
    /// token. Anything else is dropped rather than painting half the app.
    /// </summary>
    private static bool IsUsable(UamTheme theme)
    {
        return !string.IsNullOrWhiteSpace(theme.Id) &&
               !string.IsNullOrWhiteSpace(theme.Name) &&
               theme.IsValid();
    }

    private sealed class StoredThemes
    {
        public string? CurrentId { get; set; }

        public List<UamTheme> CustomThemes { get; set; } = [];
    }
}

/// <summary>Shared JSON options for the theme files.</summary>
internal static class ThemeJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };
}
