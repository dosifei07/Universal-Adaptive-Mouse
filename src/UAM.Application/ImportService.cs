using System.Text.Json;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Application;

/// <summary>Thrown when a provider's terms position forbids integration.</summary>
public sealed class ProviderNotPermittedException : InvalidOperationException
{
    public ProviderNotPermittedException(ProviderDefinition provider)
        : base(
            $"Provider '{provider.Name}' is not importable: {provider.Terms}. " +
            provider.TermsNote)
    {
        Provider = provider;
    }

    public ProviderDefinition Provider { get; }
}

/// <summary>
/// Thrown when the provider has no live grant for the scope an import needs.
/// Terms can look acceptable while the specific import scope is missing,
/// expired or revoked; that still fails closed before anything is stored.
/// </summary>
public sealed class ProviderNotAuthorizedException : InvalidOperationException
{
    public ProviderNotAuthorizedException(
        ProviderDefinition provider,
        ProviderPermissionScope scope,
        ProviderAuthorizationState state)
        : base(
            $"Provider '{provider.Name}' is not authorized for {scope}: " +
            $"{state}. Missing, expired, revoked or ambiguous authorization " +
            "never permits canonical training import.")
    {
        Provider = provider;
        Scope = scope;
        State = state;
    }

    public ProviderDefinition Provider { get; }

    public ProviderPermissionScope Scope { get; }

    public ProviderAuthorizationState State { get; }
}

/// <summary>
/// Thrown when a document is tagged as pilot rehearsal data. Pilot sessions
/// run before registration to rehearse the protocol; nothing they record is
/// study data, so the import refuses it before touching the store.
/// </summary>
public sealed class PilotDataImportException : InvalidOperationException
{
    public PilotDataImportException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Thrown when a file or document is larger than the importer will read. The
/// limit protects the app from a runaway file before it is parsed or stored.
/// </summary>
public sealed class ImportLimitExceededException : IOException
{
    public ImportLimitExceededException(string message)
        : base(message)
    {
    }
}


/// <summary>Stage of an import shown in progress UI and logs.</summary>
public enum ImportStage
{
    Reading,
    Validating,
    Storing,
    Completed
}

/// <summary>One progress update emitted while an import runs.</summary>
public sealed record ImportProgress
{
    public required ImportStage Stage { get; init; }

    public int ProcessedObservations { get; init; }

    public int TotalObservations { get; init; }

    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// Overall progress in [0, 1]. Validation and storage each cover half of
    /// the bar so the fraction never moves backwards between stages.
    /// </summary>
    public double Fraction
    {
        get
        {
            var stageFraction = TotalObservations <= 0
                ? 0
                : Math.Clamp((double)ProcessedObservations / TotalObservations, 0, 1);

            return Stage switch
            {
                ImportStage.Validating => stageFraction * 0.5,
                ImportStage.Storing => 0.5 + stageFraction * 0.5,
                ImportStage.Completed => 1,
                _ => 0
            };
        }
    }
}

public sealed record ImportResult
{
    public required ImportOutcome Outcome { get; init; }

    public required TrainingDocument Document { get; init; }

    /// <summary>The stored provenance record; null when nothing was stored.</summary>
    public ImportRecord? Record { get; init; }

    public int SavedCount { get; init; }

    public int RejectedCount { get; init; }

    public string Detail { get; init; } = string.Empty;

    public bool IsDuplicate => Outcome == ImportOutcome.Duplicate;
}

public interface IImportService
{
    Task<ImportResult> ImportFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<ImportResult> ImportContentAsync(
        string content,
        CancellationToken cancellationToken = default);

    Task<ImportResult> ImportDocumentAsync(
        TrainingDocument document,
        string contentHash,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// File import variant that reports stage progress. Implementations that
    /// do not support progress fall back to the ordinary import.
    /// </summary>
    Task<ImportResult> ImportFileWithProgressAsync(
        string filePath,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken = default)
        => ImportFileAsync(filePath, cancellationToken);

    Task<IReadOnlyList<ImportRecord>> GetImportsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Imports canonical training documents with provenance and idempotency.
///
/// The identity of an import is provider + source session + SHA-256 content
/// hash. Seeing the same content again only updates attempt metadata; it never
/// writes observations twice. Provider terms are checked before any data is
/// stored, so a "not permitted" source cannot be imported at all.
/// </summary>
public sealed class ImportService : IImportService
{
    /// <summary>Largest canonical document the importer reads, in bytes.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    /// <summary>Largest number of observations one document may carry.</summary>
    public const int MaxObservations = 1_000_000;

    private readonly TrainingStoreFactory _storeFactory;
    private readonly IProviderAuthorizationStore _authorizations;
    private readonly IProviderImportPolicy _importPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly long _maxFileBytes;
    private readonly int _maxObservations;

    /// <summary>
    /// The optional limits exist so tests can exercise the guards with tiny
    /// inputs; the desktop and CLI always use the constants above.
    /// </summary>
    public ImportService(
        TrainingStoreFactory storeFactory,
        IProviderAuthorizationStore? authorizationStore = null,
        TimeProvider? timeProvider = null,
        IProviderImportPolicy? importPolicy = null,
        long maxFileBytes = MaxFileBytes,
        int maxObservations = MaxObservations)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
        _authorizations = authorizationStore ??
            CodeDefinedProviderAuthorizationStore.Instance;
        _importPolicy = importPolicy ?? DefaultProviderImportPolicy.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _maxFileBytes = maxFileBytes > 0
            ? maxFileBytes
            : throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        _maxObservations = maxObservations > 0
            ? maxObservations
            : throw new ArgumentOutOfRangeException(nameof(maxObservations));
    }

    public Task<ImportResult> ImportFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        return ImportFileWithProgressAsync(filePath, null, cancellationToken);
    }

