using UAM.GameFeedback;

namespace UAM.Application;

/// <summary>
/// Storage and deletion for experimental inferred game feedback. Feedback
/// records and calibration profiles are descriptive only: this service has
/// no analysis, optimization, recommendation, approval or apply operation,
/// and no other service reads these records.
/// </summary>
public interface IGameFeedbackService
{
    Task SaveProfileAsync(
        GameFeedbackProfile profile,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GameFeedbackProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default);

    Task<GameFeedbackProfile?> GetProfileAsync(
        string id,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one calibration profile explicitly.</summary>
    Task<bool> DeleteProfileAsync(
        string id,
        CancellationToken cancellationToken = default);

    Task SaveRunAsync(
        GameFeedbackRunSummary run,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GameFeedbackRunSummary>> GetRunsAsync(
        CancellationToken cancellationToken = default);

    Task<GameFeedbackRunSummary?> GetRunAsync(
        string id,
        CancellationToken cancellationToken = default);

    Task<GameFeedbackRunSummary?> GetRunForTransformationAsync(
        string transformationRunId,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteRunAsync(
        string id,
        CancellationToken cancellationToken = default);

    Task<int> ClearRunsAsync(CancellationToken cancellationToken = default);
}

public sealed class GameFeedbackService : IGameFeedbackService
{
    private readonly TrainingStoreFactory _storeFactory;

    public GameFeedbackService(TrainingStoreFactory storeFactory)
    {
        _storeFactory = storeFactory
            ?? throw new ArgumentNullException(nameof(storeFactory));
    }

    public async Task SaveProfileAsync(
        GameFeedbackProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        await store.SaveGameFeedbackProfileAsync(profile, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<GameFeedbackProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "game-feedback-profiles",
            (store, token) => store.GetGameFeedbackProfilesAsync(token),
            cancellationToken);
    }

    public Task<GameFeedbackProfile?> GetProfileAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return _storeFactory.ReadAsync(
            $"game-feedback-profile:{id}",
            (store, token) => store.GetGameFeedbackProfileAsync(id, token),
            cancellationToken);
    }

    public async Task<bool> DeleteProfileAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        return await store.DeleteGameFeedbackProfileAsync(
                id,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SaveRunAsync(
        GameFeedbackRunSummary run,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        await store.SaveGameFeedbackRunAsync(run, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<GameFeedbackRunSummary>> GetRunsAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "game-feedback-runs",
            (store, token) => store.GetGameFeedbackRunsAsync(token),
            cancellationToken);
    }

    public Task<GameFeedbackRunSummary?> GetRunAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return _storeFactory.ReadAsync(
            $"game-feedback-run:{id}",
            (store, token) => store.GetGameFeedbackRunAsync(id, token),
            cancellationToken);
    }

    public Task<GameFeedbackRunSummary?> GetRunForTransformationAsync(
        string transformationRunId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transformationRunId);

        return _storeFactory.ReadAsync(
            $"game-feedback-run-for:{transformationRunId}",
            (store, token) => store.GetGameFeedbackRunForTransformationAsync(
                transformationRunId,
                token),
            cancellationToken);
    }

    public async Task<bool> DeleteRunAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        return await store.DeleteGameFeedbackRunAsync(
                id,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> ClearRunsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(
            cancellationToken).ConfigureAwait(false);

        return await store.ClearGameFeedbackRunsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
