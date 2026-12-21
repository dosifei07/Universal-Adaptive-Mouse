using System.Runtime.InteropServices;

namespace UAM.Input.Windows;

/// <summary>
/// A low-level mouse hook (<c>WH_MOUSE_LL</c>) on its own thread with a message
/// loop. The callback returns true to suppress the event. The hook is process
/// wide but only installed while a transformation session is running.
/// </summary>
internal sealed class WindowsLowLevelMouseHook : IDisposable
{
    /// <summary>The global keyboard shortcut that restores 1.0x.</summary>
    public const string PanicHotkeyText = "Ctrl+Shift+X";

    private readonly Func<int, int, bool, bool> _onMove;
    private readonly Action? _onPanic;
    private readonly Action<bool>? _onLeftButton;
    private readonly NativeMethods.LowLevelMouseProc _callback;
    private readonly TaskCompletionSource<Exception?> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Thread? _thread;
    private nint _hook;
    private uint _threadId;
    private volatile bool _panicHotkeyRegistered;
    private bool _disposed;

    /// <param name="onMove">
    /// Called with the event's screen coordinates and whether the event was
    /// injected. Returns true to swallow the event.
    /// </param>
    /// <param name="onPanic">
    /// Called on the hook thread when the global panic hotkey is pressed. A
    /// hook that cannot register the hotkey stays usable; the caller offers a
    /// button as well.
    /// </param>
    public WindowsLowLevelMouseHook(
        Func<int, int, bool, bool> onMove,
        Action? onPanic = null,
        Action<bool>? onLeftButton = null)
    {
        _onMove = onMove ?? throw new ArgumentNullException(nameof(onMove));
        _onPanic = onPanic;
        _onLeftButton = onLeftButton;

        // Held in a field so the delegate cannot be collected while Windows
        // still calls it.
        _callback = Callback;
    }

    /// <summary>True when the global panic hotkey was accepted by Windows.</summary>
    public bool PanicHotkeyRegistered => _panicHotkeyRegistered;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WindowsLowLevelMouseHook));
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "uam-mouse-hook"
        };
        _thread.Start();

        var error = await _ready.Task
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        if (error is not null)
        {
            throw new InputTransformationUnavailableException(
                "The Windows mouse hook could not be installed: " +
                error.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Unhooking is safe from any thread; the message loop then needs a
        // quit message so the hook thread can end.
        if (_hook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = 0;
        }

        if (_panicHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(0, NativeMethods.PanicHotkeyId);
            _panicHotkeyRegistered = false;
        }

        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessageW(
                _threadId,
                NativeMethods.WmQuit,
                0,
                0);
        }

        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    private void Run()
    {
        try
        {
            _threadId = NativeMethods.GetCurrentThreadId();

            // A managed hook needs a module handle on some hosts. Try the
            // process module first and fall back to a null handle.
            _hook = NativeMethods.SetWindowsHookExW(
                NativeMethods.WhMouseLl,
                _callback,
                NativeMethods.GetModuleHandleW(null),
                0);

            if (_hook == 0)
            {
                _hook = NativeMethods.SetWindowsHookExW(
                    NativeMethods.WhMouseLl,
                    _callback,
                    0,
                    0);
            }

            if (_hook == 0)
            {
                _ready.TrySetResult(new InvalidOperationException(
                    $"SetWindowsHookEx failed with Win32 error " +
                    $"{Marshal.GetLastWin32Error()}."));
                return;
            }

            // The panic hotkey is registered on this thread so its WM_HOTKEY
            // arrives in the loop below. A refused registration is not fatal:
            // the status readout says so and the UI keeps its button.
            _panicHotkeyRegistered = NativeMethods.RegisterHotKey(
                0,
                NativeMethods.PanicHotkeyId,
                NativeMethods.ModControl |
                NativeMethods.ModShift |
                NativeMethods.ModNoRepeat,
                NativeMethods.VkX);

            _ready.TrySetResult(null);

            // The hook is delivered through this thread's message queue, so
            // the loop must keep pumping until the session ends.
            while (true)
            {
                var result = NativeMethods.GetMessageW(out var message, 0, 0, 0);

                if (result <= 0)
                {
                    break;
                }

                if (message.Message == NativeMethods.WmHotkey)
                {
                    if (message.WParam == NativeMethods.PanicHotkeyId)
                    {
                        _onPanic?.Invoke();
                    }

                    continue;
                }

                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessageW(ref message);
            }
        }
        catch (Exception exception)
        {
            _ready.TrySetResult(exception);
        }
    }

    private nint Callback(int code, nint wParam, nint lParam)
    {
        if (code < 0)
        {
            return NativeMethods.CallNextHookEx(0, code, wParam, lParam);
        }

        try
        {
            if (wParam == NativeMethods.WmMouseMove)
            {
                var data = Marshal.PtrToStructure<NativeMethods.MsllHookStruct>(
                    lParam);
                var injected =
                    (data.Flags &
                     (NativeMethods.LlmhfInjected |
                      NativeMethods.LlmhfLowerIlInjected)) != 0 ||
                    data.ExtraInfo == NativeMethods.TransformationMarker;

                if (_onMove(data.Pt.X, data.Pt.Y, injected))
                {
                    return 1;
                }
            }
            else if (_onLeftButton is not null &&
                     (wParam == NativeMethods.WmLeftButtonDown ||
                      wParam == NativeMethods.WmLeftButtonUp))
            {
                var data = Marshal.PtrToStructure<NativeMethods.MsllHookStruct>(
                    lParam);
                var injected =
                    (data.Flags &
                     (NativeMethods.LlmhfInjected |
                      NativeMethods.LlmhfLowerIlInjected)) != 0 ||
                    data.ExtraInfo == NativeMethods.TransformationMarker;

                // Injected and synthetic buttons are never trigger pulls.
                if (!injected)
                {
                    _onLeftButton(wParam == NativeMethods.WmLeftButtonDown);
                }
            }
        }
        catch
        {
            // An exception must never escape a hook callback: it would be
            // re-raised on the message loop and could wedge input handling.
            // Falling through passes the event on untouched.
        }

        return NativeMethods.CallNextHookEx(0, code, wParam, lParam);
    }
}
