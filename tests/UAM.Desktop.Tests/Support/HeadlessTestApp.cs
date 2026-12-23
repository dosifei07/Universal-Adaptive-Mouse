using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;

[assembly: AvaloniaTestApplication(typeof(UAM.Desktop.Tests.HeadlessTestApp))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace UAM.Desktop.Tests;

/// <summary>
/// Boots the real application resources and styles on Avalonia's headless
/// platform. The XUnit integration runs each <c>[AvaloniaFact]</c> on the
/// platform's own dispatch loop. The Application is shared per assembly so the
/// platform is initialised once, and no test touches the real user data
/// folder. Any test that constructs an Avalonia control or window must use
/// <c>[AvaloniaFact]</c>; constructing one on an ordinary xunit worker thread
/// can claim <c>Dispatcher.UIThread</c> before the headless platform starts.
/// </summary>
public static class HeadlessTestApp
{
    // Skia gives the headless platform a real renderer, so bitmap export and
    // pixel checks exercise the same drawing code the desktop app uses.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<UAM.Desktop.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });

    /// <summary>
    /// Waits for a task while pumping the Avalonia dispatcher, so continuations
    /// that post back to the UI thread run on it. Keeping the test method
    /// synchronous avoids handing control to xunit's async context, which can
    /// resume on another thread and trip UI thread checks.
    /// </summary>
    public static void Wait(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();

            task.ContinueWith(
                _ => Dispatcher.UIThread.Post(() => frame.Continue = false),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            Dispatcher.UIThread.PushFrame(frame);
        }

        task.GetAwaiter().GetResult();
    }

    public static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.GetAwaiter().GetResult();
    }
}
