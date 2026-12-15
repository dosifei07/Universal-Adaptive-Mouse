using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.Shared.Formatting;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// Approved per-game profiles, manual edits of approved profiles, and export.
/// Everything here has already crossed the approval boundary; pending
/// recommendations are not reachable from this page.
/// </summary>
public sealed class ProfilesViewModel : PageViewModelBase
{
    private readonly IProfileService _service;
    private readonly string _exportDirectory;

    private ProfileItemViewModel? _selected;
    private string? _pendingSelectionGameId;
    private bool _isEditing;
    private double _editDpi;
    private double _editInGameSensitivity;
    private int[] _directionalKeys = [];
    private SpeedBand[] _speedKeys = [];
    private string _exportPath = string.Empty;
    private string? _statusMessage;
    private IReadOnlyList<ProfileRevisionItemViewModel> _revisions = [];
    private ProfileRevisionItemViewModel? _selectedRevision;
    private string _cloneGameId = string.Empty;
    private ProfileExportFormatOption _selectedExportFormat;
    private ProfileItemViewModel? _mixFirstProfile;
    private ProfileItemViewModel? _mixSecondProfile;
    private double _mixWeight = 0.5;
    private string _mixTargetGameId = string.Empty;

    public ProfilesViewModel(IProfileService service, string? exportDirectory = null)
        : base(PageKey.Profiles)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _exportDirectory = string.IsNullOrWhiteSpace(exportDirectory)
            ? Path.GetFullPath("exports")
            : exportDirectory;

