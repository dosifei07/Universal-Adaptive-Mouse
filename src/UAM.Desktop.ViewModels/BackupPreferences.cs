using System.Globalization;
using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The user's choice for automatic local backups and their retention limit,
/// stored as a small JSON file beside the local database. Automatic backups
/// are on by default and keep the newest few dated copies; turning them off
/// stops both new automatic copies and retention cleanup. A broken or missing
/// file falls back to the defaults.
/// </summary>
public sealed class BackupPreferences
{
    public const string FileName = "uam.backups.json";

    public const bool DefaultEnabled = true;

    public const int DefaultRetentionLimit =
        UAM.Application.DatabaseMaintenanceService.DefaultAutomaticBackupRetention;

    public const int MinimumRetentionLimit =
        UAM.Application.DatabaseMaintenanceService.MinimumAutomaticBackupRetention;

    public const int MaximumRetentionLimit =
        UAM.Application.DatabaseMaintenanceService.MaximumAutomaticBackupRetention;

    private const string EnabledProperty = "automaticBackupsEnabled";
    private const string RetentionProperty = "retentionLimit";

    private string? _path;

    private BackupPreferences(bool enabled, int retentionLimit)
    {
        AutomaticBackupsEnabled = enabled;
        RetentionLimit = ClampLimit(retentionLimit);
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static BackupPreferences CreateInMemory(
        bool enabled = DefaultEnabled,
        int retentionLimit = DefaultRetentionLimit) =>
        new(enabled, retentionLimit);

    /// <summary>Whether a dated automatic copy is written at start-up.</summary>
    public bool AutomaticBackupsEnabled { get; private set; }

    /// <summary>
    /// How many automatic copies are kept. Only automatic copies beyond this
    /// limit are removed; every other backup file is left alone.
    /// </summary>
    public int RetentionLimit { get; private set; }

    public static BackupPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return CreateInMemory();
        }

        var preferences = CreateInMemory();
        preferences._path = Path.Combine(folder, FileName);
        preferences.Load();

        return preferences;
    }

    public static int ClampLimit(int retentionLimit) =>
        Math.Clamp(retentionLimit, MinimumRetentionLimit, MaximumRetentionLimit);

    /// <summary>
    /// Stores the on/off choice. A file that cannot be written keeps the
    /// choice for this run only; it never blocks the user from changing it.
    /// </summary>
    public void SetAutomaticBackupsEnabled(bool enabled)
    {
        if (AutomaticBackupsEnabled == enabled)
        {
            return;
        }

        AutomaticBackupsEnabled = enabled;
        Save();
    }

    /// <summary>Stores the retention limit, clamped to 1-20.</summary>
    public void SetRetentionLimit(int retentionLimit)
    {
        var clamped = ClampLimit(retentionLimit);

        if (RetentionLimit == clamped)
        {
            return;
        }

        RetentionLimit = clamped;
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

            if (document.RootElement.TryGetProperty(EnabledProperty, out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                AutomaticBackupsEnabled = enabled.GetBoolean();
            }

            if (document.RootElement.TryGetProperty(RetentionProperty, out var limit) &&
                limit.ValueKind == JsonValueKind.Number &&
                limit.TryGetInt32(out var parsed))
            {
                RetentionLimit = ClampLimit(parsed);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable file leaves the defaults in place.
            AutomaticBackupsEnabled = DefaultEnabled;
            RetentionLimit = DefaultRetentionLimit;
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
            var json =
                "{\"" + EnabledProperty + "\": " +
                (AutomaticBackupsEnabled ? "true" : "false") +
                ", \"" + RetentionProperty + "\": " +
                RetentionLimit.ToString(CultureInfo.InvariantCulture) + "}";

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
