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

    /// <summary>
    /// Blends two approved profiles into one saved profile. <paramref
    /// name="firstWeight"/> is the share of the first profile (0..1); every
    /// gain and the DPI/sensitivity values are weighted the same way. A gain
    /// that only one profile carries contributes its neutral value (1.0) from
    /// the other side, so the blend never invents a bias.
    /// </summary>
    Task<ApprovedProfile> MixProfilesAsync(
        string firstGameId,
        string secondGameId,
        double firstWeight,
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

    public Task<IReadOnlyList<ApprovedProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        return _storeFactory.ReadAsync(
            "approved-profiles",
            (store, token) => store.GetApprovedProfilesAsync(token),
            cancellationToken);
    }

    public Task<ApprovedProfile?> GetProfileAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        return _storeFactory.ReadAsync(
            $"approved-profile:{gameId}",
            (store, token) => store.GetApprovedProfileAsync(gameId, token),
            cancellationToken);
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

    public Task<IReadOnlyList<ProfileRevision>> GetRevisionsAsync(
        string gameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        return _storeFactory.ReadAsync(
            $"profile-revisions:{gameId}",
            (store, token) => store.GetProfileRevisionsAsync(gameId, token),
            cancellationToken);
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

    public async Task<ApprovedProfile> MixProfilesAsync(
        string firstGameId,
        string secondGameId,
        double firstWeight,
        string newGameId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstGameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secondGameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newGameId);

        if (!double.IsFinite(firstWeight) || firstWeight < 0 || firstWeight > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(firstWeight),
                firstWeight,
                "The first profile's weight must be between 0 and 1.");
        }

        var firstId = firstGameId.Trim();
        var secondId = secondGameId.Trim();
        var target = newGameId.Trim();

        if (string.Equals(firstId, secondId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Mixing needs two different profiles.",
                nameof(secondGameId));
        }

        if (string.Equals(firstId, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(secondId, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The mixed profile needs a game id that differs from both " +
                "profiles it is made from, so neither source is replaced.",
                nameof(newGameId));
        }

        await using var store = await _storeFactory.CreateAsync(cancellationToken);

        var first = await store.GetApprovedProfileAsync(firstId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{firstId}'.");
        var second = await store.GetApprovedProfileAsync(secondId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"No approved profile exists for '{secondId}'.");

        var secondWeight = 1.0 - firstWeight;
        var now = DateTime.UtcNow;

        static double Blend(
            IReadOnlyDictionary<int, double> a,
            IReadOnlyDictionary<int, double> b,
            int key,
            double aWeight,
            double bWeight)
        {
            return (a.TryGetValue(key, out var av) ? av : 1.0) * aWeight +
                   (b.TryGetValue(key, out var bv) ? bv : 1.0) * bWeight;
        }

        static double BlendBand(
            IReadOnlyDictionary<SpeedBand, double> a,
            IReadOnlyDictionary<SpeedBand, double> b,
            SpeedBand key,
            double aWeight,
            double bWeight)
        {
            return (a.TryGetValue(key, out var av) ? av : 1.0) * aWeight +
                   (b.TryGetValue(key, out var bv) ? bv : 1.0) * bWeight;
        }

        var directionalKeys = first.Profile.DirectionalGains.Keys
            .Union(second.Profile.DirectionalGains.Keys)
            .OrderBy(x => x)
            .ToList();
        var speedKeys = first.Profile.SpeedGains.Keys
            .Union(second.Profile.SpeedGains.Keys)
            .OrderBy(x => (int)x)
            .ToList();

        var mixed = new ApprovedProfile
        {
            Id = $"prf_{Guid.NewGuid():N}",
            GameId = target,
            RecommendationId = string.Empty,
            Profile = new GameProfile
            {
                GameId = target,
                Dpi = first.Profile.Dpi * firstWeight + second.Profile.Dpi * secondWeight,
                InGameSensitivity =
                    first.Profile.InGameSensitivity * firstWeight +
                    second.Profile.InGameSensitivity * secondWeight,
                DirectionalGains = directionalKeys.ToDictionary(
                    key => key,
                    key => Blend(
                        first.Profile.DirectionalGains,
                        second.Profile.DirectionalGains,
                        key,
                        firstWeight,
                        secondWeight)),
                SpeedGains = speedKeys.ToDictionary(
                    key => key,
                    key => BlendBand(
                        first.Profile.SpeedGains,
                        second.Profile.SpeedGains,
                        key,
                        firstWeight,
                        secondWeight)),
                UpdatedAtUtc = now
            },
            ApprovedBy = _options.ApprovedBy,
            ApprovedAtUtc = now,
            IsManuallyEdited = true,
            GainBasis = ApprovedGainBasis.Custom
        };

        await store.SaveApprovedProfileAsync(mixed, cancellationToken);
        return mixed;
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
