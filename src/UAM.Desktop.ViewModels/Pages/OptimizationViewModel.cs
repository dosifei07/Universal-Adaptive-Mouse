using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Recommendation review and the approval workflow.
///
/// Approval boundary, enforced here and in the service layer:
/// <list type="bullet">
///   <item>Loading, generating, selecting, or filtering never approves.</item>
///   <item>Approval is two explicit steps: begin, then confirm, for the same
///   recommendation. Changing the selection cancels the pending confirmation.</item>
///   <item>Only a recommendation whose domain record says
///   <see cref="StoredRecommendation.CanApprove"/> can reach the service.</item>
///   <item>The only approval path is <see cref="IOptimizationService.ApproveAsync"/>,
///   which runs <c>RecommendationApprover</c>. This class never builds an
///   <see cref="ApprovedProfile"/> itself.</item>
/// </list>
/// </summary>
public sealed class OptimizationViewModel : PageViewModelBase
{
    private sealed record OptimizationData(
        IReadOnlyList<StoredRecommendation> Recommendations,
        IReadOnlyList<string> Games);

    private readonly IOptimizationService _service;
    private readonly IAnalysisService _analysisService;

    private IReadOnlyList<RecommendationItemViewModel> _all = [];
    private RecommendationItemViewModel? _selected;
    private RecommendationStatus? _statusFilter;
    private string? _selectedGame;
    private string? _pendingSelectionId;
    private string? _approvalTargetId;
    private bool _isConfirmingApproval;
    private string? _rejectionNote;
    private string? _statusMessage;
    private bool _isCustomizingGains;
    private int[] _directionalKeys = [];
    private SpeedBand[] _speedKeys = [];

