using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The transformation boundaries the user started recently, most recent
/// first. It is a small JSON file beside the local database and only feeds a
/// picker; starting a transformation still requires the explicit Start press.
/// A broken or missing file means no recent entries, never a blocked app.
/// </summary>
public sealed class TransformationBoundaryPreferences
{
    public const string FileName = "uam.boundaries.json";

    public const int MaximumRecent = 8;

    private const string RecentPropertyName = "recentBoundaries";

    private readonly List<string> _recent = [];
    private string? _path;

    private TransformationBoundaryPreferences()
    {
    }

    /// <summary>Used by tests and by a build with no persisted settings.</summary>
    public static TransformationBoundaryPreferences CreateInMemory() => new();

    /// <summary>The remembered boundaries, most recent first.</summary>
    public IReadOnlyList<string> Recent => _recent;

    public static TransformationBoundaryPreferences ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (string.IsNullOrEmpty(folder))
        {
            return new TransformationBoundaryPreferences();
        }

        var preferences = new TransformationBoundaryPreferences
        {
            _path = Path.Combine(folder, FileName)
        };

        preferences.Load();

        return preferences;
    }

    /// <summary>
    /// Records a boundary that was actually used. Blank values and exact
    /// duplicates (ignoring case) are ignored or moved to the front, and the
    /// list stays short enough to scan.
    /// </summary>
    public void Record(string? boundary)
    {
        var trimmed = boundary?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        var existing = _recent.FindIndex(x =>
            string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase));

        if (existing == 0)
        {
            return;
        }

        if (existing > 0)
        {
            _recent.RemoveAt(existing);
        }

        _recent.Insert(0, trimmed);

        if (_recent.Count > MaximumRecent)
        {
            _recent.RemoveRange(
                MaximumRecent,
                _recent.Count - MaximumRecent);
        }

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

            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(
                    RecentPropertyName,
                    out var recent) ||
                recent.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in recent.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var boundary = item.GetString()?.Trim();

                if (string.IsNullOrEmpty(boundary) ||
                    _recent.Any(x => string.Equals(
                        x,
                        boundary,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                _recent.Add(boundary);

                if (_recent.Count == MaximumRecent)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _recent.Clear();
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
                JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [RecentPropertyName] = _recent
                }));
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
