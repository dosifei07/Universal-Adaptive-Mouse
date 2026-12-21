using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;
using UAM.Input;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Lists training-data sources and what actually works today. The legacy
/// <see cref="Providers"/> list is kept for compatibility; the full
/// <see cref="Registry"/> adds terms positions and honest health. UAM Lab is a
/// child view model on this page, not an eighth top-level page.
/// </summary>
public sealed class IntegrationsViewModel : PageViewModelBase
{
    private readonly IProviderHealthService? _healthService;
    private readonly IAimlabsExperimentalModule? _aimlabs;
    private readonly IImportService? _importService;
    private readonly Func<CancellationToken, Task>? _warmCache;
    private readonly string? _importFolderPath;

    private CancellationTokenSource? _importCancellation;
    private string _importProgressMessage = string.Empty;
    private double _importProgressFraction;
    private bool _isImporting;
    private string? _cacheWarmStatus;

    private string _aimlabsDataFolder = string.Empty;
    private string? _aimlabsStatusMessage;
    private int _aimlabsReplayCount;
    private string? _importStatusMessage;

    public IntegrationsViewModel(
        ILabSessionService? labService,
        IProviderHealthService? healthService,
        IStudySessionAttemptService attemptService,
        FrozenLabGains? frozenGains = null,
        PilotLabGains? pilotGains = null,
        Func<StudyRegistration?>? registrationSource = null,
        string? frozenGainsPath = null,
        string? pilotGainsPath = null,
        IProviderAuthorizationStore? authorizationStore = null,
        IAimlabsExperimentalModule? aimlabs = null,
        IHostActivityGuard? activityGuard = null,
        IImportService? importService = null,
        string? importFolderPath = null,
        Func<CancellationToken, Task>? warmCache = null,
        CrosshairPreferences? crosshairPreferences = null)
        : base(PageKey.Integrations)
    {
        _healthService = healthService;
        _aimlabs = aimlabs;
        _importService = importService;
        _warmCache = warmCache;
        CancelImportCommand = new RelayCommand(
            () => _importCancellation?.Cancel(),
            () => IsImporting);
        // Show the real folder, not the relative setting from the options.
        _importFolderPath = string.IsNullOrWhiteSpace(importFolderPath)
            ? null
            : Path.GetFullPath(importFolderPath);

        ScanAimlabsCommand = new AsyncRelayCommand(
            () => ScanAimlabsReplaysAsync(),
            () => !IsBusy && _aimlabs?.IsAvailable == true);
        ImportAimlabsCommand = new AsyncRelayCommand(
            () => ImportAimlabsReplaysAsync(),
            () => !IsBusy && _aimlabs?.IsAvailable == true);
        ArgumentNullException.ThrowIfNull(attemptService);
        Lab = new LabViewModel(
            labService,
            activityGuard: activityGuard,
            crosshairPreferences: crosshairPreferences);
        Study = new StudySessionViewModel(
            Lab,
            attemptService,
            frozenGains: frozenGains,
            pilotGains: pilotGains,
            registrationSource: registrationSource,
            frozenGainsPath: frozenGainsPath,
            pilotGainsPath: pilotGainsPath,
            activityGuard: activityGuard);

        Providers =
        [
            new IntegrationProviderViewModel(
                "Training JSON import",
                IntegrationStatus.Available,
                "Import a versioned, provider-neutral training document from a " +
                "file or the watched imports folder. Re-importing the same " +
                "content creates no duplicate observations."),
            new IntegrationProviderViewModel(
                "Aimlabs",
                IntegrationStatus.Research,
                "UAM can read Aimlabs replay files that are already on this " +
                "machine through the experimental module. It does not call, " +
                "scrape or connect to the Aimlabs service, and it uploads " +
                "nothing.")
        ];

        // Planned placeholders are not listed: a row that says "Planned" is a
        // dead end for the user, and the provider registry already records each
        // source's real authorization state.

        foreach (var provider in ProviderRegistry.All)
        {
            Registry.Add(ProviderStatusViewModel.FromDefinition(
                provider,
                authorizationStore));
        }

        RefreshCommand = new AsyncRelayCommand(
            () => RefreshAsync(),
            () => !IsBusy && _healthService is not null);
    }

    public IReadOnlyList<IntegrationProviderViewModel> Providers { get; }

    public ObservableCollection<ProviderStatusViewModel> Registry { get; } = [];

    public LabViewModel Lab { get; }

    /// <summary>The v0.4 study session panel that drives <see cref="Lab"/>.</summary>
    public StudySessionViewModel Study { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>True when this build can import a document from a chosen file.</summary>
    public bool CanImport => _importService is not null;

    public string ImportFolderPath => _importFolderPath ?? string.Empty;

    public bool HasImportFolderPath => !string.IsNullOrWhiteSpace(_importFolderPath);

    public string? ImportStatusMessage
    {
        get => _importStatusMessage;
        private set
        {
            if (SetProperty(ref _importStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasImportStatusMessage));
            }
        }
    }

