namespace UAM.Application;

/// <summary>
/// Locates Aimlabs replay files that already exist on this machine. UAM reads
/// files the user already has; it does not call, scrape or connect to Aimlabs'
/// service, and nothing is uploaded or redistributed.
///
/// The paths below are candidates only. A folder that does not exist is never
/// reported, and a scan never creates, moves or deletes a file.
/// </summary>
public static class AimlabsLocalData
{
    public const string ReplayPattern = "*.avro";

    /// <summary>A scan stops here so a huge folder cannot stall the app.</summary>
    public const int MaximumReplays = 500;

    /// <summary>
    /// Candidate replay folders, most specific first. Only existing
    /// directories are returned.
    /// </summary>
    public static IReadOnlyList<string> DefaultReplayFolders()
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);

            if (!string.IsNullOrWhiteSpace(local))
            {
                candidates.Add(Path.Combine(local, "Aimlabs", "Saved", "Replays"));
                candidates.Add(Path.Combine(local, "Aimlabs", "Replays"));
            }

            var programFilesX86 =
                Environment.GetEnvironmentVariable("ProgramFiles(x86)");

            if (!string.IsNullOrWhiteSpace(programFilesX86))
            {
                candidates.Add(Path.Combine(
                    programFilesX86,
                    "Steam",
                    "steamapps",
                    "common",
                    "Aimlabs",
                    "Saved",
                    "Replays"));
            }
        }

        return candidates
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The first existing candidate folder, or null.</summary>
    public static string? FindDefaultFolder()
    {
        return DefaultReplayFolders().FirstOrDefault();
    }

    /// <summary>
    /// Replay files in <paramref name="folderPath"/> and its Replays
    /// subfolder, newest first. Unreadable files, a missing folder and an
    /// unreadable folder all yield an empty list rather than an exception, so
    /// the page can report a count instead of failing.
    /// </summary>
    public static IReadOnlyList<string> FindReplays(
        string? folderPath,
        int maximum = MaximumReplays)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || maximum <= 0)
        {
            return [];
        }

        var folders = new List<string> { folderPath };

        if (Directory.Exists(Path.Combine(folderPath, "Replays")))
        {
            folders.Add(Path.Combine(folderPath, "Replays"));
        }

        var replays = new List<string>();

        foreach (var folder in folders)
        {
            replays.AddRange(Enumerate(folder));
        }

        return replays
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(LastWriteUtc)
            .Take(maximum)
            .ToList();
    }

    private static IEnumerable<string> Enumerate(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            return Directory
                .EnumerateFiles(folder, ReplayPattern, SearchOption.TopDirectoryOnly)
                .ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static DateTime LastWriteUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }
}