    public async Task<ImportResult> ImportFileWithProgressAsync(
        string filePath,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        progress?.Report(new ImportProgress
        {
            Stage = ImportStage.Reading,
            Message = "Checking the file size and reading the document."
        });

        var length = new FileInfo(filePath).Length;

        if (length > _maxFileBytes)
        {
            throw new ImportLimitExceededException(
                $"The import file is {length:N0} bytes, above the " +
                $"{_maxFileBytes:N0}-byte limit. Nothing was stored.");
        }

        var content = await File.ReadAllTextAsync(filePath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var document = TrainingDocumentJson.Deserialize(content);
        var hash = TrainingDocumentJson.ComputeContentHash(content);

        return await ImportDocumentWithProgressAsync(
            document,
            hash,
            progress,
            cancellationToken);
    }

    public async Task<ImportResult> ImportContentAsync(
        string content,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        var byteCount = System.Text.Encoding.UTF8.GetByteCount(content);

        if (byteCount > _maxFileBytes)
        {
            throw new ImportLimitExceededException(
                $"The import content is {byteCount:N0} bytes, above the " +
                $"{_maxFileBytes:N0}-byte limit. Nothing was stored.");
        }

        var document = TrainingDocumentJson.Deserialize(content);
        return await ImportDocumentAsync(
            document,
            TrainingDocumentJson.ComputeContentHash(content),
            cancellationToken);
    }

    public Task<ImportResult> ImportDocumentAsync(
        TrainingDocument document,
        string contentHash,
        CancellationToken cancellationToken = default)
    {
        return ImportDocumentWithProgressAsync(
            document,
            contentHash,
            null,
            cancellationToken);
    }

    private async Task<ImportResult> ImportDocumentWithProgressAsync(
        TrainingDocument document,
        string contentHash,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);

        if (document.Observations.Count > _maxObservations)
        {
            throw new ImportLimitExceededException(
                $"The document carries {document.Observations.Count:N0} " +
                $"observations, above the {_maxObservations:N0} limit. " +
                "Nothing was stored.");
        }

        if (document.IsPilot)
        {
            throw new PilotDataImportException(
                $"Document '{document.SourceSessionId}' is tagged as a pilot " +
                "rehearsal, not study data. Pilot sessions run before " +
                "registration and are never imported, whatever study id they " +
                "claim; nothing was stored.");
        }

        var provider = ProviderRegistry.Find(document.Provider)
            ?? throw new InvalidOperationException(
                $"Unknown provider '{document.Provider}'.");

        // The default policy is exactly ProviderDefinition.CanIntegrate. The
        // only shipped alternative is the experimental Aimlabs opt-in, which
        // still refuses any provider recorded as not permitted.
        if (!_importPolicy.CanImport(provider))
        {
            throw new ProviderNotPermittedException(provider);
        }

        // Terms position alone is not enough: canonical import is a separate
        // scope with its own evidence, expiry and revocation record. The
        // authorization check runs before the store is created or any row is
        // written, and it fails closed if the record cannot be loaded or
        // belongs to a different provider.
        var authorization = LoadAuthorization(provider);
        var nowForAuthorization = _timeProvider.GetUtcNow().UtcDateTime;
        const ProviderPermissionScope requiredScope =
            ProviderPermissionScope.CanonicalTrainingImport;

        if (!ProviderAuthorizationPolicy.IsAuthorized(
                provider.Id,
                authorization,
                requiredScope,
                nowForAuthorization))
        {
            // Report the state of the scope the import actually needs. A
            // foreign or missing record has no valid state for this provider
            // and is reported as not established.
            var denialState =
                authorization is not null &&
                ProviderAuthorizationPolicy.IsSameProvider(
                    provider.Id,
                    authorization.ProviderId)
                    ? authorization.ScopeState(
                        requiredScope,
                        nowForAuthorization)
                    : ProviderAuthorizationState.NotEstablished;

            throw new ProviderNotAuthorizedException(
                provider,
                requiredScope,
                denialState);
        }

        var block = ImportBlock.From(document);
        document = TrainingDocumentJson.Prepare(document);

        var now = DateTime.UtcNow;

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        // Identity is provider + source session + content hash. A document
        // whose content changed is a new import, not a duplicate, even when it
        // describes the same session and block as a previous one. Matching on
        // session/block alone silently discarded corrected re-exports.
        var existing = await store.FindImportRecordAsync(
                provider.Id,
                document.SourceSessionId,
                contentHash,
                block,
                cancellationToken)
            ?? await store.FindImportRecordByHashAsync(
                contentHash,
                cancellationToken);

        if (existing is not null)
        {
            var touched = await store.TouchImportRecordAsync(
                existing.Id,
                now,
                cancellationToken) ?? existing;

            return new ImportResult
            {
                Outcome = ImportOutcome.Duplicate,
                Document = document,
                Record = touched,
                Detail =
                    $"This {provider.Name} document was already imported. " +
                    "No observations were written again."
            };
        }

        var record = new ImportRecord
        {
            Id = $"imp_{Guid.NewGuid():N}",
            Provider = provider.Id,
            SourceSessionId = document.SourceSessionId,
            Condition = document.Condition,
            StudyPhase = document.StudyPhase,
            IsReturnToBaseline = document.IsReturnToBaseline,
            BlockIndex = document.BlockIndex,
            StudyId = document.StudyId,
            GainWindowMilliseconds = document.GainWindowMilliseconds,
            ContentHash = contentHash,
            CaptureMethod = document.CaptureMethod,
            ObservationCount = 0,
            FirstImportedAtUtc = now,
            LastImportedAtUtc = now,
            ImportCount = 1
        };

        // The rows and their provenance record commit together. A failure to
        // write the record cannot leave observations that the next import
        // would duplicate.
        var total = document.Observations.Count;

        progress?.Report(new ImportProgress
        {
            Stage = ImportStage.Validating,
            ProcessedObservations = 0,
            TotalObservations = total,
            Message = $"Validating {total:N0} observation(s)."
        });

        var storeProgress = progress is null
            ? null
            : new InlineProgress<int>(count =>
            {
                if (count <= total)
                {
                    progress.Report(new ImportProgress
                    {
                        Stage = ImportStage.Validating,
                        ProcessedObservations = count,
                        TotalObservations = total,
                        Message = $"Validating {count:N0} of {total:N0} observation(s)."
                    });
                }
                else
                {
                    var stored = Math.Min(count - total, total);
                    progress.Report(new ImportProgress
                    {
                        Stage = ImportStage.Storing,
                        ProcessedObservations = stored,
                        TotalObservations = total,
                        Message = $"Storing {stored:N0} of {total:N0} observation(s)."
                    });
                }
            });

        var save = await store.SaveImportAsync(
            document.Observations,
            record,
            cancellationToken,
            storeProgress);

        if (save.SavedCount == 0)
        {
            if (save.RejectedCount > 0)
            {
                return new ImportResult
                {
                    Outcome = ImportOutcome.Rejected,
                    Document = document,
                    SavedCount = 0,
                    RejectedCount = save.RejectedCount,
                    Detail =
                        "No observation in the document passed validation, so " +
                        "nothing was stored."
                };
            }

            // The content hash was new, but every row already exists (for
            // example the file was analysed with --save first). Provenance is
            // still recorded; nothing is counted twice.
            return new ImportResult
            {
                Outcome = ImportOutcome.Duplicate,
                Document = document,
                Record = record,
                SavedCount = 0,
                RejectedCount = 0,
                Detail =
                    "Every observation in this document is already stored. " +
                    "No observations were written again."
            };
        }

        progress?.Report(new ImportProgress
        {
            Stage = ImportStage.Completed,
            ProcessedObservations = total,
            TotalObservations = total,
            Message = $"Imported {save.SavedCount:N0} observation(s)."
        });

        return new ImportResult
        {
            Outcome = ImportOutcome.Imported,
            Document = document,
            Record = record with { ObservationCount = save.SavedCount },
            SavedCount = save.SavedCount,
            RejectedCount = save.RejectedCount,
            Detail =
                $"Imported {save.SavedCount} observation(s) from " +
                $"{provider.Name}."
        };
    }

    public async Task<IReadOnlyList<ImportRecord>> GetImportsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.GetImportRecordsAsync(
            cancellationToken: cancellationToken);
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public InlineProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value) => _handler(value);
    }

    internal static bool IsParseFailure(Exception exception)
    {
        return exception is JsonException or TrainingDocumentVersionException;
    }

    /// <summary>
    /// Loads this provider's own authorization record. A store failure is a
    /// "cannot load" result and must fail closed: it never falls back to the
    /// built-in baseline grants.
    /// </summary>
    private ProviderAuthorization? LoadAuthorization(ProviderDefinition provider)
    {
        try
        {
            return _authorizations.Find(provider.Id);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}
