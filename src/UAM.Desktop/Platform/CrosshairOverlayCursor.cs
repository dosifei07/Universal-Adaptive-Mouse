using System.Runtime.InteropServices;

namespace UAM.Desktop.Platform;

/// <summary>
/// Reads the OS pointer position for the overlay's follow-cursor mode. It
/// only queries the pointer: it never moves it, captures it or changes input.
/// Windows uses <c>GetCursorPos</c>; X11 uses <c>XQueryPointer</c> on the root
/// window. A native Wayland session has no portable pointer query, so
/// creation fails with a plain reason and the overlay stays centred.
/// </summary>
internal sealed class CrosshairOverlayCursor : IDisposable
{
    private nint _x11;
    private nint _display;
    private nint _root;
    private readonly XQueryPointerDelegate? _queryPointer;
    private readonly XCloseDisplayDelegate? _closeDisplay;

    private CrosshairOverlayCursor(
        nint x11,
        nint display,
        nint root,
        XQueryPointerDelegate? queryPointer,
        XCloseDisplayDelegate? closeDisplay)
    {
        _x11 = x11;
        _display = display;
        _root = root;
        _queryPointer = queryPointer;
        _closeDisplay = closeDisplay;
    }

    public static bool TryCreate(out CrosshairOverlayCursor? cursor, out string detail)
    {
        cursor = null;

        if (OperatingSystem.IsWindows())
        {
            cursor = new CrosshairOverlayCursor(0, 0, 0, null, null);
            detail = string.Empty;
            return true;
        }

        if (!OperatingSystem.IsLinux())
        {
            detail =
                "Following the pointer is implemented for Windows and X11 " +
                "Linux only; the crosshair stays centred.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            detail =
                "Following the pointer needs an X11 display. A native Wayland " +
                "session does not offer a portable pointer query, so the " +
                "crosshair stays centred.";
            return false;
        }

        nint library = 0;
        nint display = 0;
        nint root = 0;
        XCloseDisplayDelegate? closeDisplay = null;

        try
        {
            if (!NativeLibrary.TryLoad("libX11.so.6", out library))
            {
                detail =
                    "libX11.so.6 is not available, so the pointer position " +
                    "cannot be read; the crosshair stays centred.";
                return false;
            }

            var openDisplay = GetExport<XOpenDisplayDelegate>(
                library,
                "XOpenDisplay");
            var defaultRoot = GetExport<XDefaultRootWindowDelegate>(
                library,
                "XDefaultRootWindow");
            closeDisplay = GetExport<XCloseDisplayDelegate>(
                library,
                "XCloseDisplay");
            var queryPointer = GetExport<XQueryPointerDelegate>(
                library,
                "XQueryPointer");

            display = openDisplay(null);

            if (display == 0)
            {
                detail =
                    "The X11 display could not be opened, so the pointer " +
                    "position cannot be read; the crosshair stays centred.";
                NativeLibrary.Free(library);
                return false;
            }

            root = defaultRoot(display);

            if (root == 0)
            {
                detail =
                    "The X11 root window is unavailable, so the pointer " +
                    "position cannot be read; the crosshair stays centred.";
                closeDisplay(display);
                NativeLibrary.Free(library);
                return false;
            }

            cursor = new CrosshairOverlayCursor(
                library,
                display,
                root,
                queryPointer,
                closeDisplay);
            detail = string.Empty;
            return true;
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or DllNotFoundException
                      or MarshalDirectiveException
                      or BadImageFormatException)
        {
            if (display != 0)
            {
                closeDisplay?.Invoke(display);
            }

            if (library != 0)
            {
                NativeLibrary.Free(library);
            }

            detail =
                $"The pointer position could not be read: {exception.Message}. " +
                "The crosshair stays centred.";
            return false;
        }
    }

    /// <summary>
    /// Reads the pointer position in physical screen pixels. Returns false on
    /// a host or moment where no position is available; callers then draw
    /// nothing until the next successful read.
    /// </summary>
    public bool TryGetPosition(out int screenX, out int screenY)
    {
        screenX = 0;
        screenY = 0;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!GetCursorPos(out var point))
                {
                    return false;
                }

                screenX = point.X;
                screenY = point.Y;
                return true;
            }

            if (OperatingSystem.IsLinux() && _display != 0 && _queryPointer is not null)
            {
                return _queryPointer(
                    _display,
                    _root,
                    out _,
                    out _,
                    out screenX,
                    out screenY,
                    out _,
                    out _,
                    out _);
            }
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or DllNotFoundException
                      or MarshalDirectiveException)
        {
            return false;
        }

        return false;
    }

    public void Dispose()
    {
        var display = _display;
        var library = _x11;

        _display = 0;
        _x11 = 0;
        _root = 0;

        if (display != 0)
        {
            _closeDisplay?.Invoke(display);
        }

        if (library != 0)
        {
            NativeLibrary.Free(library);
        }
    }

    private static T GetExport<T>(nint library, string name)
        where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(
            NativeLibrary.GetExport(library, name));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XOpenDisplayDelegate(string? name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XDefaultRootWindowDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XCloseDisplayDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool XQueryPointerDelegate(
        nint display,
        nint window,
        out nint rootReturn,
        out nint childReturn,
        out int rootX,
        out int rootY,
        out int windowX,
        out int windowY,
        out uint maskReturn);
}
