using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace UAM.Desktop.Shared.Diagnostics;

/// <summary>
/// Writes a small crash report for an exception the application did not handle,
/// and names the file so the user can find it. The report holds only the
/// exception, the app version and the host's OS/runtime: no database rows, no
/// pointer samples and no environment dump.
///
/// <see cref="Install"/> attaches an <see cref="AppDomain.UnhandledException"/>
/// handler and a <see cref="TaskScheduler.UnobservedTaskException"/> handler, so
/// a crash leaves a file behind instead of only ending the process.
/// </summary>
public static class CrashReporter
{
    public const string FilePrefix = "uam-crash-";

    public const string FileExtension = ".txt";

    /// <summary>
    /// Marker naming the newest report. It is what lets a later launch find the
    /// report, because a fatal crash has no console to print to.
    /// </summary>
    public const string PendingFileName = "last-crash.txt";

    /// <summary>A stack trace longer than this is cut, so a report stays small.</summary>
    public const int MaximumExceptionCharacters = 4000;

    private const string TruncationMarker = "\n[truncated]";

    private static int _installed;

    /// <summary>True once the process-wide handlers are attached.</summary>
    public static bool IsInstalled => Volatile.Read(ref _installed) == 1;

    /// <summary>
    /// Where reports are written unless a caller names another folder:
    /// <c>UAM/crash</c> under the user's local application data, falling back to
    /// the profile folder when the platform reports none.
    /// </summary>
    public static string Directory
    {
        get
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
    }

    /// <summary>
    /// Attaches the handlers once per process. Calling it twice is harmless, so
    /// startup and a test can both call it.
    /// </summary>
    public static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>Detaches the handlers. The next <see cref="Install"/> reattaches.</summary>
    public static void Uninstall()
    {
        if (Interlocked.Exchange(ref _installed, 0) == 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    /// <summary>
    /// The report the previous run left for this one, or null when there is
    /// none. A marker whose report is gone is stale and is deleted, so the app
    /// does not point at a file that no longer exists.
    /// </summary>
    public static string? PendingReportPath(string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Directory;
        }

        var marker = Path.Combine(directory, PendingFileName);

        try
        {
            if (!File.Exists(marker))
            {
                return null;
            }

            var path = File.ReadAllText(marker).Trim();

            if (path.Length > 0 && File.Exists(path))
            {
                return path;
            }

            File.Delete(marker);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            // An unreadable marker means no pending report, not a failure: the
            // report file itself is still on disk.
        }

        return null;
    }

    /// <summary>Forgets the pending report, so the notice is not shown again.</summary>
    public static void DismissPendingReport(string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Directory;
        }

        try
        {
            File.Delete(Path.Combine(directory, PendingFileName));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            // Nothing to do: a marker that survives only repeats the notice.
        }
    }

    /// <summary>
    /// Writes a report into <paramref name="directory"/> and returns its path,
    /// or an empty string when even the fallback could not be written. A failure
    /// here never throws: a diagnostic must not replace the original failure.
    /// </summary>
    public static string Report(
        Exception? exception,
        string source,
        string? directory = null)
    {
        directory = string.IsNullOrWhiteSpace(directory) ? Directory : directory;

        var path = Path.Combine(
            directory,
            $"{FilePrefix}" +
            $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}" +
            $"{FileExtension}");

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(path, Describe(exception, source, path));
        }
        catch (Exception failure) when (
            failure is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            // Without a file the message still has to reach the user, so the
            // exception text goes to the console instead.
            Announce($"UAM could not write a crash report: {failure.Message}");
            Announce(Describe(exception, source, null));

            return string.Empty;
        }

        Record(path, directory);
        Announce($"{source}: a crash report was written to {path}");

        return path;
    }

    /// <summary>
    /// The report body. <paramref name="path"/> is included when the file was
    /// written, so a report copied out of the folder still says where it came
    /// from.
    /// </summary>
    private static string Describe(Exception? exception, string source, string? path)
    {
        var text = exception?.ToString() ?? "No exception object was provided.";

        if (text.Length > MaximumExceptionCharacters)
        {
            text = text[..MaximumExceptionCharacters] + TruncationMarker;
        }

        var builder = new StringBuilder();

        builder.AppendLine("UAM desktop crash report");
        builder.AppendLine($"Written: {DateTime.UtcNow:O}");
        builder.AppendLine($"Source: {source}");
        builder.AppendLine($"Version: {Version()}");
        builder.AppendLine($"OS: {RuntimeInformation.OSDescription}");
        builder.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");

        if (path is not null)
        {
            builder.AppendLine($"Report: {path}");
        }

        builder.AppendLine();
        builder.AppendLine(text);

        return builder.ToString();
    }

    private static string Version()
    {
        var version = typeof(CrashReporter).Assembly.GetName().Version;

        return version is null ? "unknown" : version.ToString();
    }

    /// <summary>
    /// Names <paramref name="path"/> as the pending report, so the next launch
    /// can show it. A marker that cannot be written never fails the report.
    /// </summary>
    private static void Record(string path, string directory)
    {
        try
        {
            File.WriteAllText(Path.Combine(directory, PendingFileName), path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException)
        {
            // The report is on disk and announced; only the launch-time notice
            // is lost.
        }
    }

    /// <summary>
    /// Prints the path to the console and the trace sink. A fatal handler can
    /// print but not open a window, so the next launch is what shows the path
    /// in the app; the trace line only appears when UAM_TRACE is set.
    /// </summary>
    private static void Announce(string message)
    {
        try
        {
            Console.Error.WriteLine(message);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // No console (a desktop launch): the trace sink is still tried.
        }

        try
        {
            UamTrace.Write(message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Announcing a crash must not throw another one.
        }
    }

    private static void OnUnhandledException(
        object? sender,
        UnhandledExceptionEventArgs eventArgs)
    {
        Report(eventArgs.ExceptionObject as Exception, "unhandled exception");
    }

    private static void OnUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs eventArgs)
    {
        // Observing the exception keeps the handler from being re-raised, and
        // the report records it either way.
        eventArgs.SetObserved();

        Report(eventArgs.Exception, "unobserved task exception");
    }
}
