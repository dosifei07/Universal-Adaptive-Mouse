using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Application;

/// <summary>
/// The warning text a user must accept before Aimlabs replay data may be
/// imported. Keeping it as a constant means the acknowledgement stored in the
/// settings file names exactly what was accepted.
/// </summary>
public static class ExperimentalModeNotice
{
    public const string AimlabsWarning =
        "Aimlabs remains Research / PermissionRequested in UAM's provider " +
        "registry. Enabling experimental imports means you choose, on your own " +
        "responsibility, to import replay data you already have into your local " +
        "UAM database. UAM still does not connect to Aimlabs, scrape its " +
        "service, or redistribute your data. Replay decoding is best-effort: " +
        "shot events, hit flags and signed endpoint error are not recovered.";

    public const string GeneralWarning =
        "Experimental mode enables features that are not part of the stable " +
        "product surface. They may change or be removed, and their output is " +
        "not evidence of a validated aiming model.";
}

/// <summary>
/// Owns the current experimental-mode settings and persists them next to the
/// local database. The service never changes provider terms, participant
/// consent or the code-defined authorization baseline; it only records the
/// user's explicit local opt-in.
/// </summary>
public interface IExperimentalModeService
{
    ExperimentalModeSettings Current { get; }

    /// <summary>Raised after a successful settings change.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Loads persisted settings. A missing file leaves experimental mode off.
    /// An invalid file throws rather than repairing itself, so access cannot
    /// be granted by a corrupt or hand-edited record.
    /// </summary>
    Task<ExperimentalModeSettings> LoadAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the experimental-mode switch. Enabling requires a non-empty
    /// acknowledgement of <see cref="ExperimentalModeNotice.AimlabsWarning"/>
    /// and records the supplied UTC timestamp.
    /// </summary>
    Task<ExperimentalModeSettings> SetEnabledAsync(
        bool enabled,
        string? acknowledgement,
        DateTime utcNow,
        CancellationToken cancellationToken = default);
}

public static class ExperimentalModePaths
{
    public const string FileName = "uam-experimental.json";

    public static string ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);

        return Path.Combine(
            string.IsNullOrWhiteSpace(directory) ? "." : directory,
            FileName);
    }
}

/// <summary>
/// File-backed <see cref="IExperimentalModeService"/>. Writes are
/// serialized by a semaphore and go through a temporary file so a crash cannot
/// leave a half-written settings record. Reading is always validated.
/// </summary>
public sealed class FileExperimentalModeService : IExperimentalModeService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ExperimentalModeSettings _current;

    public FileExperimentalModeService(
        string settingsPath,
        ExperimentalModeSettings? initial = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        _settingsPath = Path.GetFullPath(settingsPath);
        _current = initial ?? ExperimentalModeSettings.Disabled;
        _current.Validate();
    }

    public ExperimentalModeSettings Current => _current;

    public event EventHandler? Changed;

    public async Task<ExperimentalModeSettings> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            if (!File.Exists(_settingsPath))
            {
                _current = ExperimentalModeSettings.Disabled;
                return _current;
            }

            var json = await File.ReadAllTextAsync(
                _settingsPath,
                cancellationToken);

            return LoadCore(json);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Synchronous load for the composition root, which runs before an async
    /// context is safe to block. It uses the same validation as
    /// <see cref="LoadAsync"/>.
    /// </summary>
    public ExperimentalModeSettings Load()
    {
        _gate.Wait();

        try
        {
            if (!File.Exists(_settingsPath))
            {
                _current = ExperimentalModeSettings.Disabled;
                return _current;
            }

            return LoadCore(File.ReadAllText(_settingsPath));
        }
        finally
        {
            _gate.Release();
        }
    }

    private ExperimentalModeSettings LoadCore(string json)
    {
        var loaded = JsonSerializer.Deserialize<ExperimentalModeSettings>(
                json,
                JsonOptions)
            ?? throw new InvalidOperationException(
                "The experimental settings file is empty.");

        loaded.Validate();
        _current = loaded;
        return _current;
    }

    public async Task<ExperimentalModeSettings> SetEnabledAsync(
        bool enabled,
        string? acknowledgement,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (enabled && string.IsNullOrWhiteSpace(acknowledgement))
        {
            throw new ArgumentException(
                "Enabling experimental mode requires accepting the " +
                "experimental warning.",
                nameof(acknowledgement));
        }

        if (utcNow.Kind == DateTimeKind.Unspecified)
        {
            throw new ArgumentException(
                "The acknowledgement timestamp must be explicit UTC or local " +
                "time.",
                nameof(utcNow));
        }

        var utc = utcNow.Kind == DateTimeKind.Local
            ? utcNow.ToUniversalTime()
            : utcNow;

        var updated = enabled
            ? new ExperimentalModeSettings
            {
                SchemaVersion = ExperimentalModeSettings.CurrentSchemaVersion,
                Enabled = true,
                AimlabsTermsAcknowledged = true,
                AcknowledgedAtUtc = utc,
                Acknowledgement = acknowledgement!.Trim()
            }
            : ExperimentalModeSettings.Disabled;

        updated.Validate();

        await _gate.WaitAsync(cancellationToken);

        try
        {
            var directory = Path.GetDirectoryName(_settingsPath);

            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporaryPath = _settingsPath + ".tmp";
            await File.WriteAllTextAsync(
                temporaryPath,
                JsonSerializer.Serialize(updated, JsonOptions),
                cancellationToken);
            File.Move(temporaryPath, _settingsPath, overwrite: true);

            _current = updated;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return _current;
    }
}

