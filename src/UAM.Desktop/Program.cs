using Avalonia;
using System;
using UAM.Desktop.Shared.Diagnostics;

namespace UAM.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // A second copy would fight over the database file, the imports folder
        // and the global hotkey. It signals the first copy and exits.
        using var instance = SingleInstanceGuard.Acquire();

        if (instance is null)
        {
            return;
        }

        // A crash before the window exists must still leave a report, so the
        // handlers are attached before Avalonia starts.
        CrashReporter.Install();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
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
