using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// A participant, plan and session number identify one study attempt. A
/// completed attempt must not be silently repeated under the same SessionId;
/// only a fully excluded attempt may be redone, under a new attempt id.
/// </summary>
public sealed class V04SessionAttemptTests : IDisposable
{
    private const long Seed = 20261204;
    private const string Participant = "1";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-session-attempt-tests",
        Guid.NewGuid().ToString("N"));

    private readonly TrainingStoreFactory _storeFactory;
    private readonly ImportService _importService;

    public V04SessionAttemptTests()
    {
        Directory.CreateDirectory(_directory);

        _storeFactory = new TrainingStoreFactory(
            Path.Combine(_directory, "uam.db"));
        _importService = new ImportService(_storeFactory);
    }

    private StudySessionViewModel CreateStudy(bool pilot = false)
    {
        var lab = new LabViewModel(
            new LabSessionService(_importService),
            new DisabledAccelerationProbe());

        return new StudySessionViewModel(
            lab,
            new StudySessionAttemptService(_storeFactory),
            new LabSessionGeneratorOptions
            {
                TrialsPerBlock = 16,
                WarmUpTrials = 8,
                DistancesPixels = [100, 200],
                Seed = Seed
            },
            pilotGains: pilot
                ? new PilotLabGains
                {
                    Gains = LabGainSet.Neutral(),
                    SessionIds = ["pilot-cal-a", "pilot-cal-b"],
                    ObservationCount = 2
                }
                : null,
            probe: new DisabledAccelerationProbe(),
            seedSource: () => Seed,
            registrationSource: () => null);
    }

    [Fact]
    public async Task SecondCompletedAttempt_IsRefused()
    {
        var study = CreateStudy();
        study.SelectedPlanType = study.PlanTypes.Single(
            x => x.Kind == StudySessionKind.Calibration);
        study.ParticipantId = Participant;

        study.Start();

        Assert.True(
            study.Lab.IsRunning,
            $"study: {study.ErrorMessage}; lab: {study.Lab.ErrorMessage}");
        Assert.True(study.Lab.TargetCount > 0);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError, study.Lab.ErrorMessage);
        Assert.False(study.HasError, study.ErrorMessage);

        await using (var store = await _storeFactory.CreateAsync())
        {
            var sessions = await store.GetSessionsAsync();

            Assert.Single(sessions);
            Assert.Equal("1-calibration-1", sessions[0].SessionId);
        }

        study.Start();

        Assert.True(study.HasError);
        Assert.Contains("non-excluded", study.ErrorMessage);
        Assert.Contains("1-calibration-1", study.ErrorMessage);
        Assert.Contains("exclude-session", study.ErrorMessage);
        Assert.Contains("--reason", study.ErrorMessage);
        Assert.False(study.Lab.IsRunning);
    }

    [Fact]
    public async Task RedoAfterExcludedAttempt_GetsADistinctAttemptId()
    {
        var study = CreateStudy();
        study.SelectedPlanType = study.PlanTypes.Single(
            x => x.Kind == StudySessionKind.Calibration);
        study.ParticipantId = "2";

        study.Start();

        // A confinement failure while the block runs tags the whole attempt.
        study.Lab.ReportPointerConfinement(
            isActive: false,
            detail: "test: pointer confinement unavailable");

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError, study.Lab.ErrorMessage);

        await using (var store = await _storeFactory.CreateAsync())
        {
            var attempts = await store.GetSessionAttemptsAsync("2");

            var first = Assert.Single(attempts);
            Assert.Equal("2-calibration-1", first.SessionId);
            Assert.Equal(0, first.NonExcludedObservationCount);
        }

        study.Start();

        Assert.False(study.HasError, study.ErrorMessage);
        Assert.True(study.Lab.IsRunning);
        Assert.Equal("2-calibration-1-attempt-2", study.Lab.SessionId);
        Assert.Contains("Redo attempt 2", study.StatusMessage);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError, study.Lab.ErrorMessage);

        await using (var store = await _storeFactory.CreateAsync())
        {
            var sessions = await store.GetSessionsAsync();

            Assert.Equal(2, sessions.Count);
            Assert.Contains(sessions, x => x.SessionId == "2-calibration-1");
            Assert.Contains(
                sessions,
                x => x.SessionId == "2-calibration-1-attempt-2");
        }
    }

    [Fact]
    public async Task InstrumentCheck_IsRepeatableAndGetsDistinctIds()
    {
        var study = CreateStudy();
        study.SelectedPlanType = study.PlanTypes.Single(
            x => x.Kind == StudySessionKind.InstrumentCheck);
        study.ParticipantId = "3";

        study.Start();
        Assert.Equal("3-instrument-check", study.Lab.SessionId);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        Assert.False(study.Lab.HasError, study.Lab.ErrorMessage);

        study.Start();

        Assert.False(study.HasError, study.ErrorMessage);
        Assert.True(study.Lab.IsRunning);
        Assert.Equal("3-instrument-check-attempt-2", study.Lab.SessionId);

        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        await using var store = await _storeFactory.CreateAsync();
        var sessions = await store.GetSessionsAsync();

        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, x => Assert.Contains(
            "instrument-check",
            x.SessionId,
            StringComparison.Ordinal));
    }

    [Fact]
    public async Task PilotRehearsal_CanRepeatWithoutDatabaseCleanup()
    {
        var study = CreateStudy(pilot: true);
        study.IsPilotMode = true;
        study.ParticipantId = "4";
        study.ParticipantConsented = true;

        study.Start();
        ClickAll(study.Lab);
        await study.Lab.CompleteSessionAsync();

        // Pilot data is refused by import before the store is opened.
        Assert.True(study.Lab.HasError);
        Assert.Contains(
            "pilot",
            study.Lab.ErrorMessage,
            StringComparison.OrdinalIgnoreCase);

        study.Start();

        Assert.False(study.HasError, study.ErrorMessage);
        Assert.True(study.Lab.IsRunning);
        Assert.True(study.Lab.IsPilotSession);

        study.Abort();
    }

    [Fact]
    public void ExperimentalSessionIds_CoverAllTwelveSessions()
    {
        for (var session = 1; session <= 12; session++)
        {
            var baseId = StudySessionIds.BaseSessionId(
                Participant,
                StudyPlanKind.Experimental,
                session);

            Assert.Equal($"{Participant}-experimental-{session}", baseId);
            Assert.Equal(
                1,
                StudySessionIds.MatchAttempt(
                    baseId, baseId, StudyPlanKind.Experimental));
            Assert.Equal(
                2,
                StudySessionIds.MatchAttempt(
                    $"{baseId}-attempt-2",
                    baseId,
                    StudyPlanKind.Experimental));
        }
    }

    private static void ClickAll(LabViewModel lab)
    {
        var total = lab.TargetCount;

        for (var index = 0; index < total; index++)
        {
            lab.RecordClick(lab.CurrentTargetX, lab.CurrentTargetY);
        }
    }

    private sealed class DisabledAccelerationProbe : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read()
        {
            return PointerAccelerationState.Disabled;
        }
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
}
