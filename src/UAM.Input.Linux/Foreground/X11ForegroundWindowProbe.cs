using System.Runtime.InteropServices;

namespace UAM.Input.Linux;

/// <summary>
/// Reads the front window on X11 through libX11: <c>_NET_ACTIVE_WINDOW</c> on
/// the root window, then <c>WM_CLASS</c> and <c>_NET_WM_PID</c>. Xorg and an
/// XWayland application answer here too, so a Flatpak game that runs on
/// XWayland is matched.
/// </summary>
internal sealed class X11ForegroundWindowProbe : IForegroundWindowProbe
{
    private const int Success = 0;
    private const uint AnyPropertyType = 0;
    private const uint XaCardinal = 6;

    private nint _display;

    private nint _activeWindowAtom;

    private bool _disposed;

    private X11ForegroundWindowProbe(nint display, nint activeWindowAtom)
    {
        _display = display;
        _activeWindowAtom = activeWindowAtom;
    }

    public string Description => "X11 (_NET_ACTIVE_WINDOW)";

    public bool IsAvailable => _display != 0;

    /// <summary>Opens the display once; null when X11 is not reachable.</summary>
    public static X11ForegroundWindowProbe? TryCreate(out string detail)
    {
        nint display;

        try
        {
            display = XOpenDisplay(0);
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException)
        {
            // A headless host or a minimal container can lack libX11 entirely.
            // That is an unavailable probe, not a crash in the app.
            detail =
                "libX11 is not installed, so the front window cannot be read.";
            return null;
        }

        if (display == 0)
        {
            detail = "X11 is not reachable, so the front window cannot be read.";
            return null;
        }

        nint atom;

        try
        {
            atom = XInternAtom(display, "_NET_ACTIVE_WINDOW", true);
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException)
        {
            XCloseDisplay(display);
            detail =
                "libX11 is not usable, so the front window cannot be read.";
            return null;
        }

        if (atom == 0)
        {
            XCloseDisplay(display);
            detail =
                "The X11 window manager does not publish _NET_ACTIVE_WINDOW.";
            return null;
        }

        detail = "X11 (_NET_ACTIVE_WINDOW).";
        return new X11ForegroundWindowProbe(display, atom);
    }

    public ForegroundApplication? Current()
    {
        if (_display == 0)
        {
            return null;
        }

        try
        {
            var window = ActiveWindow();

            if (window == 0)
            {
                return null;
            }

            var processId = ReadProcessId(window);
            var processName = processId is { } id
                ? ProcessNameReader.Read(id)
                : null;

            return new ForegroundApplication
            {
                AppId = ReadClass(window),
                ProcessName = processName,
                ProcessId = processId
            };
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_display != 0)
        {
            XCloseDisplay(_display);
            _display = 0;
        }
    }

    private nint ActiveWindow()
    {
        var root = XDefaultRootWindow(_display);
        nint property = 0;
        nint actualType = 0;
        var status = XGetWindowProperty(
            _display,
            root,
            _activeWindowAtom,
            0,
            1,
            false,
            AnyPropertyType,
            ref actualType,
            out var format,
            out var itemCount,
            out _,
            ref property);

        if (status != Success || property == 0)
        {
            return 0;
        }

        try
        {
            if (format != 32 || itemCount < 1)
            {
                return 0;
            }

            // Xlib stores 32-bit properties in an array of long, so reading a
            // pointer-sized value gives the window id on 32- and 64-bit hosts.
            return Marshal.ReadIntPtr(property);
        }
        finally
        {
            XFree(property);
        }
    }

    private string? ReadClass(nint window)
    {
        XClassHint hint;
        var status = XGetClassHint(_display, window, out hint);

        if (status == 0)
        {
            return null;
        }

        try
        {
            // The class is the second field; res_name is the instance name.
            var value = hint.ResClass != 0
                ? Marshal.PtrToStringAnsi(hint.ResClass)
                : hint.ResName != 0
                    ? Marshal.PtrToStringAnsi(hint.ResName)
                    : null;

            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        finally
        {
            if (hint.ResName != 0)
            {
                XFree(hint.ResName);
            }

            if (hint.ResClass != 0)
            {
                XFree(hint.ResClass);
            }
        }
    }

    private int? ReadProcessId(nint window)
    {
        var atom = XInternAtom(_display, "_NET_WM_PID", true);

        if (atom == 0)
        {
            return null;
        }

        nint property = 0;
        nint actualType = 0;
        var status = XGetWindowProperty(
            _display,
            window,
            atom,
            0,
            1,
            false,
            XaCardinal,
            ref actualType,
            out var format,
            out var itemCount,
            out _,
            ref property);

        if (status != Success || property == 0)
        {
            return null;
        }

        try
        {
            if (format != 32 || itemCount < 1)
            {
                return null;
            }

            var value = (int)Marshal.ReadIntPtr(property);
            return value > 0 ? value : null;
        }
        finally
        {
            XFree(property);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XClassHint
    {
        public nint ResName;

        public nint ResClass;
    }

    [DllImport("libX11", EntryPoint = "XOpenDisplay", SetLastError = false)]
    private static extern nint XOpenDisplay(nint displayName);

    [DllImport("libX11", EntryPoint = "XCloseDisplay", SetLastError = false)]
    private static extern int XCloseDisplay(nint display);

    [DllImport("libX11", EntryPoint = "XDefaultRootWindow", SetLastError = false)]
    private static extern nint XDefaultRootWindow(nint display);

    [DllImport("libX11", EntryPoint = "XInternAtom", SetLastError = false)]
    private static extern nint XInternAtom(
        nint display,
        string atomName,
        bool onlyIfExists);

    [DllImport("libX11", EntryPoint = "XGetWindowProperty", SetLastError = false)]
    private static extern int XGetWindowProperty(
        nint display,
        nint window,
        nint property,
        nint longOffset,
        nint longLength,
        bool deleteProperty,
        nuint requiredType,
        ref nint actualType,
        out int actualFormat,
        out nuint itemCount,
        out nuint bytesAfter,
        ref nint data);

    [DllImport("libX11", EntryPoint = "XGetClassHint", SetLastError = false)]
    private static extern int XGetClassHint(
        nint display,
        nint window,
        out XClassHint hint);

    [DllImport("libX11", EntryPoint = "XFree", SetLastError = false)]
    private static extern int XFree(nint data);
}

/// <summary>Turns a process id into the name the user would type.</summary>
internal static class ProcessNameReader
{
    public static string? Read(int processId)
    {
        try
        {
            var arguments = File.ReadAllBytes($"/proc/{processId}/cmdline");
            var end = Array.IndexOf(arguments, (byte)0);

            if (end <= 0)
            {
                end = arguments.Length;
            }

            if (end == 0)
            {
                return null;
            }

            var command = System.Text.Encoding.UTF8.GetString(arguments, 0, end);
            var name = Path.GetFileName(command);

            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException)
        {
            return null;
        }
    }
}
