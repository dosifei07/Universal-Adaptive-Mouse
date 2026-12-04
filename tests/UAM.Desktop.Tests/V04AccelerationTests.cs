using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 5, 13.2 and 14.12: the input source is recorded as
/// ui-pointer-position, acceleration Enabled rejects the session, and Unknown
/// proceeds only with a recorded participant attestation.
/// </summary>
public sealed class V04AccelerationTests
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static readonly AccelerationAttestation Attestation = new()
    {
        Wording = "The participant confirmed OS pointer acceleration is off.",
        AttestedAtUtc = Now,
        ParticipantId = "participant-1"
    };

    private static LabTrial Trial() => new()
    {
        Target = new LabTarget
        {
            Index = 0,
            X = 200,
            Y = 100,
            Radius = 20
        },
        Start = new LabPoint(100, 100),
        End = new LabPoint(200, 100),
        StartMilliseconds = 100,
        EndMilliseconds = 500,
        Hit = true,
        TrialIndex = 0,
        BlockIndex = 1
    };

    private static LabSessionCapture Capture(
        PointerAccelerationState state,
        AccelerationAttestation? attestation = null) => new()
    {
        SessionId = "acceleration-session",
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        StartedUtc = Now,
        Hardware = new HardwareMetadata
        {
            PointerAcceleration = state,
            PointerAccelerationEnabled = state == PointerAccelerationState.Enabled,
            AccelerationAttestation = attestation
        },
        Trials = [Trial()]
    };

    [Fact]
    public void Engine_RequiresAttestationWhenAccelerationIsUnknown()
    {
        var engine = new LabSessionEngine();

        Assert.Throws<InvalidOperationException>(
            () => engine.BuildDocument(
                Capture(PointerAccelerationState.Unknown)));

        var document = engine.BuildDocument(Capture(
            PointerAccelerationState.Unknown,
            Attestation));

        Assert.Equal(
            Attestation.Wording,
            document.Hardware!.AccelerationAttestation!.Wording);
    }

    [Fact]
    public void Engine_RejectsEnabledEvenWithAnAttestation()
    {
        Assert.Throws<InvalidOperationException>(
            () => new LabSessionEngine().BuildDocument(Capture(
                PointerAccelerationState.Enabled,
                Attestation)));
    }

    [Fact]
    public void Engine_RecordsTheInputSource()
    {
        var document = new LabSessionEngine().BuildDocument(
            Capture(PointerAccelerationState.Disabled));

        Assert.Equal(InputSources.UiPointerPosition, document.Hardware!.InputSource);

        var reloaded = TrainingDocumentJson.Deserialize(
            TrainingDocumentJson.Serialize(document));

        Assert.Equal(
            InputSources.UiPointerPosition,
            reloaded.Hardware!.InputSource);
    }

    [Fact]
    public void Engine_RejectsAnAttestationWithoutWordingOrUtc()
    {
        Assert.Throws<InvalidOperationException>(
            () => new LabSessionEngine().BuildDocument(Capture(
                PointerAccelerationState.Unknown,
                new AccelerationAttestation
                {
                    Wording = " ",
                    AttestedAtUtc = Now
                })));

        Assert.Throws<ArgumentException>(
            () => new LabSessionEngine().BuildDocument(Capture(
                PointerAccelerationState.Unknown,
                new AccelerationAttestation
                {
                    Wording = "confirmed",
                    AttestedAtUtc = new DateTime(
                        2026, 11, 28, 12, 0, 0,
                        DateTimeKind.Unspecified)
                })));
    }

    [Fact]
    public void ViewModel_UnknownAccelerationNeedsAnAttestation()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];
        var vm = new LabViewModel(
            new FakeLabService(),
            new StubAccelerationProbe(PointerAccelerationState.Unknown));

        Assert.Throws<InvalidOperationException>(() =>
            vm.StartPlannedSession(
                plan,
                "participant-1",
                participantConsented: true));
        Assert.False(vm.IsRunning);

        vm.StartPlannedSession(
            plan,
            "participant-1",
            participantConsented: true,
            accelerationAttestation: Attestation);

        Assert.True(vm.IsRunning);
    }

    [Fact]
    public async Task ViewModel_StoresTheInputSourceAndAttestation()
    {
        var plan = new LabSessionGenerator()
            .GenerateCalibration("participant-1", 42)[0];
        var service = new FakeLabService();
        var vm = new LabViewModel(
            service,
            new StubAccelerationProbe(PointerAccelerationState.Unknown));

        vm.StartPlannedSession(
            plan,
            "participant-1",
            participantConsented: true,
            accelerationAttestation: Attestation);

        for (var index = 0; index < vm.TargetCount; index++)
        {
            vm.RecordClick(vm.CurrentTargetX, vm.CurrentTargetY);
        }

        await vm.CompleteSessionAsync();

        var hardware = service.Capture!.Hardware!;

        Assert.Equal(InputSources.UiPointerPosition, hardware.InputSource);
        Assert.Equal(
            PointerAccelerationState.Unknown,
            hardware.PointerAcceleration);
        Assert.Equal(
            Attestation.Wording,
            hardware.AccelerationAttestation!.Wording);
    }

    private sealed class StubAccelerationProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }

    private sealed class FakeLabService : ILabSessionService
    {
        public LabSessionCapture? Capture { get; private set; }

        public Task<LabSessionResult> CompleteAsync(
            LabSessionCapture capture,
            CancellationToken cancellationToken = default)
        {
            Capture = capture;

            var document = new LabSessionEngine().BuildDocument(capture);

            return Task.FromResult(new LabSessionResult
            {
                Document = document,
                Import = new ImportResult
                {
                    Outcome = ImportOutcome.Imported,
                    Document = document
                },
                Documents = [document],
                Imports = [],
                TrialCount = capture.Trials.Count,
                HitCount = capture.Trials.Count(x => x.Hit)
            });
        }
    }
}
