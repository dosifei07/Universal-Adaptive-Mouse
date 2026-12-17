using System.Text.Json;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The small marker kept beside the local database while an opted-in summary
/// capture is running. It holds only the run metadata (no movement, counts or
/// timestamps per event) so a run that did not stop cleanly can be recorded as
/// Interrupted at the next start. It is removed when the run is finalized.
/// </summary>
public sealed class TransformationRunCheckpoint
{
    public const string FileName = "uam.transformation-run.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string? _path;

    private TransformationRunCheckpoint(string? path)
    {
        _path = path;
    }

    public static TransformationRunCheckpoint CreateInMemory() => new(null);

    public static TransformationRunCheckpoint ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var folder = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        return new TransformationRunCheckpoint(
            string.IsNullOrEmpty(folder)
                ? null
                : Path.Combine(folder, FileName));
    }

    /// <summary>Writes the marker. A failure never stops a transformation.</summary>
    public void Write(TransformationRunCaptureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_path is null)
        {
            return;
        }

        var temporaryPath = _path + ".tmp";

        try
        {
            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(context, Options));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            NotSupportedException)
        {
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// Reads the marker from an unfinished run, or null when none exists or it
    /// cannot be decoded. A corrupt marker is not treated as a run.
    /// </summary>
    public TransformationRunCaptureContext? TryRead()
    {
        if (_path is null || !File.Exists(_path))
        {
            return null;
        }

        try
        {
            var context = JsonSerializer.Deserialize<TransformationRunCaptureContext>(
                File.ReadAllText(_path),
                Options);

            if (context is null ||
                string.IsNullOrWhiteSpace(context.Id) ||
                string.IsNullOrWhiteSpace(context.ApplicationBoundary) ||
                context.StartedAtUtc == default)
            {
                return null;
            }

            return context;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Removes the marker after a run was finalized or recovered.</summary>
    public void Clear()
    {
        if (_path is null)
        {
            return;
        }

        TryDelete(_path);
        TryDelete(_path + ".tmp");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            NotSupportedException)
        {
            // A stray marker or temporary file is harmless.
        }
    }
}
