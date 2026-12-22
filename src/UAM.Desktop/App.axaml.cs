using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using UAM.Desktop.Shared.Diagnostics;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop;

public partial class App : Avalonia.Application
{
    private DesktopComposition? _composition;
    private MainWindow? _mainWindow;
    private TutorialPreferences? _tutorialPreferences;
    private TutorialWindow? _tutorialWindow;
    private TrayIcon? _tray;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private bool _quitRequested;
    private UAM.Application.UamApplicationOptions? _selfTestOptions;
    private string? _selfTestDirectory;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.SelfTestMode)
            {
                StartSelfTest(desktop);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // A fresh install uses the per-user data folder; an existing
            // working-directory install is kept where it is. Resolve once so
            // themes, the tutorial flag and the database all sit together.
            var dataOptions = UAM.Application.UamDataPaths.ForCurrentUser();

            // The palette must be in place before the first window is built so
            // the shell never flashes the design-time default colours. Saved
            // custom palettes load from beside the local database.
            ThemeService.Instance.Initialize(dataOptions.DatabasePath);
            ThemeService.Instance.Apply(ThemeService.Instance.Current);

            _desktop = desktop;
            _tutorialPreferences = TutorialPreferences.ForDatabase(
                dataOptions.DatabasePath);
            _composition = AppComposition.Create(
                PrepareLocalData(dataOptions));
            _mainWindow = new MainWindow
            {
                DataContext = _composition.Main,
            };

            desktop.MainWindow = _mainWindow;

            // A crash writes its report but cannot open a window, so the notice
            // waits for the shell: the window needs a realised owner to size
            // and centre against.
            _mainWindow.Opened += (_, _) =>
            {
                ShowPendingCrashReport(_mainWindow);

                if (_tutorialPreferences is { HasSeenTutorial: false })
                {
                    // Let the shell and the first page finish painting before
                    // the modal tour takes over.
                    Dispatcher.UIThread.Post(
                        ShowTutorial,
                        DispatcherPriority.Background);
                }
            };

            // Closing or minimizing hides the window only when the user asked
            // for it or a transformation is running. Both need a tray icon:
            // without one the window would be out of reach.
            _mainWindow.Closing += OnMainWindowClosing;
            _mainWindow.PropertyChanged += OnMainWindowPropertyChanged;

            SetupTray(desktop);

            if (Settings is { } settings)
            {
                settings.IsTrayAvailable = _tray is not null;
                settings.QuitRequested += (_, _) => _ = QuitAsync();
            }

            // A second start asks this copy to come to the front.
            SingleInstanceGuard.Current?.SetActivationHandler(
                () => Dispatcher.UIThread.Post(ShowMainWindow));

            // The watcher imports documents dropped into the imports folder.
            // Re-scans are idempotent, so pick up existing files on startup.
            _composition.Watcher?.Start();

            // NavigateAsync reports failures through the view model, so this
            // fire-and-forget call cannot fault unobserved.
            _ = _composition.Main.InitializeAsync();

            desktop.Exit += (_, _) =>
            {
                TrayIcon.SetIcons(this, null);
                _tray = null;
                _ = _composition?.DisposeAsync();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Boots the real Avalonia shell against a temporary data folder and runs
    /// the packaged-app health check. The process exits with the check's
    /// result, so the release workflow can run it against a packaged artifact.
    /// </summary>
    private void StartSelfTest(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _desktop = desktop;

        try
        {
            _selfTestDirectory = Path.Combine(
                Path.GetTempPath(),
                "uam-self-test-" + Guid.NewGuid().ToString("N"));
            var dataDirectory = Path.Combine(_selfTestDirectory, "data");
            Directory.CreateDirectory(dataDirectory);

            _selfTestOptions = new UAM.Application.UamApplicationOptions
            {
                DatabasePath = Path.Combine(dataDirectory, "uam.db"),
                ImportFolderPath = Path.Combine(dataDirectory, "imports"),
                WatchImports = false
            };

            ThemeService.Instance.Initialize(_selfTestOptions.DatabasePath);
            ThemeService.Instance.Apply(ThemeService.Instance.Current);

            _composition = AppComposition.Create(_selfTestOptions);
            _mainWindow = new MainWindow
            {
                DataContext = _composition.Main,
            };
            desktop.MainWindow = _mainWindow;

            _mainWindow.Opened += (_, _) => Dispatcher.UIThread.Post(
                () => _ = RunSelfTestAsync(desktop),
                DispatcherPriority.Background);

            _mainWindow.Show();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("UAM self-test failed to start: " + exception);
            SelfTestRunner.DeleteTemporaryDirectory(_selfTestDirectory);
            desktop.Shutdown(1);
        }
    }

    private async Task RunSelfTestAsync(
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        var exitCode = 1;

        try
        {
            await SelfTestRunner.RunAsync(
                _composition!,
                _selfTestOptions!,
                Console.WriteLine);
            Console.WriteLine("UAM self-test passed.");
            exitCode = 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("UAM self-test failed: " + exception);
        }
        finally
        {
            if (_composition is not null)
            {
                await _composition.DisposeAsync();
            }

            try
            {
                _mainWindow?.Close();
            }
            catch (Exception)
            {
                // The window may already be gone; cleanup still continues.
            }

            SelfTestRunner.DeleteTemporaryDirectory(_selfTestDirectory);
            desktop.Shutdown(exitCode);
        }
    }

    /// <summary>
    /// Prepares the local database before the app opens it: a copy from an
    /// older version is kept on upgrade, then one dated automatic backup is
    /// written per day under the user's visible retention limit. A failure
    /// here must never stop the app: it is reported to the trace log and the
    /// start continues.
    /// </summary>
    private static UAM.Application.UamApplicationOptions PrepareLocalData(
        UAM.Application.UamApplicationOptions options)
    {
        var version = UAM.Core.AppVersion.Of(
            typeof(UAM.Application.UamApplicationOptions).Assembly);

        try
        {
            var service = new UAM.Application.DatabaseMaintenanceService(options);
            var backup = service.EnsureUpgradeBackup(version);

            if (backup is not null)
            {
                options = options with { UpgradeBackupPath = backup };
            }

            var preferences = BackupPreferences.ForDatabase(options.DatabasePath);
            var automatic = service.EnsureAutomaticBackup(
                preferences.AutomaticBackupsEnabled,
                preferences.RetentionLimit,
                DateTime.UtcNow);

            if (automatic.Created || automatic.RemovedBackups.Count > 0)
            {
                UamTrace.Write("Automatic backup: " + automatic.Message);
            }
        }
        catch (Exception exception)
        {
            UamTrace.Write(
                "Could not prepare the local database backup: " +
                exception.Message);
        }

        return options;
    }

    /// <summary>
    /// Opens the getting-started tour beside the shell. It is modeless so the
    /// user can look at the page it navigates to and then come back to it.
    /// </summary>
    public void ShowTutorial()
    {
        if (_mainWindow is null || _composition is null)
        {
            return;
        }

        if (_tutorialWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var window = new TutorialWindow(
            _composition.Main,
            _tutorialPreferences ?? TutorialPreferences.CreateInMemory());

        _tutorialWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_tutorialWindow, window))
            {
                _tutorialWindow = null;
            }
        };

        window.Show(_mainWindow);
    }

    /// <summary>Brings the window back from the tray or from minimized.</summary>
    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        _mainWindow.Show();

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    private void SetupTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var showItem = new NativeMenuItem("Show UAM");
            showItem.Click += (_, _) => ShowMainWindow();

            var panicItem = new NativeMenuItem("Instant restore (1.0x)");
            panicItem.Click += (_, _) =>
            {
                _composition?.Transformation?.Panic();
            };

            var resumeItem = new NativeMenuItem("Resume gains");
            resumeItem.Click += (_, _) =>
            {
                _composition?.Transformation?.Resume();
            };

            var quitItem = new NativeMenuItem("Quit UAM");
            quitItem.Click += async (_, _) => await QuitAsync();

            var menu = new NativeMenu
            {
                showItem,
                new NativeMenuItemSeparator(),
                panicItem,
                resumeItem,
                new NativeMenuItemSeparator(),
                quitItem
            };

            var icon = new WindowIcon(
                AssetLoader.Open(
                    new Uri("avares://UAM.Desktop/Assets/avalonia-logo.ico")));

            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "Universal Adaptive Mouse",
                Menu = menu,
                IsVisible = true
            };

            _tray.Clicked += (_, _) => ShowMainWindow();

            TrayIcon.SetIcons(this, new TrayIcons { _tray });
        }
        catch (Exception exception)
        {
            // A desktop without a tray (some Wayland sessions, a missing
            // appindicator library) keeps the normal close behaviour: closing
            // the window quits, so the app is never left running unseen.
            _tray = null;
            UamTrace.Write($"The system tray is unavailable: {exception.Message}");
        }
    }

    /// <summary>
    /// The one quit path, used by the tray menu and the Settings page. It
    /// releases the hook before the process ends, so a transformation never
    /// outlives the window it belonged to.
    /// </summary>
    private async Task QuitAsync()
    {
        if (_quitRequested)
        {
            return;
        }

        _quitRequested = true;

        try
        {
            // Save page input (for example the voice folder) before exit.
            _composition?.Main.DeactivateCurrentPage();

            // The overlay has no close button, so it goes with the app.
            _composition?.CrosshairOverlay?.Hide();

            // Release the hook before the process ends.
            if (_composition?.Transformation is { } transformation)
            {
                await transformation.StopAsync(
                    UAM.Core.Models.TransformationRunStatus.ApplicationQuit);
            }
        }
        finally
        {
            _desktop?.Shutdown();
        }
    }

    private SettingsViewModel? Settings =>
        _composition?.Main.GetPage(PageKey.Settings) as SettingsViewModel;

    private TransformationCoordinator? Transformation =>
        _composition?.Transformation;

    /// <summary>
    /// True only while a transformation is running or the user asked to keep
    /// UAM in the tray. Watching the imports folder is not enough on its own,
    /// because a desktop may show no tray icon and the window would be lost.
    /// </summary>
    private bool ShouldStayInTray()
    {
        return Transformation?.IsTransforming == true ||
               Settings?.KeepRunningInTray == true;
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_quitRequested)
        {
            return;
        }

        if (_tray is not null && ShouldStayInTray())
        {
            e.Cancel = true;
            _mainWindow?.Hide();
            return;
        }

        if (Transformation?.IsTransforming != true)
        {
            // The window will close and the app will exit, so save input and
            // stop the overlay.
            _composition?.Main.DeactivateCurrentPage();
            _composition?.CrosshairOverlay?.Hide();
            return;
        }

        // There is no tray to hide into and closing ends the process, so the
        // hook is released before the app goes away.
        e.Cancel = true;
        _ = QuitAsync();
    }

    private void OnMainWindowPropertyChanged(
        object? sender,
        AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty ||
            _quitRequested ||
            _tray is null ||
            _mainWindow is null ||
            _mainWindow.WindowState != WindowState.Minimized ||
            !ShouldStayInTray())
        {
            return;
        }

        // Minimizing is the same request as closing: keep the hook alive out
        // of sight only when a tray can bring the window back.

        _mainWindow.Hide();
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
