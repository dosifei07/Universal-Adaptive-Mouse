using System.Collections.ObjectModel;
using System.Globalization;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>One labeled coarse bucket and its sample count.</summary>
public sealed class TransformationRunBucketCount
{
    public TransformationRunBucketCount(string label, long count)
    {
        Label = label;
        Count = count;
    }

    public string Label { get; }

    public long Count { get; }

    public string CountText =>
        Count.ToString("N0", CultureInfo.InvariantCulture);
}

/// <summary>One stored run in the list and the source of its detail view.</summary>
public sealed class TransformationRunRowViewModel
{
    public TransformationRunRowViewModel(TransformationRunSummary summary)
    {
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
    }

    public TransformationRunSummary Summary { get; }

    public string Id => Summary.Id;

    public string StartedText =>
        Summary.StartedAtUtc.ToString(
            "yyyy-MM-dd HH:mm",
            CultureInfo.InvariantCulture) + " UTC";

    public string DurationText =>
        FormatDuration(Summary.EndedAtUtc - Summary.StartedAtUtc);

    public string BoundaryText => Summary.ApplicationBoundary;

    public string StatusText => StatusLabel(Summary.Status);

    public string LifecycleDetailText => Summary.Status switch
    {
        TransformationRunStatus.Completed =>
            "The run was stopped normally.",
        TransformationRunStatus.ExperimentalModeDisabled =>
            "The run stopped because Experimental Mode was turned off.",
        TransformationRunStatus.ApplicationQuit =>
            "The run ended because the app quit.",
        TransformationRunStatus.Interrupted =>
            "A partial record survived an interrupted run.",
        TransformationRunStatus.Truncated =>
            "Capture stopped at its documented limit; counts are partial.",
        TransformationRunStatus.CaptureFailed =>
            "The run happened but its summary could not be recorded completely.",
        _ => "No lifecycle note is available."
    };

    public long TransformedEvents => Summary.TransformedEvents;

    public string TransformedCountText =>
        Summary.TransformedEvents.ToString("N0", CultureInfo.InvariantCulture);

    public bool HasTransformedMovement => Summary.TransformedEvents > 0;

    /// <summary>Short factual one-line list summary.</summary>
    public string ShortSummary => HasTransformedMovement
        ? $"{BoundaryText} · {DurationText} · {TransformedCountText} " +
          $"movement{(Summary.TransformedEvents == 1 ? string.Empty : "s")} transformed"
        : $"{BoundaryText} · {DurationText} · no transformed movement observed";

    public bool IsPartialCapture =>
        Summary.IsPartial ||
        Summary.CapReached ||
        Summary.Status is TransformationRunStatus.Interrupted or
            TransformationRunStatus.Truncated or
            TransformationRunStatus.CaptureFailed;

    public string PartialNote => IsPartialCapture
        ? "Capture was not complete for this run. The counts shown are partial."
        : "Capture completed for the whole run.";

    public static string StatusLabel(TransformationRunStatus status)
    {
        return status switch
        {
            TransformationRunStatus.Completed => "Completed",
            TransformationRunStatus.ExperimentalModeDisabled => "Stopped",
            TransformationRunStatus.ApplicationQuit => "Stopped",
            TransformationRunStatus.Interrupted => "Interrupted",
            TransformationRunStatus.Truncated => "Truncated",
            TransformationRunStatus.CaptureFailed => "Capture failed",
            _ => status.ToString()
        };
    }

    internal static string FormatDuration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        var hours = (int)value.TotalHours;

        return hours > 0
            ? $"{hours}h {value.Minutes:00}m {value.Seconds:00}s"
            : $"{value.Minutes}m {value.Seconds:00}s";
    }
}

/// <summary>
/// Separate, descriptive review page for opted-in transformation-run
/// summaries. It offers list, detail, delete and clear only. It exposes no
/// analysis, recommendation, approval or profile action, and it is not mixed
/// into the training History page or its filters and trends.
/// </summary>
public sealed class TransformationRunsViewModel : PageViewModelBase
{
    private readonly ITransformationRunSummaryService _service;

