using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.Tests;

internal sealed class FakeDashboardService : IDashboardService
{
    public Func<CancellationToken, Task<DashboardSummary>> Handler { get; set; } =
        _ => Task.FromResult(Samples.EmptyDashboard());

    public Func<CancellationToken, Task<DashboardCounts>>? CountsHandler { get; set; }

    public int Calls { get; private set; }

    public int CountsCalls { get; private set; }

    public Task<DashboardSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Handler(cancellationToken);
    }

    public Task<DashboardCounts> GetCountsAsync(
        CancellationToken cancellationToken = default)
    {
        CountsCalls++;

        if (CountsHandler is not null)
        {
            return CountsHandler(cancellationToken);
        }

        return LoadCountsFromHandlerAsync(cancellationToken);
    }

    private async Task<DashboardCounts> LoadCountsFromHandlerAsync(
        CancellationToken cancellationToken)
    {
        var summary = await Handler(cancellationToken);

        return new DashboardCounts
        {
            SessionCount = summary.SessionCount,
            ObservationCount = summary.ObservationCount,
            GameCount = summary.GameCount,
            PendingRecommendationCount = summary.PendingApprovalCount,
            ApprovedProfileCount = summary.ProfileCount,
            LastObservationUtc = summary.LastObservationUtc
        };
    }
}

internal sealed class FakeAnalysisService : IAnalysisService
{
    public Func<string?, CancellationToken, Task<AnalysisResult>> Handler { get; set; } =
        (_, _) => Task.FromResult(Samples.Analysis());

    public Func<CancellationToken, Task<IReadOnlyList<string>>> GamesHandler { get; set; } =
        _ => Task.FromResult<IReadOnlyList<string>>(["valorant", "cs2"]);

    public List<string?> RequestedGames { get; } = [];

    public Task<IReadOnlyList<string>> GetGamesAsync(CancellationToken cancellationToken = default)
    {
        return GamesHandler(cancellationToken);
    }

    public Task<AnalysisResult> AnalyzeAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        RequestedGames.Add(gameId);
        return Handler(gameId, cancellationToken);
    }
}

internal sealed class FakeOptimizationService : IOptimizationService
{
    public List<StoredRecommendation> Items { get; } = [];

    public Exception? GenerateFailure { get; set; }

    public Exception? ApproveFailure { get; set; }

    public Func<StoredRecommendation>? GenerateResult { get; set; }

    public List<string?> GenerateCalls { get; } = [];

    public List<string> ApproveCalls { get; } = [];

    public List<(string Id, GainOverrides Overrides)> ApproveOverrides { get; } = [];

    public List<(string Id, string? Note)> RejectCalls { get; } = [];

    public Func<CancellationToken, Task<IReadOnlyList<StoredRecommendation>>>? ListHandler { get; set; }

    public Task<IReadOnlyList<StoredRecommendation>> GetRecommendationsAsync(
        RecommendationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (ListHandler is not null)
        {
            return ListHandler(cancellationToken);
        }

        IReadOnlyList<StoredRecommendation> result = Items
            .Where(x => status is null || x.Status == status)
            .ToList();

        return Task.FromResult(result);
    }

    public Task<StoredRecommendation> GenerateAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        GenerateCalls.Add(gameId);

        if (GenerateFailure is not null)
        {
            return Task.FromException<StoredRecommendation>(GenerateFailure);
        }

        var stored = GenerateResult?.Invoke()
            ?? Samples.Stored("rec_new", gameId: gameId ?? "valorant");

        Items.Insert(0, stored);
        return Task.FromResult(stored);
    }

    public Task<StoredRecommendation> ApproveAsync(
        string recommendationId,
        CancellationToken cancellationToken = default,
        GainOverrides? overrides = null)
    {
        ApproveCalls.Add(recommendationId);

        if (overrides is not null)
        {
            ApproveOverrides.Add((recommendationId, overrides));
        }

        if (ApproveFailure is not null)
        {
            return Task.FromException<StoredRecommendation>(ApproveFailure);
        }

        var index = Items.FindIndex(x => x.Id == recommendationId);
        var updated = Items[index] with { Status = RecommendationStatus.Approved };
        Items[index] = updated;
        return Task.FromResult(updated);
    }

    public Task<StoredRecommendation> RejectAsync(
        string recommendationId,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        RejectCalls.Add((recommendationId, note));

        var index = Items.FindIndex(x => x.Id == recommendationId);
        var updated = Items[index] with
        {
            Status = RecommendationStatus.Rejected,
            DecisionNote = note
        };
        Items[index] = updated;
        return Task.FromResult(updated);
    }
}