/// <summary>
/// Decides whether the provider may enter the canonical import path. The
/// default policy is the registry's own <see cref="ProviderDefinition.CanIntegrate"/>.
/// An experimental policy may add an explicitly opted-in provider, but it can
/// never admit a provider whose terms are recorded as not permitted.
/// </summary>
public interface IProviderImportPolicy
{
    bool CanImport(ProviderDefinition provider);

    /// <summary>
    /// Non-null when the decision relies on an explicit experimental override.
    /// Callers can record this in provenance or display it to the user.
    /// </summary>
    string? OverrideReason(ProviderDefinition provider);
}

public sealed class DefaultProviderImportPolicy : IProviderImportPolicy
{
    public static DefaultProviderImportPolicy Instance { get; } = new();

    public bool CanImport(ProviderDefinition provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.CanIntegrate;
    }

    public string? OverrideReason(ProviderDefinition provider) => null;
}

/// <summary>
/// Adds exactly one narrow exception: Aimlabs data may be imported only while
/// the user has experimental mode on and has acknowledged the Aimlabs warning.
/// Requested-permission terms are allowed by that opt-in; a not-permitted
/// provider is still refused.
/// </summary>
public sealed class ExperimentalProviderImportPolicy : IProviderImportPolicy
{
    private readonly IExperimentalModeService _experimentalMode;

    public ExperimentalProviderImportPolicy(
        IExperimentalModeService experimentalMode)
    {
        _experimentalMode = experimentalMode
            ?? throw new ArgumentNullException(nameof(experimentalMode));
    }

    public bool CanImport(ProviderDefinition provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (provider.CanIntegrate)
        {
            return true;
        }

        return IsExperimentalAimlabs(provider);
    }

    public string? OverrideReason(ProviderDefinition provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return !provider.CanIntegrate && IsExperimentalAimlabs(provider)
            ? "Experimental Mode: user acknowledged the Aimlabs import warning."
            : null;
    }

    private bool IsExperimentalAimlabs(ProviderDefinition provider)
    {
        if (!string.Equals(
                provider.Id,
                ProviderRegistry.Aimlabs,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Never weaken a recorded refusal. Only the research/requested state
        // can be lifted by an explicit local opt-in.
        if (provider.Terms != TermsPosition.PermissionRequested ||
            provider.Maturity != ProviderMaturity.Research)
        {
            return false;
        }

        return _experimentalMode.Current.AllowsAimlabsImport;
    }
}

/// <summary>
/// Wraps the read-only baseline authorization store and, only while
/// experimental Aimlabs imports are enabled, replaces the Aimlabs
/// canonical-import scope with an audited local grant. The grant carries the
/// user's acknowledgement as its evidence and is derived through
/// <see cref="ProviderAuthorizationPolicy.Transition"/>, so it follows the same
/// validated state machine as every other scope change.
/// </summary>
public sealed class ExperimentalModeAuthorizationStore :
    IProviderAuthorizationStore
{
    private readonly IProviderAuthorizationStore _inner;
    private readonly IExperimentalModeService _experimentalMode;

    public ExperimentalModeAuthorizationStore(
        IProviderAuthorizationStore inner,
        IExperimentalModeService experimentalMode)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _experimentalMode = experimentalMode
            ?? throw new ArgumentNullException(nameof(experimentalMode));
    }

    public IReadOnlyList<ProviderAuthorization> All =>
        _inner.All
            .Select(ApplyOverride)
            .OfType<ProviderAuthorization>()
            .ToList();

    public ProviderAuthorization? Find(string? providerId)
    {
        return ApplyOverride(_inner.Find(providerId));
    }

    private ProviderAuthorization? ApplyOverride(
        ProviderAuthorization? authorization)
    {
        if (authorization is null ||
            !string.Equals(
                authorization.ProviderId,
                ProviderRegistry.Aimlabs,
                StringComparison.OrdinalIgnoreCase))
        {
            return authorization;
        }

        var settings = _experimentalMode.Current;

        if (!settings.AllowsAimlabsImport ||
            settings.AcknowledgedAtUtc is not { } acknowledgedAt)
        {
            return authorization;
        }

        try
        {
            return ProviderAuthorizationPolicy.Transition(
                authorization,
                ProviderPermissionScope.CanonicalTrainingImport,
                ProviderAuthorizationState.PermissionGranted,
                acknowledgedAt,
                "Experimental Mode: the local user explicitly accepted the " +
                "Aimlabs import warning.",
                evidenceReference:
                    "Local user acknowledgement recorded in " +
                    ExperimentalModePaths.FileName +
                    " at " + acknowledgedAt.ToString("u"));
        }
        catch (InvalidProviderAuthorizationTransitionException)
        {
            // The baseline no longer has the state this override expects.
            // Failing closed is safer than substituting a different record.
            return authorization;
        }
    }
}
