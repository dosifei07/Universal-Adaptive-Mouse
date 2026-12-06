using Microsoft.Data.Sqlite;

namespace UAM.Application;

/// <summary>Local maintenance actions the Settings page offers.</summary>
public interface IDatabaseMaintenanceService
{
    /// <summary>
    /// Writes a consistent copy of the local database to
    /// <paramref name="destinationPath"/> and returns its full path. It uses
    /// SQLite's own backup into a new file, so a copy taken while the app is
    /// running is never a torn page image.
    /// </summary>
    Task<string> BackupAsync(
        string destinationPath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Backs up the configured database without touching the live rows. Switching
/// databases is a configuration change (the app opens one local file at start
/// up), so this service only ever produces copies.
/// </summary>
public sealed class DatabaseMaintenanceService : IDatabaseMaintenanceService
{
    private readonly UamApplicationOptions _options;

    public DatabaseMaintenanceService(UamApplicationOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<string> BackupAsync(
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var source = Path.GetFullPath(_options.DatabasePath);
        var destination = Path.GetFullPath(destinationPath);

        if (string.Equals(source, destination, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The backup path must differ from the database path.");
        }

        if (!File.Exists(source))
        {
            throw new InvalidOperationException(
                $"The local database '{source}' does not exist yet, so there " +
                "is nothing to back up.");
        }

        // A stale destination would make SQLITE_ERROR out of an obvious
        // mistake, so remove it first instead of failing obscurely.
        if (File.Exists(destination))
        {
            File.Delete(destination);
        }

        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = new SqliteConnection($"Data Source={source}");
        await connection.OpenAsync(cancellationToken);

        // VACUUM INTO takes a literal path, not a parameter; the path is
        // escaped for a single-quoted SQLite string literal.
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"VACUUM INTO '{destination.Replace("'", "''", StringComparison.Ordinal)}'";
        await command.ExecuteNonQueryAsync(cancellationToken);

        return destination;
    }
}
