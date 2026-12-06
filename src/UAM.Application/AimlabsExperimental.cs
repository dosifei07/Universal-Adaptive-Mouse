using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Options for deriving a canonical training document from an Aimlabs replay.
/// The replay does not carry a wall-clock session start, so a start time must
/// come from the user or from a documented file-time fallback. The converter
/// never invents a session timestamp.
/// </summary>
public sealed record AimlabsReplayImportOptions
{
    /// <summary>
    /// Explicit UTC session start. When omitted, the replay file's last-write
    /// time is used and recorded as the time basis.
    /// </summary>
    public DateTime? StartUtc { get; init; }

    public string? SessionId { get; init; }

    public string? ScenarioId { get; init; }

    /// <summary>
    /// Provisional degrees-to-pixels bridge. The replay has no DPI, FOV or
    /// resolution, so this is a unit bridge for experiments, not a measurement.
    /// </summary>
    public double PixelsPerDegree { get; init; } = 1.0;
}

/// <summary>
/// The removable Aimlabs experimental surface. Everything the rest of the app
/// needs is expressed here, so deleting the concrete module and falling back to
/// <see cref="DisabledAimlabsExperimentalModule"/> leaves the stable pipeline
/// unchanged.
/// </summary>
public interface IAimlabsExperimentalModule
{
    /// <summary>True when this build contains the experimental module.</summary>
    bool IsAvailable { get; }

    /// <summary>True only while the user's local experimental opt-in allows Aimlabs.</summary>
    bool IsEnabled { get; }

    /// <summary>Import policy used by the application's single import service.</summary>
    IProviderImportPolicy ImportPolicy { get; }

    /// <summary>Authorization store used by the application's single import service.</summary>
    IProviderAuthorizationStore AuthorizationStore { get; }

    /// <summary>The application's canonical import service.</summary>
    IImportService ImportService { get; }

    /// <summary>Replay movement -> canonical observations, gated by experimental mode.</summary>
    IAimlabsReplayTrainingImportService TrainingImport { get; }
}

/// <summary>
/// Builds and optionally imports a canonical training document from an Aimlabs
/// replay. The source remains Aimlabs; the document only enters storage through
/// the normal import validation, provenance and idempotency path.
/// </summary>
public interface IAimlabsReplayTrainingImportService
{
    Task<TrainingDocument> BuildDocumentAsync(
        string replayPath,
        AimlabsReplayImportOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<ImportResult> ImportAsync(
        string replayPath,
        AimlabsReplayImportOptions? options = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Stable fallback used when the Aimlabs experimental module is not shipped.
/// It exposes exactly the default policy, baseline authorization and no-op
/// training import, so deleting the module cannot change stable behaviour.
/// </summary>
public sealed class DisabledAimlabsExperimentalModule :
    IAimlabsExperimentalModule
{
    public DisabledAimlabsExperimentalModule(
        TrainingStoreFactory storeFactory,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(storeFactory);

        ImportService = new ImportService(
            storeFactory,
            CodeDefinedProviderAuthorizationStore.Instance,
            timeProvider);
    }

    public bool IsAvailable => false;

    public bool IsEnabled => false;

    public IProviderImportPolicy ImportPolicy =>
        DefaultProviderImportPolicy.Instance;

    public IProviderAuthorizationStore AuthorizationStore =>
        CodeDefinedProviderAuthorizationStore.Instance;

    public IImportService ImportService { get; }

    public IAimlabsReplayTrainingImportService TrainingImport { get; } =
        new DisabledAimlabsReplayTrainingImportService();

    private sealed class DisabledAimlabsReplayTrainingImportService :
        IAimlabsReplayTrainingImportService
    {
        public Task<TrainingDocument> BuildDocumentAsync(
            string replayPath,
            AimlabsReplayImportOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException(
                "The Aimlabs experimental module is not included in this build.");
        }

        public Task<ImportResult> ImportAsync(
            string replayPath,
            AimlabsReplayImportOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException(
                "The Aimlabs experimental module is not included in this build.");
        }
    }
}
