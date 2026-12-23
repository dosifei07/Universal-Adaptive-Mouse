using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>
    /// Force flat surfaces even on a Liquid Glass theme. Older files without
    /// the field default to false.
    /// </summary>
    public bool SolidSurfaces { get; private set; }

    /// <summary>Disable glass transitions. Defaults to false when missing.</summary>
    public bool ReducedMotion { get; private set; }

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

    /// <summary>Replaces the stored selection, custom palettes and effect flags.</summary>
    public void Save(
        string? currentId,
        IEnumerable<UamTheme> customThemes,
        bool solidSurfaces = false,
        bool reducedMotion = false)
    {
        CurrentId = string.IsNullOrWhiteSpace(currentId) ? null : currentId;
        SolidSurfaces = solidSurfaces;
        ReducedMotion = reducedMotion;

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

            if (root.TryGetProperty("solidSurfaces", out var solid) &&
                solid.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                SolidSurfaces = solid.GetBoolean();
            }

            if (root.TryGetProperty("reducedMotion", out var motion) &&
                motion.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                ReducedMotion = motion.GetBoolean();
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
            SolidSurfaces = false;
            ReducedMotion = false;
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
                SolidSurfaces = SolidSurfaces,
                ReducedMotion = ReducedMotion,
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

        public bool SolidSurfaces { get; set; }

        public bool ReducedMotion { get; set; }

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
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
