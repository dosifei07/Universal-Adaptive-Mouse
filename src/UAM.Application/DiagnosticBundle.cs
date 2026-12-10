using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace UAM.Application;

/// <summary>
/// Writes a small text bundle for a bug report: the host and runtime, the facts
/// the caller supplies (version, theme, database and mode state) and the tail of
/// the trace log with the names of recent crash reports.
///
/// It never reads training rows, pointer samples, gains history or the
/// environment. With redaction on, the home folder becomes <c>&lt;home&gt;</c> and
/// a rooted path is reduced to its file name, so a bundle can be shared without
/// exposing where the user keeps their files.
/// </summary>
public sealed class DiagnosticBundleService
{
    public const string FilePrefix = "uam-diagnostics-";

    public const string FileExtension = ".txt";

    public const int MaximumTraceLines = 40;

    public const int MaximumCrashReports = 5;

    /// <summary>Set this variable to point the trace log somewhere else.</summary>
    public const string TraceFileVariable = "UAM_TRACE_FILE";

    /// <summary>Default trace file name, as the trace sink writes it.</summary>
    public const string DefaultTraceFileName = "uam-trace.log";

    /// <summary>
    /// Writes one bundle into <paramref name="destinationDirectory"/> and
    /// returns its full path. The caller supplies the application facts, so this
    /// service holds no opinion about the desktop app or the CLI.
    /// </summary>
    public Task<string> ExportAsync(
        string destinationDirectory,
        IReadOnlyList<KeyValuePair<string, string>> facts,
        bool redact,
        string? traceFilePath = null,
        string? crashDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentNullException.ThrowIfNull(facts);

        var directory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);

        var path = Path.Combine(
            directory,
            $"{FilePrefix}" +
            $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}" +
            $"{FileExtension}");

        var text = Build(facts, redact, traceFilePath, crashDirectory);

        return WriteAsync(path, text, cancellationToken);
    }

    /// <summary>The bundle body. Public so a test can check its sections.</summary>
    public string Build(
        IReadOnlyList<KeyValuePair<string, string>> facts,
        bool redact,
        string? traceFilePath = null,
        string? crashDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var builder = new StringBuilder();

        builder.AppendLine("UAM diagnostic bundle");
        builder.AppendLine($"Written: {DateTime.UtcNow:O}");
        builder.AppendLine();
        builder.AppendLine("== Host ==");
        builder.AppendLine($"OS: {RuntimeInformation.OSDescription}");
        builder.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        builder.AppendLine($"Architecture: {RuntimeInformation.ProcessArchitecture}");
        builder.AppendLine($"Processor count: {Environment.ProcessorCount}");
        builder.AppendLine();
        builder.AppendLine("== Application ==");

        foreach (var fact in facts)
        {
            builder.AppendLine($"{fact.Key}: {Redact(fact.Value, redact)}");
        }

        builder.AppendLine();
        builder.AppendLine("== Recent crash reports ==");
        AppendCrashes(builder, crashDirectory ?? DefaultCrashDirectory(), redact);

        builder.AppendLine();
        builder.AppendLine(
            $"== Trace log (last {MaximumTraceLines} lines) ==");
        AppendTrace(builder, traceFilePath ?? DefaultTracePath(), redact);

        return builder.ToString();
    }

    /// <summary>
    /// With redaction on, the home folder is replaced and a rooted path is
    /// reduced to its file name. Redaction is off by default: a maintainer asked
    /// for the bundle needs the path unless the user chose to hide it.
    /// </summary>
    public static string Redact(string value, bool redact)
    {
        if (string.IsNullOrEmpty(value) || !redact)
        {
            return value;
        }

        var text = value;
        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        var pathLike = Path.IsPathRooted(text);

        if (!string.IsNullOrWhiteSpace(home))
        {
            if (text.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            {
                // The path lives under the home folder, so it is a real path
                // even when the temporary folder sits inside the profile (as it
                // does on Windows).
                pathLike = true;
            }

            text = text.Replace(home, "<home>", StringComparison.OrdinalIgnoreCase);
        }

        return pathLike ? Path.GetFileName(text) : text;
    }

    /// <summary>
    /// Where the trace sink writes unless <see cref="TraceFileVariable"/> names
    /// another file. Resolved here as well so the CLI can include it without a
    /// reference to the desktop assembly.
    /// </summary>
    public static string DefaultTracePath()
    {
        var configured = Environment.GetEnvironmentVariable(TraceFileVariable);

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);

        return Path.Combine(
            string.IsNullOrEmpty(home) ? "." : home,
            DefaultTraceFileName);
    }

    /// <summary><c>UAM/crash</c> under the local application data folder.</summary>
    public static string DefaultCrashDirectory()
    {
        var root = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(root))
        {
            root = Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile);
        }

        return Path.Combine(
            string.IsNullOrWhiteSpace(root) ? "." : root,
            "UAM",
            "crash");
    }

    private static void AppendCrashes(
        StringBuilder builder,
        string directory,
        bool redact)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                builder.AppendLine("None recorded.");
                return;
            }

            var reports = Directory
                .GetFiles(directory, "uam-crash-*.txt", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(MaximumCrashReports)
                .ToList();

            if (reports.Count == 0)
            {
                builder.AppendLine("None recorded.");
                return;
            }

            foreach (var report in reports)
            {
                builder.AppendLine(
                    $"{report.Name} ({report.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss} UTC)");

                var line = FirstLine(report.FullName);

                if (line.Length > 0)
                {
                    builder.AppendLine($"  {Redact(line, redact)}");
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            builder.AppendLine($"Could not list crash reports: {exception.Message}");
        }
    }

    private static void AppendTrace(
        StringBuilder builder,
        string? path,
        bool redact)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            builder.AppendLine("Not configured.");
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                builder.AppendLine(
                    "No trace file exists. Set UAM_TRACE=1 before a run to record one.");
                return;
            }

            var lines = File.ReadAllLines(path);

            foreach (var line in lines.TakeLast(MaximumTraceLines))
            {
                builder.AppendLine(Redact(line, redact));
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            builder.AppendLine($"Could not read the trace file: {exception.Message}");
        }
    }

    private static string FirstLine(string path)
    {
        try
        {
            using var reader = new StreamReader(path);

            return reader.ReadLine() ?? string.Empty;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            return string.Empty;
        }
    }

    private static async Task<string> WriteAsync(
        string path,
        string text,
        CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, text, cancellationToken);
        return path;
    }
}
