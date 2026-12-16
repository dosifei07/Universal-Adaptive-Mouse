using System.Globalization;
using Microsoft.Data.Sqlite;

namespace UAM.Application;

/// <summary>A maintenance action refused with an actionable explanation.</summary>
public sealed class DatabaseMaintenanceException : InvalidOperationException
{
    public DatabaseMaintenanceException(string message)
        : base(message)
    {
    }

    public DatabaseMaintenanceException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Snapshot of the local database file's health and footprint.</summary>
public sealed record DatabaseHealthReport
{
    public bool DatabaseExists { get; init; }

    public bool QuickCheckOk { get; init; }

    /// <summary>First row of PRAGMA quick_check ("ok" when healthy).</summary>
    public string QuickCheckMessage { get; init; } = "";

    public long DatabaseBytes { get; init; }

    public long WalBytes { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Latest backup copy found beside the database, if any.</summary>
    public string? LastBackupPath { get; init; }

    public DateTime? LastBackupUtc { get; init; }

    /// <summary>True when the database file itself is marked read-only.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Free bytes on the volume holding the database, when known.</summary>
    public long? AvailableFreeBytes { get; init; }

    /// <summary>True when the volume is below the safety threshold.</summary>
    public bool IsLowDiskSpace { get; init; }

    public string Summary { get; init; } = "";
}

/// <summary>Outcome of a checkpoint, VACUUM or ANALYZE run.</summary>
public sealed record DatabaseMaintenanceResult
{
    public required string Action { get; init; }

    public required string Message { get; init; }

    /// <summary>Bytes reclaimed, where the action measures them.</summary>
    public long ReclaimedBytes { get; init; }
}

/// <summary>What a restore replaced, and what it found in the file.</summary>
public sealed record DatabaseRestoreResult
{
    /// <summary>The backup file the user chose.</summary>
    public required string RestoredFrom { get; init; }

    /// <summary>
    /// Copy of the database that the restore replaced, or null when there was
    /// no live database yet. It lets a wrong choice be undone.
    /// </summary>
    public string? ReplacedCopyPath { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }
}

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

