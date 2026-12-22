using System.Globalization;
using System.Text;
using UAM.Core.Models;
using UAM.Input;

namespace UAM.Application;

/// <summary>
/// The answer from mapping the foreground application to a suggested game id.
/// A suggestion is only a guess shown to the user; nothing is written under
/// the suggested game until the user confirms or corrects it.
/// </summary>
public sealed record GameDetectionResult
{
    /// <summary>The foreground application that was read, when one was found.</summary>
    public ForegroundApplicationInfo? Application { get; init; }

    /// <summary>The suggested game id, or null when none could be derived.</summary>
    public string? SuggestedGameId { get; init; }

    /// <summary>True when the application matched the built-in game table.</summary>
    public bool IsKnownGame { get; init; }

    /// <summary>Why detection failed, or null when a suggestion was produced.</summary>
    public string? FailureReason { get; init; }

    public bool Found =>
        Application is not null && !string.IsNullOrWhiteSpace(SuggestedGameId);
}

/// <summary>
/// Maps a foreground application (process image name or desktop app id) to a
/// game id. The table covers common mouse-aim titles and the first-party
/// training providers from <see cref="ProviderRegistry"/>. Unknown
/// applications get a derived, slug-shaped suggestion instead of a refusal, so
/// the user only has to correct the guess rather than type everything.
/// </summary>
public static class GameDetectionService
{
    // Keys are normalized process names: lower case, no directory and no
    // trailing ".exe". Values are the canonical game ids UAM uses in profiles.
    private static readonly Dictionary<string, string> KnownProcesses = new(
        StringComparer.OrdinalIgnoreCase)
    {
        // First-party and training providers from the registry.
        ["uam.desktop"] = ProviderRegistry.UamLab,
        ["uam.desktop.viewmodels"] = ProviderRegistry.UamLab,
        ["aimlabs"] = ProviderRegistry.Aimlabs,
        ["fpsaimtrainer"] = ProviderRegistry.KovaaKs,
        ["kovaaks"] = ProviderRegistry.KovaaKs,
        ["kovaak"] = ProviderRegistry.KovaaKs,

        // Common aim and shooter titles.
        ["valorant-win64-shipping"] = "valorant",
        ["valorant"] = "valorant",
        ["cs2"] = "cs2",
        ["csgo"] = "csgo",
        ["overwatch"] = "overwatch",
        ["r5apex"] = "apex-legends",
        ["r5apex_dx12"] = "apex-legends",
        ["fortniteclient-win64-shipping"] = "fortnite",
        ["rainbowsix"] = "rainbow-six-siege",
        ["rainbowsix_dx11"] = "rainbow-six-siege",
        ["rainbowsix_dx12"] = "rainbow-six-siege",
        ["rainbowsix_vulkan"] = "rainbow-six-siege",
        ["league of legends"] = "league-of-legends",
        ["dota2"] = "dota-2",
        ["tf_win64"] = "team-fortress-2",
        ["rustclient"] = "rust",
        ["tslgame"] = "pubg",
        ["cod"] = "call-of-duty",
        ["modernwarfare"] = "call-of-duty",
        ["osu!"] = "osu",
        ["osu"] = "osu",
        ["diabotical"] = "diabotical",
        ["destiny2"] = "destiny-2",
        ["haloinfinite"] = "halo-infinite",
        ["portalwars-win64-shipping"] = "splitgate",
        ["xonotic-x86_64"] = "xonotic",
        ["xonotic-sdl"] = "xonotic",
        ["quakelive"] = "quake-live",
        ["quake3"] = "quake-iii-arena",
        ["cstrike"] = "counter-strike-source",
        ["left4dead2"] = "left-4-dead-2",
        ["borderlands3"] = "borderlands-3",
        ["hypercharge-win64-shipping"] = "hypercharge"
    };

