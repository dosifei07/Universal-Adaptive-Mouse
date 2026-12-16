namespace UAM.Application;

/// <summary>
/// Chooses where the local database, themes and import folder live. A new
/// install writes into a per-user data folder; an install that already has its
/// files beside the executable keeps using that folder, so upgrading does not
/// move or split existing data. <c>UAM_DATA_DIR</c> overrides both.
/// </summary>
public static class UamDataPaths
{
    public const string OverrideEnvironmentVariable = "UAM_DATA_DIR";

    public const string ApplicationFolderName = "UAM";

    /// <summary>Files whose presence means a legacy working-directory install.</summary>
    private static readonly string[] LegacyMarkers =
    [
        "uam.db",
        "uam.themes.json",
        "uam.tutorial.json",
        "uam.boundaries.json",
        "uam-experimental.json",
        "uam.tray.json"
    ];

    /// <summary>
    /// The folder this start should use. A non-empty override wins; otherwise
    /// an existing legacy install keeps its current directory, and a fresh
    /// install uses <paramref name="perUserDirectory"/>.
    /// </summary>
    public static string ResolveDirectory(
        string currentDirectory,
        string perUserDirectory,
        string? environmentOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(perUserDirectory);

        if (!string.IsNullOrWhiteSpace(environmentOverride))
        {
            return Path.GetFullPath(environmentOverride.Trim());
        }

        var current = Path.GetFullPath(currentDirectory);

        if (HasLegacyFiles(current))
        {
            return current;
        }

        return Path.GetFullPath(perUserDirectory);
    }

    /// <summary>
    /// The options the desktop and CLI use when no path was given. The folder
    /// is created on first use so a read-only working directory is not needed.
    /// </summary>
    public static UamApplicationOptions ForCurrentUser(
        string? currentDirectory = null,
        string? perUserDirectory = null)
    {
        var current = currentDirectory ?? Directory.GetCurrentDirectory();
        var perUser = perUserDirectory ?? DefaultPerUserDirectory();
        var directory = ResolveDirectory(
            current,
            perUser,
            Environment.GetEnvironmentVariable(OverrideEnvironmentVariable));

        Directory.CreateDirectory(directory);

        return new UamApplicationOptions
        {
            DatabasePath = Path.Combine(directory, "uam.db"),
            ImportFolderPath = Path.Combine(directory, "imports")
        };
    }

    /// <summary>The database path a fresh install uses.</summary>
    public static string DefaultDatabasePath =>
        Path.Combine(DefaultPerUserDirectory(), "uam.db");

    /// <summary><c>%LOCALAPPDATA%\UAM</c> on Windows, <c>~/.local/share/UAM</c> on Linux.</summary>
    public static string DefaultPerUserDirectory()
    {
        var root = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(root))
        {
            // A minimal environment without a home directory still needs a
            // writable place; the working directory is the documented fallback.
            root = Directory.GetCurrentDirectory();
        }

        return Path.Combine(root, ApplicationFolderName);
    }

    private static bool HasLegacyFiles(string directory)
    {
        foreach (var marker in LegacyMarkers)
        {
            if (File.Exists(Path.Combine(directory, marker)))
            {
                return true;
            }
        }

        return Directory.Exists(Path.Combine(directory, "imports"));
    }
}
