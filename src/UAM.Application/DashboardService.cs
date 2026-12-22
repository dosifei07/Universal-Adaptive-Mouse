using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Lightweight database counts used by pages that do not need the analyzed
/// model. Kept in the application layer so view models never see the data
/// layer's storage records.
/// </summary>
public sealed record DashboardCounts
{
    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public int GameCount { get; init; }

    public int ApprovedProfileCount { get; init; }

    public int PendingRecommendationCount { get; init; }

    public DateTime? LastObservationUtc { get; init; }
}

public sealed record DashboardSummary
{
    public int SessionCount { get; init; }

    public int ObservationCount { get; init; }

    public int GameCount { get; init; }

    public int ProfileCount { get; init; }

    public int PendingApprovalCount { get; init; }

    public DateTime? LastObservationUtc { get; init; }

    public required IReadOnlyList<DirectionalEstimate> DirectionalEstimates { get; init; }

    public required IReadOnlyList<SpeedEstimate> SpeedEstimates { get; init; }

    public StoredRecommendation? PendingRecommendation { get; init; }

    public ApprovedProfile? ActiveProfile { get; init; }

    /// <summary>
    /// Speed-band calibration behind the speed estimates, including the note
    /// that says whether the bands are the player's own tertiles or the
    /// global defaults.
    /// </summary>
    public SpeedBandCalibration SpeedBands { get; init; } = SpeedBandCalibration.Defaults;

    public bool HasData => ObservationCount > 0;
}

public interface IDashboardService
{
    Task<DashboardSummary> GetSummaryAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lightweight counts for pages that do not need the analyzed model, such
    /// as Settings. Reading the model requires loading every observation.
    /// </summary>
    Task<DashboardCounts> GetCountsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds the dashboard from persisted observations and recommendation state.
/// Every displayed number comes from SQLite; nothing is synthesized.
/// </summary>
public sealed class DashboardService : IDashboardService
{
    private readonly TrainingStoreFactory _storeFactory;
    private readonly UamApplicationOptions _options;

    public DashboardService(
        TrainingStoreFactory storeFactory,
        UamApplicationOptions options)
    {
        _storeFactory = storeFactory;
        _options = options;
    }

    public Task<DashboardCounts> GetCountsAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "dashboard-counts",
            async (store, token) =>
            {
                var counts = await store.GetDataCountsAsync(token)
                    .ConfigureAwait(false);

                return new DashboardCounts
                {
                    SessionCount = counts.SessionCount,
                    ObservationCount = counts.ObservationCount,
                    GameCount = counts.GameCount,
                    ApprovedProfileCount = counts.ApprovedProfileCount,
                    PendingRecommendationCount =
                        counts.PendingRecommendationCount,
                    LastObservationUtc = counts.LastObservationUtc
                };
            },
            cancellationToken);
    }

    public Task<DashboardSummary> GetSummaryAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.CachedAsync(
            $"dashboard-summary:{_options.PlayerId}",
            async token =>
            {
                await using var store = await _storeFactory
                    .CreateAsync(token)
                    .ConfigureAwait(false);

                var counts = await store.GetDataCountsAsync(token)
                    .ConfigureAwait(false);

                // A tagged session stays stored, but it must not contribute to
                // an estimate. The observation total is the usable count for
                // the same reason, so an entirely tagged database reads as
                // empty here.
                var observations = (await _storeFactory
                        .GetObservationsAsync(token)
                        .ConfigureAwait(false))
                    .Where(x => !x.IsExcluded())
                    .ToList();

                var snapshot = await AnalysisSnapshots.GetGlobalReportAsync(
                        _storeFactory,
                        _options.PlayerId,
                        token)
                    .ConfigureAwait(false);
                var model = snapshot.Report.Model;

                var pending = await store.GetRecommendationsAsync(
                    RecommendationStatus.Pending,
                    cancellationToken: token).ConfigureAwait(false);

                var profiles = await store
                    .GetApprovedProfilesAsync(token)
                    .ConfigureAwait(false);

                return new DashboardSummary
                {
                    SessionCount = counts.SessionCount,
                    ObservationCount = observations.Count,
                    GameCount = counts.GameCount,
                    ProfileCount = counts.ApprovedProfileCount,
                    PendingApprovalCount = counts.PendingRecommendationCount,
                    LastObservationUtc = counts.LastObservationUtc,
                    DirectionalEstimates = model.DirectionalEstimates,
                    SpeedEstimates = model.SpeedEstimates,
                    SpeedBands = snapshot.SpeedBands,
                    PendingRecommendation = pending.FirstOrDefault(),
                    ActiveProfile = profiles.FirstOrDefault()
                };
            },
            cancellationToken);
    }
}
