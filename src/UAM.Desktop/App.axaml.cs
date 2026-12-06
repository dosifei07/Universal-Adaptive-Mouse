using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using UAM.Desktop.Shared.Diagnostics;
using UAM.Desktop.Theming;
using UAM.Desktop.Views;

namespace UAM.Desktop;

public partial class App : Avalonia.Application
{
    private DesktopComposition? _composition;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The palette must be in place before the first window is built so
            // the shell never flashes the design-time default colours.
            ThemeService.Instance.Apply(ThemeService.Instance.Current);

            _composition = AppComposition.Create();

            desktop.MainWindow = new MainWindow
            {
                DataContext = _composition.Main,
            };

            // A crash writes its report but cannot open a window, so the notice
            // waits for the shell: the window needs a realised owner to size
            // and centre against.
            desktop.MainWindow.Opened += (_, _) =>
                ShowPendingCrashReport(desktop.MainWindow);

            // The watcher imports documents dropped into the imports folder.
            // Re-scans are idempotent, so pick up existing files on startup.
            _composition.Watcher?.Start();

            // NavigateAsync reports failures through the view model, so this
            // fire-and-forget call cannot fault unobserved.
            _ = _composition.Main.InitializeAsync();

            desktop.Exit += (_, _) =>
            {
                _ = _composition?.DisposeAsync();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Opens the previous run's crash report path, because a crash writes its
    /// report but cannot open a window. The show is guarded: the diagnostic must
    /// never be the reason the app fails to start, and a failure leaves the
    /// notice for the next launch.
    /// </summary>
    private static void ShowPendingCrashReport(Window owner)
    {
        if (CrashReporter.PendingReportPath() is not { } path)
        {
            return;
        }

        try
        {
            var window = new CrashReportWindow(path);

            window.Closed += (_, _) => CrashReporter.DismissPendingReport();
            window.Show(owner);
        }
        catch (Exception exception)
        {
            UamTrace.Write(
                $"Could not show the previous crash report: {exception.Message}");
        }
    }
}
