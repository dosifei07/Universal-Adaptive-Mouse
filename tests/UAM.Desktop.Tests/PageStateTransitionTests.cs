using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 9: headless coverage of the state transitions on the reorganised
/// pages, beyond the initial render. The Input transformation card moves
/// through start, instant restore, resume and stop; the Data page asks for
/// confirmation before a restore and shows the result; the new pages show
/// their failure text when settings or files are broken.
/// </summary>
public sealed class PageStateTransitionTests
{
    private static IEnumerable<T> Descendants<T>(Control root)
        where T : Control => root.GetLogicalDescendants().OfType<T>();

    private static Window ShowInWindow(Control content)
    {
        var window = new Window
        {
            Width = 1400,
            Height = 2200,
            Content = content
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static string CreateFolder(string name)
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [AvaloniaFact]
    public async Task InputPage_TransformationCardReflectsStartPanicResumeAndStop()
    {
        var folder = CreateFolder("uam-input-states");
        var coordinator = new TransformationCoordinator();

        try
        {
            var mode = new FileExperimentalModeService(
                Path.Combine(folder, "uam-experimental.json"));
            await mode.LoadAsync();
            await mode.SetEnabledAsync(
                enabled: true,
                acknowledgement: "test acknowledgement",
                utcNow: DateTime.UtcNow);

            var session = new ToggleSession();
            coordinator = new TransformationCoordinator(
                new ExperimentalInputTransformationService(
                    mode,
                    new ToggleAdapter(session)));

            var vm = new InputViewModel(coordinator, mode);
            await vm.RefreshAsync();

            var view = new InputView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var live = view.FindControl<Border>("LiveHookStatus")!;
                var status = view.FindControl<TextBlock>("TransformationStatusText")!;
                var error = view.FindControl<TextBlock>("TransformationErrorText")!;

                var start = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Start input transformation");
                var stop = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Stop input transformation");
                var panic = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Instant restore gains to 1.0x");
                var resume = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Resume transformation gains");

                // The gate is gone and the card is idle.
                Assert.False(vm.ShowsExperimentalGate);
                Assert.False(live.IsVisible);
                Assert.False(stop.IsEffectivelyEnabled);
                Assert.False(panic.IsEffectivelyEnabled);
                Assert.False(resume.IsEffectivelyEnabled);
                Assert.False(error.IsVisible);

                // Starting is gated on a named boundary.
                Assert.False(start.IsEffectivelyEnabled);
                vm.HorizontalGainText = "1.20";
                vm.TransformationBoundary = "notepad.exe";
                Dispatcher.UIThread.RunJobs();
                Assert.True(start.IsEffectivelyEnabled);

                await vm.StartTransformationAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.True(vm.IsTransforming);
                Assert.True(live.IsVisible);
                Assert.True(start.IsEffectivelyEnabled == false);
                Assert.True(stop.IsEffectivelyEnabled);
                Assert.True(panic.IsEffectivelyEnabled);
                Assert.False(resume.IsEffectivelyEnabled);
                Assert.Contains("Transforming", status.Text);

                await vm.PanicTransformationAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.True(vm.IsPanicBypassed);
                Assert.False(panic.IsEffectivelyEnabled);
                Assert.True(resume.IsEffectivelyEnabled);
                Assert.Contains("Instant restore", vm.StatusMessage);
                Assert.Contains("active", vm.PanicStateText);

                await vm.ResumeTransformationAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.IsPanicBypassed);
                Assert.True(panic.IsEffectivelyEnabled);
                Assert.False(resume.IsEffectivelyEnabled);
                Assert.Contains("ready", vm.PanicStateText);

                await vm.StopTransformationAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.IsTransforming);
                Assert.False(live.IsVisible);
                Assert.False(stop.IsEffectivelyEnabled);
                Assert.True(start.IsEffectivelyEnabled);
                Assert.Equal("Not running", status.Text);

                // A refused start stays inside the card and names the reason;
                // fixing the gain clears the stale refusal.
                vm.HorizontalGainText = "1.0";
                vm.VerticalGainText = "1.0";
                Dispatcher.UIThread.RunJobs();
                await vm.StartTransformationAsync();
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.IsTransforming);
                Assert.False(live.IsVisible);
                Assert.True(error.IsVisible);
                Assert.Contains("Both gains are 1.0", error.Text);

                vm.HorizontalGainText = "1.20";
                Dispatcher.UIThread.RunJobs();
                Assert.False(error.IsVisible);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [AvaloniaFact]
    public async Task DataPage_RestoreAsksForConfirmationThenShowsTheKeptCopy()
    {
        var folder = CreateFolder("uam-data-restore-states");
        var databasePath = Path.Combine(folder, "uam.db");

        try
        {
            var options = new UamApplicationOptions { DatabasePath = databasePath };
            var service = new DatabaseMaintenanceService(options);

            await SeedAsync(databasePath, "session-a");
            var copy = await service.BackupAsync(Path.Combine(folder, "copy.db"));
            await SeedAsync(databasePath, "session-b");

            var vm = new DataViewModel(
                options,
                new FakeDashboardService(),
                maintenance: service,
                dataManagement: new DataManagementService(
                    new TrainingStoreFactory(databasePath)));
            await vm.RefreshAsync();

            var view = new DataView { DataContext = vm };
            var window = ShowInWindow(view);

            try
            {
                var status = view.FindControl<TextBlock>("DataStatusText")!;
                var error = view.FindControl<TextBlock>("DataErrorText")!;
                var confirm = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Confirm action");
                var cancel = Descendants<Button>(view).Single(x =>
                    AutomationProperties.GetName(x) == "Cancel action");

                // Choosing a file only opens the review banner; nothing is
                // replaced until Confirm is pressed.
                await vm.RequestRestoreDataAsync(copy);
                Dispatcher.UIThread.RunJobs();

                Assert.True(confirm.IsEffectivelyVisible);
                Assert.True(cancel.IsEffectivelyVisible);
                Assert.Contains("Replace the local database", vm.PendingConfirmationText);
                Assert.Equal(2, await CountSessionsAsync(databasePath));

                // Cancel leaves the live database untouched.
                vm.CancelPendingCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.HasPendingConfirmation);
                Assert.False(confirm.IsEffectivelyVisible);
                Assert.False(error.IsVisible);
                Assert.Equal(2, await CountSessionsAsync(databasePath));

                // Confirming replaces the data and shows the confirmation in
                // the page, naming the safety copy that kept the old rows.
                await vm.RequestRestoreDataAsync(copy);
                Dispatcher.UIThread.RunJobs();
                await vm.ConfirmPendingCommand.ExecuteAsync(null);
                Dispatcher.UIThread.RunJobs();

                Assert.False(vm.HasPendingConfirmation);
                Assert.False(error.IsVisible);
                Assert.True(status.IsVisible);
                Assert.Contains("Restored your data from", vm.StatusMessage);
                Assert.Contains("is kept as", vm.StatusMessage);
                Assert.Equal(vm.StatusMessage, status.Text);
                Assert.Equal(1, await CountSessionsAsync(databasePath));

                // A bad file shows the failure in the page instead of a stale
                // success message.
                var junk = Path.Combine(folder, "not-a-database.db");
                await File.WriteAllTextAsync(junk, "not a database");
                await vm.RestoreDataAsync(junk);
                Dispatcher.UIThread.RunJobs();

                Assert.True(error.IsVisible);
                Assert.Contains("not a readable SQLite database", error.Text);
                Assert.False(status.IsVisible);
                Assert.Equal(1, await CountSessionsAsync(databasePath));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    [AvaloniaFact]
    public async Task NewPages_ShowFailureTextWhenSettingsAreBroken()
    {
        var folder = CreateFolder("uam-page-failure-states");
        var settingsPath = Path.Combine(folder, "uam-experimental.json");

        try
        {
            await File.WriteAllTextAsync(settingsPath, "{ not valid json");

            var options = new UamApplicationOptions
            {
                DatabasePath = Path.Combine(folder, "uam.db")
            };
            var mode = new FileExperimentalModeService(settingsPath);
            var settings = new SettingsViewModel(options, new FakeDashboardService(), mode);
            var input = new InputViewModel(new TransformationCoordinator(), mode);
            var feedback = new GameFeedbackViewModel(new TransformationCoordinator(), mode);

            var settingsView = new SettingsView { DataContext = settings };
            var inputView = new InputView { DataContext = input };
            var feedbackView = new GameFeedbackView { DataContext = feedback };
            var window = ShowInWindow(new StackPanel
            {
                Children = { settingsView, inputView, feedbackView }
            });

            try
            {
                await settings.RefreshAsync();
                await input.RefreshAsync();
                await feedback.RefreshAsync();
                Dispatcher.UIThread.RunJobs();

                // A corrupt experimental-mode file keeps the switch off and
                // reports the failure on every page that reads it.
                Assert.True(settings.HasError);
                Assert.False(settings.IsExperimentalModeEnabled);
                var settingsError = settingsView.FindControl<TextBlock>("SettingsErrorText")!;
                Assert.True(settingsError.IsVisible);
                Assert.Equal(settings.ErrorMessage, settingsError.Text);

                Assert.True(input.HasError);
                Assert.False(input.IsExperimentalModeEnabled);
                Assert.True(input.ShowsExperimentalGate);
                Assert.Contains(
                    Descendants<TextBlock>(inputView),
                    x => x.IsVisible && x.Text == input.ExperimentalGateMessage);

                Assert.True(feedback.HasError);
                Assert.False(feedback.IsExperimentalModeEnabled);
                Assert.True(feedback.ShowsExperimentalGate);
                var feedbackError = feedbackView.FindControl<TextBlock>(
                    "GameFeedbackPageErrorText")!;
                Assert.True(feedbackError.IsVisible);
                Assert.Equal(feedback.ErrorMessage, feedbackError.Text);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    private static async Task SeedAsync(string databasePath, string sessionId)
    {
        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync();
        await store.SaveObservationsAsync(
        [
            new TrainingObservation
            {
                SessionId = sessionId,
                GameId = "valorant",
                ScenarioId = "gridshot",
                TimestampUtc = DateTime.UtcNow,
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.1,
                AcquisitionTimeMs = 300,
                Hit = true,
                MovementKind = MovementKind.Flick
            }
        ]);
    }

    private static async Task<int> CountSessionsAsync(string databasePath)
    {
        await using var store = new TrainingStore(databasePath);
        return (await store.GetSessionsAsync()).Count;
    }

    private sealed class ToggleAdapter(ToggleSession session) :
        IInputTransformationAdapter
    {
        public InputTransformationStatus Status { get; } = new()
        {
            Platform = "test",
            IsAvailable = true,
            Detail = "Test transformation adapter."
        };

        public Task<IInputTransformationSession> StartAsync(
            InputTransformationRequest request,
            CancellationToken cancellationToken = default)
        {
            session.Request = request;
            return Task.FromResult<IInputTransformationSession>(session);
        }
    }

    private sealed class ToggleSession : IInputTransformationSession
    {
        private bool _bypassed;

        public InputTransformationRequest? Request { get; set; }

        public string ApplicationBoundary => Request?.ApplicationBoundary ?? string.Empty;

        public string Platform => "test";

        public double HorizontalGain => Request?.HorizontalGain ?? 1.0;

        public double VerticalGain => Request?.VerticalGain ?? 1.0;

        public bool IsActive { get; private set; } = true;

        public long TransformedEvents { get; private set; }

        public long PassedThroughEvents { get; private set; }

        public InputTransformationDiagnostics Diagnostics => new()
        {
            BoundaryMatched = true,
            GainModeDescription = Request is null
                ? InputTransformationRequest.SimpleGainModeDescription
                : InputTransformationRequest.SimpleGainModeDescription,
            IsBypassed = _bypassed,
            TransformedEvents = TransformedEvents,
            PassedThroughEvents = PassedThroughEvents
        };

        public void Panic()
        {
            _bypassed = true;
        }

        public void Resume()
        {
            _bypassed = false;
        }

        public ValueTask DisposeAsync()
        {
            IsActive = false;
            return ValueTask.CompletedTask;
        }
    }
}