internal sealed class FakeProfileService : IProfileService
{
    public List<ApprovedProfile> Items { get; } = [];

    public Func<CancellationToken, Task<IReadOnlyList<ApprovedProfile>>>? ListHandler { get; set; }

    public Exception? ExportFailure { get; set; }

    public Exception? SaveFailure { get; set; }

    public List<(string GameId, string Path)> ExportCalls { get; } = [];

    public List<ProfileExportFormat> ExportFormats { get; } = [];

    public List<(string GameId, GameProfile Profile)> SaveCalls { get; } = [];

    public List<ProfileRevision> Revisions { get; } = [];

    public List<(string GameId, string RevisionId)> RestoreCalls { get; } = [];

    public List<(string Source, string Target)> CloneCalls { get; } = [];

    public Task<IReadOnlyList<ApprovedProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        if (ListHandler is not null)
        {
            return ListHandler(cancellationToken);
        }

        return Task.FromResult<IReadOnlyList<ApprovedProfile>>(Items.ToList());
    }

    public Task<ApprovedProfile?> GetProfileAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Items
            .Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.ApprovedAtUtc)
            .FirstOrDefault());
    }

    public Task<ApprovedProfile> SaveEditedProfileAsync(
        string gameId,
        GameProfile editedProfile,
        CancellationToken cancellationToken = default)
    {
        SaveCalls.Add((gameId, editedProfile));

        if (SaveFailure is not null)
        {
            return Task.FromException<ApprovedProfile>(SaveFailure);
        }

        var saved = new ApprovedProfile
        {
            Id = "prf_edited_" + SaveCalls.Count,
            GameId = gameId,
            RecommendationId = "rec_x",
            Profile = editedProfile,
            ApprovedAtUtc = Samples.Now.AddMinutes(SaveCalls.Count),
            IsManuallyEdited = true
        };

        Items.Add(saved);
        return Task.FromResult(saved);
    }

    public Task<IReadOnlyList<ProfileRevision>> GetRevisionsAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ProfileRevision> result = Revisions
            .Where(x => x.GameId == gameId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToList();

        return Task.FromResult(result);
    }

    public Task<ApprovedProfile> RestoreRevisionAsync(
        string gameId,
        string revisionId,
        CancellationToken cancellationToken = default)
    {
        RestoreCalls.Add((gameId, revisionId));

        var revision = Revisions.FirstOrDefault(x => x.Id == revisionId)
            ?? throw new KeyNotFoundException(revisionId);

        var restored = new ApprovedProfile
        {
            Id = "prf_restored_" + RestoreCalls.Count,
            GameId = gameId,
            RecommendationId = revision.RecommendationId ?? string.Empty,
            Profile = revision.Profile,
            ApprovedAtUtc = Samples.Now.AddMinutes(RestoreCalls.Count),
            IsManuallyEdited = revision.IsManuallyEdited,
            GainBasis = revision.GainBasis
        };

        Items.Add(restored);
        return Task.FromResult(restored);
    }

    public Task<ApprovedProfile> CloneProfileAsync(
        string sourceGameId,
        string newGameId,
        CancellationToken cancellationToken = default)
    {
        CloneCalls.Add((sourceGameId, newGameId));

        var source = Items.FirstOrDefault(x => x.GameId == sourceGameId)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{sourceGameId}'.");

        var cloned = new ApprovedProfile
        {
            Id = "prf_clone_" + CloneCalls.Count,
            GameId = newGameId,
            RecommendationId = source.RecommendationId,
            Profile = source.Profile with { GameId = newGameId },
            ApprovedAtUtc = Samples.Now.AddMinutes(CloneCalls.Count),
            IsManuallyEdited = true,
            GainBasis = source.GainBasis
        };

        Items.Add(cloned);
        return Task.FromResult(cloned);
    }

    public List<(string First, string Second, double Weight, string Target)> MixCalls { get; } = [];

    public Exception? MixFailure { get; set; }

    public Task<ApprovedProfile> MixProfilesAsync(
        string firstGameId,
        string secondGameId,
        double firstWeight,
        string newGameId,
        CancellationToken cancellationToken = default)
    {
        MixCalls.Add((firstGameId, secondGameId, firstWeight, newGameId));

        if (MixFailure is not null)
        {
            return Task.FromException<ApprovedProfile>(MixFailure);
        }

        var first = Items.FirstOrDefault(x => x.GameId == firstGameId)
            ?? throw new InvalidOperationException(firstGameId);
        var second = Items.FirstOrDefault(x => x.GameId == secondGameId)
            ?? throw new InvalidOperationException(secondGameId);
        var secondWeight = 1 - firstWeight;

        var mixed = new ApprovedProfile
        {
            Id = "prf_mix_" + MixCalls.Count,
            GameId = newGameId,
            RecommendationId = string.Empty,
            Profile = first.Profile with
            {
                GameId = newGameId,
                Dpi = first.Profile.Dpi * firstWeight + second.Profile.Dpi * secondWeight,
                InGameSensitivity =
                    first.Profile.InGameSensitivity * firstWeight +
                    second.Profile.InGameSensitivity * secondWeight,
                DirectionalGains = first.Profile.DirectionalGains.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value * firstWeight +
                        (second.Profile.DirectionalGains.TryGetValue(pair.Key, out var value)
                            ? value
                            : 1.0) * secondWeight),
                SpeedGains = first.Profile.SpeedGains.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value * firstWeight +
                        (second.Profile.SpeedGains.TryGetValue(pair.Key, out var value)
                            ? value
                            : 1.0) * secondWeight)
            },
            ApprovedAtUtc = Samples.Now.AddMinutes(MixCalls.Count),
            IsManuallyEdited = true,
            GainBasis = ApprovedGainBasis.Custom
        };

        Items.Add(mixed);
        return Task.FromResult(mixed);
    }

    public Task<string> ExportAsync(
        string gameId,
        string destinationPath,
        CancellationToken cancellationToken = default,
        ProfileExportFormat format = ProfileExportFormat.Json)
    {
        ExportCalls.Add((gameId, destinationPath));
        ExportFormats.Add(format);

        return ExportFailure is not null
            ? Task.FromException<string>(ExportFailure)
            : Task.FromResult(Path.GetFullPath(destinationPath));
    }
}

