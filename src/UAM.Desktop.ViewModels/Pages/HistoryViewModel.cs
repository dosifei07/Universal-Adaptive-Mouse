using System.Collections.ObjectModel;
using System.Globalization;
using UAM.Analytics;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Stored training sessions with game and scenario filters. Read-only.
/// </summary>
public sealed class HistoryViewModel : PageViewModelBase
{
    private sealed record HistoryData(
        IReadOnlyList<string> Games,
        IReadOnlyList<string> Scenarios,
        IReadOnlyList<TrainingSessionSummary> Sessions);

    private readonly IHistoryService _service;
    private readonly IProgressService? _progressService;

    private string? _selectedGame;
    private string? _selectedScenario;
    private bool _suppressSelection;
    private ProgressReport? _progress;

    /// <param name="progressService">
    /// Optional session trend. Without it the page shows the session table
    /// alone, as it did before the progress panel existed.
    /// </param>
    public HistoryViewModel(
        IHistoryService service,
        IProgressService? progressService = null)
        : base(PageKey.History)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _progressService = progressService;

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy);
        ClearFiltersCommand = new AsyncRelayCommand(
            () => SetFiltersAsync(null, null),
            () => !IsBusy && (_selectedGame is not null || _selectedScenario is not null));
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ClearFiltersCommand { get; }

    public ObservableCollection<string> Games { get; } = [];

    public ObservableCollection<string> Scenarios { get; } = [];

    public ObservableCollection<SessionRowViewModel> Sessions { get; } = [];

    public string? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_suppressSelection || _selectedGame == value)
            {
                return;
            }

            // A scenario belongs to a game, so changing the game resets it.
            _ = SetFiltersAsync(value, null);
        }
    }

    public string? SelectedScenario
    {
        get => _selectedScenario;
        set
        {
            if (_suppressSelection || _selectedScenario == value)
            {
                return;
            }

            _ = SetFiltersAsync(_selectedGame, value);
        }
    }

    public bool HasSessions => Sessions.Count > 0;

    public bool IsEmpty => HasLoaded && !HasSessions && !HasError;

    public bool IsFiltered => _selectedGame is not null || _selectedScenario is not null;

    /// <summary>True when data exists but the filters hide all of it.</summary>
    public bool IsFilteredEmpty => IsEmpty && IsFiltered;

    public string SessionCountText => UamFormat.Count(Sessions.Count);

    public string ObservationTotalText =>
        UamFormat.Count(Sessions.Sum(x => x.ObservationCount));

    // ---- Session trend ------------------------------------------------

    public bool HasProgress => _progress is { HasData: true };

    public bool HasTrend => _progress?.Trend.HasTrend ?? false;

    public bool HasBestSession => _progress?.Trend.BestSession is not null;

    public bool HasPlateau => _progress?.Trend.IsPlateau ?? false;

    /// <summary>
    /// True when the visible sessions span more than one scenario. A trend over
    /// mixed tasks compares different skills, so the card says so.
    /// </summary>
    public bool HasMixedScenarios { get; private set; }

    public string MixedScenarioText =>
        "Comparing across mixed scenarios. Filter by a single scenario for a " +
        "true trend.";

    public string TrendHeadline
    {
        get
        {
            if (!HasProgress)
            {
                return "No progress yet";
            }

            if (!HasTrend)
            {
                return "Not enough sessions";
            }

            return _progress!.Trend.Direction switch
            {
                TrendDirection.Improving => "Improving",
                TrendDirection.GettingWorse => "Getting worse",
                _ => "Flat"
            };
        }
    }

    /// <summary>
    /// Compares the first and the last session of the current filter. A
    /// negative percentage means the mean error fell, which is better.
    /// </summary>
    public string TrendText
    {
        get
        {
            if (_progress is not { HasData: true })
            {
                return string.Empty;
            }

            var trend = _progress.Trend;

            if (!trend.HasTrend)
            {
                var count = trend.SessionCount;
                return $"Three sessions are needed for a trend. " +
                    $"{UamFormat.Count(count)} session" +
                    (count == 1 ? "" : "s") + " stored.";
            }

            if (trend.IsFlat)
            {
                // The first and the last session may differ in direction from
                // the slope. A percentage here would contradict the slope, so
                // a flat trend reports the move against the spread instead.
                var spread = trend.Consistency.ToString(
                    "0.0000",
                    CultureInfo.CurrentCulture);

                return $"Mean absolute error went from " +
                    $"{UamFormat.Error(trend.FirstError)} to " +
                    $"{UamFormat.Error(trend.LastError)} across " +
                    $"{UamFormat.Count(trend.SessionCount)} sessions. The change " +
                    $"is smaller than the session spread ({spread}), so the " +
                    "trend reads as flat.";
            }

            return $"Mean absolute error went from " +
                $"{UamFormat.Error(trend.FirstError)} to " +
                $"{UamFormat.Error(trend.LastError)} " +
                $"({UamFormat.Delta(trend.ChangeRatio)}) across " +
                $"{UamFormat.Count(trend.SessionCount)} sessions.";
        }
    }

    public string SlopeText
    {
        get
        {
            if (!HasTrend)
            {
                return string.Empty;
            }

            var slope = _progress!.Trend.SlopePerSession;
            var text = $"Average change: {UamFormat.Error(slope)} error per " +
                "session.";

            return _progress.Trend.IsFlat
                ? text + " The change is smaller than the session spread, so it " +
                  "is noise."
                : text + " A negative value means the error fell.";
        }
    }

    public string BestSessionText
    {
        get
        {
            var best = _progress?.Trend.BestSession;

            return best is null
                ? string.Empty
                : $"Best session: {best.SessionId} on " +
                  $"{UamFormat.Date(best.StartedUtc)} " +
                  $"({UamFormat.Error(best.MeanAbsoluteErrorRatio)} mean " +
                  $"error, {UamFormat.Percent(best.HitRate)} hits).";
        }
    }

    public string ConsistencyText
    {
        get
        {
            if (!HasTrend)
            {
                return string.Empty;
            }

            var spread = _progress!.Trend.Consistency.ToString(
                "0.0000",
                CultureInfo.CurrentCulture);

            return $"Session spread: {spread} standard deviation. " +
                "A lower number is steadier.";
        }
    }

    public string PlateauText =>
        "The last three sessions are within 0.0100 of each other. " +
        "The curve may have flattened.";

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var game = _selectedGame;
        var scenario = _selectedScenario;

        return LoadLatestAsync(
            async token =>
            {
                var games = await _service.GetGamesAsync(token);

                // A filter that no longer exists (for example after the
                // database changed) is dropped instead of showing nothing.
                var effectiveGame = game is not null && games.Contains(game)
                    ? game
                    : null;

                var scenarios = await _service.GetScenariosAsync(effectiveGame, token);

                var effectiveScenario = scenario is not null && scenarios.Contains(scenario)
                    ? scenario
                    : null;

                var sessions = await _service.GetSessionsAsync(
                    effectiveGame,
                    effectiveScenario,
                    token);

                // The trend uses the same filters as the table, so it can
                // never describe sessions that the filters hide.
                var progress = _progressService is null
                    ? null
                    : await _progressService.GetProgressAsync(
                        effectiveGame,
                        effectiveScenario,
                        token);

                return (Data: new HistoryData(games, scenarios, sessions),
                        Game: effectiveGame,
                        Scenario: effectiveScenario,
                        Progress: progress);
            },
            loaded => Apply(
                loaded.Data,
                loaded.Game,
                loaded.Scenario,
                loaded.Progress),
            cancellationToken);
    }

    /// <summary>Sets both filters at once and waits for the reload.</summary>
    public Task SetFiltersAsync(
        string? gameId,
        string? scenarioId,
        CancellationToken cancellationToken = default)
    {
        _suppressSelection = true;
        try
        {
            _selectedGame = gameId;
            _selectedScenario = scenarioId;
        }
        finally
        {
            _suppressSelection = false;
        }

        OnPropertyChanged(nameof(SelectedGame));
        OnPropertyChanged(nameof(SelectedScenario));

        return RefreshAsync(cancellationToken);
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        ClearFiltersCommand.RaiseCanExecuteChanged();
    }

    private void Apply(
        HistoryData data,
        string? game,
        string? scenario,
        ProgressReport? progress)
    {
        _progress = progress;

        // Each session is compared with the session before it that ran the
        // same scenario. Two different tasks do not share a scale, so a
        // scenario's first session has no change to show.
        var changes = new Dictionary<string, double?>(StringComparer.Ordinal);

        if (progress is not null)
        {
            var previousByScenario =
                new Dictionary<string, double>(StringComparer.Ordinal);

            foreach (var point in progress.Trend.Sessions)
            {
                var key = point.GameId + "\u001f" + point.ScenarioId;

                if (previousByScenario.TryGetValue(key, out var previous) &&
                    previous > 0)
                {
                    changes[point.SessionId] =
                        (point.MeanAbsoluteErrorRatio - previous) / previous;
                }

                previousByScenario[key] = point.MeanAbsoluteErrorRatio;
            }
        }

        // Mixed tasks in one list make a session-to-session change and a trend
        // misleading, so the progress card says so.
        HasMixedScenarios = data.Sessions
            .Select(x => x.ScenarioId)
            .Distinct(StringComparer.Ordinal)
            .Count() > 1;

        _suppressSelection = true;
        try
        {
            Replace(Games, data.Games);
            Replace(Scenarios, data.Scenarios);

            Sessions.Clear();
            foreach (var session in data.Sessions.OrderByDescending(x => x.LastObservationUtc))
            {
                Sessions.Add(new SessionRowViewModel(
                    session,
                    changes.GetValueOrDefault(session.SessionId)));
            }

            _selectedGame = game;
            _selectedScenario = scenario;
        }
        finally
        {
            _suppressSelection = false;
        }

        OnPropertyChanged(string.Empty);
        ClearFiltersCommand.RaiseCanExecuteChanged();
    }

    private static void Replace(ObservableCollection<string> target, IEnumerable<string> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }
}
