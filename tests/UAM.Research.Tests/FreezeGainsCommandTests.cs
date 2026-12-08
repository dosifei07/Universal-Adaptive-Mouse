using System.Security.Cryptography;
using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Research.Tests;

/// <summary>
/// The freeze-gains command is the operational step that turns stored
/// calibration data into the two files the desktop app loads. It must use the
/// audited freezer, refuse each precondition by name, and be deterministic, so
/// the same database always freezes to the same bytes.
/// </summary>
public sealed class FreezeGainsCommandTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime RegisteredAt =
        new(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-freeze-gains-tests",
        Guid.NewGuid().ToString("N"));

    public FreezeGainsCommandTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string DatabasePath => Path.Combine(_directory, "uam.db");

    private string FrozenPath => Path.Combine(_directory, "v0.4-frozen-gains.json");

    private string PilotPath => Path.Combine(_directory, "v0.4-pilot-gains.json");

    // An explicit path that does not exist means "no marker". Passing it keeps
    // these tests independent of the repository's own registration marker.
    private string NoMarkerPath =>
        Path.Combine(_directory, "no-marker", "v0.4-registration.json");

    private static TrainingObservation Observation(
        string sessionId,
        int trialIndex,
        StudyCondition condition = StudyCondition.A,
        StudyPhase phase = StudyPhase.Calibration,
        DateTime? timestamp = null) => new()
    {
        SessionId = sessionId,
        GameId = "uam-lab",
        ScenarioId = "2d-flick-grid",
        TimestampUtc = timestamp ?? Now.AddSeconds(trialIndex),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.05,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick,
        Condition = condition,
        StudyPhase = phase,
        BlockIndex = 0,
        TrialIndex = trialIndex,
        StudyId = StudyIds.UamV04,
        GainWindowMilliseconds = 40,
        TargetDistancePixels = 150,
        TargetDiameterPixels = 20
    };

    private async Task WriteCalibrationAsync(
        params TrainingObservation[] observations)
    {
        await using var store = new TrainingStore(DatabasePath);
        await store.InitializeAsync();
        await store.SaveObservationsAsync(observations);
    }

    private Task WriteTwoCalibrationSessionsAsync()
    {
        return WriteCalibrationAsync(
            Observation("cal-a", 0),
            Observation("cal-a", 1),
            Observation("cal-b", 0),
            Observation("cal-b", 1));
    }

    /// <summary>
    /// A marker bound to the protocol file beside it, exactly as
    /// StudyRegistrationFile expects to find one.
    /// </summary>
    private string WriteMarker(
        string? directoryName = "registration",
        string protocol = "# protocol\n")
    {
        var directory = Path.Combine(_directory, directoryName ?? "registration");
        Directory.CreateDirectory(directory);

        var protocolPath = Path.Combine(
            directory,
            StudyRegistrationFile.ProtocolFileName);
        File.WriteAllText(protocolPath, protocol);

        var marker = new
        {
            studyId = StudyIds.UamV04,
            registeredAtUtc = RegisteredAt,
            registrationCommit = "abc123",
            protocolSha256 = Sha256(File.ReadAllBytes(protocolPath)),
            thresholdsSha256 = Sha256OfLetter('a'),
            analysisScriptSha256 = Sha256OfLetter('b'),
            analysisConfigSha256 = Sha256OfLetter('c'),
            fixturesSha256 = new Dictionary<string, string>
            {
                ["fixture.json"] = Sha256OfLetter('d')
            }
        };

        var path = Path.Combine(directory, "v0.4-registration.json");
        File.WriteAllText(path, JsonSerializer.Serialize(marker));

        return path;
    }

    private static string Sha256(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string Sha256OfLetter(char letter)
    {
        return Sha256([(byte)letter]);
    }

    private static FreezeGainsOptions FrozenOptions(
        string databasePath,
        string markerPath,
        string outputPath) => new()
    {
        Kind = "frozen",
        DatabasePath = databasePath,
        MarkerPath = markerPath,
        OutputPath = outputPath
    };

    private FreezeGainsOptions PilotOptions(
        string databasePath,
        string? markerPath,
        string outputPath) => new()
    {
        Kind = "pilot",
        DatabasePath = databasePath,
        MarkerPath = markerPath ?? NoMarkerPath,
        OutputPath = outputPath
    };

    [Fact]
    public async Task Frozen_DoesNotUseTaggedCalibrationSessions()
    {
        await WriteCalibrationAsync(
            Observation("cal-a", 0),
            Observation("cal-a", 1),
            Observation("cal-b", 0),
            Observation("cal-b", 1),
            Tagged(Observation("tagged", 0)),
            Tagged(Observation("tagged", 1)));

        var markerPath = WriteMarker();

        var result = await FreezeGains.FreezeAsync(
            FrozenOptions(DatabasePath, markerPath, FrozenPath));

        Assert.Equal(["cal-a", "cal-b"], result.SessionIds);
        Assert.Equal(4, result.ObservationCount);
    }

    [Fact]
    public async Task Pilot_DoesNotUseTaggedCalibrationSessions()
    {
        await WriteCalibrationAsync(
            Observation("cal-a", 0),
            Observation("cal-a", 1),
            Observation("cal-b", 0),
            Observation("cal-b", 1),
            Tagged(Observation("tagged", 0)),
            Tagged(Observation("tagged", 1)));

        var result = await FreezeGains.FreezeAsync(
            PilotOptions(DatabasePath, markerPath: null, PilotPath));

        Assert.Equal(["cal-a", "cal-b"], result.SessionIds);
        Assert.Equal(4, result.ObservationCount);
    }

    private static TrainingObservation Tagged(TrainingObservation observation) =>
        observation with
        {
            ExclusionReason =
                StudyExclusionReasons.PointerConfinementUnavailable
        };

    [Fact]
    public async Task Frozen_WithoutARegistrationMarker_RefusesNamingTheCheck()
    {
        await WriteTwoCalibrationSessionsAsync();

        var missing = Path.Combine(_directory, "nowhere", "v0.4-registration.json");

        var exception = await Assert.ThrowsAsync<FreezeGainsException>(
            () => FreezeGains.FreezeAsync(
                FrozenOptions(DatabasePath, missing, FrozenPath)));

        Assert.Equal(FreezeRefusal.NoRegistrationMarker, exception.Check);
        Assert.Contains(
            "no registration marker",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(FrozenPath));
    }

    [Fact]
    public async Task Frozen_WithTheProtocolEditedAfterRegistration_RefusesNamingTheCheck()
    {
        await WriteTwoCalibrationSessionsAsync();

        var markerPath = WriteMarker(protocol: "# protocol as registered\n");

        // The marker still names the registered hash, but the file changed.
        File.WriteAllText(
            Path.Combine(
                Path.GetDirectoryName(markerPath)!,
                StudyRegistrationFile.ProtocolFileName),
            "# protocol, edited after registration\n");

        var exception = await Assert.ThrowsAsync<FreezeGainsException>(
            () => FreezeGains.FreezeAsync(
                FrozenOptions(DatabasePath, markerPath, FrozenPath)));

        Assert.Equal(FreezeRefusal.ProtocolHashMismatch, exception.Check);
        Assert.Contains(
            "protocol hash mismatch",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(FrozenPath));
    }

    [Fact]
    public async Task Frozen_RefusesToOverwriteAnExistingFreeze()
    {
        await WriteTwoCalibrationSessionsAsync();
        var markerPath = WriteMarker();

        var first = await FreezeGains.FreezeAsync(
            FrozenOptions(DatabasePath, markerPath, FrozenPath));

        var before = File.ReadAllBytes(FrozenPath);

        var exception = await Assert.ThrowsAsync<FreezeGainsException>(
            () => FreezeGains.FreezeAsync(
                FrozenOptions(DatabasePath, markerPath, FrozenPath)));

        Assert.Equal(FreezeRefusal.OutputExists, exception.Check);
        Assert.Contains(
            "already exists",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, File.ReadAllBytes(FrozenPath));
        Assert.Equal(first.GainsHash, FreezeGains.Describe(first)
            .Split('\n')
            .Single(x => x.StartsWith("gains hash:", StringComparison.Ordinal))
            .Split(':', 2)[1]
            .Trim());
    }

    [Fact]
    public async Task Pilot_WithARegistrationMarker_Refuses()
    {
        await WriteTwoCalibrationSessionsAsync();
        var markerPath = WriteMarker();

        var exception = await Assert.ThrowsAsync<FreezeGainsException>(
            () => FreezeGains.FreezeAsync(
                PilotOptions(DatabasePath, markerPath, PilotPath)));

        Assert.Equal(FreezeRefusal.PilotNotAllowed, exception.Check);
        Assert.Contains(
            "Pilot mode is unavailable",
            exception.Message,
            StringComparison.Ordinal);
        Assert.False(File.Exists(PilotPath));
    }

    [Fact]
    public async Task Pilot_WithoutAMarker_WritesUnfrozenPilotGains()
    {
        await WriteTwoCalibrationSessionsAsync();

        var result = await FreezeGains.FreezeAsync(
            PilotOptions(DatabasePath, markerPath: null, PilotPath));

        Assert.Equal("pilot", result.Kind);
        Assert.Equal(Path.GetFullPath(PilotPath), result.OutputPath);
        Assert.Equal(["cal-a", "cal-b"], result.SessionIds);
        Assert.Equal(4, result.ObservationCount);
        Assert.Null(result.RegistrationFileHash);

        var pilot = LabGainFiles.TryLoadPilot(PilotPath);

        Assert.NotNull(pilot);
        Assert.False(pilot.IsFrozen);
        Assert.Equal(PilotLabGains.UnfrozenLabel, pilot.Label);
        Assert.Equal(result.GainsHash, pilot.GainsHash);

        // Pilot output can never stand in for study gains.
        Assert.Throws<InvalidOperationException>(
            () => LabGainFiles.TryLoadFrozen(PilotPath));
    }

    [Fact]
    public async Task Pilot_IsDeterministicAcrossRuns()
    {
        await WriteTwoCalibrationSessionsAsync();

        var first = await FreezeGains.FreezeAsync(
            PilotOptions(DatabasePath, markerPath: null, PilotPath));
        var firstBytes = File.ReadAllBytes(PilotPath);

        var second = await FreezeGains.FreezeAsync(
            PilotOptions(DatabasePath, markerPath: null, PilotPath));
        var secondBytes = File.ReadAllBytes(PilotPath);

        Assert.Equal(first.GainsHash, second.GainsHash);
        Assert.Equal(first.SessionIds, second.SessionIds);
        Assert.Equal(firstBytes, secondBytes);
    }

    [Fact]
    public async Task Pilot_WithoutEligibleCalibrationSessions_Refuses()
    {
        // Experimental rows and a non-study session never enter the fit.
        await WriteCalibrationAsync(
            Observation("exp-1", 0, condition: StudyCondition.B,
                phase: StudyPhase.Experimental),
            Observation("exp-2", 0, condition: StudyCondition.D,
                phase: StudyPhase.Experimental));

        var exception = await Assert.ThrowsAsync<FreezeGainsException>(
            () => FreezeGains.FreezeAsync(
                PilotOptions(DatabasePath, markerPath: null, PilotPath)));

        Assert.Equal(FreezeRefusal.NoEligibleSessions, exception.Check);
        Assert.Contains(
            "calibration sessions",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(PilotPath));
    }

    [Fact]
    public async Task Frozen_RoundTripsThroughTheGainFilesAndTheStudyGate()
    {
        await WriteTwoCalibrationSessionsAsync();
        var markerPath = WriteMarker();
        var marker = StudyRegistrationFile.Load(markerPath);

        var result = await FreezeGains.FreezeAsync(
            FrozenOptions(DatabasePath, markerPath, FrozenPath));

        Assert.Equal(marker.FileHash, result.RegistrationFileHash);

        var description = FreezeGains.Describe(result);

        Assert.Contains(result.GainsHash, description, StringComparison.Ordinal);
        Assert.Contains(
            marker.FileHash,
            description,
            StringComparison.Ordinal);
        Assert.Contains("cal-a", description, StringComparison.Ordinal);
        Assert.Contains("cal-b", description, StringComparison.Ordinal);
        Assert.Contains(
            Path.GetFullPath(FrozenPath),
            description,
            StringComparison.Ordinal);

        var loaded = LabGainFiles.TryLoadFrozen(FrozenPath);

        Assert.NotNull(loaded);
        Assert.Equal(result.GainsHash, loaded.GainsHash);
        Assert.Equal(marker.FileHash, loaded.Inputs.RegistrationFileHash);

        var decision = StudyGainGate.ForStudy(loaded, marker);

        Assert.True(decision.IsAllowed);
        Assert.False(decision.IsPilot);
        Assert.NotNull(decision.Gains);

        // A different marker on disk must refuse the frozen file.
        var otherMarker = StudyRegistrationFile.Load(
            WriteMarker(directoryName: "registration-b", protocol: "# other\n"));

        Assert.Equal(
            StudyGainCheck.RegistrationMarkerMismatch,
            StudyGainGate.ForStudy(loaded, otherMarker).Check);
    }

    [Fact]
    public async Task RunAsync_FreezesGainsAndReportsTheResolvedPath()
    {
        await WriteTwoCalibrationSessionsAsync();
        var markerPath = WriteMarker();

        var exitCode = await ResearchApplication.RunAsync(
        [
            "freeze-gains",
            "--kind", "frozen",
            "--db", DatabasePath,
            "--marker", markerPath,
            "--out", FrozenPath
        ]);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(FrozenPath));
        Assert.NotNull(LabGainFiles.TryLoadFrozen(FrozenPath));
    }

    [Fact]
    public async Task RunAsync_ReportsRefusalsAsANonZeroExit()
    {
        await WriteTwoCalibrationSessionsAsync();

        var missingMarker = await ResearchApplication.RunAsync(
        [
            "freeze-gains",
            "--kind", "frozen",
            "--db", DatabasePath,
            "--marker", Path.Combine(_directory, "absent.json"),
            "--out", FrozenPath
        ]);

        Assert.Equal(1, missingMarker);

        var noDatabase = await ResearchApplication.RunAsync(
        [
            "freeze-gains",
            "--kind", "pilot",
            "--out", PilotPath
        ]);

        Assert.Equal(1, noDatabase);
        Assert.False(File.Exists(FrozenPath));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may briefly hold the file; temp output is disposable.
        }
    }
}
