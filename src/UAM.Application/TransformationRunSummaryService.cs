using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// Storage and deletion for private, opt-in transformation-run summaries.
/// This service exposes no analysis, recommendation or profile operation:
/// summaries are descriptive records and are never training evidence.
/// </summary>
public interface ITransformationRunSummaryService
{
    Task SaveAsync(
        TransformationRunSummary summary,
        CancellationToken cancellationToken = default);

    /// <summary>All stored summaries, newest run first.</summary>
    Task<IReadOnlyList<TransformationRunSummary>> GetSummariesAsync(
        CancellationToken cancellationToken = default);

    Task<TransformationRunSummary?> GetSummaryAsync(
        string id,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one summary. False when the id was not stored.</summary>
    Task<bool> DeleteAsync(
        string id,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes every stored summary and returns how many rows went.</summary>
    Task<int> ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class TransformationRunSummaryService :
    ITransformationRunSummaryService
{
    private readonly TrainingStoreFactory _storeFactory;

    public TransformationRunSummaryService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
    }

    public async Task SaveAsync(
        TransformationRunSummary summary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        await store.SaveTransformationRunSummaryAsync(summary, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TransformationRunSummary>> GetSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "transformation-runs",
            (store, token) => store.GetTransformationRunSummariesAsync(token),
            cancellationToken);
    }

    public Task<TransformationRunSummary?> GetSummaryAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return _storeFactory.ReadAsync(
            $"transformation-run:{id}",
            (store, token) => store.GetTransformationRunSummaryAsync(id, token),
            cancellationToken);
    }

    public async Task<bool> DeleteAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        return await store.DeleteTransformationRunSummaryAsync(
                id,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> ClearAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        return await store.ClearTransformationRunSummariesAsync(
                cancellationToken)
            .ConfigureAwait(false);
    }
}