    public bool HasImportStatusMessage =>
        !string.IsNullOrWhiteSpace(_importStatusMessage);

    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (SetProperty(ref _isImporting, value))
            {
                OnPropertyChanged(nameof(CanCancelImport));
                CancelImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanCancelImport => IsImporting;

    public string ImportProgressMessage
    {
        get => _importProgressMessage;
        private set => SetProperty(ref _importProgressMessage, value ?? string.Empty);
    }

    public double ImportProgressFraction
    {
        get => _importProgressFraction;
        private set => SetProperty(ref _importProgressFraction, value);
    }

    public string? CacheWarmStatus
    {
        get => _cacheWarmStatus;
        private set
        {
            if (SetProperty(ref _cacheWarmStatus, value))
            {
                OnPropertyChanged(nameof(HasCacheWarmStatus));
            }
        }
    }

    public bool HasCacheWarmStatus => !string.IsNullOrWhiteSpace(_cacheWarmStatus);

    public Task CacheWarmTask { get; private set; } = Task.CompletedTask;

    public RelayCommand CancelImportCommand { get; }

    /// <summary>
    /// Imports a canonical training document through the normal validation
    /// and provenance path. Re-importing the same content stores nothing.
    /// </summary>
    public async Task ImportFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (_importService is null)
        {
            ErrorMessage = "Training document import is not available in this build.";
            return;
        }

        ImportStatusMessage = null;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        _importCancellation = linked;
        IsImporting = true;
        ImportProgressMessage = "Reading the document.";
        ImportProgressFraction = 0;
        ErrorMessage = null;

        try
        {
            var result = await _importService.ImportFileWithProgressAsync(
                filePath,
                new InlineProgress<ImportProgress>(update =>
                {
                    ImportProgressMessage = update.Message;
                    ImportProgressFraction = update.Fraction;
                }),
                linked.Token);

            ImportProgressFraction = 1;
            ImportStatusMessage = result.Outcome switch
            {
                ImportOutcome.Duplicate =>
                    "This document was already imported; nothing was duplicated.",
                _ => $"Imported {result.SavedCount} observations and rejected " +
                     $"{result.RejectedCount}. Open Analysis to review them."
            };

            if (result.Outcome == ImportOutcome.Imported)
            {
                BeginCacheWarm();
            }
        }
        catch (OperationCanceledException)
        {
            ImportStatusMessage =
                "Import cancelled. The database transaction was rolled back, " +
                "so no partial observation or provenance row was stored.";
            ImportProgressMessage = "Cancelled.";
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or
            System.Text.Json.JsonException)
        {
            ErrorMessage = exception.Message;
            ImportStatusMessage = null;
        }
        finally
        {
            _importCancellation = null;
            IsImporting = false;
            CancelImportCommand.RaiseCanExecuteChanged();
        }
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public InlineProgress(Action<T> handler) => _handler = handler;

        public void Report(T value) => _handler(value);
    }

    private void BeginCacheWarm()
    {
        if (_warmCache is null)
        {
            return;
        }

        var warm = _warmCache;
        CacheWarmStatus = "Warming the analysis cache in the background.";
        CacheWarmTask = Task.Run(async () =>
        {
            try
            {
                await warm(CancellationToken.None);
                CacheWarmStatus = "Analysis cache is warm.";
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or
                UnauthorizedAccessException)
            {
                CacheWarmStatus = $"Cache warm-up did not finish: {exception.Message}";
            }
        });
    }

    public string Notice =>
        "Only providers with permitted terms and real code are importable. " +
        "UAM does not read game telemetry. The optional input transformation " +
        "in Settings is off by default and only runs when explicitly started.";

    public bool HasAvailableProvider => Providers.Any(x => x.IsAvailable);

