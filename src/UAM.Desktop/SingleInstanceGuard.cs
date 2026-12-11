using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace UAM.Desktop;

/// <summary>
/// Keeps one UAM.Desktop process per user session. A second copy signals the
/// first copy to come to the front and exits, so two copies never fight over
/// the SQLite file, the imports folder or the global hotkey.
///
/// The lock is a named mutex. The activation signal is a small file in the
/// user's temporary folder rather than a named event: .NET named events are
/// Windows-only, while named mutexes and files work on every desktop host.
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = "UAM.Desktop.SingleInstance.v1";

    private readonly Mutex _mutex;
    private readonly object _gate = new();

    private Action? _handler;
    private bool _activationPending;
    private volatile bool _stopping;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex)
    {
        _mutex = mutex;
    }

    /// <summary>The running guard, or null before the first instance starts.</summary>
    public static SingleInstanceGuard? Current { get; private set; }

    private static string ActivationPath
    {
        get
        {
            var user = Environment.UserName;
            var safeUser = string.IsNullOrWhiteSpace(user)
                ? "user"
                : string.Concat(user.Split(
                    Path.GetInvalidFileNameChars(),
                    StringSplitOptions.RemoveEmptyEntries));

            return Path.Combine(
                Path.GetTempPath(),
                $"UAM.Desktop.Activate.{safeUser}.v1");
        }
    }

    /// <summary>
    /// Takes the single-instance lock. Returns null when another copy already
    /// runs; in that case the other copy is asked to show its window.
    /// </summary>
    public static SingleInstanceGuard? Acquire()
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName);

        bool owned;

        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous copy ended without releasing the lock. The lock is
            // now ours, which is the safe outcome.
            owned = true;
        }

        if (!owned)
        {
            mutex.Dispose();
            SignalFirstInstance();
            return null;
        }

        // A marker left by a crashed copy must not activate this new window.
        TryDeleteActivationFile();

        var guard = new SingleInstanceGuard(mutex);

        Current = guard;
        _ = Task.Run(guard.ListenAsync);

        return guard;
    }

    /// <summary>
    /// Registers the callback that brings the window forward. A signal that
    /// arrived before this call is delivered at once.
    /// </summary>
    public void SetActivationHandler(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        bool raise;

        lock (_gate)
        {
            _handler = handler;
            raise = _activationPending;
            _activationPending = false;
        }

        if (raise)
        {
            handler();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Current = null;
        _stopping = true;

        TryDeleteActivationFile();

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // This process did not own the lock; nothing to release.
        }

        _mutex.Dispose();
    }

    private static void SignalFirstInstance()
    {
        // The first copy creates its listener just after it takes the lock, so
        // a fast second start can arrive before the loop is ready. The marker
        // file does not depend on that ordering: it remains until it is read.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.WriteAllText(
                    ActivationPath,
                    DateTime.UtcNow.Ticks.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
                return;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private async Task ListenAsync()
    {
        while (!_stopping)
        {
            var signalled = false;

            try
            {
                if (File.Exists(ActivationPath))
                {
                    signalled = true;
                    File.Delete(ActivationPath);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // A concurrent read or a transient file error is retried on
                // the next pass; it must not stop the listener.
            }

            if (signalled)
            {
                Action? handler;

                lock (_gate)
                {
                    handler = _handler;

                    if (handler is null)
                    {
                        _activationPending = true;
                    }
                }

                handler?.Invoke();
            }

            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    private static void TryDeleteActivationFile()
    {
        try
        {
            File.Delete(ActivationPath);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Nothing to clean up, or another process owns the file.
        }
    }
}
