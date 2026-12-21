using System.Text.Json;
using System.Text.Json.Serialization;

namespace UAM.GameFeedback;

public sealed class GameFeedbackVersionException : Exception
{
    public GameFeedbackVersionException(string message)
        : base(message)
    {
    }
}

public static class GameFeedbackValidator
{
    public static void ValidateProfile(GameFeedbackProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        RequireText(profile.Id, 64, nameof(profile.Id));
        RequireText(profile.GameId, 200, nameof(profile.GameId));
        RequireText(profile.Platform, 40, nameof(profile.Platform));

        if (profile.CreatedAtUtc == default || profile.UpdatedAtUtc == default)
        {
            throw new ArgumentException(
                "A game feedback profile needs creation and update times.");
        }

        if (profile.FeatureVector.Count != GameFeedbackFormat.FeatureCount)
        {
            throw new ArgumentException(
                "A game feedback profile needs exactly " +
                $"{GameFeedbackFormat.FeatureCount} feature values.");
        }

        foreach (var value in profile.FeatureVector)
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentException(
                    "A game feedback profile feature vector must be finite.");
            }
        }

        if (profile.ClickWindowMilliseconds is < 20 or > 2000)
        {
            throw new ArgumentException(
                "The click-to-hit window must be between 20 and 2000 ms.");
        }

        if (!double.IsFinite(profile.DetectionThreshold) ||
            profile.DetectionThreshold is < 0 or > 1)
        {
            throw new ArgumentException(
                "The detection threshold must be between 0 and 1.");
        }

        RequireNonNegative(profile.ValidationTriggerPulls, "ValidationTriggerPulls");
        RequireNonNegative(profile.ValidationHits, "ValidationHits");
        RequireNonNegative(profile.ValidationFalsePositives, "ValidationFalsePositives");
        RequireNonNegative(profile.ValidationFalseNegatives, "ValidationFalseNegatives");

        if (profile.ValidationPrecision is < 0 or > 1 ||
            !double.IsFinite(profile.ValidationPrecision) ||
            profile.ValidationRecall is < 0 or > 1 ||
            !double.IsFinite(profile.ValidationRecall))
        {
            throw new ArgumentException(
                "Validation precision and recall must be between 0 and 1.");
        }

        if (profile.Status == GameFeedbackProfileStatus.Validated &&
            (!profile.MeetsValidationGate || !profile.SourceModeAllowed))
        {
            throw new ArgumentException(
                "A validated game feedback profile must pass the validation gate.");
        }
    }

    public static void ValidateRun(GameFeedbackRunSummary run)
    {
        ArgumentNullException.ThrowIfNull(run);

        RequireText(run.Id, 64, nameof(run.Id));
        RequireText(run.ProfileId, 64, nameof(run.ProfileId));
        RequireText(run.GameId, 200, nameof(run.GameId));
        RequireText(run.Platform, 40, nameof(run.Platform));

        if (run.TransformationRunId is { Length: > 64 })
        {
            throw new ArgumentException(
                "The linked transformation run id is too long.");
        }

        if (run.StartedAtUtc == default || run.EndedAtUtc == default)
        {
            throw new ArgumentException(
                "A game feedback run needs start and end times.");
        }

        if (run.EndedAtUtc < run.StartedAtUtc)
        {
            throw new ArgumentException(
                "A game feedback run cannot end before it starts.");
        }

        RequireNonNegative(run.TriggerPulls, nameof(run.TriggerPulls));
        RequireNonNegative(run.TriggerPullsWithHit, nameof(run.TriggerPullsWithHit));
        RequireNonNegative(run.HitmarkerEvents, nameof(run.HitmarkerEvents));
        RequireNonNegative(run.MultiHitTriggerPulls, nameof(run.MultiHitTriggerPulls));
        RequireNonNegative(run.AmbiguousEvents, nameof(run.AmbiguousEvents));
        RequireNonNegative(run.AudioFramesProcessed, nameof(run.AudioFramesProcessed));
        RequireNonNegative(run.AudioGapMilliseconds, nameof(run.AudioGapMilliseconds));

        if (run.TriggerPullsWithHit > run.TriggerPulls)
        {
            throw new ArgumentException(
                "Hit-confirmed trigger pulls cannot exceed trigger pulls.");
        }

        if (run.MultiHitTriggerPulls > run.TriggerPullsWithHit)
        {
            throw new ArgumentException(
                "Multi-hit trigger pulls cannot exceed hit-confirmed pulls.");
        }

        if (run.HitmarkerEvents < run.TriggerPullsWithHit)
        {
            throw new ArgumentException(
                "Hitmarker events cannot be fewer than hit-confirmed pulls.");
        }

        if (run.ValidationPrecisionSnapshot is < 0 or > 1 ||
            !double.IsFinite(run.ValidationPrecisionSnapshot) ||
            run.ValidationRecallSnapshot is < 0 or > 1 ||
            !double.IsFinite(run.ValidationRecallSnapshot))
        {
            throw new ArgumentException(
                "Validation snapshots must be between 0 and 1.");
        }

        const GameFeedbackQualityFlag knownFlags =
            GameFeedbackQualityFlag.AudioSourceChanged |
            GameFeedbackQualityFlag.PacketLoss |
            GameFeedbackQualityFlag.AudioGap |
            GameFeedbackQualityFlag.ProfileUnvalidated |
            GameFeedbackQualityFlag.AutomaticFireUnsupported |
            GameFeedbackQualityFlag.RunIncomplete |
            GameFeedbackQualityFlag.Truncated |
            GameFeedbackQualityFlag.SourceSystemWide;

        if ((run.QualityFlags & ~knownFlags) != 0)
        {
            throw new ArgumentException(
                "The game feedback run has unknown quality flags.");
        }
    }

    private static void RequireText(string? value, int maximumLength, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} is required.");
        }

        if (value.Length > maximumLength)
        {
            throw new ArgumentException($"{name} is too long.");
        }
    }

    private static void RequireNonNegative(long value, string name)
    {
        if (value < 0)
        {
            throw new ArgumentException($"{name} cannot be negative.");
        }
    }
}

