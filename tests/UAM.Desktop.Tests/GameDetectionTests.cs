using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;
using UAM.GameFeedback;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// Automatic game detection: a foreground process or desktop app id is mapped
/// to a suggested game id, shown as a guess, and the first calibration session
/// waits for the user to confirm or correct that guess.
/// </summary>
public sealed class GameDetectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-game-detection-tests",
        Guid.NewGuid().ToString("N"));

    public GameDetectionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    private sealed class FixedDetector(ForegroundApplicationDetection result) :
        IForegroundApplicationDetector
    {
        public string Description => "test foreground detector";

        public ForegroundApplicationDetection Detect() => result;
    }

    private sealed class ThrowingDetector : IForegroundApplicationDetector
    {
        public string Description => "throwing detector";

        public ForegroundApplicationDetection Detect() =>
            throw new InvalidOperationException("window query failed");
    }

    private sealed class SupportedModule : IGameFeedbackModule
    {
        public string Platform => "test";

        public bool IsSupported => true;

        public GameFeedbackAudioSourceInfo GetSourceInfo(
            GameFeedbackAudioRequest request) => new()
            {
                IsAvailable = true,
                Description = "test source",
                Kind = request.Kind
            };

        public IGameFeedbackAudioSource CreateAudioSource(
            GameFeedbackAudioRequest request) =>
            throw new NotSupportedException();

        public IPhysicalTriggerSource? CreateTriggerSource() =>
            new TriggerSource();

        private sealed class TriggerSource : IPhysicalTriggerSource
        {
            public Task StartAsync(
                Action<bool> onButton,
                CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private static ForegroundApplicationInfo App(
        string? processName = null,
        string? appId = null) => new()
        {
            ProcessName = processName,
            AppId = appId
        };

    [Theory]
    [InlineData("VALORANT-Win64-Shipping.exe", "valorant")]
    [InlineData("C:\\Games\\VALORANT-Win64-Shipping.exe", "valorant")]
    [InlineData("cs2.exe", "cs2")]
    [InlineData("r5apex_dx12.exe", "apex-legends")]
    [InlineData("RainbowSix_DX12.exe", "rainbow-six-siege")]
    [InlineData("Aimlabs.exe", ProviderRegistry.Aimlabs)]
    [InlineData("FPSAimTrainer.exe", ProviderRegistry.KovaaKs)]
    [InlineData("UAM.Desktop.exe", ProviderRegistry.UamLab)]
    [InlineData("osu!.exe", "osu")]
    public void KnownProcessNames_MapToCanonicalGameIds(
        string processName,
        string expected)
    {
        var suggestion = GameDetectionService.SuggestGameId(App(processName));

        Assert.NotNull(suggestion);
        Assert.Equal(expected, suggestion.Value.GameId);
        Assert.True(suggestion.Value.Known);
    }

    [Fact]
    public void LinuxAppIds_MapThroughTheAppIdTable()
    {
        var suggestion = GameDetectionService.SuggestGameId(
            App(processName: "sober", appId: "org.vinegarhq.Sober"));

        Assert.NotNull(suggestion);
        Assert.Equal("roblox", suggestion.Value.GameId);
        Assert.True(suggestion.Value.Known);
    }

    [Fact]
    public void UnknownApplication_GetsADerivedGuessFlaggedAsUnknown()
    {
        var suggestion = GameDetectionService.SuggestGameId(
            App(processName: "My Aim Trainer.exe"));

        Assert.NotNull(suggestion);
        Assert.Equal("my-aim-trainer", suggestion.Value.GameId);
        Assert.False(suggestion.Value.Known);
    }

    [Fact]
    public void MissingDetectorOrForeground_FailsWithAReasonInsteadOfGuessing()
    {
        var missing = GameDetectionService.Detect(detector: null);
        Assert.False(missing.Found);
        Assert.Contains("not configured", missing.FailureReason, StringComparison.OrdinalIgnoreCase);

        var none = GameDetectionService.Detect(new FixedDetector(
            new ForegroundApplicationDetection
            {
                FailureReason = "no foreground window"
            }));
        Assert.False(none.Found);
        Assert.Equal("no foreground window", none.FailureReason);

        var threw = GameDetectionService.Detect(new ThrowingDetector());
        Assert.False(threw.Found);
        Assert.Contains("window query failed", threw.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Detect_ReturnsForegroundApplicationAndSuggestion()
    {
        var result = GameDetectionService.Detect(new FixedDetector(
            new ForegroundApplicationDetection
            {
                Application = App("cs2.exe")
            }));

        Assert.True(result.Found);
        Assert.True(result.IsKnownGame);
        Assert.Equal("cs2", result.SuggestedGameId);
        Assert.Equal("cs2.exe", result.Application!.ProcessName);
    }

    [Fact]
    public void GameFeedbackPage_RequiresConfirmationOfTheDetectedGuessBeforeCalibration()
    {
        var coordinator = new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(
                new TrainingStoreFactory(DatabasePath)),
            gameFeedbackModule: new SupportedModule());
        var detector = new FixedDetector(new ForegroundApplicationDetection
        {
            Application = App("VALORANT-Win64-Shipping.exe")
        });
        var viewModel = new GameFeedbackViewModel(
            coordinator,
            experimentalMode: null,
            foregroundDetector: detector);

        Assert.True(viewModel.CanDetectGame);
        viewModel.GameFeedbackEnabled = true;

        viewModel.DetectGame();

        Assert.Equal("valorant", viewModel.GameFeedbackGameId);
        Assert.Equal("VALORANT-Win64-Shipping.exe", viewModel.GameFeedbackProcessName);
        Assert.True(viewModel.IsGameDetectionConfirmationPending);
        Assert.False(viewModel.CanStartGameFeedbackCalibration);
        Assert.Contains("confirm", viewModel.GameDetectionMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VALORANT-Win64-Shipping.exe", viewModel.DetectedApplicationText, StringComparison.Ordinal);
        Assert.Contains("valorant", viewModel.DetectedApplicationText, StringComparison.Ordinal);

        viewModel.ConfirmDetectedGame();

        Assert.False(viewModel.IsGameDetectionConfirmationPending);
        Assert.True(viewModel.CanStartGameFeedbackCalibration);
        Assert.Contains("Confirmed", viewModel.GameDetectionMessage, StringComparison.Ordinal);

        // Correcting the guess puts it back into the "needs confirmation" state.
        viewModel.GameFeedbackGameId = "valorant-ranked";
        Assert.True(viewModel.IsGameDetectionConfirmationPending);
        Assert.False(viewModel.CanStartGameFeedbackCalibration);

        viewModel.ConfirmDetectedGame();
        Assert.False(viewModel.IsGameDetectionConfirmationPending);
        Assert.True(viewModel.CanStartGameFeedbackCalibration);
    }

    [Fact]
    public void GameFeedbackPage_UnknownApplication_ShowsAFlaggedGuessAndStillAsks()
    {
        var coordinator = new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(
                new TrainingStoreFactory(DatabasePath)),
            gameFeedbackModule: new SupportedModule());
        var viewModel = new GameFeedbackViewModel(
            coordinator,
            experimentalMode: null,
            foregroundDetector: new FixedDetector(
                new ForegroundApplicationDetection
                {
                    Application = App("NewAimGame.exe")
                }));

        viewModel.GameFeedbackEnabled = true;
        viewModel.DetectGame();

        Assert.Equal("newaimgame", viewModel.GameFeedbackGameId);
        Assert.True(viewModel.IsGameDetectionConfirmationPending);
        Assert.Contains("not in the known game table", viewModel.GameDetectionMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(viewModel.CanStartGameFeedbackCalibration);
    }

    [Fact]
    public void GameFeedbackPage_DetectionFailure_LeavesManualValuesUntouched()
    {
        var coordinator = new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(
                new TrainingStoreFactory(DatabasePath)),
            gameFeedbackModule: new SupportedModule());
        var viewModel = new GameFeedbackViewModel(
            coordinator,
            experimentalMode: null,
            foregroundDetector: new FixedDetector(
                new ForegroundApplicationDetection
                {
                    FailureReason = "no foreground window"
                }));

        viewModel.GameFeedbackEnabled = true;
        viewModel.GameFeedbackGameId = "my-game";
        viewModel.GameFeedbackProcessName = "my-game.exe";

        viewModel.DetectGame();

        Assert.Equal("my-game", viewModel.GameFeedbackGameId);
        Assert.Equal("my-game.exe", viewModel.GameFeedbackProcessName);
        Assert.False(viewModel.IsGameDetectionConfirmationPending);
        Assert.True(viewModel.CanStartGameFeedbackCalibration);
        Assert.Contains("no foreground window", viewModel.GameDetectionMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void GameFeedbackPage_WithoutDetector_ReportsUnavailableAndKeepsManualEntry()
    {
        var coordinator = new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(
                new TrainingStoreFactory(DatabasePath)),
            gameFeedbackModule: new SupportedModule());
        var viewModel = new GameFeedbackViewModel(coordinator);

        Assert.False(viewModel.CanDetectGame);
        Assert.Contains("not configured", viewModel.GameDetectionHint, StringComparison.OrdinalIgnoreCase);

        viewModel.DetectGame();

        Assert.False(viewModel.IsGameDetectionConfirmationPending);
        Assert.Contains("not configured", viewModel.GameDetectionMessage, StringComparison.OrdinalIgnoreCase);
    }
}
