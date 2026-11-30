using System.Security.Cryptography;
using UAM.Application;
using UAM.Core.Models;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol sections 13.1, 14.8 and 16.1: an experimental session may start
/// only with the freezer's stored output, and only when the registration marker
/// hash recorded in that output still matches the marker on disk. The refusal
/// names the check that failed. Pilot gains are a separate record with no marker
/// hash, so they can never pass the study check.
/// </summary>
public sealed class StudyGainGateTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-study-gain-gate-tests",
        Guid.NewGuid().ToString("N"));

    public StudyGainGateTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private static LabGainSet StudyGains() => new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + x * 0.01),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.01)
    };

    private StudyRegistration Registration(string name, string protocolBody)
    {
        var directory = Path.Combine(_directory, name);

        Directory.CreateDirectory(directory);

        var protocol = Path.Combine(directory, "v0.4-protocol.md");

        File.WriteAllText(protocol, protocolBody);

        var protocolHash = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(protocol)));
        var dummy = new string('a', 64);
        var path = Path.Combine(directory, "v0.4-registration.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "studyId": "uam-v0.4",
              "registeredAtUtc": "2026-12-01T00:00:00Z",
              "registrationCommit": "{{name}}",
              "protocolSha256": "{{protocolHash}}",
              "thresholdsSha256": "{{dummy}}",
              "analysisScriptSha256": "{{dummy}}",
              "analysisConfigSha256": "{{dummy}}",
              "fixturesSha256": { "fixtures/a.json": "{{dummy}}" }
            }
            """);

        return StudyRegistrationFile.Load(path);
    }

    private static FrozenLabGains Frozen(
        StudyRegistration? marker,
        LabGainSet? gains = null)
    {
        var set = gains ?? StudyGains();

        return new FrozenLabGains
        {
            Gains = set,
            GainsHash = set.ComputeHash(),
            Inputs = new LabGainFreezeInputs
            {
                StudyId = StudyIds.UamV04,
                SessionCount = 2,
                SessionIds = ["cal-a", "cal-b"],
                ObservationCount = 20,
                RegistrationFileHash = marker?.FileHash
            }
        };
    }

    private static PilotLabGains PilotGains()
    {
        var set = StudyGains() with
        {
            GlobalGain = 1.0,
            DirectionalGains = Enumerable.Range(0, 8)
                .ToDictionary(x => x, x => 1.0 + x * 0.02)
        };

        return new PilotLabGains
        {
            Gains = set,
            SessionIds = ["cal-a", "cal-b"],
            ObservationCount = 20
        };
    }

    [Fact]
    public void StudyGains_WithoutAFrozenSet_NameTheMissingGainSet()
    {
        var marker = Registration("marker-a", "# protocol a\n");

        var decision = StudyGainGate.ForStudy(null, marker);

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.NoGainSet, decision.Check);
        Assert.Contains("No frozen gain set", decision.Message);
        Assert.Null(decision.Gains);
    }

    [Fact]
    public void StudyGains_WithoutARegistrationMarker_NameTheMissingMarker()
    {
        var marker = Registration("marker-a", "# protocol a\n");

        var decision = StudyGainGate.ForStudy(Frozen(marker), null);

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.NoRegistrationMarker, decision.Check);
        Assert.Contains("No registration marker", decision.Message);
    }

    [Fact]
    public void StudyGains_FromAFileWithoutAMarkerHash_AreRefused()
    {
        // A frozen record with no recorded marker hash is not study output,
        // and a pilot-derived set can never be promoted by adding a marker.
        var decision = StudyGainGate.ForStudy(
            Frozen(marker: null),
            Registration("marker-a", "# protocol a\n"));

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.NoRegistrationMarker, decision.Check);
        Assert.Contains("No registration marker hash", decision.Message);
    }

    [Fact]
    public void StudyGains_WithADifferentMarker_NameTheHashMismatch()
    {
        var marker = Registration("marker-a", "# protocol a\n");
        var other = Registration("marker-b", "# protocol b\n");

        Assert.NotEqual(marker.FileHash, other.FileHash);

        var decision = StudyGainGate.ForStudy(Frozen(marker), other);

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.RegistrationMarkerMismatch, decision.Check);
        Assert.Contains("Registration marker hash mismatch", decision.Message);
        Assert.Contains(marker.FileHash[..8], decision.Message);
        Assert.Contains(other.FileHash[..8], decision.Message);
    }

    [Fact]
    public void StudyGains_WithTheMatchingMarker_Pass()
    {
        var marker = Registration("marker-a", "# protocol a\n");
        var frozen = Frozen(marker);

        var decision = StudyGainGate.ForStudy(frozen, marker);

        Assert.True(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.Passed, decision.Check);
        Assert.False(decision.IsPilot);
        Assert.Equal(marker.FileHash, decision.RegistrationFileHash);
        Assert.Equal(
            frozen.Gains.ComputeHash(),
            decision.Gains!.ComputeHash());
    }

    [Fact]
    public void PilotGains_AreUnavailableOnceARegistrationMarkerExists()
    {
        var marker = Registration("marker-a", "# protocol a\n");

        var decision = StudyGainGate.ForPilot(PilotGains(), marker);

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.PilotNotAllowed, decision.Check);
        Assert.Contains("Pilot mode is unavailable", decision.Message);
        Assert.Null(decision.Gains);
    }

    [Fact]
    public void PilotGains_PassWithoutAMarkerAndCarryNoMarkerHash()
    {
        var decision = StudyGainGate.ForPilot(PilotGains(), null);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.IsPilot);
        Assert.Null(decision.RegistrationFileHash);
        Assert.Contains("pilot", decision.Label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PilotGains_WithoutAPilotSet_NameTheMissingPilotSet()
    {
        var decision = StudyGainGate.ForPilot(null, null);

        Assert.False(decision.IsAllowed);
        Assert.Equal(StudyGainCheck.NoGainSet, decision.Check);
        Assert.Contains("No pilot gain set", decision.Message);
    }

    [Fact]
    public void GainFiles_RoundTripTheFrozenGainsAndTheirMarkerHash()
    {
        var marker = Registration("marker-a", "# protocol a\n");
        var frozen = Frozen(marker);
        var path = Path.Combine(_directory, "v0.4-frozen-gains.json");

        LabGainFiles.SaveFrozen(frozen, path);

        var loaded = LabGainFiles.TryLoadFrozen(path);

        Assert.NotNull(loaded);
        Assert.Equal(frozen.GainsHash, loaded!.GainsHash);
        Assert.Equal(
            frozen.Gains.ComputeHash(),
            loaded.Gains.ComputeHash());
        Assert.Equal(marker.FileHash, loaded.Inputs.RegistrationFileHash);
        Assert.Equal(["cal-a", "cal-b"], loaded.Inputs.SessionIds);
        Assert.Equal(StudyIds.UamV04, loaded.Inputs.StudyId);
    }

    [Fact]
    public void GainFiles_KeepPilotFilesOutOfTheFrozenSlot()
    {
        var frozenPath = Path.Combine(_directory, "frozen.json");
        var pilotPath = Path.Combine(_directory, "pilot.json");

        LabGainFiles.SaveFrozen(Frozen(Registration("m", "# p\n")), frozenPath);
        LabGainFiles.SavePilot(PilotGains(), pilotPath);

        Assert.Throws<InvalidOperationException>(
            () => LabGainFiles.TryLoadFrozen(pilotPath));
        Assert.Throws<InvalidOperationException>(
            () => LabGainFiles.TryLoadPilot(frozenPath));
    }

    [Fact]
    public void GainFiles_RejectAFrozenFileWhoseGainsDoNotMatchItsHash()
    {
        var frozen = Frozen(Registration("marker-a", "# protocol a\n"));
        var path = Path.Combine(_directory, "frozen.json");

        LabGainFiles.SaveFrozen(frozen, path);

        var json = File.ReadAllText(path);

        File.WriteAllText(
            path,
            json.Replace(
                frozen.GainsHash,
                new string('0', 64),
                StringComparison.Ordinal));

        Assert.Throws<InvalidOperationException>(
            () => LabGainFiles.TryLoadFrozen(path));
    }

    [Fact]
    public void GainFiles_WithoutAFileMeanNoGainSet()
    {
        Assert.Null(LabGainFiles.TryLoadFrozen(
            Path.Combine(_directory, "absent.json")));
        Assert.Null(LabGainFiles.TryLoadPilot(
            Path.Combine(_directory, "absent.json")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp output is disposable.
        }
    }
}