public static class GameFeedbackJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static string SerializeProfile(GameFeedbackProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        GameFeedbackValidator.ValidateProfile(profile);
        return JsonSerializer.Serialize(profile, Options);
    }

    public static GameFeedbackProfile DeserializeProfile(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var profile = JsonSerializer.Deserialize<GameFeedbackProfile>(
                json,
                Options)
            ?? throw new JsonException(
                "The game feedback profile produced a null value.");

        ValidateVersion(profile.SchemaVersion);
        GameFeedbackValidator.ValidateProfile(profile);
        return profile;
    }

    public static string SerializeRun(GameFeedbackRunSummary run)
    {
        ArgumentNullException.ThrowIfNull(run);
        GameFeedbackValidator.ValidateRun(run);
        return JsonSerializer.Serialize(run, Options);
    }

    public static GameFeedbackRunSummary DeserializeRun(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var run = JsonSerializer.Deserialize<GameFeedbackRunSummary>(
                json,
                Options)
            ?? throw new JsonException(
                "The game feedback run produced a null value.");

        ValidateVersion(run.SchemaVersion);
        GameFeedbackValidator.ValidateRun(run);
        return run;
    }

    private static void ValidateVersion(string? schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(schemaVersion))
        {
            throw new JsonException(
                "The game feedback record has no schema version.");
        }

        var parts = schemaVersion.Split('.');

        if (parts.Length < 2 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out _))
        {
            throw new GameFeedbackVersionException(
                $"Schema version '{schemaVersion}' is not a valid version.");
        }

        if (major > GameFeedbackFormat.SupportedMajorVersion)
        {
            throw new GameFeedbackVersionException(
                $"Schema version '{schemaVersion}' is newer than this build " +
                $"supports (major {GameFeedbackFormat.SupportedMajorVersion}).");
        }

        if (major < 1)
        {
            throw new GameFeedbackVersionException(
                $"Schema version '{schemaVersion}' is not supported.");
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };

        options.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        return options;
    }
}
