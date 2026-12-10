using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Desktop.Tests;

/// <summary>
/// The profile export formats and the saved copies that let a user undo a bad
/// tweak. These run against a real SQLite file, because the snapshot happens
/// inside the only write path of the store.
/// </summary>
public sealed class ProfileExportAndRevisionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-profile-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ProfileExportAndRevisionTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private TrainingStoreFactory Factory => new(_databasePath);

    private ProfileService Service => new(
        Factory,
        new UamApplicationOptions { DatabasePath = _databasePath });

    private static GameProfile Profile(
        string gameId,
        double sector0,
        double sector1)
    {
        return new GameProfile
        {
            GameId = gameId,
            Dpi = 800,
            InGameSensitivity = 0.4,
            DirectionalGains = new Dictionary<int, double>
            {
                [0] = sector0,
                [1] = sector1,
                [2] = 1.0,
                [3] = 1.0,
                [4] = 1.0,
                [5] = 1.0,
                [6] = 1.0,
                [7] = 1.0
            },
            SpeedGains = new Dictionary<SpeedBand, double>
            {
                [SpeedBand.Slow] = 1.0,
                [SpeedBand.Medium] = 0.99,
                [SpeedBand.Fast] = 1.0
            },
            UpdatedAtUtc = Samples.Now
        };
    }

    private static ApprovedProfile Approved(
        string id,
        string gameId,
        double sector0,
        double sector1,
        int minutes)
    {
        return new ApprovedProfile
        {
            Id = id,
            GameId = gameId,
            RecommendationId = "rec_" + id,
            Profile = Profile(gameId, sector0, sector1),
            ApprovedBy = "tester",
            ApprovedAtUtc = Samples.Now.AddMinutes(minutes)
        };
    }

    private async Task SeedAsync(params ApprovedProfile[] profiles)
    {
        await using var store = await Factory.CreateAsync();

        foreach (var profile in profiles)
        {
            await store.SaveApprovedProfileAsync(profile);
        }
    }

    // ---- Export formats -------------------------------------------------

    [Fact]
    public void Json_IsTheCanonicalFormat()
    {
        var text = ProfileExportFormatter.Serialize(
            Profile("valorant", 0.98, 1.02),
            ProfileExportFormat.Json);

        Assert.Contains("valorant", text);
        Assert.Contains("0.98", text);
    }

    [Fact]
    public void Toml_CarriesTheSameValuesInNamedTables()
    {
        var text = ProfileExportFormatter.Serialize(
            Profile("valorant", 0.98, 1.02),
            ProfileExportFormat.Toml);

        Assert.Contains("gameId = \"valorant\"", text);
        Assert.Contains("[directionalGains]", text);
        Assert.Contains("right = 0.98", text);
        Assert.Contains("upperRight = 1.02", text);
        Assert.Contains("[speedGains]", text);
        Assert.Contains("medium = 0.99", text);
    }

    [Fact]
    public void Ini_UsesPlainSectionsAndKeys()
    {
        var text = ProfileExportFormatter.Serialize(
            Profile("valorant", 0.98, 1.02),
            ProfileExportFormat.Ini);

        Assert.Contains("[profile]", text);
        Assert.Contains("gameId=valorant", text);
        Assert.Contains("[directionalGains]", text);
        Assert.Contains("right=0.98", text);
        Assert.Contains("[speedGains]", text);
        Assert.Contains("medium=0.99", text);
    }

    [Theory]
    [InlineData("JSON", ProfileExportFormat.Json)]
    [InlineData(" toml ", ProfileExportFormat.Toml)]
    [InlineData("Ini", ProfileExportFormat.Ini)]
    public void TryParse_AcceptsKnownNames(string text, ProfileExportFormat expected)
    {
        Assert.True(ProfileExportFormatter.TryParse(text, out var format));
        Assert.Equal(expected, format);
    }

    [Fact]
    public void TryParse_RejectsOtherNames()
    {
        Assert.False(ProfileExportFormatter.TryParse("yaml", out _));
    }

    [Theory]
    [InlineData(ProfileExportFormat.Json, ".json")]
    [InlineData(ProfileExportFormat.Toml, ".toml")]
    [InlineData(ProfileExportFormat.Ini, ".ini")]
    public void FileExtension_FollowsTheFormat(
        ProfileExportFormat format,
        string expected)
    {
        Assert.Equal(expected, ProfileExportFormatter.FileExtension(format));
    }

    // ---- Service export -------------------------------------------------

    [Fact]
    public async Task Export_WritesTheChosenFormatToDisk()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.98, 1.0, 0));
        var path = Path.Combine(_directory, "out", "profile.ini");

        var written = await Service.ExportAsync(
            "valorant",
            path,
            format: ProfileExportFormat.Ini);

        Assert.True(File.Exists(written));
        var text = await File.ReadAllTextAsync(written);
        Assert.Contains("[profile]", text);
        Assert.Contains("right=0.98", text);
    }

    [Fact]
    public async Task Export_RefusesAProfileThatWasNeverApproved()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service.ExportAsync(
                "cs2",
                Path.Combine(_directory, "cs2.json")));

        Assert.Contains("must be approved", error.Message);
    }

    // ---- Revisions ------------------------------------------------------

    [Fact]
    public async Task OverwritingAProfile_KeepsTheReplacedCopy()
    {
        await SeedAsync(
            Approved("prf_first", "valorant", 0.90, 1.0, 0),
            Approved("prf_second", "valorant", 0.95, 1.06, 1));

        var revision = Assert.Single(await Service.GetRevisionsAsync("valorant"));

        Assert.Equal("prf_first", revision.SourceProfileId);
        Assert.Equal(0.90, revision.Profile.DirectionalGains[0]);
        Assert.Equal(1.0, revision.Profile.DirectionalGains[1]);
        Assert.Equal(ProfileRevisionReasons.Superseded, revision.Reason);
    }

    [Fact]
    public async Task OnlyTheFirstProfileForAGame_HasNoRevision()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.90, 1.0, 0));

        Assert.Empty(await Service.GetRevisionsAsync("valorant"));
    }

    [Fact]
    public async Task Restore_MakesTheOldCopyCurrent_AndKeepsTheReplacedOne()
    {
        await SeedAsync(
            Approved("prf_first", "valorant", 0.90, 1.0, 0),
            Approved("prf_second", "valorant", 0.95, 1.06, 1));

        var revision = Assert.Single(await Service.GetRevisionsAsync("valorant"));

        var restored = await Service.RestoreRevisionAsync("valorant", revision.Id);

        Assert.Equal(0.90, restored.Profile.DirectionalGains[0]);
        Assert.Equal(1.0, restored.Profile.DirectionalGains[1]);

        var current = await Service.GetProfileAsync("valorant");
        Assert.Equal(restored.Id, current?.Id);
        Assert.Equal(0.90, current?.Profile.DirectionalGains[0]);

        // The revert is itself reversible: the profile it replaced is now a
        // saved copy too.
        var revisions = await Service.GetRevisionsAsync("valorant");
        Assert.Equal(2, revisions.Count);
        Assert.Contains(
            revisions,
            x => x.Profile.DirectionalGains[0] == 0.95 &&
                 x.Profile.DirectionalGains[1] == 1.06);
    }

    [Fact]
    public async Task Restore_RejectsARevisionOfAnotherGame()
    {
        await SeedAsync(
            Approved("prf_first", "valorant", 0.90, 1.0, 0),
            Approved("prf_second", "valorant", 0.95, 1.06, 1));

        var revision = Assert.Single(await Service.GetRevisionsAsync("valorant"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service.RestoreRevisionAsync("cs2", revision.Id));

        Assert.Contains("belongs to 'valorant'", error.Message);
    }

    [Fact]
    public async Task Restore_UnknownRevision_IsReported()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => Service.RestoreRevisionAsync("valorant", "rev_missing"));
    }

    // ---- Clone ----------------------------------------------------------

    [Fact]
    public async Task Clone_CopiesTheGainsToASecondGameId()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.95, 1.06, 0));

        var cloned = await Service.CloneProfileAsync("valorant", "valorant-casual");

        Assert.Equal("valorant-casual", cloned.GameId);
        Assert.True(cloned.IsManuallyEdited);

        var copy = await Service.GetProfileAsync("valorant-casual");
        Assert.Equal(0.95, copy?.Profile.DirectionalGains[0]);
        Assert.Equal(1.06, copy?.Profile.DirectionalGains[1]);

        var source = await Service.GetProfileAsync("valorant");
        Assert.Equal("prf_first", source?.Id);
    }

    [Fact]
    public async Task Clone_NeedsADifferentGameId()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.95, 1.06, 0));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Service.CloneProfileAsync("valorant", "VALORANT"));
    }

    [Fact]
    public async Task Clone_NeedsAnApprovedSource()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service.CloneProfileAsync("cs2", "cs2-casual"));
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
