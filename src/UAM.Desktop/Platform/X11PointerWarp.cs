using System.Runtime.InteropServices;

namespace UAM.Desktop.Platform;

/// <summary>
/// Minimal X11 pointer warp used to keep the hidden OS pointer inside the Lab
/// canvas. Avalonia exposes pointer capture but not an OS-level warp, so this
/// wraps libX11 directly. It is deliberately optional: if the session is
/// Wayland or libX11 is unavailable, creation fails and the caller warns and
/// tags the session instead of pretending the pointer is confined.
/// </summary>
internal sealed class X11PointerWarp : IDisposable
{
    private readonly nint _library;
    private readonly nint _display;
    private readonly nint _root;
    private readonly XCloseDisplayDelegate _closeDisplay;
    private readonly XFlushDelegate _flush;
    private readonly XWarpPointerDelegate _warp;

    private X11PointerWarp(
        nint library,
        nint display,
        nint root,
        XCloseDisplayDelegate closeDisplay,
        XFlushDelegate flush,
        XWarpPointerDelegate warp)
    {
        _library = library;
        _display = display;
        _root = root;
        _closeDisplay = closeDisplay;
        _flush = flush;
        _warp = warp;
        Detail = "X11 pointer capture and recentre.";
    }

    public string Detail { get; }

    /// <summary>
    /// Creates a warp for the current X11 display, or returns null with a
    /// human-readable reason when confinement is not available.
    /// </summary>
    public static X11PointerWarp? TryCreate(out string detail)
    {
        if (!OperatingSystem.IsLinux())
        {
            detail = "Pointer confinement is implemented for X11 on Linux only.";
            return null;
        }

        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");

        if (string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase))
        {
            detail = "Wayland does not expose the X11 pointer warp used for " +
                     "Lab confinement.";
            return null;
        }

        if (!NativeLibrary.TryLoad("libX11.so.6", out var library))
        {
            detail = "libX11.so.6 is not available, so the Lab cannot confine " +
                     "the OS pointer.";
            return null;
        }

        try
        {
            // Xlib is not thread-safe unless this is called before any other
            // Xlib function. Today the display is opened and used on one
            // thread, but making the library safe keeps the control robust if
            // the warp ever moves to a worker thread.
            if (NativeLibrary.TryGetExport(
                    library,
                    "XInitThreads",
                    out var initThreadsPointer))
            {
                var initThreads =
                    Marshal.GetDelegateForFunctionPointer<XInitThreadsDelegate>(
                        initThreadsPointer);
                initThreads();
            }

            var openDisplay = GetExport<XOpenDisplayDelegate>(
                library,
                "XOpenDisplay");
            var defaultRootWindow = GetExport<XDefaultRootWindowDelegate>(
                library,
                "XDefaultRootWindow");
            var closeDisplay = GetExport<XCloseDisplayDelegate>(
                library,
                "XCloseDisplay");
            var flush = GetExport<XFlushDelegate>(library, "XFlush");
            var warp = GetExport<XWarpPointerDelegate>(
                library,
                "XWarpPointer");

            var display = openDisplay(null);

            if (display == 0)
            {
                NativeLibrary.Free(library);
                detail = "The X11 display could not be opened, so the Lab " +
                         "cannot confine the OS pointer.";
                return null;
            }

            var root = defaultRootWindow(display);

            if (root == 0)
            {
                closeDisplay(display);
                NativeLibrary.Free(library);
                detail = "The X11 root window is unavailable, so the Lab " +
                         "cannot confine the OS pointer.";
                return null;
            }

            detail = string.Empty;

            return new X11PointerWarp(
                library,
                display,
                root,
                closeDisplay,
                flush,
                warp);
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or MarshalDirectiveException
                      or DllNotFoundException)
        {
            NativeLibrary.Free(library);
            detail = $"The X11 pointer warp is unavailable: {exception.Message}";
            return null;
        }
    }

    /// <summary>Moves the hidden OS pointer to a screen position.</summary>
    public bool TryWarp(int screenX, int screenY, out string? error)
    {
        try
        {
            var result = _warp(
                _display,
                0,
                _root,
                0,
                0,
                0,
                0,
                screenX,
                screenY);

            _flush(_display);

            if (result == 0)
            {
                error = "X11 rejected the pointer warp.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or MarshalDirectiveException)
        {
            error = $"The X11 pointer warp failed: {exception.Message}";
            return false;
        }
    }

    public void Dispose()
    {
        if (_display != 0)
        {
            _closeDisplay(_display);
        }

        NativeLibrary.Free(_library);
    }

    private static T GetExport<T>(nint library, string name)
        where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(
            NativeLibrary.GetExport(library, name));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XInitThreadsDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XOpenDisplayDelegate(string? name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XDefaultRootWindowDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XCloseDisplayDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XFlushDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XWarpPointerDelegate(
        nint display,
        nint sourceWindow,
        nint destinationWindow,
        int sourceX,
        int sourceY,
        uint sourceWidth,
        uint sourceHeight,
        int destinationX,
        int destinationY);
}