    // Desktop app ids used by Linux compositors, keyed exactly (case-insensitive).
    private static readonly Dictionary<string, string> KnownAppIds = new(
        StringComparer.OrdinalIgnoreCase)
    {
        ["org.vinegarhq.Sober"] = "roblox",
        ["com.valvesoftware.Steam"] = "steam",
        ["net.lutris.Lutris"] = "lutris"
    };

    /// <summary>
    /// Asks the detector for the foreground application and maps it to a
    /// suggested game id. Never throws for host detection failures; they are
    /// returned in <see cref="GameDetectionResult.FailureReason"/>.
    /// </summary>
    public static GameDetectionResult Detect(
        IForegroundApplicationDetector? detector)
    {
        if (detector is null)
        {
            return new GameDetectionResult
            {
                FailureReason =
                    "Foreground application detection is not configured in " +
                    "this build. Enter the game id and process name by hand."
            };
        }

        ForegroundApplicationDetection detection;

        try
        {
            detection = detector.Detect();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NotSupportedException)
        {
            return new GameDetectionResult
            {
                FailureReason =
                    "Foreground application detection failed: " +
                    exception.Message +
                    " Enter the game id and process name by hand."
            };
        }

        if (detection.Application is not { } application ||
            string.IsNullOrWhiteSpace(application.Boundary))
        {
            return new GameDetectionResult
            {
                FailureReason = detection.FailureReason ??
                    "No foreground application was reported. Open the game, " +
                    "then try again, or enter the values by hand."
            };
        }

        var suggestion = SuggestGameId(application);

        return suggestion is null
            ? new GameDetectionResult
            {
                Application = application,
                FailureReason =
                    "The foreground application could not be turned into a " +
                    "game id. Enter the game id and process name by hand."
            }
            : new GameDetectionResult
            {
                Application = application,
                SuggestedGameId = suggestion.Value.GameId,
                IsKnownGame = suggestion.Value.Known
            };
    }

    /// <summary>
    /// Maps a foreground application to a game id. Known titles use their
    /// canonical id; anything else gets a slug derived from the process or
    /// app id, flagged as unknown so the UI can ask the user to check it.
    /// </summary>
    public static (string GameId, bool Known)? SuggestGameId(
        ForegroundApplicationInfo application)
    {
        ArgumentNullException.ThrowIfNull(application);

        var appId = application.AppId?.Trim();
        var process = application.ProcessName?.Trim();

        if (process is { Length: > 0 } &&
            KnownProcesses.TryGetValue(NormalizeProcessKey(process), out var byProcess))
        {
            return (byProcess, true);
        }

        if (appId is { Length: > 0 } &&
            KnownAppIds.TryGetValue(appId, out var byAppId))
        {
            return (byAppId, true);
        }

        // Some compositors report the process name in the app id field.
        if (appId is { Length: > 0 } &&
            KnownProcesses.TryGetValue(NormalizeProcessKey(appId), out var byAppIdProcess))
        {
            return (byAppIdProcess, true);
        }

        var source = process is { Length: > 0 } ? process : appId;
        var slug = Slug(source);

        return slug is null ? null : (slug, false);
    }

    /// <summary>
    /// Normalizes a process name for table lookup: last path segment, lower
    /// case, trailing ".exe" removed.
    /// </summary>
    public static string NormalizeProcessKey(string value)
    {
        var text = value.Trim();
        var separator = text.LastIndexOfAny(['/', '\\']);

        if (separator >= 0 && separator < text.Length - 1)
        {
            text = text[(separator + 1)..];
        }

        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        return text.ToLower(CultureInfo.InvariantCulture);
    }

    private static string? Slug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var separator = text.LastIndexOfAny(['/', '\\']);

        if (separator >= 0 && separator < text.Length - 1)
        {
            text = text[(separator + 1)..];
        }

        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        var builder = new StringBuilder(text.Length);
        var pendingDash = false;

        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingDash && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingDash = false;
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                pendingDash = true;
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }
}