        _selectedExportFormat = ExportFormats[0];

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy && !IsEditing);
        BeginEditCommand = new RelayCommand(BeginEdit, () => CanBeginEdit);
        SaveEditCommand = new AsyncRelayCommand(() => SaveEditAsync(), () => CanSaveEdit);
        DiscardEditCommand = new RelayCommand(DiscardEdit, () => IsEditing);
        ExportCommand = new AsyncRelayCommand(() => ExportAsync(), () => CanExport);
        CloneCommand = new AsyncRelayCommand(() => CloneAsync(), () => CanClone);
        RevertRevisionCommand = new AsyncRelayCommand(
            () => RevertRevisionAsync(),
            () => CanRevertRevision);
        MixCommand = new AsyncRelayCommand(() => MixProfilesAsync(), () => CanMix);
        ViewOptimizationCommand = new RelayCommand(
            () => RequestNavigation(PageKey.Optimization));

    }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand BeginEditCommand { get; }

    public AsyncRelayCommand SaveEditCommand { get; }

    public RelayCommand DiscardEditCommand { get; }

    public AsyncRelayCommand ExportCommand { get; }

    /// <summary>Copies the selected profile to a new game id.</summary>
    public AsyncRelayCommand CloneCommand { get; }

    /// <summary>Restores a saved copy of an earlier approved profile.</summary>
    public AsyncRelayCommand RevertRevisionCommand { get; }

    /// <summary>Blends two approved profiles into a new saved profile.</summary>
    public AsyncRelayCommand MixCommand { get; }

    public RelayCommand ViewOptimizationCommand { get; }

    /// <summary>The readable formats a profile can be exported to.</summary>
    public IReadOnlyList<ProfileExportFormatOption> ExportFormats { get; } =
    [
        new(ProfileExportFormat.Json, "JSON"),
        new(ProfileExportFormat.Toml, "TOML"),
        new(ProfileExportFormat.Ini, "INI")
    ];

    /// <summary>Saved copies of earlier approved profiles, newest first.</summary>
    public IReadOnlyList<ProfileRevisionItemViewModel> Revisions => _revisions;

    public bool HasRevisions => _revisions.Count > 0;

    public ProfileRevisionItemViewModel? SelectedRevision
    {
        get => _selectedRevision;
        set
        {
            if (SetProperty(ref _selectedRevision, value))
            {
                OnPropertyChanged(nameof(CanRevertRevision));
                RevertRevisionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The game id a clone will be saved under.</summary>
    public string CloneGameId
    {
        get => _cloneGameId;
        set
        {
            if (SetProperty(ref _cloneGameId, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanClone));
                CloneCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The first profile in a mix; its share is <see cref="MixWeight"/>.</summary>
    public ProfileItemViewModel? MixFirstProfile
    {
        get => _mixFirstProfile;
        set
        {
            if (SetProperty(ref _mixFirstProfile, value))
            {
                OnPropertyChanged(nameof(MixWeightText));
                OnPropertyChanged(nameof(CanMix));
                MixCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The second profile in a mix; it receives the remaining share.</summary>
    public ProfileItemViewModel? MixSecondProfile
    {
        get => _mixSecondProfile;
        set
        {
            if (SetProperty(ref _mixSecondProfile, value))
            {
                OnPropertyChanged(nameof(MixWeightText));
                OnPropertyChanged(nameof(CanMix));
                MixCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Share of the first profile, from 0 (all second) to 1 (all first).</summary>
    public double MixWeight
    {
        get => _mixWeight;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;

            if (SetProperty(ref _mixWeight, clamped))
            {
                OnPropertyChanged(nameof(MixWeightText));
            }
        }
    }

    /// <summary>The split as a readable sentence, so the slider's meaning is explicit.</summary>
    public string MixWeightText =>
        $"{Math.Round(_mixWeight * 100):0}% {_mixFirstProfile?.GameId ?? "first"} / " +
        $"{Math.Round((1 - _mixWeight) * 100):0}% {_mixSecondProfile?.GameId ?? "second"}";

    /// <summary>The game id the mixed profile is saved under.</summary>
    public string MixTargetGameId
    {
        get => _mixTargetGameId;
        set
        {
            if (SetProperty(ref _mixTargetGameId, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanMix));
                MixCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanMix =>
        !IsBusy && !_isEditing &&
        _mixFirstProfile is not null && _mixSecondProfile is not null &&
        !string.Equals(
            _mixFirstProfile.GameId,
            _mixSecondProfile.GameId,
            StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(_mixTargetGameId) &&
        !string.Equals(
            _mixTargetGameId.Trim(),
            _mixFirstProfile.GameId,
            StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(
            _mixTargetGameId.Trim(),
            _mixSecondProfile.GameId,
            StringComparison.OrdinalIgnoreCase);

    public ProfileExportFormatOption SelectedExportFormat
    {
        get => _selectedExportFormat;
        set
        {
            var option = value ?? ExportFormats[0];

            if (ReferenceEquals(option, _selectedExportFormat))
            {
                return;
            }

            _selectedExportFormat = option;
            OnPropertyChanged(nameof(SelectedExportFormat));
            ResetExportPath();
        }
    }

    /// <summary>The latest approved profile for each game.</summary>
    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    public ObservableCollection<EditableGainViewModel> EditDirectionalGains { get; } = [];

    public ObservableCollection<EditableGainViewModel> EditSpeedGains { get; } = [];

    public ProfileItemViewModel? SelectedProfile
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
            {
                return;
            }

            if (_isEditing)
            {
                // Do not silently discard an edit in progress; tell the view
                // to snap back to the profile being edited.
                OnPropertyChanged(nameof(SelectedProfile));
                return;
            }

            _selected = value;
            ResetExportPath();
            SelectedRevision = null;
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(ShowsSelectionHint));
            UpdateCommands();
            _ = LoadRevisionsAsync();
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>Profiles exist but none is selected, so the detail pane needs a hint.</summary>
    public bool ShowsSelectionHint =>
        HasLoaded && !HasSelection && Profiles.Count > 0 && !HasError;

    public bool IsEmpty => HasLoaded && Profiles.Count == 0 && !HasError;

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(HasUnsavedChanges));
                UpdateCommands();
            }
        }
    }

    public double EditDpi
    {
        get => _editDpi;
        set
        {
            if (SetProperty(ref _editDpi, value))
            {
                OnEditorChanged();
            }
        }
    }

    public double EditInGameSensitivity
    {
        get => _editInGameSensitivity;
        set
        {
            if (SetProperty(ref _editInGameSensitivity, value))
            {
                OnEditorChanged();
            }
        }
    }

    public override bool HasUnsavedChanges =>
        _isEditing && _selected is not null &&
        (EditDirectionalGains.Any(x => x.HasChanged) ||
         EditSpeedGains.Any(x => x.HasChanged) ||
         _editDpi != _selected.Profile.Dpi ||
         _editInGameSensitivity != _selected.Profile.InGameSensitivity);

    public bool EditorIsValid =>
        EditDirectionalGains.All(x => x.IsValid) &&
        EditSpeedGains.All(x => x.IsValid) &&
        double.IsFinite(_editDpi) && _editDpi >= 0 &&
        double.IsFinite(_editInGameSensitivity) && _editInGameSensitivity >= 0;

    public string ExportPath
    {
        get => _exportPath;
        set
        {
            if (SetProperty(ref _exportPath, value ?? string.Empty))
            {
                UpdateCommands();
            }
        }
    }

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

    public bool CanBeginEdit => !IsBusy && !_isEditing && _selected is not null;

    public bool CanSaveEdit => !IsBusy && _isEditing && HasUnsavedChanges;

    public bool CanExport =>
        !IsBusy && !_isEditing && _selected is not null &&
        !string.IsNullOrWhiteSpace(_exportPath);

    public bool CanClone =>
        !IsBusy && !_isEditing && _selected is not null &&
        !string.IsNullOrWhiteSpace(_cloneGameId) &&
        !string.Equals(
            _cloneGameId.Trim(),
            _selected.GameId,
            StringComparison.OrdinalIgnoreCase);

    public bool CanRevertRevision =>
        !IsBusy && !_isEditing && _selected is not null &&
        _selectedRevision is not null;

    /// <summary>
    /// Reads the saved copies for the selected profile. A profile with no
    /// earlier version simply shows an empty list.
    /// </summary>
    public async Task LoadRevisionsAsync(CancellationToken cancellationToken = default)
    {
        var gameId = _selected?.GameId;

        if (gameId is null)
        {
            SetRevisions([]);
            return;
        }

        // Revision loading is secondary detail for the selected profile. It
        // runs without toggling the page busy flag, so selecting a profile
        // never briefly disables edit/export while the list is fetched.
        try
        {
            var revisions = await _service.GetRevisionsAsync(
                gameId,
                cancellationToken);

            // A newer selection owns the list now.
            if (!string.Equals(_selected?.GameId, gameId, StringComparison.Ordinal))
            {
                return;
            }

            SetRevisions(
                revisions.Select(x => new ProfileRevisionItemViewModel(x)).ToList());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            ErrorMessage = exception.Message;
        }
    }

    /// <summary>
    /// Restores a saved copy as the newest approved profile. The profile it
    /// replaces is snapshotted, so this action can itself be undone.
    /// </summary>
    public async Task RevertRevisionAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRevertRevision || _selected is null || _selectedRevision is null)
        {
            return;
        }

        var gameId = _selected.GameId;
        var revisionId = _selectedRevision.Id;
        var restored = false;

        StatusMessage = null;

        await RunSafeAsync(async () =>
        {
            await _service.RestoreRevisionAsync(gameId, revisionId, cancellationToken);
            restored = true;
            StatusMessage =
                $"Restored an earlier {gameId} profile. The profile it replaced " +
                "was saved first, so you can revert back.";
        });

        if (restored)
        {
            _pendingSelectionGameId = gameId;
            await RefreshAsync(cancellationToken);
        }
    }

    /// <summary>Copies the selected profile to a second game id.</summary>
    public async Task CloneAsync(CancellationToken cancellationToken = default)
    {
        if (!CanClone || _selected is null)
        {
            return;
        }

        var source = _selected.GameId;
        var target = _cloneGameId.Trim();
        var cloned = false;

        StatusMessage = null;

        await RunSafeAsync(async () =>
        {
            await _service.CloneProfileAsync(source, target, cancellationToken);
            cloned = true;
            StatusMessage = $"Cloned the {source} profile to {target}.";
        });

        if (cloned)
        {
            CloneGameId = string.Empty;
            _pendingSelectionGameId = target;
            await RefreshAsync(cancellationToken);
        }
    }

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_isEditing)
        {
            // Reloading would replace the profile under the editor.
            return Task.CompletedTask;
        }

        return LoadLatestAsync(
            token => _service.GetProfilesAsync(token),
            Apply,
            cancellationToken);
    }

    public void BeginEdit()
    {
        if (!CanBeginEdit || _selected is null)
        {
            return;
        }

        var profile = _selected.Profile;

        EditDirectionalGains.Clear();
        EditSpeedGains.Clear();

        var directional = profile.DirectionalGains.OrderBy(x => x.Key).ToList();
        _directionalKeys = directional.Select(x => x.Key).ToArray();

        foreach (var pair in directional)
        {
            EditDirectionalGains.Add(Track(new EditableGainViewModel(
                UamFormat.Direction(pair.Key),
                UamFormat.DirectionArrow(pair.Key),
                pair.Value)));
        }

        var speed = profile.SpeedGains.OrderBy(x => (int)x.Key).ToList();
        _speedKeys = speed.Select(x => x.Key).ToArray();

        foreach (var pair in speed)
        {
            EditSpeedGains.Add(Track(new EditableGainViewModel(
                UamFormat.Band(pair.Key),
                null,
                pair.Value)));
        }

        _editDpi = profile.Dpi;
        _editInGameSensitivity = profile.InGameSensitivity;
        OnPropertyChanged(nameof(EditDpi));
        OnPropertyChanged(nameof(EditInGameSensitivity));

        StatusMessage = null;
        IsEditing = true;
        OnEditorChanged();
    }

    public void DiscardEdit()
    {
        EditDirectionalGains.Clear();
        EditSpeedGains.Clear();
        _directionalKeys = [];
        _speedKeys = [];

        IsEditing = false;
        OnPropertyChanged(nameof(HasUnsavedChanges));
        UpdateCommands();
    }

    public async Task SaveEditAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSaveEdit || _selected is null)
        {
            return;
        }

        if (!EditorIsValid)
        {
            ErrorMessage =
                "Every gain must be a positive number, and DPI and in-game " +
                "sensitivity cannot be negative.";
            return;
        }

        var gameId = _selected.GameId;

        var edited = _selected.Profile with
        {
            Dpi = _editDpi,
            InGameSensitivity = _editInGameSensitivity,
            DirectionalGains = _directionalKeys
                .Zip(EditDirectionalGains, (key, row) => (key, row.Gain))
                .ToDictionary(x => x.key, x => x.Gain),
            SpeedGains = _speedKeys
                .Zip(EditSpeedGains, (key, row) => (key, row.Gain))
                .ToDictionary(x => x.key, x => x.Gain)
        };

        StatusMessage = null;
        var saved = false;

        await RunSafeAsync(async () =>
        {
            await _service.SaveEditedProfileAsync(gameId, edited, cancellationToken);
            saved = true;
            StatusMessage = $"Saved your edits to the {gameId} profile.";
        });

        if (saved)
        {
            DiscardEdit();
            _pendingSelectionGameId = gameId;
            await RefreshAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Blends two profiles into a new game id. Neither source is changed; the
    /// new profile is an approved, manually-edited version like any other.
    /// </summary>
    public async Task MixProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (!CanMix || _mixFirstProfile is null || _mixSecondProfile is null)
        {
            return;
        }

        var first = _mixFirstProfile.GameId;
        var second = _mixSecondProfile.GameId;
        var weight = _mixWeight;
        var target = _mixTargetGameId.Trim();
        var mixed = false;

        StatusMessage = null;

        await RunSafeAsync(async () =>
        {
            await _service.MixProfilesAsync(
                first,
                second,
                weight,
                target,
                cancellationToken);
            mixed = true;
            StatusMessage =
                $"Mixed {first} and {second} into {target} " +
                $"({Math.Round(weight * 100):0}% / {Math.Round((1 - weight) * 100):0}%).";
        });

        if (mixed)
        {
            MixTargetGameId = string.Empty;
            _pendingSelectionGameId = target;
            await RefreshAsync(cancellationToken);
        }
    }

    public async Task ExportAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExport || _selected is null)
        {
            return;
        }

        var gameId = _selected.GameId;
        var path = _exportPath;

        StatusMessage = null;

        await RunSafeAsync(async () =>
        {
            var fullPath = await _service.ExportAsync(
                gameId,
                path,
                cancellationToken,
                _selectedExportFormat.Format);

            StatusMessage =
                $"Exported the {gameId} profile to {fullPath} " +
                $"({_selectedExportFormat.Label}).";
        });
    }

    protected override void OnBusyChanged()
    {
        UpdateCommands();
    }

    private void Apply(IReadOnlyList<ApprovedProfile> profiles)
    {
        // The store returns every approved version, including manual edits.
        // The page shows only the newest approved profile per game.
        var latest = profiles
            .GroupBy(x => x.GameId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(x => x.ApprovedAtUtc).First())
            .OrderByDescending(x => x.ApprovedAtUtc)
            .ToList();

        var keepGameId = _pendingSelectionGameId ?? _selected?.GameId;
        var keepMixFirst = _mixFirstProfile?.GameId;
        var keepMixSecond = _mixSecondProfile?.GameId;
        _pendingSelectionGameId = null;

        Profiles.Clear();
        foreach (var approved in latest)
        {
            Profiles.Add(new ProfileItemViewModel(approved));
        }

        _mixFirstProfile = keepMixFirst is null
            ? null
            : Profiles.FirstOrDefault(x => x.GameId == keepMixFirst);
        _mixSecondProfile = keepMixSecond is null
            ? null
            : Profiles.FirstOrDefault(x => x.GameId == keepMixSecond);
        OnPropertyChanged(nameof(MixFirstProfile));
        OnPropertyChanged(nameof(MixSecondProfile));
        OnPropertyChanged(nameof(MixWeightText));
        OnPropertyChanged(nameof(CanMix));

        if (_isEditing)
        {
            DiscardEdit();
        }

        _selected = keepGameId is null
            ? null
            : Profiles.FirstOrDefault(x => x.GameId == keepGameId);

        ResetExportPath();
        SelectedRevision = null;
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowsSelectionHint));
        UpdateCommands();
        _ = LoadRevisionsAsync();
    }

    private void SetRevisions(
        IReadOnlyList<ProfileRevisionItemViewModel> revisions)
    {
        _revisions = revisions;
        _selectedRevision = null;

        OnPropertyChanged(nameof(Revisions));
        OnPropertyChanged(nameof(HasRevisions));
        OnPropertyChanged(nameof(SelectedRevision));
        OnPropertyChanged(nameof(CanRevertRevision));
        RevertRevisionCommand.RaiseCanExecuteChanged();
    }

    private void ResetExportPath()
    {
        ExportPath = _selected is null
            ? string.Empty
            : Path.Combine(
                _exportDirectory,
                _selected.Profile.ToFileIdentifier() +
                ProfileExportFormatter.FileExtension(_selectedExportFormat.Format));
    }

    private EditableGainViewModel Track(EditableGainViewModel editor)
    {
        editor.Changed += (_, _) => OnEditorChanged();
        return editor;
    }

    private void OnEditorChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(EditorIsValid));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        // The view binds these buttons' IsEnabled to the flags as well as their
        // commands, and a binding only refreshes when its own property is
        // announced. Without this a button keeps the state it had when the page
        // was first shown.
        OnPropertyChanged(nameof(CanBeginEdit));
        OnPropertyChanged(nameof(CanSaveEdit));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanClone));
        OnPropertyChanged(nameof(CanRevertRevision));
        OnPropertyChanged(nameof(CanMix));

        RefreshCommand.RaiseCanExecuteChanged();
        BeginEditCommand.RaiseCanExecuteChanged();
        SaveEditCommand.RaiseCanExecuteChanged();
        DiscardEditCommand.RaiseCanExecuteChanged();
        ExportCommand.RaiseCanExecuteChanged();
        CloneCommand.RaiseCanExecuteChanged();
        RevertRevisionCommand.RaiseCanExecuteChanged();
        MixCommand.RaiseCanExecuteChanged();
    }
}
