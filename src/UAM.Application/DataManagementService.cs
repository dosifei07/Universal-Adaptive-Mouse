using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>One import provenance row plus the live row counts behind it.</summary>
public sealed record ImportHistoryItem
{
    public required ImportRecord Record { get; init; }

    /// <summary>Rows currently stored for this import's session and block.</summary>
    public int StoredObservationCount { get; init; }

    public int ExcludedObservationCount { get; init; }

    public int IncludedObservationCount =>
        Math.Max(0, StoredObservationCount - ExcludedObservationCount);
}

public sealed record DataDeletionResult
{
    public int SessionsDeleted { get; init; }

    public int ObservationsDeleted { get; init; }

    public int ImportRecordsDeleted { get; init; }

    public string Message { get; init; } = "";
}

public sealed record DataArchiveResult
{
    public required string Path { get; init; }

    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    /// <summary>Lower-case SHA-256 of the archive file.</summary>
    public required string Sha256 { get; init; }

    public string Message { get; init; } = "";
}

/// <summary>Persisted archive envelope for old sessions removed from the live database.</summary>
public sealed record DataArchiveDocument
{
    public string SchemaVersion { get; init; } = "1.0";

    public DateTime ArchivedAtUtc { get; init; }

    public DateTime OlderThanUtc { get; init; }

    public required IReadOnlyList<TrainingSessionSummary> Sessions { get; init; }

    public required IReadOnlyList<TrainingObservation> Observations { get; init; }
}

public interface IDataManagementService
{
    Task<IReadOnlyList<ImportHistoryItem>> GetImportsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Stored sessions with observation and exclusion counts.</summary>
    Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Removes exclusion tags from every row of a session.</summary>
    Task<int> UndoExclusionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>Tags several sessions for exclusion atomically.</summary>
    Task<int> BulkExcludeAsync(
        IReadOnlyCollection<string> sessionIds,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes sessions whose last observation is before the cutoff to a JSON
    /// archive, then removes them from the live database in one transaction.
    /// </summary>
    Task<DataArchiveResult> ArchiveOldDataAsync(
        DateTime olderThanUtc,
        string destinationPath,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one import's rows and provenance record atomically.</summary>
    Task<DataDeletionResult> DeleteImportAsync(
        string importId,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a session (all games/blocks) and its provenance.</summary>
    Task<DataDeletionResult> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// User-facing data management operations. Every destructive action runs in
/// one database transaction and reports exact row counts back to the caller.
/// </summary>
public sealed class DataManagementService : IDataManagementService
{
    private readonly TrainingStoreFactory _storeFactory;

    public DataManagementService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
    }

    public async Task<IReadOnlyList<ImportHistoryItem>> GetImportsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var records = await store.GetImportRecordsAsync(
            cancellationToken: cancellationToken);

        var items = new List<ImportHistoryItem>(records.Count);

        foreach (var record in records)
        {
            var counts = await store.GetImportBlockCountsAsync(
                record,
                cancellationToken);

            items.Add(new ImportHistoryItem
            {
                Record = record,
                StoredObservationCount = counts.StoredCount,
                ExcludedObservationCount = counts.ExcludedCount
            });
        }

        return items;
    }

    public async Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.GetSessionsAsync(cancellationToken: cancellationToken);
    }

    public async Task<int> UndoExclusionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.UndoSessionExclusionAsync(sessionId, cancellationToken);
    }

    public async Task<int> BulkExcludeAsync(
        IReadOnlyCollection<string> sessionIds,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                "An exclusion reason is required.",
                nameof(reason));
        }

        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.ExcludeSessionsAsync(
            sessionIds,
            reason,
            cancellationToken);
    }

    public async Task<DataArchiveResult> ArchiveOldDataAsync(
        DateTime olderThanUtc,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var cutoff = olderThanUtc.Kind == DateTimeKind.Utc
            ? olderThanUtc
            : olderThanUtc.ToUniversalTime();
        var destination = Path.GetFullPath(destinationPath);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var sessions = (await store.GetSessionsAsync(cancellationToken))
            .Where(x => x.LastObservationUtc < cutoff)
            .ToList();

        if (sessions.Count == 0)
        {
            return new DataArchiveResult
            {
                Path = destination,
                SessionCount = 0,
                ObservationCount = 0,
                Sha256 = "",
                Message = "No sessions are older than the selected cutoff."
            };
        }

        var sessionIds = sessions
            .Select(x => x.SessionId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var observations = await store.LoadObservationsForSessionsAsync(
            sessionIds,
            cancellationToken);

        var archive = new DataArchiveDocument
        {
            ArchivedAtUtc = DateTime.UtcNow,
            OlderThanUtc = cutoff,
            Sessions = sessions,
            Observations = observations
        };

        var json = JsonSerializer.Serialize(
            archive,
            new JsonSerializerOptions
            {
                WriteIndented = false,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });

        var directory = Path.GetDirectoryName(destination);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write the archive completely before touching the live rows. A failed
        // write leaves the database unchanged.
        var temp = destination + ".tmp";
        await File.WriteAllTextAsync(temp, json, cancellationToken);
        File.Move(temp, destination, overwrite: true);

        var hash = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                await File.ReadAllBytesAsync(destination, cancellationToken)));

        var deleted = await store.DeleteSessionsAsync(
            sessionIds,
            cancellationToken);

        return new DataArchiveResult
        {
            Path = destination,
            SessionCount = deleted.SessionsDeleted,
            ObservationCount = deleted.ObservationsDeleted,
            Sha256 = hash,
            Message =
                $"Archived {deleted.SessionsDeleted} session(s) and " +
                $"{deleted.ObservationsDeleted} observation(s) to " +
                $"{destination}."
        };
    }

    public async Task<DataDeletionResult> DeleteImportAsync(
        string importId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importId);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        var deleted = await store.DeleteImportAsync(importId, cancellationToken);

        if (deleted.ImportRecordsDeleted == 0)
        {
            throw new KeyNotFoundException(
                $"Import record '{importId}' was not found.");
        }

        return new DataDeletionResult
        {
            SessionsDeleted = deleted.SessionsDeleted,
            ObservationsDeleted = deleted.ObservationsDeleted,
            ImportRecordsDeleted = deleted.ImportRecordsDeleted,
            Message =
                $"Deleted the import and {deleted.ObservationsDeleted} " +
                "observation(s)."
        };
    }

    public async Task<DataDeletionResult> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        var deleted = await store.DeleteSessionAsync(sessionId, cancellationToken);

        return new DataDeletionResult
        {
            SessionsDeleted = deleted.SessionsDeleted,
            ObservationsDeleted = deleted.ObservationsDeleted,
            ImportRecordsDeleted = deleted.ImportRecordsDeleted,
            Message =
                $"Deleted session '{sessionId}' " +
                $"({deleted.ObservationsDeleted} observation(s), " +
                $"{deleted.ImportRecordsDeleted} import record(s))."
        };
    }
}
