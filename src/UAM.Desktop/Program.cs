using Avalonia;
using System;
using System.Linq;
using UAM.Desktop.Shared.Diagnostics;

namespace UAM.Desktop;

sealed class Program
{
    internal static bool SelfTestMode { get; private set; }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        SelfTestMode = args.Any(
            x => string.Equals(x, "--self-test", StringComparison.OrdinalIgnoreCase));

        if (!SelfTestMode)
        {
            // A second copy would fight over the database file, the imports folder
            // and the global hotkey. It signals the first copy and exits.
            using var instance = SingleInstanceGuard.Acquire();

            if (instance is null)
            {
                return 0;
            }

            // A crash before the window exists must still leave a report, so the
            // handlers are attached before Avalonia starts.
            CrashReporter.Install();
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception exception) when (SelfTestMode)
        {
            Console.Error.WriteLine("UAM self-test failed to start: " + exception);
            return 1;
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