    private TransformationRunRowViewModel? _selectedRun;
    private string? _pendingClearAllText;
    private string? _statusMessage;

    public TransformationRunsViewModel(ITransformationRunSummaryService service)
        : base(PageKey.TransformationRuns)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));

        RefreshCommand = new AsyncRelayCommand(
            () => RefreshAsync(),
            () => !IsBusy);
        RequestClearAllCommand = new RelayCommand(
            RequestClearAll,
            () => !IsBusy && HasRuns);
        ConfirmClearAllCommand = new AsyncRelayCommand(
            () => ConfirmClearAllAsync(),
            () => !IsBusy && HasPendingClearAll);
        CancelClearAllCommand = new RelayCommand(
            CancelClearAll,
            () => HasPendingClearAll);
        DeleteSelectedCommand = new AsyncRelayCommand(
            () => DeleteSelectedRunAsync(),
            () => !IsBusy && HasSelectedRun);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand DeleteSelectedCommand { get; }

    public RelayCommand RequestClearAllCommand { get; }

    public AsyncRelayCommand ConfirmClearAllCommand { get; }

    public RelayCommand CancelClearAllCommand { get; }

    public ObservableCollection<TransformationRunRowViewModel> Runs { get; } = [];

    public ObservableCollection<TransformationRunBucketCount> DirectionBuckets { get; } = [];

    public ObservableCollection<TransformationRunBucketCount> MagnitudeBuckets { get; } = [];

    public bool HasRuns => Runs.Count > 0;

    public bool IsEmpty => HasLoaded && !HasRuns && !HasError;

    public string EmptyStateText =>
        "No transformation run summaries are stored. A summary appears here " +
        "only when you turn on \"Save a private summary of this run\" in " +
        "Settings before starting a transformation.";

    public TransformationRunRowViewModel? SelectedRun
    {
        get => _selectedRun;
        set
        {
            if (SetProperty(ref _selectedRun, value))
            {
                OnPropertyChanged(nameof(HasSelectedRun));
                RefreshSelectedDetail();
                DeleteSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedRun => _selectedRun is not null;

    public string SelectedHeader => SelectedSummary is not { } summary
        ? string.Empty
        : $"{_selectedRun!.StartedText} · {summary.ApplicationBoundary}";

    // ---- Detail: run configuration ----

    public string ConfigurationBoundaryText =>
        SelectedSummary?.ApplicationBoundary ?? string.Empty;

    public string ConfigurationPlatformText =>
        SelectedSummary?.Platform ?? string.Empty;

    public string ConfigurationGainModeText =>
        SelectedSummary?.GainModeDescription ?? string.Empty;

    public string ConfigurationGainsText => SelectedSummary is { } summary
        ? $"Horizontal {FormatGain(summary.HorizontalGain)} · " +
          $"Vertical {FormatGain(summary.VerticalGain)}"
        : string.Empty;

    public string ConfigurationAdapterText =>
        SelectedSummary?.AdapterDescription ?? string.Empty;

    public string ConfigurationAppVersionText =>
        SelectedSummary?.AppVersion ?? string.Empty;

    // ---- Detail: what happened ----

    public string MatchedTimeText => SelectedSummary is { } summary
        ? FormatMilliseconds(summary.BoundaryMatchedMilliseconds)
        : string.Empty;

    public string WaitingTimeText => SelectedSummary is { } summary
        ? FormatMilliseconds(summary.BoundaryWaitingMilliseconds)
        : string.Empty;

    public string BoundaryMatchCountText => SelectedSummary is { } summary
        ? $"{summary.BoundaryMatchCount.ToString("N0", CultureInfo.InvariantCulture)} matched transition(s)"
        : string.Empty;

    public string TransformedCountText =>
        SelectedSummary is { } summary
            ? summary.TransformedEvents.ToString("N0", CultureInfo.InvariantCulture)
            : string.Empty;

    public string PassedThroughCountText =>
        SelectedSummary is { } summary
            ? summary.PassedThroughEvents.ToString("N0", CultureInfo.InvariantCulture)
            : string.Empty;

    public string PanicResumeText => SelectedSummary is { } summary
        ? $"{summary.PanicActivations} panic activation(s), " +
          $"{summary.ResumeActivations} resume(s), " +
          $"{FormatMilliseconds(summary.BypassMilliseconds)} in bypass"
        : string.Empty;

    // ---- Detail: movement observed ----

    public bool HasMovementObserved =>
        SelectedSummary is { TransformedEvents: > 0 };

    public string MovementNote => SelectedSummary is null
        ? string.Empty
        : SelectedSummary.TransformedEvents == 0
            ? "No transformed movement observed in this run."
            : "Counts below cover transformed movement only, while the " +
              "boundary matched and the gains were applied.";

    // ---- Detail: limits and completeness ----

    public string CompletenessText => _selectedRun is null
        ? string.Empty
        : $"{_selectedRun.StatusText}. {_selectedRun.PartialNote}";

    public string QualityNotesText
    {
        get
        {
            if (SelectedSummary is not { } summary)
            {
                return string.Empty;
            }

            var notes = new List<string>();

            if (summary.BoundaryProbeUnavailable)
            {
                notes.Add(
                    "The platform could not report the foreground window, " +
                    "so the boundary ran in global mode.");
            }

            if (summary.InjectionFailureCount > 0)
            {
                notes.Add(
                    $"{summary.InjectionFailureCount.ToString("N0", CultureInfo.InvariantCulture)} " +
                    "injected movement write(s) failed; those movements passed " +
                    "through unchanged.");
            }

            if (summary.CapReached)
            {
                notes.Add(
                    "Capture reached its documented limit, so bucket counts " +
                    "stopped at the limit.");
            }

            if (summary.IsPartial)
            {
                notes.Add("Parts of this summary are incomplete.");
            }

            if (summary.Status == TransformationRunStatus.CaptureFailed)
            {
                notes.Add(
                    "The run ended, but its summary could not be recorded " +
                    "completely.");
            }

            return notes.Count == 0
                ? "No quality notes were recorded."
                : string.Join(" ", notes);
        }
    }

    public string LimitsText =>
        "This summary does not measure game outcomes, aim error, hit rate or " +
        "3D sensitivity. It describes one run with these gains; it does not " +
        "show that the gains helped. It is a descriptive record and is not " +
        "evidence for changing a profile.";

    public string PlatformCaveatText => SelectedSummary?.Platform switch
    {
        "windows" =>
            "Windows: the transformation is a cursor-level hook. Games that " +
            "read raw device input may not be transformed.",
        "linux" =>
            "Linux: the transformation acts on the input device broadly. " +
            "Boundary matching depends on the compositor reporting the front " +
            "window; without it the boundary runs in global mode.",
        _ =>
            "Platform caveat: this build documents cursor-level and " +
            "device-level behaviour for Windows and Linux only."
    };

    // ---- Delete and clear ----

    public string? PendingClearAllText
    {
        get => _pendingClearAllText;
        private set
        {
            if (SetProperty(ref _pendingClearAllText, value))
            {
                OnPropertyChanged(nameof(HasPendingClearAll));
                ConfirmClearAllCommand.RaiseCanExecuteChanged();
                CancelClearAllCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasPendingClearAll =>
        !string.IsNullOrWhiteSpace(_pendingClearAllText);

    public string StatusMessage
    {
        get => _statusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    public override Task OnActivatedAsync(
        CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        return LoadLatestAsync(
            token => _service.GetSummariesAsync(token),
            summaries =>
            {
                var previousId = _selectedRun?.Id;

                Runs.Clear();
                foreach (var summary in summaries)
                {
                    Runs.Add(new TransformationRunRowViewModel(summary));
                }

                _selectedRun = previousId is null
                    ? Runs.FirstOrDefault()
                    : Runs.FirstOrDefault(x => x.Id == previousId) ??
                      Runs.FirstOrDefault();

                OnPropertyChanged(nameof(SelectedRun));
                OnPropertyChanged(nameof(HasSelectedRun));
                OnPropertyChanged(nameof(HasRuns));
                RefreshSelectedDetail();
                RequestClearAllCommand.RaiseCanExecuteChanged();
                DeleteSelectedCommand.RaiseCanExecuteChanged();
            },
            cancellationToken);
    }

    /// <summary>Deletes the selected summary after the user chose Delete.</summary>
    public async Task DeleteSelectedRunAsync(
        CancellationToken cancellationToken = default)
    {
        var selected = _selectedRun;

        if (selected is null)
        {
            return;
        }

        await RunSafeAsync(async () =>
        {
            var deleted = await _service.DeleteAsync(
                selected.Id,
                cancellationToken);

            CancelClearAll();
            StatusMessage = deleted
                ? $"Deleted the summary for {selected.StartedText} · " +
                  $"{selected.BoundaryText}."
                : "The summary was already deleted.";

            await RefreshAsync(cancellationToken);
        });
    }

    public void RequestClearAll()
    {
        if (!HasRuns)
        {
            return;
        }

        PendingClearAllText =
            $"Delete all {Runs.Count} stored transformation run summaries? " +
            "This cannot be undone unless you restore a backup.";
    }

    /// <summary>
    /// Deletes every summary only after the two-step confirmation. A call
    /// without a pending confirmation does nothing.
    /// </summary>
    public async Task ConfirmClearAllAsync(
        CancellationToken cancellationToken = default)
    {
        if (!HasPendingClearAll)
        {
            return;
        }

        CancelClearAll();

        await RunSafeAsync(async () =>
        {
            var count = await _service.ClearAsync(cancellationToken);

            StatusMessage = count == 1
                ? "Deleted 1 stored run summary."
                : $"Deleted all {count} stored run summaries.";

            await RefreshAsync(cancellationToken);
        });
    }

    public void CancelClearAll()
    {
        PendingClearAllText = null;
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        DeleteSelectedCommand.RaiseCanExecuteChanged();
        RequestClearAllCommand.RaiseCanExecuteChanged();
        ConfirmClearAllCommand.RaiseCanExecuteChanged();
        CancelClearAllCommand.RaiseCanExecuteChanged();
    }

    private TransformationRunSummary? SelectedSummary => _selectedRun?.Summary;

    private void RefreshSelectedDetail()
    {
        DirectionBuckets.Clear();
        MagnitudeBuckets.Clear();

        if (SelectedSummary is { } summary)
        {
            var sectors = summary.DirectionSectorCounts ?? [];
            for (var index = 0;
                 index < TransformationRunBuckets.DirectionSectorCount;
                 index++)
            {
                DirectionBuckets.Add(new TransformationRunBucketCount(
                    TransformationRunBuckets.DirectionSectorLabels[index],
                    index < sectors.Count ? sectors[index] : 0));
            }

            var magnitudes = summary.MagnitudeBucketCounts ?? [];
            for (var index = 0;
                 index < TransformationRunBuckets.MagnitudeBucketCount;
                 index++)
            {
                MagnitudeBuckets.Add(new TransformationRunBucketCount(
                    TransformationRunBuckets.MagnitudeBucketLabels[index],
                    index < magnitudes.Count ? magnitudes[index] : 0));
            }
        }

        OnPropertyChanged(string.Empty);
    }

    private static string FormatMilliseconds(long milliseconds)
    {
        var value = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));

        if (value.TotalHours >= 1)
        {
            return $"{(int)value.TotalHours}h {value.Minutes:00}m {value.Seconds:00}s";
        }

        return value.TotalMinutes >= 1
            ? $"{value.Minutes}m {value.Seconds:00}s"
            : $"{value.Seconds}s";
    }

    private static string FormatGain(double gain)
    {
        return gain.ToString("0.###", CultureInfo.InvariantCulture) + "x";
    }
}
