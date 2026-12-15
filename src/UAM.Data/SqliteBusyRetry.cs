using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace UAM.Data;

/// <summary>
/// Retries a short database operation when SQLite reports that another
/// connection holds the lock. Each attempt starts with a fresh context and a
/// short backoff, so the desktop app and the CLI can share one file without
/// failing on the first collision.
/// </summary>
internal static class SqliteBusyRetry
{
    /// <summary>Total attempts, including the first one.</summary>
    public const int MaxAttempts = 4;

    private static readonly int[] DelaysMilliseconds = [100, 200, 400];

    public static bool IsBusy(SqliteException exception)
    {
        // 5 = SQLITE_BUSY, 6 = SQLITE_LOCKED. Extended codes keep the low byte.
        return exception.SqliteErrorCode is 5 or 6;
    }

    private static bool IsBusy(DbUpdateException exception)
    {
        return exception.InnerException is SqliteException sqlite &&
               IsBusy(sqlite);
    }

    public static async Task<T> ExecuteAsync<T>(
        string databasePath,
        Func<Task<T>> operation,
        Action reset,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(reset);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation().ConfigureAwait(false);
            }
            catch (Exception exception)
                when (exception is SqliteException sqlite && IsBusy(sqlite) ||
                      exception is DbUpdateException update && IsBusy(update))
            {
                if (attempt >= MaxAttempts)
                {
                    throw new DatabaseBusyException(databasePath, exception);
                }

                reset();

                var delay = DelaysMilliseconds[
                    Math.Min(attempt - 1, DelaysMilliseconds.Length - 1)];

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
