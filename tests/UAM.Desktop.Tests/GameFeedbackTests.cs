using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;
using UAM.GameFeedback;
using UAM.GameFeedback.Linux;
using UAM.GameFeedback.Windows;
using UAM.Input;

namespace UAM.Desktop.Tests;

/// <summary>
/// Experimental inferred game feedback: the detector and validation gate, the
/// aggregate collector, dedicated storage and deletion, and the descriptive
/// Transformation runs detail. No raw audio is stored anywhere.
/// </summary>
public sealed class GameFeedbackTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-game-feedback-tests",
        Guid.NewGuid().ToString("N"));

    public GameFeedbackTests()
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

    private static float[] Frame(double lowHz, double highHz, double amplitude)
    {
        var samples = new float[GameFeedbackFormat.FrameSamples];

        for (var index = 0; index < samples.Length; index++)
        {
            var time = index / (double)GameFeedbackFormat.SampleRate;
            var value = (Math.Sin(2 * Math.PI * lowHz * time) +
                         Math.Sin(2 * Math.PI * highHz * time)) * amplitude * 0.5;
            samples[index] = (float)value;
        }

        return samples;
    }

    private static float[] HitFrame() => Frame(800, 2400, 0.8);

    private static float[] ConfuserFrame() => Frame(200, 5000, 0.5);

    private static void LabelTriggerPull(
        GameFeedbackCalibrationSession session,
        float[] frame,
        GameFeedbackSampleLabel label,
        ref long timestamp)
    {
        timestamp += 1000;
        var press = timestamp;
        session.RecordTriggerPress(press);
        session.ProcessAudioFrame(frame, press + 30);
        session.RecordTriggerRelease(press + 20);
        timestamp = press + 300;
        Assert.True(session.LabelPending(label, timestamp, out _));
    }

    private static GameFeedbackProfile CalibratedProfile(
        int positives = 30,
        int negatives = 20,
        bool acknowledged = true,
        GameFeedbackAudioSourceKind kind =
            GameFeedbackAudioSourceKind.SystemWide)
    {
        var session = new GameFeedbackCalibrationSession();
        var timestamp = 1000L;

        for (var index = 0; index < positives; index++)
        {
            LabelTriggerPull(
                session,
                HitFrame(),
                GameFeedbackSampleLabel.Hitmarker,
                ref timestamp);
        }

        for (var index = 0; index < negatives; index++)
        {
            LabelTriggerPull(
                session,
                ConfuserFrame(),
                GameFeedbackSampleLabel.Confuser,
                ref timestamp);
        }

        return session.BuildProfile(new GameFeedbackProfileRequest
        {
            GameId = "test-game",
            Boundary = "test-game.exe",
            Platform = "linux",
            AudioSourceKind = kind,
            SystemAudioAcknowledged = acknowledged
        });
    }

    private static GameFeedbackRunCollector Collector(
        GameFeedbackProfile profile,
        Func<long> clock,
        GameFeedbackAudioSourceKind kind =
            GameFeedbackAudioSourceKind.SystemWide)
    {
        return new GameFeedbackRunCollector(
            profile,
            new GameFeedbackRunContext
            {
                Id = "gfr_test",
                GameId = profile.GameId,
                Platform = "linux",
                StartedAtUtc = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc),
                AudioSourceKind = kind,
                AudioSourceDescription = "test monitor"
            },
            clock);
    }

    [Fact]
    public void Calibration_ValidatesWithEnoughLabelledTriggerPulls()
    {
        var profile = CalibratedProfile();

        GameFeedbackValidator.ValidateProfile(profile);
        Assert.Equal(GameFeedbackProfileStatus.Validated, profile.Status);
        Assert.True(profile.IsValidated);
        Assert.Equal(50, profile.ValidationTriggerPulls);
        Assert.True(profile.ValidationPrecision >= 0.95);
        Assert.True(profile.ValidationRecall >= 0.80);
        Assert.Equal(GameFeedbackFormat.FeatureCount, profile.FeatureVector.Count);
        Assert.Contains(
            "\"featureVector\"",
            GameFeedbackJson.SerializeProfile(profile),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Calibration_WithoutTheGateOrAcknowledgementStaysUnvalidated()
    {
        var tooFew = CalibratedProfile(positives: 10, negatives: 10);
        Assert.Equal(GameFeedbackProfileStatus.Unvalidated, tooFew.Status);
        Assert.False(tooFew.IsValidated);

        var noWarning = CalibratedProfile(acknowledged: false);
        Assert.Equal(GameFeedbackProfileStatus.Unvalidated, noWarning.Status);
        Assert.False(noWarning.IsValidated);

        // Per-process capture does not need the system-wide warning.
        var perProcess = CalibratedProfile(
            acknowledged: false,
            kind: GameFeedbackAudioSourceKind.PerProcess);
        Assert.Equal(GameFeedbackProfileStatus.Validated, perProcess.Status);
        Assert.True(perProcess.IsValidated);
    }

    [Fact]
    public void Calibration_LabelsPendingTriggerPullsOnlyOnce()
    {
        var session = new GameFeedbackCalibrationSession();

        Assert.False(session.LabelPending(
            GameFeedbackSampleLabel.Hitmarker,
            1000,
            out var emptyError));
        Assert.NotNull(emptyError);

        var timestamp = 1000L;
        LabelTriggerPull(
            session,
            HitFrame(),
            GameFeedbackSampleLabel.Hitmarker,
            ref timestamp);

        Assert.Equal(1, session.PositivePullCount);
        Assert.Equal(0, session.PendingPullCount);
        Assert.Equal(1, session.LabelledTriggerPulls);
        Assert.False(session.LabelPending(
            GameFeedbackSampleLabel.Confuser,
            timestamp,
            out _));
    }

    [Fact]
    public void Calibration_RejectsAConfuserThatSoundsLikeTheTemplate()
    {
        var session = new GameFeedbackCalibrationSession();
        var timestamp = 1000L;

        for (var index = 0; index < 30; index++)
        {
            LabelTriggerPull(
                session,
                HitFrame(),
                GameFeedbackSampleLabel.Hitmarker,
                ref timestamp);
        }

        for (var index = 0; index < 20; index++)
        {
            // The same sound labelled as a non-hitmarker makes precision fail.
            LabelTriggerPull(
                session,
                HitFrame(),
                GameFeedbackSampleLabel.Confuser,
                ref timestamp);
        }

        var profile = session.BuildProfile(new GameFeedbackProfileRequest
        {
            GameId = "test-game",
            Platform = "linux",
            SystemAudioAcknowledged = true
        });

        Assert.Equal(GameFeedbackProfileStatus.Unvalidated, profile.Status);
        Assert.False(profile.IsValidated);
    }

    [Fact]
    public void Collector_PairsTriggerPullsWithHitmarkers()
    {
        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);

        // A pull outside the boundary is not counted.
        collector.SetBoundaryMatched(false);
        now = 900;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        collector.SetBoundaryMatched(true);

        now = 1000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);
        now = 1070;
        collector.ProcessAudioFrame(ConfuserFrame(), now);

        now = 2000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 2050;
        collector.ProcessAudioFrame(HitFrame(), now);
        now = 2120;
        collector.ProcessAudioFrame(HitFrame(), now);

        var summary = collector.Complete();

        GameFeedbackValidator.ValidateRun(summary);
        Assert.Equal(GameFeedbackRunStatus.Completed, summary.Status);
        Assert.Equal(2, summary.TriggerPulls);
        Assert.Equal(2, summary.TriggerPullsWithHit);
        Assert.Equal(3, summary.HitmarkerEvents);
        Assert.Equal(1, summary.MultiHitTriggerPulls);
        Assert.Equal(GameFeedbackQualityFlag.SourceSystemWide, summary.QualityFlags);
        Assert.True(summary.CanShowInferredRate);
        Assert.Equal(4, summary.AudioFramesProcessed);
    }

    [Fact]
    public void Collector_MarksOverlappingTriggerWindowsAsAmbiguous()
    {
        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);

        now = 1000;
        collector.RecordPhysicalTriggerPress();
        now = 1010;
        collector.RecordPhysicalTriggerRelease();
        now = 1040;
        collector.RecordPhysicalTriggerPress();
        now = 1050;
        collector.RecordPhysicalTriggerRelease();
        now = 1060;
        collector.ProcessAudioFrame(HitFrame(), now);

        var summary = collector.Complete();

        Assert.Equal(2, summary.TriggerPulls);
        Assert.Equal(0, summary.TriggerPullsWithHit);
        Assert.Equal(1, summary.AmbiguousEvents);
        Assert.Equal(0, summary.HitmarkerEvents);
    }

    [Fact]
    public void Collector_HidesRateForAutomaticFireAndUnstableAudio()
    {
        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);
        collector.RecordPhysicalTriggerPress();
        now = 1500;
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);

        var autoSummary = collector.Complete();

        Assert.Equal(GameFeedbackRunStatus.AutomaticFireUnsupported, autoSummary.Status);
        Assert.Equal(1, autoSummary.TriggerPullsWithHit);
        Assert.False(autoSummary.CanShowInferredRate);

        var stableNow = 1000L;
        var unstable = Collector(profile, () => stableNow);
        unstable.SetBoundaryMatched(true);
        unstable.RecordPhysicalTriggerPress();
        unstable.RecordPhysicalTriggerRelease();
        stableNow = 1050;
        unstable.ProcessAudioFrame(HitFrame(), stableNow);
        unstable.MarkAudioGap(500);
        unstable.MarkAudioSourceChanged();

        var unstableSummary = unstable.Complete();

        Assert.True(unstableSummary.IsPartial);
        Assert.False(unstableSummary.CanShowInferredRate);
        Assert.True(unstableSummary.QualityFlags.HasFlag(
            GameFeedbackQualityFlag.AudioGap));
        Assert.True(unstableSummary.QualityFlags.HasFlag(
            GameFeedbackQualityFlag.AudioSourceChanged));
    }

    [Fact]
    public void Collector_InvalidProfileAndAudioFailureDoNotShowARate()
    {
        var invalid = CalibratedProfile(positives: 10, negatives: 10);
        var now = 1000L;
        var collector = Collector(invalid, () => now);
        collector.SetBoundaryMatched(true);
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();

        var summary = collector.Complete();

        Assert.Equal(GameFeedbackRunStatus.ProfileInvalid, summary.Status);
        Assert.True(summary.IsPartial);
        Assert.False(summary.CanShowInferredRate);

        var profile = CalibratedProfile();
        var failed = Collector(profile, () => now);
        failed.SetBoundaryMatched(true);
        failed.MarkAudioUnavailable();

        var failedSummary = failed.Complete();

        Assert.Equal(GameFeedbackRunStatus.AudioUnavailable, failedSummary.Status);
        Assert.False(failedSummary.CanShowInferredRate);
    }

    [Fact]
    public void RunJson_RoundTripsAndRejectsNewerMajorVersion()
    {
        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);
        now = 1000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);

        var run = collector.Complete();
        var json = GameFeedbackJson.SerializeRun(run);
        var restored = GameFeedbackJson.DeserializeRun(json);

        Assert.Equal(run.Id, restored.Id);
        Assert.Equal(run.TriggerPullsWithHit, restored.TriggerPullsWithHit);
        Assert.Equal(GameFeedbackAudioSourceKind.SystemWide, restored.AudioSourceKind);
        foreach (var forbidden in new[]
                 {
                     "pcm", "waveform", "clip", "spectrogram", "sampledata",
                     "rawaudio", "transcript"
                 })
        {
            Assert.DoesNotContain(
                forbidden,
                json,
                StringComparison.OrdinalIgnoreCase);
        }

        var newer = json.Replace(
            "\"schemaVersion\":\"1.0\"",
            "\"schemaVersion\":\"2.0\"",
            StringComparison.Ordinal);

        Assert.Throws<GameFeedbackVersionException>(
            () => GameFeedbackJson.DeserializeRun(newer));
    }

    [Fact]
    public async Task Store_KeepsProfilesAndRunsSeparateAndCascadesLinkedDeletes()
    {
        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);
        now = 1000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);

        var run = collector.Complete() with
        {
            Id = "gfr_linked",
            TransformationRunId = "run_linked"
        };

        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.InitializeAsync();
            await store.SaveGameFeedbackProfileAsync(profile);
            await store.SaveGameFeedbackRunAsync(run);
            await store.SaveTransformationRunSummaryAsync(TransformationSummary("run_linked"));
            await store.SaveTransformationRunSummaryAsync(TransformationSummary("run_other"));

            var profiles = await store.GetGameFeedbackProfilesAsync();
            Assert.Single(profiles);
            Assert.Equal(profile.Id, profiles[0].Id);
            Assert.Equal(
                GameFeedbackRunStatus.Completed,
                (await store.GetGameFeedbackRunAsync("gfr_linked"))!.Status);
            Assert.NotNull(await store.GetGameFeedbackRunForTransformationAsync("run_linked"));

            // Feedback is never training data.
            Assert.Empty(await store.GetSessionsAsync());
            Assert.Empty(await store.LoadObservationsAsync());
            Assert.Empty(await store.GetImportRecordsAsync());

            // Deleting the linked summary removes its feedback row in the
            // same operation.
            Assert.True(await store.DeleteTransformationRunSummaryAsync("run_linked"));
            Assert.Null(await store.GetGameFeedbackRunAsync("gfr_linked"));
            Assert.Single(await store.GetTransformationRunSummariesAsync());

            // Deleting the profile keeps the historical run snapshot.
            Assert.True(await store.DeleteGameFeedbackProfileAsync(profile.Id));
            Assert.Empty(await store.GetGameFeedbackProfilesAsync());
        }

        // Clear all summaries also removes their linked feedback rows.
        var service = new GameFeedbackService(new TrainingStoreFactory(DatabasePath));
        var runTwo = run with { Id = "gfr_two", TransformationRunId = "run_two" };

        await using (var store = new TrainingStore(DatabasePath))
        {
            await store.SaveTransformationRunSummaryAsync(TransformationSummary("run_two"));
            await store.SaveGameFeedbackRunAsync(runTwo);
        }

        var summaryService = new TransformationRunSummaryService(
            new TrainingStoreFactory(DatabasePath));
        Assert.Equal(2, await summaryService.ClearAsync());
        Assert.Null(await service.GetRunAsync("gfr_two"));
    }

    [Fact]
    public async Task RunDetailShowsTheInferredRateOnlyWhenGatePassed()
    {
        var factory = new TrainingStoreFactory(DatabasePath);
        var summaryService = new TransformationRunSummaryService(factory);
        var feedbackService = new GameFeedbackService(factory);
        await summaryService.SaveAsync(TransformationSummary("run_detail"));

        var profile = CalibratedProfile();
        var now = 1000L;
        var collector = Collector(profile, () => now);
        collector.SetBoundaryMatched(true);
        now = 1000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);
        var valid = collector.Complete() with
        {
            Id = "gfr_valid",
            TransformationRunId = "run_detail"
        };
        await feedbackService.SaveRunAsync(valid);

        var viewModel = new TransformationRunsViewModel(
            summaryService,
            feedbackService);
        await viewModel.RefreshAsync();

        Assert.True(viewModel.HasFeedbackRun);
        Assert.True(viewModel.CanShowFeedbackRate);
        Assert.Contains("inferred proxy", viewModel.FeedbackRateText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not game telemetry", viewModel.FeedbackClaimsText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("system-wide", viewModel.FeedbackProvenanceText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 of 1 trigger pulls", viewModel.FeedbackRateText, StringComparison.Ordinal);

        // A partial run shows counts but no inferred rate.
        await feedbackService.SaveRunAsync(valid with
        {
            Id = "gfr_partial",
            IsPartial = true,
            Status = GameFeedbackRunStatus.CaptureFailed,
            StartedAtUtc = valid.StartedAtUtc.AddMinutes(1),
            EndedAtUtc = valid.EndedAtUtc.AddMinutes(1)
        });

        var partialViewModel = new TransformationRunsViewModel(
            summaryService,
            feedbackService);
        await partialViewModel.RefreshAsync();

        Assert.True(partialViewModel.HasFeedbackRun);
        Assert.False(partialViewModel.CanShowFeedbackRate);
        Assert.Equal(string.Empty, partialViewModel.FeedbackRateText);
        Assert.Contains("capture was not complete", partialViewModel.FeedbackRateHiddenReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GameFeedbackPage_IsOffByDefaultAndPerRunOnly()
    {
        var factory = new TrainingStoreFactory(DatabasePath);
        var settings = new GameFeedbackViewModel(new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(factory),
            gameFeedbackModule: new DisabledGameFeedbackModule("test")));

        Assert.False(settings.GameFeedbackEnabled);
        Assert.False(settings.CaptureGameFeedbackForRun);
        Assert.False(settings.IsGameFeedbackModuleSupported);
        Assert.False(settings.CanCaptureGameFeedbackForRun);
        Assert.False(settings.CanStartGameFeedbackCalibration);

        var profile = CalibratedProfile();
        var supported = new GameFeedbackViewModel(new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(factory),
            gameFeedbackModule: new FakeModule()));
        supported.GameFeedbackProfiles.Add(new GameFeedbackProfileRow(profile));
        supported.GameFeedbackEnabled = true;
        supported.GameFeedbackSystemAudioAcknowledged = true;
        supported.SelectedGameFeedbackProfile =
            supported.GameFeedbackProfiles[0];

        Assert.True(supported.CanCaptureGameFeedbackForRun);
        Assert.False(supported.CaptureGameFeedbackForRun);

        supported.CaptureGameFeedbackForRun = true;
        Assert.True(supported.CaptureGameFeedbackForRun);

        // A fresh launch starts unchecked again.
        var relaunched = new GameFeedbackViewModel(new TransformationCoordinator(
            gameFeedback: new GameFeedbackService(factory),
            gameFeedbackModule: new FakeModule()));
        relaunched.GameFeedbackProfiles.Add(new GameFeedbackProfileRow(profile));
        Assert.False(relaunched.GameFeedbackEnabled);
        Assert.False(relaunched.CaptureGameFeedbackForRun);
        Assert.False(relaunched.CanCaptureGameFeedbackForRun);
    }

    [Fact]
    public async Task DisabledModule_ReportsUnavailabilityAndOpensNoAudio()
    {
        var module = new DisabledGameFeedbackModule(
            "test",
            "audio capture disabled for test");
        var request = new GameFeedbackAudioRequest
        {
            Kind = GameFeedbackAudioSourceKind.SystemWide,
            SystemAudioAcknowledged = true
        };
        var info = module.GetSourceInfo(request);

        Assert.False(module.IsSupported);
        Assert.False(info.IsAvailable);
        Assert.Contains("disabled", info.UnavailableReason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(module.CreateTriggerSource());

        var source = module.CreateAudioSource(request);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => source.StartAsync(_ => { }));
        await source.DisposeAsync();
    }

    [Fact]
    public void PlatformModules_RefuseOtherHostsHonestly()
    {
        var request = new GameFeedbackAudioRequest
        {
            Kind = GameFeedbackAudioSourceKind.SystemWide,
            SystemAudioAcknowledged = true
        };

        if (!OperatingSystem.IsWindows())
        {
            var info = new WindowsGameFeedbackModule().GetSourceInfo(request);
            Assert.False(info.IsAvailable);
            Assert.Contains("Windows", info.UnavailableReason, StringComparison.Ordinal);
        }

        if (!OperatingSystem.IsLinux())
        {
            var info = new LinuxGameFeedbackModule().GetSourceInfo(request);
            Assert.False(info.IsAvailable);
        }
    }

    [Fact]
    public void PlatformModules_RequireProcessNameForPerProcessAndWarningForSystemWide()
    {
        var perProcess = new GameFeedbackAudioRequest
        {
            Kind = GameFeedbackAudioSourceKind.PerProcess
        };
        var systemWide = new GameFeedbackAudioRequest
        {
            Kind = GameFeedbackAudioSourceKind.SystemWide
        };
        var modules = new IGameFeedbackModule[]
        {
            new DisabledGameFeedbackModule("test"),
            new LinuxGameFeedbackModule(),
            new WindowsGameFeedbackModule()
        };

        foreach (var module in modules)
        {
            var missingProcess = module.GetSourceInfo(perProcess);
            Assert.False(missingProcess.IsAvailable);
            Assert.Equal(GameFeedbackAudioSourceKind.PerProcess, missingProcess.Kind);

            var missingWarning = module.GetSourceInfo(systemWide);
            Assert.False(missingWarning.IsAvailable);
        }
    }

    [Fact]
    public void RunDetail_ShowsPerProcessProvenanceWithoutSystemWideRangeFlag()
    {
        var profile = CalibratedProfile(
            acknowledged: false,
            kind: GameFeedbackAudioSourceKind.PerProcess);
        var now = 1000L;
        var collector = Collector(
            profile,
            () => now,
            GameFeedbackAudioSourceKind.PerProcess);
        collector.SetBoundaryMatched(true);
        now = 1000;
        collector.RecordPhysicalTriggerPress();
        collector.RecordPhysicalTriggerRelease();
        now = 1050;
        collector.ProcessAudioFrame(HitFrame(), now);

        var summary = collector.Complete();

        Assert.Equal(GameFeedbackAudioSourceKind.PerProcess, summary.AudioSourceKind);
        Assert.False(summary.QualityFlags.HasFlag(
            GameFeedbackQualityFlag.SourceSystemWide));
        Assert.True(summary.CanShowInferredRate);
    }

    private static TransformationRunSummary TransformationSummary(string id)
    {
        var now = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

        return new TransformationRunSummary
        {
            Id = id,
            StartedAtUtc = now,
            EndedAtUtc = now.AddMinutes(5),
            AppVersion = "1.2.7",
            Platform = "linux",
            ApplicationBoundary = "test-game.exe",
            GainModeDescription = "simple horizontal/vertical gains",
            HorizontalGain = 1.2,
            VerticalGain = 1.0,
            AdapterDescription = "test adapter",
            Status = TransformationRunStatus.Completed,
            DirectionSectorCounts = [1, 0, 0, 0, 0, 0, 0, 0],
            MagnitudeBucketCounts = [0, 1, 0, 0, 0, 0]
        };
    }

    private sealed class FakeModule : IGameFeedbackModule
    {
        public string Platform => "test";

        public bool IsSupported => true;

        public GameFeedbackAudioSourceInfo GetSourceInfo(
            GameFeedbackAudioRequest request) => new()
        {
            IsAvailable = request.Kind == GameFeedbackAudioSourceKind.PerProcess
                ? !string.IsNullOrWhiteSpace(request.TargetProcessName)
                : request.SystemAudioAcknowledged,
            Description = request.Kind == GameFeedbackAudioSourceKind.PerProcess
                ? "test source (per-process)"
                : "test source (system-wide)",
            Kind = request.Kind,
            UnavailableReason = "test source unavailable"
        };

        public IGameFeedbackAudioSource CreateAudioSource(
            GameFeedbackAudioRequest request) =>
            throw new NotSupportedException();

        public IPhysicalTriggerSource? CreateTriggerSource() =>
            new FakeTriggerSource();
    }

    private sealed class FakeTriggerSource : IPhysicalTriggerSource
    {
        public Task StartAsync(
            Action<bool> onButton,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