    /// <summary>
    /// Replaces the local database with <paramref name="sourcePath"/>. The file
    /// it replaces is copied aside first, so a restore can be undone. The file
    /// must be a UAM database: it is checked for readable pages and for the
    /// tables the app expects before anything is overwritten.
    /// </summary>
    Task<DatabaseRestoreResult> RestoreAsync(
        string sourcePath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs before the database is opened. When the file was last opened by a
    /// different version, it writes a copy beside the database and records the
    /// version that is about to open it. Returns the copy path, or null when
    /// this start needed no copy.
    /// </summary>
    string? EnsureUpgradeBackup(string version);

    /// <summary>Runs <c>PRAGMA quick_check</c> and reports sizes and backup state.</summary>
    Task<DatabaseHealthReport> GetHealthAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Checkpoints the write-ahead log into the main database file.</summary>
    Task<DatabaseMaintenanceResult> CheckpointWalAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Rebuilds the database file compactly and reclaims free pages.</summary>
    Task<DatabaseMaintenanceResult> VacuumAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Refreshes SQLite query-planner statistics.</summary>
    Task<DatabaseMaintenanceResult> AnalyzeAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the safe maintenance sequence: WAL checkpoint, then ANALYZE, then
    /// VACUUM when requested. Never runs VACUUM while another connection holds
    /// the file open; the failure is translated to an actionable message.
    /// </summary>
    Task<DatabaseMaintenanceResult> OptimizeAsync(
        bool vacuum,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Backs up the configured database without touching the live rows. Switching
/// databases is a configuration change (the app opens one local file at start
/// up), so backup and restore only ever produce or replace that one file.
/// </summary>
public sealed class DatabaseMaintenanceService : IDatabaseMaintenanceService
{
    /// <summary>Suffix of the sidecar that records the last version to open the file.</summary>
    public const string VersionMarkerSuffix = ".version";

    private readonly UamApplicationOptions _options;

    public DatabaseMaintenanceService(UamApplicationOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Path of the sidecar that records the opening version.</summary>
    public static string VersionMarkerPathFor(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        return Path.GetFullPath(databasePath) + VersionMarkerSuffix;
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

        await CopyDatabaseAsync(source, destination, cancellationToken)
            .ConfigureAwait(false);

        return destination;
    }

    public async Task<DatabaseRestoreResult> RestoreAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var live = Path.GetFullPath(_options.DatabasePath);
        var source = Path.GetFullPath(sourcePath);

        if (string.Equals(live, source, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The file to restore must differ from the live database.");
        }

        if (!File.Exists(source))
        {
            throw new FileNotFoundException(
                $"The file to restore '{source}' does not exist.",
                source);
        }

        var counts = await InspectAsync(source, cancellationToken)
            .ConfigureAwait(false);

        string? replaced = null;

        if (File.Exists(live))
        {
            // Keep what is about to disappear, so a wrong choice can be undone
            // by restoring this copy in turn.
            replaced = NextFreePath(
                BackupPathFor(live, "replaced", DateTime.UtcNow));

            await CopyDatabaseAsync(live, replaced, cancellationToken)
                .ConfigureAwait(false);
        }

        var directory = Path.GetDirectoryName(live);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Microsoft.Data.Sqlite pools connections by default. Closing them
        // first checkpoints their write-ahead log into the old file and drops
        // the handles, so the replacement below cannot race a late flush into
        // the restored file.
        SqliteConnection.ClearAllPools();

        // These belong to the file that is about to be replaced.
        foreach (var sidecar in new[] { live + "-wal", live + "-shm" })
        {
            if (File.Exists(sidecar))
            {
                File.Delete(sidecar);
            }
        }

        File.Copy(source, live, overwrite: true);

        // Forget the opening version so the next start copies the restored
        // file before an upgrade opens it.
        var marker = VersionMarkerPathFor(live);

        if (File.Exists(marker))
        {
            File.Delete(marker);
        }

        return new DatabaseRestoreResult
        {
            RestoredFrom = source,
            ReplacedCopyPath = replaced,
            SessionCount = counts.Sessions,
            ObservationCount = counts.Observations
        };
    }

    private const long LowDiskThresholdBytes = 100L * 1024 * 1024;

    public async Task<DatabaseHealthReport> GetHealthAsync(
        CancellationToken cancellationToken = default)
    {
        var database = Path.GetFullPath(_options.DatabasePath);

        if (!File.Exists(database))
        {
            return new DatabaseHealthReport
            {
                DatabaseExists = false,
                QuickCheckMessage = "No database file exists yet.",
                Summary = "No local database exists yet."
            };
        }

        var databaseBytes = new FileInfo(database).Length;
        var walBytes = SidecarLength(database + "-wal");
        var isReadOnly = IsReadOnlyFile(database);
        var freeBytes = TryGetAvailableFreeBytes(database);
        var isLowDisk = freeBytes is { } free && free < LowDiskThresholdBytes;
        var quick = "not run";
        var ok = false;
        var sessions = 0;
        var observations = 0;

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA quick_check";

                var first = await check.ExecuteScalarAsync(cancellationToken)
                    .ConfigureAwait(false);

                quick = Convert.ToString(first, CultureInfo.InvariantCulture)
                    ?? "unknown";
                ok = string.Equals(quick, "ok", StringComparison.OrdinalIgnoreCase);
            }

            if (ok)
            {
                sessions = await TryCountAsync(connection, "TrainingSessions", cancellationToken)
                    .ConfigureAwait(false);
                observations = await TryCountAsync(connection, "TrainingObservations", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (SqliteException exception)
        {
            quick = TranslateSqliteFailure(exception, "check the database").Message;
        }

        var lastBackup = FindLatestBackup(database);
        var summary = !ok
            ? $"Health check failed: {quick}"
            : isReadOnly
                ? "Database is healthy but read-only; changes cannot be saved."
                : isLowDisk
                    ? $"Database is healthy, but the disk has only {FormatBytes(freeBytes ?? 0)} free."
                    : $"Database is healthy ({FormatBytes(databaseBytes)}; WAL {FormatBytes(walBytes)}).";

        return new DatabaseHealthReport
        {
            DatabaseExists = true,
            QuickCheckOk = ok,
            QuickCheckMessage = quick,
            DatabaseBytes = databaseBytes,
            WalBytes = walBytes,
            SessionCount = sessions,
            ObservationCount = observations,
            LastBackupPath = lastBackup?.FullName,
            LastBackupUtc = lastBackup?.LastWriteTimeUtc,
            IsReadOnly = isReadOnly,
            AvailableFreeBytes = freeBytes,
            IsLowDiskSpace = isLowDisk,
            Summary = summary
        };
    }

    public async Task<DatabaseMaintenanceResult> CheckpointWalAsync(
        CancellationToken cancellationToken = default)
    {
        var database = RequireDatabase();
        var before = SidecarLength(database + "-wal");

        await ExecuteMaintenanceAsync(
            database,
            "PRAGMA wal_checkpoint(TRUNCATE);",
            "WAL checkpoint",
            cancellationToken).ConfigureAwait(false);

        var after = SidecarLength(database + "-wal");
        var reclaimed = Math.Max(0, before - after);

        return new DatabaseMaintenanceResult
        {
            Action = "Checkpoint",
            ReclaimedBytes = reclaimed,
            Message =
                $"Checkpointed the write-ahead log into the database " +
                $"({FormatBytes(reclaimed)} reclaimed)."
        };
    }

    public async Task<DatabaseMaintenanceResult> VacuumAsync(
        CancellationToken cancellationToken = default)
    {
        var database = RequireDatabase();
        var before = new FileInfo(database).Length;

        await ExecuteMaintenanceAsync(
            database,
            "VACUUM;",
            "VACUUM",
            cancellationToken).ConfigureAwait(false);

        var after = new FileInfo(database).Length;
        var reclaimed = Math.Max(0, before - after);

        return new DatabaseMaintenanceResult
        {
            Action = "Vacuum",
            ReclaimedBytes = reclaimed,
            Message =
                $"Rebuilt the database ({FormatBytes(reclaimed)} reclaimed; " +
                $"now {FormatBytes(after)})."
        };
    }

    public async Task<DatabaseMaintenanceResult> AnalyzeAsync(
        CancellationToken cancellationToken = default)
    {
        var database = RequireDatabase();

        await ExecuteMaintenanceAsync(
            database,
            "ANALYZE;",
            "ANALYZE",
            cancellationToken).ConfigureAwait(false);

        return new DatabaseMaintenanceResult
        {
            Action = "Analyze",
            Message = "Refreshed query-planner statistics (ANALYZE)."
        };
    }

    public async Task<DatabaseMaintenanceResult> OptimizeAsync(
        bool vacuum,
        CancellationToken cancellationToken = default)
    {
        var checkpoint = await CheckpointWalAsync(cancellationToken)
            .ConfigureAwait(false);
        var analyze = await AnalyzeAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!vacuum)
        {
            return new DatabaseMaintenanceResult
            {
                Action = "Optimize",
                ReclaimedBytes = checkpoint.ReclaimedBytes,
                Message = $"{checkpoint.Message} {analyze.Message}"
            };
        }

        var compact = await VacuumAsync(cancellationToken).ConfigureAwait(false);

        return new DatabaseMaintenanceResult
        {
            Action = "Optimize + Vacuum",
            ReclaimedBytes = checkpoint.ReclaimedBytes + compact.ReclaimedBytes,
            Message =
                $"{checkpoint.Message} {analyze.Message} {compact.Message}"
        };
    }

    private string RequireDatabase()
    {
        var database = Path.GetFullPath(_options.DatabasePath);

        if (!File.Exists(database))
        {
            throw new DatabaseMaintenanceException(
                "No local database exists yet, so there is nothing to maintain.");
        }

        if (IsReadOnlyFile(database))
        {
            throw new DatabaseMaintenanceException(
                "The database file is marked read-only. Remove the read-only " +
                "attribute (or check folder permissions) and try again; no " +
                "changes were made.");
        }

        return database;
    }

    private static async Task ExecuteMaintenanceAsync(
        string database,
        string sql,
        string action,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadWrite
        }.ToString();

        try
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw TranslateSqliteFailure(exception, action);
        }
    }

    /// <summary>Turns low-level SQLite errors into actionable guidance.</summary>
    public static DatabaseMaintenanceException TranslateSqliteFailure(
        SqliteException exception,
        string action)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var code = exception.SqliteErrorCode;

        // SQLITE_FULL = 13, SQLITE_READONLY = 8, SQLITE_CANTOPEN = 14,
        // SQLITE_IOERR = 10.
        if (code == 13)
        {
            return new DatabaseMaintenanceException(
                $"Could not {action}: the disk is full. Free some space, then " +
                "try again. No partial change was committed.",
                exception);
        }

        if (code is 8 or 14)
        {
            return new DatabaseMaintenanceException(
                $"Could not {action}: the database is read-only or cannot be " +
                "opened for writing. Check file and folder permissions, then " +
                "try again.",
                exception);
        }

        if (code is 5 or 6)
        {
            return new DatabaseMaintenanceException(
                $"Could not {action}: the database is busy. Close other UAM " +
                "windows or CLI commands and try again.",
                exception);
        }

        if (code is 10 or 11)
        {
            return new DatabaseMaintenanceException(
                $"Could not {action}: the disk reported an I/O error. Check " +
                "the drive and free space before retrying.",
                exception);
        }

        return new DatabaseMaintenanceException(
            $"Could not {action}: {exception.Message}",
            exception);
    }

    private static bool IsReadOnlyFile(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static long? TryGetAvailableFreeBytes(string database)
    {
        try
        {
            var directory = Path.GetDirectoryName(database) ?? ".";
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!)
                .AvailableFreeSpace;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            ArgumentException)
        {
            return null;
        }
    }

    private static FileInfo? FindLatestBackup(string database)
    {
        try
        {
            var directory = Path.GetDirectoryName(database) ?? ".";
            var name = Path.GetFileNameWithoutExtension(database);

            return new DirectoryInfo(directory)
                .GetFiles($"{name}-backup-*.db", SearchOption.TopDirectoryOnly)
                .OrderByDescending(x => x.LastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<int> TryCountAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CountAsync(connection, table, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    private static long SidecarLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }

        return $"{bytes / (1024.0 * 1024):0.0} MB";
    }

    public string? EnsureUpgradeBackup(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var database = Path.GetFullPath(_options.DatabasePath);

        // Nothing is stored yet, so nothing can be lost by this start.
        if (!File.Exists(database))
        {
            return null;
        }

        var marker = VersionMarkerPathFor(database);
        var previous = File.Exists(marker)
            ? File.ReadAllText(marker).Trim()
            : string.Empty;

        if (string.Equals(previous, version, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // The first start after this feature arrives has no marker, so the
        // previous version is unknown. It still gets one copy, labelled so.
        var label = string.IsNullOrWhiteSpace(previous)
            ? "previous"
            : SafeLabel(previous);

        var backup = NextFreePath(
            BackupPathFor(database, $"before-{label}", DateTime.UtcNow));

        CopyDatabase(database, backup);

        Directory.CreateDirectory(Path.GetDirectoryName(marker) ?? ".");
        File.WriteAllText(marker, version);

        return backup;
    }

    private static async Task CopyDatabaseAsync(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        RemoveDestination(destination);

        await using var connection = new SqliteConnection($"Data Source={source}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = VacuumInto(destination);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Synchronous copy for the start-up path, which must finish before the
    /// database is opened. SQLite runs these calls on the calling thread.
    /// </summary>
    private static void CopyDatabase(string source, string destination)
    {
        RemoveDestination(destination);

        using var connection = new SqliteConnection($"Data Source={source}");
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = VacuumInto(destination);
        command.ExecuteNonQuery();
    }

    private static void RemoveDestination(string destination)
    {
        var directory = Path.GetDirectoryName(destination);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // VACUUM INTO refuses an existing file, so a stale copy is replaced
        // instead of failing with an obscure SQLite error.
        if (File.Exists(destination))
        {
            File.Delete(destination);
        }
    }

    // VACUUM INTO takes a literal path, not a parameter; the path is escaped
    // for a single-quoted SQLite string literal.
    private static string VacuumInto(string destination)
    {
        return
            $"VACUUM INTO '{destination.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    /// <summary>
    /// Reads the candidate file without writing to it. A file that is not a
    /// readable database, or that lacks the tables the app reads, is refused
    /// before anything is replaced.
    /// </summary>
    private static async Task<(int Sessions, int Observations)> InspectAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        await using var connection = new SqliteConnection(connectionString);

        try
        {
            return await InspectCoreAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            // SQLite opens the file lazily, so a file that is not a database
            // fails at the first statement, not at Open.
            throw new InvalidOperationException(
                "That file is not a readable SQLite database, so it was not " +
                $"restored. {exception.Message}",
                exception);
        }
    }

    private static async Task<(int Sessions, int Observations)> InspectCoreAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check";

            var result = await check.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false);

            if (!string.Equals(
                    result as string,
                    "ok",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "That file failed its integrity check, so it was not " +
                    "restored.");
            }
        }

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (var list = connection.CreateCommand())
        {
            list.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'table'";

            await using var reader = await list
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken)
                       .ConfigureAwait(false))
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var required in RequiredTables)
        {
            if (!tables.Contains(required))
            {
                throw new InvalidOperationException(
                    $"That file is not a UAM database: the '{required}' table " +
                    "is missing, so it was not restored.");
            }
        }

        var sessions = await CountAsync(
                connection,
                RequiredTables[0],
                cancellationToken)
            .ConfigureAwait(false);

        var observations = await CountAsync(
                connection,
                RequiredTables[1],
                cancellationToken)
            .ConfigureAwait(false);

        return (sessions, observations);
    }

    private static readonly string[] RequiredTables =
    [
        "TrainingSessions",
        "TrainingObservations",
        "Recommendations",
        "ApprovedProfiles",
        "ProfileRevisions",
        "ImportRecords"
    ];

    private static async Task<int> CountAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();

        // The name is one of the compile-time constants above, not user input.
#pragma warning disable EF1003
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
#pragma warning restore EF1003

        var result = await command.ExecuteScalarAsync(cancellationToken)
            .ConfigureAwait(false);

        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static string BackupPathFor(
        string databasePath,
        string label,
        DateTime utcNow)
    {
        var directory = Path.GetDirectoryName(databasePath) ?? ".";
        var name = Path.GetFileNameWithoutExtension(databasePath);
        var stamp = utcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        return Path.Combine(directory, $"{name}-backup-{label}-{stamp}.db");
    }

    /// <summary>Keeps two backups made in the same second from colliding.</summary>
    private static string NextFreePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var counter = 2;

        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"{name}-{counter}{extension}");
            counter++;
        }

        return path;
    }

    /// <summary>Keeps a version string usable in a file name.</summary>
    private static string SafeLabel(string version)
    {
        var safe = new string(version
            .Select(x => char.IsLetterOrDigit(x) || x is '.' or '-' or '+'
                ? x
                : '-')
            .ToArray());

        return safe.Length == 0 ? "previous" : safe;
    }
}
