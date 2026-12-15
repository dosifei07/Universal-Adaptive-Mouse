using UAM.Analytics;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The global analysis model is used by both the Dashboard and the Analysis
/// page. Computing it once per stored data version keeps the second page
/// instant while both pages still see the same numbers.
/// </summary>
internal static class AnalysisSnapshots
{
    public static Task<AnalysisReport> GetGlobalReportAsync(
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

                var analyzer = new PerformanceAnalyzer();

                return analyzer.AnalyzeWithDiagnostics(playerId, observations);
            },
            cancellationToken);
    }
}
