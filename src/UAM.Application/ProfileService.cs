using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Application;

public interface IProfileService
{
    Task<IReadOnlyList<ApprovedProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default);

    Task<ApprovedProfile?> GetProfileAsync(
        string gameId,
        CancellationToken cancellationToken = default);

    Task<ApprovedProfile> SaveEditedProfileAsync(
        string gameId,
        GameProfile editedProfile,
        CancellationToken cancellationToken = default);

    /// <summary>The saved copies of earlier approved profiles, newest first.</summary>
    Task<IReadOnlyList<ProfileRevision>> GetRevisionsAsync(
        string gameId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a saved copy the newest approved profile again. The profile it
    /// replaces is snapshotted first, so a revert is itself reversible.
    /// </summary>
    Task<ApprovedProfile> RestoreRevisionAsync(
        string gameId,
        string revisionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies an approved profile to a new game id, so a user can keep a
    /// "ranked" and a "casual" variant of the same gains.
    /// </summary>
    Task<ApprovedProfile> CloneProfileAsync(
        string sourceGameId,
        string newGameId,
        CancellationToken cancellationToken = default);

    Task<string> ExportAsync(
        string gameId,
        string destinationPath,
        CancellationToken cancellationToken = default,
        ProfileExportFormat format = ProfileExportFormat.Json);
}

/// <summary>
/// Reads and edits profiles that already crossed the approval boundary, and
/// performs the only export path in the application. A pending recommendation
/// has no route to this service.
/// </summary>
public sealed class ProfileService : IProfileService
{
    private readonly TrainingStoreFactory _storeFactory;
    private readonly UamApplicationOptions _options;

    public ProfileService(
        TrainingStoreFactory storeFactory,
        UamApplicationOptions options)
    {
        _storeFactory = storeFactory;
        _options = options;
    }

    public async Task<IReadOnlyList<ApprovedProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.GetApprovedProfilesAsync(cancellationToken);
    }

    public async Task<ApprovedProfile?> GetProfileAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.GetApprovedProfileAsync(gameId, cancellationToken);
    }

    public async Task<ApprovedProfile> SaveEditedProfileAsync(
        string gameId,
        GameProfile editedProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(editedProfile);

        if (!string.Equals(gameId, editedProfile.GameId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The edited profile's game id must match the requested game.",
                nameof(editedProfile));
        }

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var existing = await store.GetApprovedProfileAsync(gameId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{gameId}'. Approve a " +
                "recommendation before editing the profile.");

        var edited = new ApprovedProfile
        {
            Id = $"prf_{Guid.NewGuid():N}",
            GameId = gameId,
            RecommendationId = existing.RecommendationId,
            Profile = editedProfile with { UpdatedAtUtc = DateTime.UtcNow },
            ApprovedBy = _options.ApprovedBy,
            ApprovedAtUtc = DateTime.UtcNow,
            IsManuallyEdited = true,
            GainBasis = ApprovedGainBasis.Custom
        };

        await store.SaveApprovedProfileAsync(edited, cancellationToken);
        return edited;
    }

    public async Task<IReadOnlyList<ProfileRevision>> GetRevisionsAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);
        return await store.GetProfileRevisionsAsync(gameId, cancellationToken);
    }

    public async Task<ApprovedProfile> RestoreRevisionAsync(
        string gameId,
        string revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(revisionId);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var revision = await store.GetProfileRevisionAsync(
            revisionId,
            cancellationToken)
            ?? throw new KeyNotFoundException(
                $"Profile revision '{revisionId}' was not found.");

        if (!string.Equals(revision.GameId, gameId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The revision belongs to '{revision.GameId}', not '{gameId}'.");
        }

        var now = DateTime.UtcNow;

        var restored = new ApprovedProfile
        {
            Id = $"prf_{Guid.NewGuid():N}",
            GameId = gameId,
            RecommendationId = revision.RecommendationId ?? string.Empty,
            Profile = revision.Profile with
            {
                GameId = gameId,
                UpdatedAtUtc = now
            },
            ApprovedBy = _options.ApprovedBy,
            ApprovedAtUtc = now,
            IsManuallyEdited = revision.IsManuallyEdited,
            GainBasis = revision.GainBasis
        };

        // The store snapshots the profile this replaces, so the revert itself
        // can be undone.
        await store.SaveApprovedProfileAsync(restored, cancellationToken);

        return restored;
    }

    public async Task<ApprovedProfile> CloneProfileAsync(
        string sourceGameId,
        string newGameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceGameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newGameId);

        var target = newGameId.Trim();

        if (string.Equals(
                sourceGameId.Trim(),
                target,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A clone needs a game id that differs from its source.",
                nameof(newGameId));
        }

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var source = await store.GetApprovedProfileAsync(
            sourceGameId,
            cancellationToken)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{sourceGameId}', so there " +
                "is nothing to clone.");

        var now = DateTime.UtcNow;

        var cloned = new ApprovedProfile
        {
            Id = $"prf_{Guid.NewGuid():N}",
            GameId = target,
            RecommendationId = source.RecommendationId,
            Profile = source.Profile with
            {
                GameId = target,
                UpdatedAtUtc = now
            },
            ApprovedBy = _options.ApprovedBy,
            ApprovedAtUtc = now,
            IsManuallyEdited = true,
            GainBasis = source.GainBasis
        };

        await store.SaveApprovedProfileAsync(cloned, cancellationToken);

        return cloned;
    }

    public async Task<string> ExportAsync(
        string gameId,
        string destinationPath,
        CancellationToken cancellationToken = default,
        ProfileExportFormat format = ProfileExportFormat.Json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var approved = await store.GetApprovedProfileAsync(gameId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{gameId}'. A recommendation " +
                "must be approved before it can be exported.");

        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(
            fullPath,
            ProfileExportFormatter.Serialize(approved.Profile, format),
            cancellationToken);

        return fullPath;
    }
}
