using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Validation;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Directional and speed analysis for the whole data set and for one game,
/// with data-quality information (accepted and rejected observations).
/// </summary>
public sealed class AnalysisViewModel : PageViewModelBase
{
    private readonly IAnalysisService _service;

    private AnalysisResult? _result;
    private string? _selectedGame;
    private bool _suppressSelection;

    private IReadOnlyList<HeatmapCellViewModel> _globalHeatmap = HeatmapCellViewModel.BuildRing(null);
    private IReadOnlyList<HeatmapCellViewModel> _gameHeatmap = HeatmapCellViewModel.BuildRing(null);
    private IReadOnlyList<SpeedEstimateViewModel> _globalSpeeds = SpeedEstimateViewModel.BuildAll(null);
    private IReadOnlyList<SpeedEstimateViewModel> _gameSpeeds = SpeedEstimateViewModel.BuildAll(null);
    private IReadOnlyList<string> _rejectionSummaries = [];
    private string _gameContextNote = string.Empty;
    private string _confidenceGuidance = string.Empty;

    /// <summary>
    /// The analyzer's minimum samples for a confident bucket. It mirrors
    /// AnalyticsOptions.MinimumSamples; this page only explains the gate.
    /// </summary>
    private const int MinimumSamplesForConfidence = 10;

