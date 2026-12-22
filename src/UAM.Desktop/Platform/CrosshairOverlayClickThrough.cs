using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace UAM.Desktop.Platform;

/// <summary>
/// Makes the crosshair overlay window click-through on Windows and X11 Linux.
/// If a host cannot be made click-through, the caller must not keep the window
/// open: a transparent window that captures every click would block the desktop.
/// </summary>
internal static class CrosshairOverlayClickThrough
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExLayered = 0x00080000;
    private const long WsExNoActivate = 0x08000000;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private const int ShapeInput = 2;
    private const int ShapeSet = 0;
    private const int Unsorted = 0;

    public static bool TryEnable(Window window, out string? reason)
    {
        var handle = window.TryGetPlatformHandle();

        if (handle is null || handle.Handle == 0)
        {
            reason = "The overlay window has no platform handle yet.";
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            if (string.Equals(handle.HandleDescriptor, "HWND", StringComparison.OrdinalIgnoreCase))
            {
                return TryEnableWindows(handle.Handle, out reason);
            }

            reason = "The overlay needs a Windows window handle.";
            return false;
        }

        if (OperatingSystem.IsLinux())
        {
            if (!string.Equals(handle.HandleDescriptor, "XID", StringComparison.OrdinalIgnoreCase))
            {
                reason = "The crosshair overlay on Linux needs an X11 window (X11 or XWayland). " +
                         "A native Wayland window cannot be made click-through by UAM.";
                return false;
            }

            return TryEnableX11(handle.Handle, out reason);
        }

        reason = "The crosshair overlay is implemented for Windows and X11 Linux only in this build.";
        return false;
    }

    private static bool TryEnableWindows(nint hwnd, out string? reason)
    {
        try
        {
            Marshal.SetLastPInvokeError(0);
            var style = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
            var updated = style |
                          WsExLayered |
                          WsExTransparent |
                          WsExToolWindow |
                          WsExNoActivate;

            Marshal.SetLastPInvokeError(0);
            var previous = SetWindowLongPtrW(hwnd, GwlExStyle, new nint(updated));

            if (previous == 0 && Marshal.GetLastPInvokeError() != 0)
            {
                reason = "Windows rejected the click-through style for the overlay window.";
                return false;
            }

            SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);

            reason = null;
            return true;
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or DllNotFoundException
                      or MarshalDirectiveException)
        {
            reason = $"The Windows click-through call is unavailable: {exception.Message}";
            return false;
        }
    }

    private static bool TryEnableX11(nint xid, out string? reason)
    {
        nint x11 = 0;
        nint xext = 0;
        nint display = 0;
        XCloseDisplayDelegate? closeDisplay = null;

        try
        {
            if (!NativeLibrary.TryLoad("libX11.so.6", out x11))
            {
                reason = "libX11.so.6 is not available, so the overlay cannot be made click-through.";
                return false;
            }

            var openDisplay = GetExport<XOpenDisplayDelegate>(x11, "XOpenDisplay");
            closeDisplay = GetExport<XCloseDisplayDelegate>(x11, "XCloseDisplay");
            var sync = GetExport<XSyncDelegate>(x11, "XSync");
            var setErrorHandler = GetExport<XSetErrorHandlerDelegate>(
                x11,
                "XSetErrorHandler");

            display = openDisplay(null);

            if (display == 0)
            {
                reason = "The X11 display could not be opened, so the overlay cannot be made click-through.";
                return false;
            }

            if (!NativeLibrary.TryLoad("libXext.so.6", out xext))
            {
                reason = "libXext.so.6 is not available, so the overlay cannot be made click-through.";
                return false;
            }

            var query = GetExport<XShapeQueryExtensionDelegate>(xext, "XShapeQueryExtension");
            var combine = GetExport<XShapeCombineRectanglesDelegate>(
                xext,
                "XShapeCombineRectangles");

            if (query(display, out _, out _) == 0)
            {
                reason = "The X11 server has no SHAPE extension, so the overlay cannot be made click-through.";
                return false;
            }

            // An empty input shape sends every pointer event to the window below.
            // X11 reports shape errors asynchronously, so install a temporary
            // handler and sync to find out whether the request was accepted
            // instead of assuming success. Xlib errors would otherwise reach
            // the default handler, which exits the process.
            var errors = 0;
            XErrorHandlerDelegate handler = (_, _) =>
            {
                Interlocked.Increment(ref errors);
                return 0;
            };

            var previousHandler = setErrorHandler(
                Marshal.GetFunctionPointerForDelegate(handler));

            try
            {
                combine(
                    display,
                    (nuint)xid,
                    ShapeInput,
                    0,
                    0,
                    0,
                    0,
                    ShapeSet,
                    Unsorted);
                sync(display, 0);
            }
            finally
            {
                setErrorHandler(previousHandler);
                GC.KeepAlive(handler);
            }

            if (Volatile.Read(ref errors) > 0)
            {
                reason = "The X11 server rejected the click-through input shape for the overlay.";
                return false;
            }

            reason = null;
            return true;
        }
        catch (Exception exception)
            when (exception is EntryPointNotFoundException
                      or DllNotFoundException
                      or MarshalDirectiveException
                      or BadImageFormatException)
        {
            reason = $"The X11 click-through call failed: {exception.Message}";
            return false;
        }
        finally
        {
            if (display != 0 && closeDisplay is not null)
            {
                closeDisplay(display);
            }

            if (xext != 0)
            {
                NativeLibrary.Free(xext);
            }

            if (x11 != 0)
            {
                NativeLibrary.Free(x11);
            }
        }
    }

    private static T GetExport<T>(nint library, string name)
        where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(
            NativeLibrary.GetExport(library, name));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XOpenDisplayDelegate(string? name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XCloseDisplayDelegate(nint display);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint XSetErrorHandlerDelegate(nint handler);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XErrorHandlerDelegate(nint display, nint errorEvent);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XSyncDelegate(nint display, int discard);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XShapeQueryExtensionDelegate(
        nint display,
        out int eventBase,
        out int errorBase);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void XShapeCombineRectanglesDelegate(
        nint display,
        nuint dest,
        int destKind,
        int xOff,
        int yOff,
        nint rects,
        int nRects,
        int op,
        int ordering);
}