internal sealed class FakeHistoryService : IHistoryService
{
    public List<TrainingSessionSummary> Sessions { get; } = [];

    public Exception? Failure { get; set; }

    public List<(string? Game, string? Scenario)> SessionRequests { get; } = [];

    public Task<IReadOnlyList<TrainingSessionSummary>> GetSessionsAsync(
        string? gameId = null,
        string? scenarioId = null,
        CancellationToken cancellationToken = default)
    {
        SessionRequests.Add((gameId, scenarioId));

        if (Failure is not null)
        {
            return Task.FromException<IReadOnlyList<TrainingSessionSummary>>(Failure);
        }

        IReadOnlyList<TrainingSessionSummary> result = Sessions
            .Where(x => gameId is null || x.GameId == gameId)
            .Where(x => scenarioId is null || x.ScenarioId == scenarioId)
            .ToList();

        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<string>> GetGamesAsync(
        CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            return Task.FromException<IReadOnlyList<string>>(Failure);
        }

        IReadOnlyList<string> games = Sessions
            .Select(x => x.GameId)
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        return Task.FromResult(games);
    }

    public Task<IReadOnlyList<string>> GetScenariosAsync(
        string? gameId = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> scenarios = Sessions
            .Where(x => gameId is null || x.GameId == gameId)
            .Select(x => x.ScenarioId)
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        return Task.FromResult(scenarios);
    }
}

/// <summary>
/// Permissive attempt rule for tests that are not exercising the start guard.
/// It keeps the legacy id shape so those tests do not need a database.
/// </summary>
internal sealed class StubStudySessionAttemptService
    : IStudySessionAttemptService
{
    public Task<StudySessionAttemptDecision> PlanAsync(
        string participantId,
        StudyPlanKind kind,
        int sessionNumber,
        bool isPilot,
        long seed,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(StudySessionAttemptDecision.Allow(
            StudySessionIds.FallbackSessionId(
                participantId,
                kind,
                sessionNumber,
                isPilot,
                seed),
            attemptNumber: 1));
    }
}

/// <summary>Minimal page for exercising <see cref="MainViewModel"/> routing.</summary>
internal sealed class StubPage : PageViewModelBase
{
    public StubPage(PageKey key) : base(key)
    {
    }

    public int Activations { get; private set; }

    public int Deactivations { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public bool Unsaved { get; set; }

    public Func<CancellationToken, Task>? ActivationHandler { get; set; }

    public override bool HasUnsavedChanges => Unsaved;

    public override async Task OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        Activations++;
        LastToken = cancellationToken;

        if (ActivationHandler is not null)
        {
            await ActivationHandler(cancellationToken);
        }
    }

    public override void OnDeactivated()
    {
        Deactivations++;
    }

    public void Request(PageKey key) => RequestNavigation(key);

    public static List<StubPage> All() =>
        NavigationCatalog.Items.Select(x => new StubPage(x.Key)).ToList();
}