    public OptimizationViewModel(
        IOptimizationService service,
        IAnalysisService analysisService)
        : base(PageKey.Optimization)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _analysisService = analysisService
            ?? throw new ArgumentNullException(nameof(analysisService));

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy);
        GenerateCommand = new AsyncRelayCommand(() => GenerateAsync(), () => CanGenerate);
        BeginApprovalCommand = new RelayCommand(BeginApproval, () => CanBeginApproval);
        ConfirmApprovalCommand = new AsyncRelayCommand(
            () => ConfirmApprovalAsync(),
            () => CanConfirmApproval);
        CancelApprovalCommand = new RelayCommand(
            CancelApproval,
            () => IsConfirmingApproval);
        RejectCommand = new AsyncRelayCommand(() => RejectAsync(), () => CanReject);
        ViewProfilesCommand = new RelayCommand(() => RequestNavigation(PageKey.Profiles));
    }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Creates a new pending recommendation. It does not approve it.</summary>
    public AsyncRelayCommand GenerateCommand { get; }

    /// <summary>Step one of approval: asks the user to confirm.</summary>
    public RelayCommand BeginApprovalCommand { get; }

    /// <summary>Step two of approval: the only command that calls ApproveAsync.</summary>
    public AsyncRelayCommand ConfirmApprovalCommand { get; }

    public RelayCommand CancelApprovalCommand { get; }

    public AsyncRelayCommand RejectCommand { get; }

    public RelayCommand ViewProfilesCommand { get; }

    public ObservableCollection<RecommendationItemViewModel> Recommendations { get; } = [];

    public ObservableCollection<string> Games { get; } = [];

    public IReadOnlyList<RecommendationStatus> AvailableStatuses { get; } =
        Enum.GetValues<RecommendationStatus>();

    public RecommendationItemViewModel? SelectedRecommendation
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
            {
                return;
            }

            // A confirmation, and any custom gains typed for it, belong to one
            // recommendation only.
            CancelApproval();
            ResetCustomization();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(CanCustomizeGains));
            UpdateCommands();
        }
    }

    public bool HasSelection => _selected is not null;

    public RecommendationStatus? StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value))
            {
                ApplyFilter();
            }
        }
    }

    public string? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (SetProperty(ref _selectedGame, value))
            {
                UpdateCommands();
            }
        }
    }

    public bool IsConfirmingApproval
    {
        get => _isConfirmingApproval;
        private set
        {
            if (SetProperty(ref _isConfirmingApproval, value))
            {
                OnPropertyChanged(nameof(ApprovalPrompt));
                UpdateCommands();
            }
        }
    }

    public string ApprovalPrompt => _isConfirmingApproval && _selected is not null
        ? $"Approve the {(_isCustomizingGains && HasCustomOverrides ? "custom" : "proposed")} " +
          $"gains for {_selected.GameId}? This creates an approved profile " +
          $"tagged {GainBasisTag} that can be exported. Nothing is applied to a " +
          "game automatically."
        : string.Empty;

    /// <summary>
    /// Optional manual overrides. Turning this on keeps the recommended values
    /// visible beside the editors and never touches the stored recommendation,
    /// so the raw telemetry is always still in front of the user.
    /// </summary>
    public bool IsCustomizingGains
    {
        get => _isCustomizingGains;
        set
        {
            if (value == _isCustomizingGains)
            {
                return;
            }

            if (value && !CanCustomizeGains)
            {
                // Refuse the toggle without lying about the state; the view
                // binds two-way and snaps back.
                OnPropertyChanged(nameof(IsCustomizingGains));
                return;
            }

            _isCustomizingGains = value;
            OnPropertyChanged(nameof(IsCustomizingGains));
            OnPropertyChanged(nameof(ShowsRecommendedGains));

            if (value)
            {
                BuildCustomRows();
            }
            else
            {
                ClearCustomRows();
            }

            OnCustomizationChanged();
        }
    }

    /// <summary>Read-only recommended gains are shown when not customising.</summary>
    public bool ShowsRecommendedGains => !_isCustomizingGains;

    public ObservableCollection<CustomGainRowViewModel> CustomDirectionalGains { get; } = [];

    public ObservableCollection<CustomGainRowViewModel> CustomSpeedGains { get; } = [];

    public bool CanCustomizeGains => !IsBusy && _selected is { CanApprove: true };

    public bool HasCustomOverrides =>
        _isCustomizingGains &&
        (CustomDirectionalGains.Any(x => x.HasChanged) ||
         CustomSpeedGains.Any(x => x.HasChanged));

    public bool CustomGainsValid =>
        CustomDirectionalGains.All(x => x.IsValid) &&
        CustomSpeedGains.All(x => x.IsValid);

    /// <summary>
    /// The tag the approved profile will carry. Custom only when the user
    /// actually changed a value, so opening the editors and approving as-is
    /// still yields a recommended profile.
    /// </summary>
    public string GainBasisTag => HasCustomOverrides
        ? "Approved (Custom)"
        : "Approved (Recommended)";

    public string CustomGainHint => _isCustomizingGains
        ? "Edit any gain that does not feel right in game. Approving stores " +
          "these values as Approved (Custom); the recommended values stay " +
          "visible and the stored recommendation is unchanged."
        : "Recommended gains are shown as measured. Turn on Customize gains to " +
          "override any value before approving.";

    public string? RejectionNote
    {
        get => _rejectionNote;
        set => SetProperty(ref _rejectionNote, value);
    }

    /// <summary>Result of the last successful action, for display.</summary>
    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    public bool NeedsTrainingData => HasLoaded && Games.Count == 0 && !HasError;

    public bool IsEmpty => HasLoaded && Recommendations.Count == 0 && !HasError;

    public bool CanGenerate => !IsBusy && Games.Count > 0;

    public bool CanBeginApproval =>
        !IsBusy && !_isConfirmingApproval && _selected is { CanApprove: true };

    public bool CanConfirmApproval =>
        !IsBusy &&
        _isConfirmingApproval &&
        _selected is { CanApprove: true } &&
        _selected.Id == _approvalTargetId &&
        (!_isCustomizingGains || CustomGainsValid);

    public bool CanReject => !IsBusy && _selected is { IsPending: true };

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        return LoadLatestAsync(
            async token => new OptimizationData(
                await _service.GetRecommendationsAsync(null, token),
                await _analysisService.GetGamesAsync(token)),
            Apply,
            cancellationToken);
    }

    public async Task GenerateAsync(CancellationToken cancellationToken = default)
    {
        if (!CanGenerate)
        {
            return;
        }

        StatusMessage = null;
        string? createdId = null;

        await RunSafeAsync(async () =>
        {
            var stored = await _service.GenerateAsync(_selectedGame, cancellationToken);
            createdId = stored.Id;

            StatusMessage = stored.CanApprove
                ? $"New recommendation for {stored.GameId} is waiting for your review."
                : $"No confident adjustment was found for {stored.GameId}. " +
                  "It was recorded for transparency and cannot be approved.";
        });

        if (createdId is not null)
        {
            _pendingSelectionId = createdId;
            await RefreshAsync(cancellationToken);
        }
    }

    public void BeginApproval()
    {
        if (!CanBeginApproval || _selected is null)
        {
            return;
        }

        _approvalTargetId = _selected.Id;
        IsConfirmingApproval = true;
    }

    public void CancelApproval()
    {
        _approvalTargetId = null;
        IsConfirmingApproval = false;
    }

    public async Task ConfirmApprovalAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return;
        }

        if (!CanConfirmApproval || _approvalTargetId is null)
        {
            // Not confirmed for this recommendation, or no longer approvable.
            CancelApproval();
            return;
        }

        string targetId = _approvalTargetId;

        // Capture the custom values before the confirmation state is cleared.
        // Editing nothing legitimately yields no overrides, so only an invalid
        // editor blocks the approval.
        if (_isCustomizingGains && !CustomGainsValid)
        {
            ErrorMessage =
                "Every custom gain must be a positive number before the " +
                "recommendation can be approved.";
            return;
        }

        var overrides = BuildOverrides();
        var tag = GainBasisTag;

        // Clear first so a double activation cannot submit twice.
        CancelApproval();
        ResetCustomization();
        StatusMessage = null;

        var approved = false;

        await RunSafeAsync(async () =>
        {
            var result = await _service.ApproveAsync(
                targetId,
                cancellationToken,
                overrides);
            approved = true;

            StatusMessage =
                $"Approved the recommendation for {result.GameId} ({tag}). The " +
                "profile is on Game Profiles; nothing was applied to a game.";
        });

        if (approved)
        {
            _pendingSelectionId = targetId;
            await RefreshAsync(cancellationToken);
        }
    }

    public async Task RejectAsync(CancellationToken cancellationToken = default)
    {
        if (!CanReject || _selected is null)
        {
            return;
        }

        var targetId = _selected.Id;
        var note = _rejectionNote;

        CancelApproval();
        StatusMessage = null;

        var rejected = false;

        await RunSafeAsync(async () =>
        {
            var result = await _service.RejectAsync(targetId, note, cancellationToken);
            rejected = true;
            StatusMessage = $"Rejected the recommendation for {result.GameId}.";
        });

        if (rejected)
        {
            RejectionNote = null;
            _pendingSelectionId = targetId;
            await RefreshAsync(cancellationToken);
        }
    }

    protected override void OnBusyChanged()
    {
        UpdateCommands();
    }

    private void Apply(OptimizationData data)
    {
        _all = data.Recommendations
            .Select(x => new RecommendationItemViewModel(x))
            .ToList();

        Games.Clear();
        foreach (var game in data.Games)
        {
            Games.Add(game);
        }

        if (_selectedGame is null || !Games.Contains(_selectedGame))
        {
            _selectedGame = Games.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedGame));
        }

        ApplyFilter();
        OnPropertyChanged(nameof(NeedsTrainingData));
        UpdateCommands();
    }

    private void ApplyFilter()
    {
        var keepId = _pendingSelectionId ?? _selected?.Id;
        _pendingSelectionId = null;

        var visible = _statusFilter is null
            ? _all
            : _all.Where(x => x.Status == _statusFilter).ToList();

        Recommendations.Clear();
        foreach (var item in visible)
        {
            Recommendations.Add(item);
        }

        // Re-select by id so a refresh keeps the user's place. The setter
        // cancels any confirmation, which is the safe default after a reload.
        SelectedRecommendation = keepId is null
            ? null
            : Recommendations.FirstOrDefault(x => x.Id == keepId);

        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// Builds the override set from the editors, or null when nothing was
    /// changed. Only keys the recommendation already carries are included, and
    /// an invalid editor blocks the whole approval rather than being dropped.
    /// </summary>
    private GainOverrides? BuildOverrides()
    {
        if (!_isCustomizingGains || !HasCustomOverrides)
        {
            return null;
        }

        if (!CustomGainsValid)
        {
            return null;
        }

        return new GainOverrides
        {
            DirectionalGains = _directionalKeys
                .Zip(CustomDirectionalGains, (key, row) => (key, row.Editor.Gain))
                .ToDictionary(x => x.key, x => x.Gain),
            SpeedGains = _speedKeys
                .Zip(CustomSpeedGains, (key, row) => (key, row.Editor.Gain))
                .ToDictionary(x => x.key, x => x.Gain)
        };
    }

    private void BuildCustomRows()
    {
        ClearCustomRows();

        if (_selected is null)
        {
            return;
        }

        var profile = _selected.Stored.Recommendation.ProposedProfile;

        var directional = profile.DirectionalGains.OrderBy(x => x.Key).ToList();
        _directionalKeys = directional.Select(x => x.Key).ToArray();

        foreach (var pair in directional)
        {
            CustomDirectionalGains.Add(Track(new CustomGainRowViewModel(
                UamFormat.Direction(pair.Key),
                UamFormat.DirectionArrow(pair.Key),
                pair.Value)));
        }

        var speed = profile.SpeedGains.OrderBy(x => (int)x.Key).ToList();
        _speedKeys = speed.Select(x => x.Key).ToArray();

        foreach (var pair in speed)
        {
            CustomSpeedGains.Add(Track(new CustomGainRowViewModel(
                UamFormat.Band(pair.Key),
                null,
                pair.Value)));
        }
    }

    private CustomGainRowViewModel Track(CustomGainRowViewModel row)
    {
        row.Editor.Changed += (_, _) => OnCustomizationChanged();
        return row;
    }

    private void ClearCustomRows()
    {
        CustomDirectionalGains.Clear();
        CustomSpeedGains.Clear();
        _directionalKeys = [];
        _speedKeys = [];
    }

    /// <summary>Leaves the editors without changing the recommendation.</summary>
    private void ResetCustomization()
    {
        if (!_isCustomizingGains && CustomDirectionalGains.Count == 0)
        {
            return;
        }

        _isCustomizingGains = false;
        ClearCustomRows();

        OnPropertyChanged(nameof(IsCustomizingGains));
        OnPropertyChanged(nameof(ShowsRecommendedGains));
        OnCustomizationChanged();
    }

    private void OnCustomizationChanged()
    {
        OnPropertyChanged(nameof(HasCustomOverrides));
        OnPropertyChanged(nameof(CustomGainsValid));
        OnPropertyChanged(nameof(GainBasisTag));
        OnPropertyChanged(nameof(CustomGainHint));
        OnPropertyChanged(nameof(ApprovalPrompt));
        OnPropertyChanged(nameof(CanCustomizeGains));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        // The view binds these buttons' IsEnabled to the flags as well as their
        // commands, and a binding only refreshes when its own property is
        // announced. Without this the Confirm approval button keeps the disabled
        // state it had when the page was first shown.
        OnPropertyChanged(nameof(CanGenerate));
        OnPropertyChanged(nameof(CanCustomizeGains));
        OnPropertyChanged(nameof(CanBeginApproval));
        OnPropertyChanged(nameof(CanConfirmApproval));
        OnPropertyChanged(nameof(CanReject));

        RefreshCommand.RaiseCanExecuteChanged();
        GenerateCommand.RaiseCanExecuteChanged();
        BeginApprovalCommand.RaiseCanExecuteChanged();
        ConfirmApprovalCommand.RaiseCanExecuteChanged();
        CancelApprovalCommand.RaiseCanExecuteChanged();
        RejectCommand.RaiseCanExecuteChanged();
    }
}