    public override async Task OnActivatedAsync(
        CancellationToken cancellationToken = default)
    {
        RefreshAimlabsFolder();

        // Without a health service the rest of this page is static, which keeps
        // the parameterless constructor usable without data or an error.
        if (_healthService is not null)
        {
            await RefreshAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Re-reads the Aimlabs card whenever the page is shown: the default folder
    /// is discovered again if the user has not typed one, and the folder on
    /// screen is scanned again so a count from an earlier visit is never shown.
    /// </summary>
    private void RefreshAimlabsFolder()
    {
        if (!IsAimlabsModuleAvailable)
        {
            return;
        }

        if (AimlabsDataFolder.Trim().Length == 0)
        {
            AimlabsDataFolder = AimlabsLocalData.FindDefaultFolder() ?? string.Empty;
        }

        if (AimlabsDataFolder.Trim().Length > 0)
        {
            ScanCurrentFolder();
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_healthService is null)
        {
            return Task.CompletedTask;
        }

        return LoadLatestAsync(
            token => _healthService.GetStatusesAsync(token),
            ApplyStatuses,
            cancellationToken);
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        ScanAimlabsCommand.RaiseCanExecuteChanged();
        ImportAimlabsCommand.RaiseCanExecuteChanged();
    }

    // ---- Aimlabs local data (experimental) ----

    public AsyncRelayCommand ScanAimlabsCommand { get; }

    public AsyncRelayCommand ImportAimlabsCommand { get; }

    /// <summary>True when this build contains the experimental module.</summary>
    public bool IsAimlabsModuleAvailable => _aimlabs?.IsAvailable == true;

    /// <summary>
    /// True only while Experimental Mode is on and the Aimlabs warning is
    /// acknowledged. The import command refuses otherwise.
    /// </summary>
    public bool IsAimlabsEnabled => _aimlabs?.IsEnabled == true;

    public string AimlabsDescription => IsAimlabsEnabled
        ? "Experimental Mode is on. UAM reads replay files from the folder " +
          "below and imports their recorded outcomes through the normal " +
          "validation, provenance and duplicate checks."
        : "Reads Aimlabs replay files that are already on this machine. " +
          "Enable Experimental Mode and acknowledge the Aimlabs warning in " +
          "Settings first.";

    /// <summary>Folder to scan. Empty until one is discovered or typed.</summary>
    public string AimlabsDataFolder
    {
        get => _aimlabsDataFolder;
        set => SetProperty(ref _aimlabsDataFolder, value ?? string.Empty);
    }

    public int AimlabsReplayCount
    {
        get => _aimlabsReplayCount;
        private set
        {
            if (SetProperty(ref _aimlabsReplayCount, value))
            {
                OnPropertyChanged(nameof(AimlabsReplayCountText));
            }
        }
    }

    public string AimlabsReplayCountText => AimlabsReplayCount == 1
        ? "1 replay found"
        : $"{AimlabsReplayCount} replays found";

    public string AimlabsStatusMessage
    {
        get => _aimlabsStatusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _aimlabsStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasAimlabsStatusMessage));
            }
        }
    }

    public bool HasAimlabsStatusMessage =>
        !string.IsNullOrWhiteSpace(_aimlabsStatusMessage);

    /// <summary>Lists the replays in the chosen folder. Imports nothing.</summary>
    public Task ScanAimlabsReplaysAsync()
    {
        if (AvailableAimlabsModule() is not null)
        {
            ScanCurrentFolder();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The experimental module, or null with the page's status message set when
    /// this build does not contain it.
    /// </summary>
    private IAimlabsExperimentalModule? AvailableAimlabsModule()
    {
        if (_aimlabs is { IsAvailable: true })
        {
            return _aimlabs;
        }

        AimlabsStatusMessage =
            "The Aimlabs experimental module is not included in this build.";

        return null;
    }

    /// <summary>
    /// Replays in the folder the page shows now. Every call reads the disk
    /// again: a remembered list would import files from a folder the user has
    /// since changed, or miss replays written after the last scan.
    /// </summary>
    private IReadOnlyList<string> ScanCurrentFolder()
    {
        var folder = AimlabsDataFolder.Trim();

        AimlabsReplayCount = 0;

        if (folder.Length == 0)
        {
            AimlabsStatusMessage =
                "Enter the folder that holds Aimlabs replay files.";
            return [];
        }

        if (!Directory.Exists(folder))
        {
            AimlabsStatusMessage = $"Folder not found: {folder}";
            return [];
        }

        var replays = AimlabsLocalData.FindReplays(folder);

        AimlabsReplayCount = replays.Count;
        AimlabsStatusMessage = replays.Count == 0
            ? $"No .avro replay files in {folder}."
            : $"Found {replays.Count} replay files in {folder}.";

        return replays;
    }

    /// <summary>
    /// Imports every scanned replay through the experimental module. Each
    /// file goes through the ordinary import path, so a duplicate is reported
    /// as a duplicate and stores nothing.
    /// </summary>
    public async Task ImportAimlabsReplaysAsync(
        CancellationToken cancellationToken = default)
    {
        var module = AvailableAimlabsModule();

        if (module is null)
        {
            return;
        }

        if (!module.IsEnabled)
        {
            AimlabsStatusMessage =
                "Enable Experimental Mode and acknowledge the Aimlabs warning " +
                "in Settings before importing.";
            return;
        }

        var paths = ScanCurrentFolder();

        if (paths.Count == 0)
        {
            return;
        }

        await RunSafeAsync(async () =>
        {
            var imported = 0;
            var duplicates = 0;
            var refused = 0;

            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var result = await module.TrainingImport.ImportAsync(
                        path,
                        null,
                        cancellationToken);

                    switch (result.Outcome)
                    {
                        case ImportOutcome.Imported:
                            imported++;
                            break;
                        case ImportOutcome.Duplicate:
                            duplicates++;
                            break;
                        default:
                            refused++;
                            break;
                    }
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or
                    NotSupportedException or IOException or
                    UnauthorizedAccessException)
                {
                    // One unreadable replay must not stop the batch. The count
                    // reports it honestly instead of hiding the file.
                    refused++;
                }
            }

            AimlabsStatusMessage =
                $"Imported {imported}, {duplicates} duplicates, " +
                $"{refused} refused or unreadable.";
        });
    }

    private void ApplyStatuses(IReadOnlyList<ProviderStatusSnapshot> statuses)
    {
        Registry.Clear();

        foreach (var status in statuses)
        {
            Registry.Add(ProviderStatusViewModel.FromSnapshot(status));
        }

        OnPropertyChanged(nameof(Registry));
        OnPropertyChanged(nameof(Notice));
    }
}