    public AnalysisViewModel(IAnalysisService service)
        : base(PageKey.Analysis)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy);
        GenerateRecommendationCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Optimization),
            () => HasData);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Opens the Optimization page; recommendations are created there.</summary>
    public RelayCommand GenerateRecommendationCommand { get; }

    public ObservableCollection<string> Games { get; } = [];

    public string? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_suppressSelection || !SetProperty(ref _selectedGame, value))
            {
                return;
            }

            // Errors are captured by RunSafeAsync, so the discarded task
            // cannot fault unobserved.
            _ = RefreshAsync();
        }
    }

    public bool HasData => _result?.HasData ?? false;

    public bool IsEmpty => HasLoaded && !HasData && !HasError;

    public bool HasGameData => _result?.GameModel.DirectionalEstimates.Count > 0;

    /// <summary>
    /// True only when more than one game exists. With a single game the
    /// selected-game sections repeat the global ones exactly, so they are
    /// hidden instead of duplicating a whole screen.
    /// </summary>
    public bool ShowsGameBreakdown => HasLoaded && Games.Count > 1;

    /// <summary>
    /// Explains how the global and selected-game sections relate: one game
    /// means they describe the same observations, several games means the game
    /// cells carry a delta from the global baseline.
    /// </summary>
    public string GameContextNote => _gameContextNote;

    public bool HasGameContextNote => _gameContextNote.Length > 0;

    /// <summary>True when the game ring carries a global baseline to compare with.</summary>
    public bool HasGameComparison => _gameHeatmap.Any(x => x.HasComparison);

    public IReadOnlyList<HeatmapCellViewModel> GlobalHeatmap => _globalHeatmap;

    public IReadOnlyList<HeatmapCellViewModel> GameHeatmap => _gameHeatmap;

    public IReadOnlyList<SpeedEstimateViewModel> GlobalSpeeds => _globalSpeeds;

    public IReadOnlyList<SpeedEstimateViewModel> GameSpeeds => _gameSpeeds;

    /// <summary>
    /// Says whether the speed bands were fitted from the player's own trials
    /// or whether the global defaults are in use and why.
    /// </summary>
    public string SpeedBandNote => _result?.SpeedBands.Note ?? string.Empty;

    public bool HasSpeedBandNote =>
        HasData && _result is not null && _result.SpeedBands.Note.Length > 0;

    public bool SpeedBandsAreCalibrated =>
        _result?.SpeedBands.IsCalibrated ?? false;

    /// <summary>
    /// Says which directions and speed bands are still below the confidence
    /// gate and how many more samples each one needs. Empty when every bucket
    /// has enough data.
    /// </summary>
    public string ConfidenceGuidance => _confidenceGuidance;

    public bool HasConfidenceGuidance => _confidenceGuidance.Length > 0;

    public string TotalObservationsText => _result is null
        ? "—"
        : UamFormat.Count(_result.TotalObservations);

    public string AcceptedText => _result is null
        ? "—"
        : UamFormat.Count(_result.AcceptedCount);

    public string RejectedText => _result is null
        ? "—"
        : UamFormat.Count(_result.RejectedCount);

    public bool HasRejections => (_result?.RejectedCount ?? 0) > 0;

    /// <summary>
    /// One line per validation code, with counts, so the player can see why
    /// observations were excluded.
    /// </summary>
    public IReadOnlyList<string> RejectionSummaries => _rejectionSummaries;

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var requested = _selectedGame;

        return LoadLatestAsync(
            token => _service.AnalyzeAsync(requested, token),
            Apply,
            cancellationToken);
    }

    /// <summary>Selects a game and waits for the analysis to finish.</summary>
    public async Task SelectGameAsync(
        string? gameId,
        CancellationToken cancellationToken = default)
    {
        _suppressSelection = true;
        try
        {
            SetProperty(ref _selectedGame, gameId, nameof(SelectedGame));
        }
        finally
        {
            _suppressSelection = false;
        }

        await RefreshAsync(cancellationToken);
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
    }

    private void Apply(AnalysisResult result)
    {
        _result = result;

        // A comparison only makes sense with something to compare against, so
        // the baseline is supplied only when more than one game is loaded.
        var hasBaseline = result.AvailableGames.Count > 1 && result.GameId is not null;

        _globalHeatmap = HeatmapCellViewModel.BuildRing(result.GlobalModel.DirectionalEstimates);
        _gameHeatmap = HeatmapCellViewModel.BuildRing(
            result.GameModel.DirectionalEstimates,
            hasBaseline ? _globalHeatmap : null);
        _gameContextNote = DescribeGameContext(result, hasBaseline);
        _globalSpeeds = SpeedEstimateViewModel.BuildAll(result.GlobalModel.SpeedEstimates);
        _gameSpeeds = SpeedEstimateViewModel.BuildAll(result.GameModel.SpeedEstimates);
        _rejectionSummaries = SummarizeRejections(result.Rejections);
        _confidenceGuidance = DescribeSampleGaps(result);

        _suppressSelection = true;
        try
        {
            Games.Clear();
            foreach (var game in result.AvailableGames)
            {
                Games.Add(game);
            }

            SetProperty(ref _selectedGame, result.GameId, nameof(SelectedGame));
        }
        finally
        {
            _suppressSelection = false;
        }

        OnPropertyChanged(string.Empty);
        GenerateRecommendationCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// Turns the empty and low-count buckets into one sentence: which
    /// directions need more samples, and which speed bands have none yet.
    /// </summary>
    private static string DescribeSampleGaps(AnalysisResult result)
    {
        var model = result.GameModel.DirectionalEstimates.Count > 0
            ? result.GameModel
            : result.GlobalModel;

        if (model.DirectionalEstimates.Count == 0 &&
            model.SpeedEstimates.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        var lowSectors = new List<string>();

        for (var sector = 0; sector < 8; sector++)
        {
            var estimate = model.DirectionalEstimates
                .FirstOrDefault(x => x.Sector == sector);
            var count = estimate?.SampleCount ?? 0;

            if (count >= MinimumSamplesForConfidence)
            {
                continue;
            }

            lowSectors.Add(
                $"{DirectionName(sector)} {count} of " +
                $"{MinimumSamplesForConfidence} " +
                $"({MinimumSamplesForConfidence - count} more needed)");
        }

        if (lowSectors.Count > 0)
        {
            parts.Add(
                "Directions below the confidence gate: " +
                string.Join(", ", lowSectors) + ".");
        }

        var lowBands = Enum.GetValues<SpeedBand>()
            .Select(band => (
                Band: band,
                Count: model.SpeedEstimates
                    .FirstOrDefault(x => x.Band == band)?.SampleCount ?? 0))
            .Where(x => x.Count > 0 && x.Count < MinimumSamplesForConfidence)
            .Select(x =>
                $"{UamFormat.Band(x.Band)} {x.Count} of " +
                $"{MinimumSamplesForConfidence} " +
                $"({MinimumSamplesForConfidence - x.Count} more needed)")
            .ToList();

        if (lowBands.Count > 0)
        {
            parts.Add(
                "Speeds below the confidence gate: " +
                string.Join(", ", lowBands) + ".");
        }

        var emptyBands = Enum.GetValues<SpeedBand>()
            .Where(band => model.SpeedEstimates
                .FirstOrDefault(x => x.Band == band)?.SampleCount is null or 0)
            .Select(UamFormat.Band)
            .ToList();

        if (emptyBands.Count > 0)
        {
            parts.Add(
                "No movement is recorded for the " +
                string.Join(" and ", emptyBands) + " speed band. " +
                MinimumSamplesForConfidence +
                " or more trials at that speed give it an estimate.");
        }

        return string.Join(" ", parts);
    }

    private static string DirectionName(int sector) => sector switch
    {
        0 => "Right",
        1 => "Upper right",
        2 => "Up",
        3 => "Upper left",
        4 => "Left",
        5 => "Lower left",
        6 => "Down",
        7 => "Lower right",
        _ => $"Sector {sector}"
    };

    private static string DescribeGameContext(AnalysisResult result, bool hasBaseline)
    {
        if (!result.HasData || result.GameId is null)
        {
            return string.Empty;
        }

        if (!hasBaseline)
        {
            return $"Only {result.GameId} has observations, so the global and " +
                $"game-specific sections below are computed from the same " +
                $"{UamFormat.Count(result.TotalObservations)} observations. " +
                "Import a second game to compare them.";
        }

        return $"Global pools {UamFormat.Count(result.AvailableGames.Count)} " +
            $"games ({UamFormat.Count(result.TotalObservations)} observations); " +
            $"{result.GameId} is compared against that baseline. Each game " +
            "cell shows its difference from the global estimate in the same " +
            "direction.";
    }

    private static IReadOnlyList<string> SummarizeRejections(
        IReadOnlyList<RejectedObservation> rejections)
    {
        return rejections
            .SelectMany(x => x.Validation.Codes)
            .GroupBy(x => x)
            .OrderByDescending(x => x.Count())
            .ThenBy(x => x.Key.ToString(), StringComparer.Ordinal)
            .Select(x => $"{x.Key}: {UamFormat.Count(x.Count())}")
            .ToList();
    }
}
