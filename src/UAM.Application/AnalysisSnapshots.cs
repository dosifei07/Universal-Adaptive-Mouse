using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The global analysis model and the speed-band calibration that produced it.
/// Computing both once per stored data version keeps the Dashboard and the
/// Analysis page identical while both see the same numbers.
/// </summary>
internal sealed record GlobalAnalysisSnapshot(
    AnalysisReport Report,
    SpeedBandCalibration SpeedBands);

internal static class AnalysisSnapshots
{
    public static Task<GlobalAnalysisSnapshot> GetGlobalReportAsync(
        TrainingStoreFactory storeFactory,
        string playerId,
        CancellationToken cancellationToken = default)
    {
        return storeFactory.CachedAsync(
            $"global-analysis:{playerId}",
            async token =>
            {
                var observations = (await storeFactory
                        .GetObservationsAsync(token)
                        .ConfigureAwait(false))
                    .Where(x => !x.IsExcluded())
                    .ToList();

                // Speed bands are fitted per player from the same valid rows
                // the analyzer will accept. With too little data the defaults
                // are used and the calibration note says so.
                var speedBands = SpeedBandCalibration.Fit(observations);
                var analyzer = new PerformanceAnalyzer(speedBands.Apply());

                return new GlobalAnalysisSnapshot(
                    analyzer.AnalyzeWithDiagnostics(playerId, observations),
                    speedBands);
            },
            cancellationToken);
    }
}
