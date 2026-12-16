using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Data.Sqlite;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Application;

/// <summary>
/// Creates short-lived, initialized stores. A store owns a DbContext, so
/// services create one per operation instead of sharing a context across
/// threads or UI interactions.
/// </summary>
/// <remarks>
/// Read-like operations can go through <see cref="ReadAsync{T}"/> and
/// <see cref="CachedAsync{T}"/>. They run on a worker thread so opening a large
/// database never blocks the UI thread, and their results are reused until the
/// database file changes. The change check is repeated before a cached value
/// is returned, so a save through another store or the CLI is visible on the
/// next read instead of serving stale rows.
/// </remarks>
public sealed class TrainingStoreFactory
{
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, object> _cache = new(StringComparer.Ordinal);
    private string _cacheFingerprint = string.Empty;
    private bool _cachePrimed;

    public TrainingStoreFactory(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
    }

    public string DatabasePath { get; }

    public async Task<TrainingStore> CreateAsync(
        CancellationToken cancellationToken = default)
    {
        var store = new TrainingStore(DatabasePath);
        try
        {
            await store.InitializeAsync(cancellationToken);
            return store;
        }
        catch
        {
            await store.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Runs work that reads fresh state on a worker thread without caching the
    /// result. Used for checks whose answer also depends on files outside the
    /// database, such as provider authorization, but must still never block
    /// the UI thread.
    /// </summary>
    internal Task<T> OffloadAsync<T>(
        Func<CancellationToken, Task<T>> load,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(load);

        return Task.Run(
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await load(cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs a read against a fresh store on a worker thread. A successful
    /// result is cached under <paramref name="cacheKey"/> until the database
    /// file changes.
    /// </summary>
    internal Task<T> ReadAsync<T>(
        string cacheKey,
        Func<TrainingStore, CancellationToken, Task<T>> load,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ArgumentNullException.ThrowIfNull(load);

        return CachedAsync(
            cacheKey,
            async token =>
            {
                await using var store = await CreateAsync(token)
                    .ConfigureAwait(false);

                return await load(store, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs a cached computation on a worker thread. The loader may itself use
    /// <see cref="ReadAsync{T}"/> or <see cref="GetObservationsAsync"/>, which
    /// lets pages share the same parsed snapshot.
    /// </summary>
    internal Task<T> CachedAsync<T>(
        string cacheKey,
        Func<CancellationToken, Task<T>> load,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
        ArgumentNullException.ThrowIfNull(load);

        return Task.Run(
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                var fingerprint = ComputeFingerprint();

                lock (_cacheGate)
                {
                    InvalidateIfChangedLocked(fingerprint);

                    if (_cache.TryGetValue(cacheKey, out var cached) &&
                        cached is T typed)
                    {
                        return typed;
                    }
                }

                var value = await load(cancellationToken).ConfigureAwait(false);

                var after = ComputeFingerprint();

                lock (_cacheGate)
                {
                    if (!string.Equals(_cacheFingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        // A newer read already invalidated the cache.
                    }
                    else if (!string.Equals(_cacheFingerprint, after, StringComparison.Ordinal))
                    {
                        InvalidateIfChangedLocked(after);
                    }
                    else
                    {
                        _cache[cacheKey] = value!;
                    }
                }

                return value;
            },
            cancellationToken);
    }

    /// <summary>
    /// The full stored observation snapshot, shared by the dashboard and the
    /// analysis page. Callers still apply their own study and exclusion
    /// filters.
    /// </summary>
    internal Task<IReadOnlyList<TrainingObservation>> GetObservationsAsync(
        CancellationToken cancellationToken = default)
    {
        return CachedAsync(
            "observations:all",
            async token =>
            {
                await using var store = await CreateAsync(token)
                    .ConfigureAwait(false);

                return await store.LoadObservationsAsync(
                    cancellationToken: token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <summary>
    /// Loads the shared observation snapshot off the UI thread so the next
    /// analysis, dashboard or optimization page opens warm instead of paying
    /// the full SQLite read on its first activation.
    /// </summary>
    public Task WarmObservationsCacheAsync(
        CancellationToken cancellationToken = default)
    {
        return GetObservationsAsync(cancellationToken);
    }

    private void InvalidateIfChangedLocked(string fingerprint)
    {
        if (_cachePrimed &&
            string.Equals(_cacheFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return;
        }

        _cache.Clear();
        _cacheFingerprint = fingerprint;
        _cachePrimed = true;
    }

    /// <summary>
    /// Cheap identity of the current database contents. The file size and
    /// timestamp catch ordinary commits; the SQLite change counter catches a
    /// write that happened within the same timestamp granularity; and the
    /// explicit write revision (PRAGMA user_version, bumped by every
    /// TrainingStore write in its transaction) catches a commit from another
    /// process even when the file statistics look unchanged.
    /// </summary>
    private string ComputeFingerprint()
    {
        return string.Join(
            "|",
            StatFile(DatabasePath, ignoreEmpty: false),
            StatFile(DatabasePath + "-wal", ignoreEmpty: true),
            StatFile(DatabasePath + "-journal", ignoreEmpty: true),
            ReadChangeCounter(DatabasePath).ToString(
                CultureInfo.InvariantCulture),
            ReadWriteRevision(DatabasePath).ToString(
                CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Reads the explicit write revision through SQLite, so a commit recorded
    /// in the WAL is visible before a checkpoint touches the main file.
    /// </summary>
    private static long ReadWriteRevision(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return -1;
            }

            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
                DefaultTimeout = 1
            }.ToString();

            using var connection = new SqliteConnection(connectionString);
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";

            var value = command.ExecuteScalar();

            return value is null or DBNull
                ? -1
                : Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (
            exception is SqliteException or IOException or
                UnauthorizedAccessException or InvalidOperationException)
        {
            return -1;
        }
    }

    private static string StatFile(string path, bool ignoreEmpty)
    {
        try
        {
            var info = new FileInfo(path);

            if (!info.Exists || (ignoreEmpty && info.Length == 0))
            {
                return "-";
            }

            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{info.Length}:{info.LastWriteTimeUtc.Ticks}");
        }
        catch (IOException)
        {
            return "-";
        }
        catch (UnauthorizedAccessException)
        {
            return "-";
        }
    }

    private static int ReadChangeCounter(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length < 100)
            {
                return 0;
            }

            Span<byte> buffer = stackalloc byte[4];
            stream.Position = 24;

            return stream.Read(buffer) == 4
                ? BinaryPrimitives.ReadInt32BigEndian(buffer)
                : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
