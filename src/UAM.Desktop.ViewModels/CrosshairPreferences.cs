using System.Text.Json;
using System.Text.Json.Serialization;

namespace UAM.Desktop.ViewModels;

/// <summary>One named crosshair the user saved.</summary>
public sealed record CrosshairPreset
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public CrosshairSettings Settings { get; init; } = CrosshairSettings.Default;
}

/// <summary>
/// The crosshair settings and saved presets, stored as a small JSON file
/// beside the local database. A missing or broken file leaves the default
/// crosshair in place. The file only changes what UAM draws on its own pages
/// and Lab grid.
/// </summary>
public sealed class CrosshairPreferences
{
    public const string FileName = "uam.crosshair.json";

    private const int MaximumStoredPresets = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly List<CrosshairPreset> _presets = [];
    private string? _path;
    private string? _activePresetId;

    private CrosshairPreferences()
    {
    }

    /// <summary>Used by tests and by a build with no persisted crosshair.</summary>
    public static CrosshairPreferences CreateInMemory() => new();

    public CrosshairSettings Current { get; private set; } = CrosshairSettings.Default;

    /// <summary>
    /// Where the overlay covers the desktop: the chosen monitor and whether
    /// the crosshair is centred or follows the pointer. The overlay itself is
    /// still off at every launch; only the placement is remembered.
    /// </summary>
    public CrosshairOverlayPlacement OverlayPlacement { get; private set; } =
        CrosshairOverlayPlacement.Default;

    /// <summary>Saved crosshairs, in the order the user created them.</summary>
    public IReadOnlyList<CrosshairPreset> Presets => _presets;

    /// <summary>The id of the preset that was last selected, if one was.</summary>
    public string? ActivePresetId => _activePresetId;

    /// <summary>Raised after the saved crosshair or presets change.</summary>
    public event EventHandler? Changed;

    public static CrosshairPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new CrosshairPreferences();
        }

        var preferences = new CrosshairPreferences
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>
    /// Clamps, applies and stores the current crosshair settings. Saved
    /// presets stay unchanged until <see cref="UpdatePreset"/> or
    /// <see cref="CreatePreset"/> is called.
    /// </summary>
    public void Save(CrosshairSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Current = settings.Normalize();

        Write();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Stores the overlay monitor and mode without touching the crosshair
    /// appearance or saved presets.
    /// </summary>
    public void SaveOverlayPlacement(CrosshairOverlayPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        var normalized = placement.Normalize();

        if (normalized == OverlayPlacement)
        {
            return;
        }

        OverlayPlacement = normalized;
        Write();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the current crosshair into an existing preset.</summary>
    public bool UpdatePreset(string? id, CrosshairSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var index = _presets.FindIndex(x => x.Id == id);

        if (index < 0)
        {
            return false;
        }

        var normalized = settings.Normalize();

        _presets[index] = _presets[index] with { Settings = normalized };
        _activePresetId = _presets[index].Id;
        Current = normalized;

        Write();
        Changed?.Invoke(this, EventArgs.Empty);

        return true;
    }

    /// <summary>
    /// Saves the current crosshair as a new preset and makes it active. Blank
    /// names get a default name, and duplicate names get a number suffix.
    /// </summary>
    public CrosshairPreset CreatePreset(
        string? name,
        CrosshairSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = settings.Normalize();
        var baseName = string.IsNullOrWhiteSpace(name)
            ? "Crosshair"
            : name.Trim();
        var uniqueName = baseName;
        var suffix = 2;

        while (_presets.Any(x =>
                   string.Equals(x.Name, uniqueName, StringComparison.OrdinalIgnoreCase)))
        {
            uniqueName = $"{baseName} ({suffix})";
            suffix++;
        }

        var preset = new CrosshairPreset
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = uniqueName,
            Settings = normalized
        };

        _presets.Add(preset);
        _activePresetId = preset.Id;
        Current = normalized;

        Write();
        Changed?.Invoke(this, EventArgs.Empty);

        return preset;
    }

    /// <summary>Applies a saved preset to the current crosshair.</summary>
    public bool SelectPreset(string? id)
    {
        var preset = _presets.FirstOrDefault(x => x.Id == id);

        if (preset is null)
        {
            return false;
        }

        _activePresetId = preset.Id;
        Current = preset.Settings.Normalize();

        Write();
        Changed?.Invoke(this, EventArgs.Empty);

        return true;
    }

    /// <summary>
    /// Deletes a saved preset. Deleting the active preset keeps the current
    /// crosshair but stops it from changing with the removed preset.
    /// </summary>
    public bool DeletePreset(string? id)
    {
        var index = _presets.FindIndex(x => x.Id == id);

        if (index < 0)
        {
            return false;
        }

        _presets.RemoveAt(index);

        if (_activePresetId == id)
        {
            _activePresetId = null;
        }

        Write();
        Changed?.Invoke(this, EventArgs.Empty);

        return true;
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

            if (root.EnumerateObject().Any(x =>
                    string.Equals(x.Name, "current", StringComparison.OrdinalIgnoreCase)))
            {
                LoadStored(document);
            }
            else
            {
                // Older files stored the current crosshair directly at the root.
                Current = root.Deserialize<CrosshairSettings>(JsonOptions)?.Normalize() ??
                          CrosshairSettings.Default;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken file leaves the default crosshair in place.
            ResetToDefault();
        }
    }

    private void LoadStored(JsonDocument document)
    {
        var stored = document.RootElement.Deserialize<StoredCrosshair>(JsonOptions);

        if (stored is null)
        {
            return;
        }

        Current = (stored.Current ?? CrosshairSettings.Default).Normalize();
        OverlayPlacement =
            (stored.OverlayPlacement ?? CrosshairOverlayPlacement.Default).Normalize();
        _presets.Clear();

        foreach (var preset in stored.Presets ?? [])
        {
            if (preset is null ||
                string.IsNullOrWhiteSpace(preset.Id) ||
                _presets.Any(x => x.Id == preset.Id))
            {
                continue;
            }

            _presets.Add(new CrosshairPreset
            {
                Id = preset.Id.Trim(),
                Name = string.IsNullOrWhiteSpace(preset.Name)
                    ? "Crosshair"
                    : preset.Name.Trim(),
                Settings = (preset.Settings ?? CrosshairSettings.Default).Normalize()
            });

            if (_presets.Count >= MaximumStoredPresets)
            {
                break;
            }
        }

        _activePresetId = _presets.Any(x => x.Id == stored.ActivePresetId)
            ? stored.ActivePresetId
            : null;
    }

    private void ResetToDefault()
    {
        Current = CrosshairSettings.Default;
        OverlayPlacement = CrosshairOverlayPlacement.Default;
        _presets.Clear();
        _activePresetId = null;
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
            var stored = new StoredCrosshair
            {
                Current = Current,
                OverlayPlacement = OverlayPlacement,
                Presets = [.. _presets],
                ActivePresetId = _activePresetId
            };

            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(stored, JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // The crosshair still applies until the app closes.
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

    private sealed class StoredCrosshair
    {
        public CrosshairSettings? Current { get; set; } = CrosshairSettings.Default;

        public CrosshairOverlayPlacement? OverlayPlacement { get; set; }

        public List<CrosshairPreset?>? Presets { get; set; } = [];

        public string? ActivePresetId { get; set; }
    }
}
