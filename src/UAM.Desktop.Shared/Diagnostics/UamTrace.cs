using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace UAM.Desktop.Shared.Diagnostics;

/// <summary>
/// Opt-in diagnostic trace sink. Nothing is written unless <c>UAM_TRACE</c> is
/// set, and the sink only ever appends text: it does not touch pointer input,
/// motion or gains. When enabled, a timestamping <see cref="TraceListener"/> is
/// attached so the Lab's existing <see cref="Trace"/> output is captured too.
/// The destination is <c>UAM_TRACE_FILE</c> when set, otherwise
/// <c>~/uam-trace.log</c>.
/// </summary>
public static class UamTrace
{
    /// <summary>Set this variable to turn the sink on.</summary>
    public const string EnableVariable = "UAM_TRACE";

    /// <summary>Overrides the log file location.</summary>
    public const string FileVariable = "UAM_TRACE_FILE";

    public const string DefaultFileName = "uam-trace.log";

    private static readonly object Gate = new();
    private static TraceListener? _listener;
    private static bool _listenerFailed;

    /// <summary>True when the environment asks for trace output.</summary>
    public static bool IsEnabled => IsEnabledValue(
        Environment.GetEnvironmentVariable(EnableVariable));

    /// <summary>
    /// The file the sink appends to. It is resolved on each call so a test or a
    /// session can point it elsewhere without restarting the process.
    /// </summary>
    public static string ResolvePath()
    {
        var configured = Environment.GetEnvironmentVariable(FileVariable);

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);

        return Path.Combine(
            string.IsNullOrEmpty(home) ? "." : home,
            DefaultFileName);
    }

    /// <summary>
    /// Appends one line to the trace file when the sink is enabled. A failure
    /// to open or write the file never propagates: diagnostics must not change
    /// a session.
    /// </summary>
    public static void Write(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (!AttachListener())
        {
            return;
        }

        try
        {
            Trace.WriteLine(message);
            Trace.Flush();
        }
        catch (Exception exception)
            when (exception is IOException
                      or UnauthorizedAccessException
                      or ObjectDisposedException)
        {
            // A diagnostic sink is never allowed to break the session.
        }
    }

    /// <summary>
    /// Detaches the listener and closes its file. The sink reattaches on the
    /// next write while the environment still enables it.
    /// </summary>
    public static void DetachListener()
    {
        lock (Gate)
        {
            if (_listener is null)
            {
                return;
            }

            Trace.Listeners.Remove(_listener);

            try
            {
                _listener.Flush();
                _listener.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already closed.
            }

            _listener = null;
        }
    }

    /// <summary>True unless the value is empty, "0", "false" or "off".</summary>
    internal static bool IsEnabledValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();

        return !string.Equals(trimmed, "0", StringComparison.Ordinal)
            && !string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase);
    }

    private static bool AttachListener()
    {
        if (!IsEnabled)
        {
            return false;
        }

        lock (Gate)
        {
            if (_listener is not null)
            {
                return true;
            }

            if (_listenerFailed)
            {
                return false;
            }

            try
            {
                var path = ResolvePath();
                var directory = Path.GetDirectoryName(path);

                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var writer = new StreamWriter(
                    new FileStream(
                        path,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true
                };

                _listener = new TimestampedTraceListener(writer);
                Trace.Listeners.Add(_listener);

                return true;
            }
            catch (Exception exception)
                when (exception is IOException
                          or UnauthorizedAccessException
                          or NotSupportedException
                          or ArgumentException)
            {
                _listenerFailed = true;
                return false;
            }
        }
    }

    /// <summary>Prefixes every line with a UTC timestamp.</summary>
    private sealed class TimestampedTraceListener(TextWriter writer) : TraceListener
    {
        public override void Write(string? message)
        {
            WriteLine(message);
        }

        public override void WriteLine(string? message)
        {
            writer.Write(DateTime.UtcNow.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                CultureInfo.InvariantCulture));
            writer.Write(' ');
            writer.WriteLine(message);
        }

        // The base listener does not close the writer it was given, so the file
        // stays open and a later delete fails on Windows.
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                writer.Flush();
                writer.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
