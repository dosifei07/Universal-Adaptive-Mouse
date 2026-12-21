using System.Collections.ObjectModel;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;
using UAM.GameFeedback;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// The optional voice assistant page. It reads short tips, compliments and
/// game comments aloud through a local voice service, using stored UAM data
/// for the content. It is off by default, changes no input, overlays no game
/// and never feeds analysis, optimization or profile approval.
/// </summary>
public sealed class AssistantViewModel : PageViewModelBase
{
    private const int MaximumRecentMessages = 5;

    private readonly AssistantPreferences _preferences;
    private readonly IAssistantVoiceService? _voice;
    private readonly IDashboardService? _dashboard;
    private readonly IGameFeedbackService? _gameFeedback;
    private readonly ITransformationRunSummaryService? _runSummaries;

    private AssistantContext _context = new();
    private bool _isEnabled;
    private string _voiceFolder;
    private string _voiceStatusText = string.Empty;
    private string _voiceStatusDetail = string.Empty;
    private bool _isVoiceReady;
    private string _currentMessage = string.Empty;
    private string _statusMessage = string.Empty;
    private string _assistantError = string.Empty;
    private bool _isSpeaking;
    private int _tipTurn;
    private int _commentTurn;
    private int _complimentTurn;

    public AssistantViewModel(
        AssistantPreferences? preferences = null,
        IAssistantVoiceService? voice = null,
        IDashboardService? dashboard = null,
        IGameFeedbackService? gameFeedback = null,
        ITransformationRunSummaryService? runSummaries = null)
        : base(PageKey.Assistant)
    {
        _preferences = preferences ?? AssistantPreferences.CreateInMemory();
        _voice = voice;
        _dashboard = dashboard;
        _gameFeedback = gameFeedback;
        _runSummaries = runSummaries;

        _isEnabled = _preferences.Enabled;
        _voiceFolder = _preferences.VoiceFolder;

        RefreshCommand = new AsyncRelayCommand(
            () => RefreshAsync(),
            () => !IsBusy);
        ReadTipCommand = new AsyncRelayCommand(
            () => ReadTipAsync(),
            () => CanSpeak);
        CommentOnGameCommand = new AsyncRelayCommand(
            () => CommentOnGameAsync(),
            () => CanSpeak);
        ComplimentCommand = new AsyncRelayCommand(
            () => ComplimentAsync(),
            () => CanSpeak);
        StopSpeakingCommand = new RelayCommand(
            StopSpeaking,
            () => IsSpeaking && _voice is not null);

        UpdateVoiceStatus();
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ReadTipCommand { get; }

    public AsyncRelayCommand CommentOnGameCommand { get; }

    public AsyncRelayCommand ComplimentCommand { get; }

    public RelayCommand StopSpeakingCommand { get; }

    /// <summary>Optional switch, off by default and stored beside the database.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                _preferences.Save(value, _voiceFolder);
                UpdateVoiceStatus();
                RaiseSpeakCommands();
            }
        }
    }

    /// <summary>Folder that holds the RVC voice model (.pth and .index).</summary>
    public string VoiceFolder
    {
        get => _voiceFolder;
        set
        {
            if (SetProperty(ref _voiceFolder, value ?? string.Empty))
            {
                _preferences.Save(_isEnabled, _voiceFolder);
                UpdateVoiceStatus();
                RaiseSpeakCommands();
            }
        }
    }

    public string VoiceStatusText
    {
        get => _voiceStatusText;
        private set => SetProperty(ref _voiceStatusText, value);
    }

    public string VoiceStatusDetail
    {
        get => _voiceStatusDetail;
        private set => SetProperty(ref _voiceStatusDetail, value);
    }

    public bool IsVoiceReady
    {
        get => _isVoiceReady;
        private set => SetProperty(ref _isVoiceReady, value);
    }

    /// <summary>The last line the assistant produced.</summary>
    public string CurrentMessage
    {
        get => _currentMessage;
        private set
        {
            if (SetProperty(ref _currentMessage, value))
            {
                OnPropertyChanged(nameof(HasCurrentMessage));
            }
        }
    }

    public bool HasCurrentMessage => _currentMessage.Length > 0;

    public string StatusMessage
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

    public bool HasStatusMessage => _statusMessage.Length > 0;

    /// <summary>A voice problem; separate from page load errors.</summary>
    public string AssistantError
    {
        get => _assistantError;
        private set
        {
            if (SetProperty(ref _assistantError, value))
            {
                OnPropertyChanged(nameof(HasAssistantError));
            }
        }
    }

    public bool HasAssistantError => _assistantError.Length > 0;

    public bool IsSpeaking
    {
        get => _isSpeaking;
        private set
        {
            if (SetProperty(ref _isSpeaking, value))
            {
                OnPropertyChanged(nameof(SpeakingText));
                RaiseSpeakCommands();
                StopSpeakingCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SpeakingText => _isSpeaking
        ? "Playing the voice line. Press Stop speaking to end it."
        : string.Empty;

    /// <summary>The newest lines first. The list is capped at five entries.</summary>
    public ObservableCollection<AssistantMessageItem> RecentMessages { get; } = [];

    public bool HasRecentMessages => RecentMessages.Count > 0;

    public bool CanSpeak => IsEnabled && !IsBusy && !IsSpeaking;

    public override Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        return RefreshAsync(cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        return LoadLatestAsync(
            LoadContextAsync,
            ApplyContext,
            cancellationToken);
    }

    public Task ReadTipAsync(CancellationToken cancellationToken = default)
    {
        return SpeakCoreAsync(
            AssistantMessages.SelectTip,
            () => _tipTurn++,
            cancellationToken);
    }

    public Task CommentOnGameAsync(CancellationToken cancellationToken = default)
    {
        return SpeakCoreAsync(
            AssistantMessages.SelectGameComment,
            () => _commentTurn++,
            cancellationToken);
    }

    public Task ComplimentAsync(CancellationToken cancellationToken = default)
    {
        return SpeakCoreAsync(
            AssistantMessages.SelectCompliment,
            () => _complimentTurn++,
            cancellationToken);
    }

    public void StopSpeaking()
    {
        _voice?.Stop();
        IsSpeaking = false;
        StatusMessage = "Stopped speaking.";
    }

    protected override void OnBusyChanged()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        RaiseSpeakCommands();
    }

    private async Task<AssistantContext> LoadContextAsync(
        CancellationToken cancellationToken)
    {
        var summary = _dashboard is null
            ? null
            : await _dashboard.GetSummaryAsync(cancellationToken);

        IReadOnlyList<GameFeedbackRunSummary> feedbackRuns = [];

        if (_gameFeedback is not null)
        {
            try
            {
                feedbackRuns = await _gameFeedback.GetRunsAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The assistant still gives tips when the feedback store fails.
                feedbackRuns = [];
            }
        }

        IReadOnlyList<TransformationRunSummary> transformationRuns = [];

        if (_runSummaries is not null)
        {
            try
            {
                transformationRuns = await _runSummaries.GetSummariesAsync(
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                transformationRuns = [];
            }
        }

        return new AssistantContext
        {
            SessionCount = summary?.SessionCount ?? 0,
            ObservationCount = summary?.ObservationCount ?? 0,
            GameCount = summary?.GameCount ?? 0,
            PendingApprovalCount = summary?.PendingApprovalCount ?? 0,
            ActiveProfileGameId = summary?.ActiveProfile?.GameId,
            LatestFeedbackRun = feedbackRuns
                .OrderByDescending(x => x.EndedAtUtc)
                .FirstOrDefault(),
            LatestTransformationRun = transformationRuns
                .OrderByDescending(x => x.EndedAtUtc)
                .FirstOrDefault()
        };
    }

    private void ApplyContext(AssistantContext context)
    {
        _context = context;
        UpdateVoiceStatus();
    }

    private async Task SpeakCoreAsync(
        Func<AssistantContext, int, AssistantLine> select,
        Func<int> advanceTurn,
        CancellationToken cancellationToken)
    {
        if (!CanSpeak)
        {
            if (!IsEnabled)
            {
                AssistantError = "Turn on the voice assistant first.";
            }

            return;
        }

        var line = select(_context, advanceTurn());

        if (string.IsNullOrWhiteSpace(line.Text))
        {
            return;
        }

        AssistantError = string.Empty;
        StatusMessage = string.Empty;
        CurrentMessage = line.Text;
        AddRecentMessage(line.Kind, line.Text);

        if (_voice is null)
        {
            AssistantError = "Voice output is not configured in this build. " +
                "The line is shown on this page only.";
            return;
        }

        var status = _voice.CheckStatus(_voiceFolder);
        ApplyVoiceStatus(status);

        if (!status.IsReady)
        {
            AssistantError = $"{status.Summary} {status.Detail}".Trim() +
                " The line is shown on this page only.";
            return;
        }

        IsSpeaking = true;
        StatusMessage = "Playing the voice line.";

        try
        {
            var result = await _voice.PlayLineAsync(
                line.Id,
                _voiceFolder,
                cancellationToken);

            if (result.Spoken)
            {
                StatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? "The line was read aloud."
                    : result.Message;
            }
            else
            {
                StatusMessage = string.Empty;
                AssistantError = result.Message;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Stopped speaking.";
        }
        catch (Exception exception)
        {
            StatusMessage = string.Empty;
            AssistantError = "Voice playback failed: " + exception.Message;
        }
        finally
        {
            IsSpeaking = false;
        }
    }

    private void AddRecentMessage(AssistantMessageKind kind, string text)
    {
        RecentMessages.Insert(
            0,
            new AssistantMessageItem(AssistantMessages.KindLabel(kind), text));

        while (RecentMessages.Count > MaximumRecentMessages)
        {
            RecentMessages.RemoveAt(RecentMessages.Count - 1);
        }

        OnPropertyChanged(nameof(HasRecentMessages));
    }

    private void UpdateVoiceStatus()
    {
        var status = _voice?.CheckStatus(_voiceFolder)
            ?? new AssistantVoiceStatus(
                false,
                "Voice output is not configured in this build.",
                "Tips and comments are shown on this page only.");

        ApplyVoiceStatus(status);
    }

    private void ApplyVoiceStatus(AssistantVoiceStatus status)
    {
        IsVoiceReady = status.IsReady;
        VoiceStatusText = status.Summary;
        VoiceStatusDetail = status.Detail;
    }

    private void RaiseSpeakCommands()
    {
        OnPropertyChanged(nameof(CanSpeak));
        ReadTipCommand.RaiseCanExecuteChanged();
        CommentOnGameCommand.RaiseCanExecuteChanged();
        ComplimentCommand.RaiseCanExecuteChanged();
        StopSpeakingCommand.RaiseCanExecuteChanged();
    }
}
