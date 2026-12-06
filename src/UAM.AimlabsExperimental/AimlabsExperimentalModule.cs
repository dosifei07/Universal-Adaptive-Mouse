using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Research.Aimlabs;

namespace UAM.AimlabsExperimental;

/// <summary>
/// The removable Aimlabs experimental module. It owns the narrow import policy,
/// the audited local authorization override, the shared import service and the
/// replay-to-training adapter. The stable app only sees
/// <see cref="IAimlabsExperimentalModule"/>; replacing this type with
/// <see cref="DisabledAimlabsExperimentalModule"/> removes every Aimlabs
/// behaviour without touching the training pipeline.
/// </summary>
public sealed class AimlabsExperimentalModule : IAimlabsExperimentalModule
{
    private readonly IExperimentalModeService _experimentalMode;

    private AimlabsExperimentalModule(
        IExperimentalModeService experimentalMode,
        ExperimentalProviderImportPolicy importPolicy,
        ExperimentalModeAuthorizationStore authorizationStore,
        ImportService importService)
    {
        _experimentalMode = experimentalMode;
        ImportPolicy = importPolicy;
        AuthorizationStore = authorizationStore;
        ImportService = importService;
        TrainingImport = new AimlabsReplayTrainingImportService(
            experimentalMode,
            importService);
    }

    public static AimlabsExperimentalModule Create(
        IExperimentalModeService experimentalMode,
        TrainingStoreFactory storeFactory,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(experimentalMode);
        ArgumentNullException.ThrowIfNull(storeFactory);

        var authorizationStore = new ExperimentalModeAuthorizationStore(
            CodeDefinedProviderAuthorizationStore.Instance,
            experimentalMode);
        var importPolicy = new ExperimentalProviderImportPolicy(
            experimentalMode);
        var importService = new ImportService(
            storeFactory,
            authorizationStore,
            timeProvider,
            importPolicy);

        return new AimlabsExperimentalModule(
            experimentalMode,
            importPolicy,
            authorizationStore,
            importService);
    }

    public bool IsAvailable => true;

    public bool IsEnabled => _experimentalMode.Current.AllowsAimlabsImport;

    public IProviderImportPolicy ImportPolicy { get; }

    public IProviderAuthorizationStore AuthorizationStore { get; }

    public IImportService ImportService { get; }

    public IAimlabsReplayTrainingImportService TrainingImport { get; }
}

/// <summary>
/// Builds and imports canonical training observations from an Aimlabs replay.
/// The user's local experimental opt-in is checked before any data is read into
/// a training document. Import then goes through the same validation,
/// provenance and idempotency path as every other provider.
/// </summary>
internal sealed class AimlabsReplayTrainingImportService :
    IAimlabsReplayTrainingImportService
{
    private readonly IExperimentalModeService _experimentalMode;
    private readonly IImportService _importService;

    public AimlabsReplayTrainingImportService(
        IExperimentalModeService experimentalMode,
        IImportService importService)
    {
        _experimentalMode = experimentalMode
            ?? throw new ArgumentNullException(nameof(experimentalMode));
        _importService = importService
            ?? throw new ArgumentNullException(nameof(importService));
    }

    public async Task<TrainingDocument> BuildDocumentAsync(
        string replayPath,
        AimlabsReplayImportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        ArgumentException.ThrowIfNullOrWhiteSpace(replayPath);

        if (!File.Exists(replayPath))
        {
            throw new FileNotFoundException(
                "Aimlabs replay file not found.",
                replayPath);
        }

        options ??= new AimlabsReplayImportOptions();

        if (!double.IsFinite(options.PixelsPerDegree) ||
            options.PixelsPerDegree <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "PixelsPerDegree must be finite and positive.");
        }

        var metadata = TryReadCompanionMetadata(replayPath);
        var report = await Task.Run(
            () => AimlabsReplayDecoder.ReadFile(replayPath, metadata),
            cancellationToken);

        // An explicit option wins; otherwise use the manifest's recorded
        // start, then the file timestamp.
        var startUtc = options.StartUtc ??
            metadata?.StartedAtUtc?.UtcDateTime ??
            File.GetLastWriteTimeUtc(replayPath);

        return AimlabsReplayConverter.ToTrainingDocument(
            report,
            new AimlabsReplayConversionOptions
            {
                SessionId = options.SessionId,
                ScenarioId = options.ScenarioId,
                StartUtc = startUtc,
                PixelsPerDegree = options.PixelsPerDegree
            });
    }

    public async Task<ImportResult> ImportAsync(
        string replayPath,
        AimlabsReplayImportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var document = await BuildDocumentAsync(
            replayPath,
            options,
            cancellationToken);

        var content = TrainingDocumentJson.Serialize(document);
        var hash = TrainingDocumentJson.ComputeContentHash(content);

        return await _importService.ImportDocumentAsync(
            document,
            hash,
            cancellationToken);
    }

    private void EnsureEnabled()
    {
        if (!_experimentalMode.Current.AllowsAimlabsImport)
        {
            throw new InvalidOperationException(
                "Aimlabs replay training requires Experimental Mode to be " +
                "enabled and the Aimlabs warning to be acknowledged.");
        }
    }

    private static AimlabsSessionMetadata? TryReadCompanionMetadata(
        string replayPath)
    {
        var baseName = Path.Combine(
            Path.GetDirectoryName(replayPath) ?? string.Empty,
            Path.GetFileNameWithoutExtension(replayPath));

        foreach (var candidate in new[]
                 {
                     baseName + ".json",
                     baseName + ".metadata.json"
                 })
        {
            if (File.Exists(candidate))
            {
                return AimlabsSessionMetadata.FromJson(
                    File.ReadAllText(candidate));
            }
        }

        return null;
    }
}
