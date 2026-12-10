using UAM.Cli;
using UAM.Core.Models;
using UAM.Data;

namespace UAM.Cli.Tests;

/// <summary>
/// The `profile` commands. They reach only approved profiles, and they write the
/// same files the Game Profiles page writes.
/// </summary>
public sealed class ProfileCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-cli-profile-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public ProfileCommandTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    private static ApprovedProfile Approved(
        string id,
        string gameId,
        double sector0,
        int minutes)
    {
        return new ApprovedProfile
        {
            Id = id,
            GameId = gameId,
            RecommendationId = "rec_" + id,
            Profile = new GameProfile
            {
                GameId = gameId,
                Dpi = 800,
                InGameSensitivity = 0.4,
                DirectionalGains = new Dictionary<int, double>
                {
                    [0] = sector0,
                    [1] = 1.0,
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
                    [SpeedBand.Medium] = 1.0,
                    [SpeedBand.Fast] = 1.0
                },
                UpdatedAtUtc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)
            },
            ApprovedAtUtc = new DateTime(
                2026,
                12,
                1,
                12,
                0,
                0,
                DateTimeKind.Utc).AddMinutes(minutes)
        };
    }

    private async Task SeedAsync(params ApprovedProfile[] profiles)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        foreach (var profile in profiles)
        {
            await store.SaveApprovedProfileAsync(profile);
        }
    }

    [Fact]
    public async Task Export_WritesTomlWhenAsked()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.98, 0));
        var path = Path.Combine(_directory, "valorant.toml");

        var exit = await CliApplication.RunAsync(
        [
            "profile", "export",
            "--game", "valorant",
            "--format", "toml",
            "--out", path,
            "--db", _databasePath
        ]);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(path));

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("[directionalGains]", text);
        Assert.Contains("right = 0.98", text);
    }

    [Fact]
    public async Task Export_RejectsAnUnknownFormat()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.98, 0));

        var exit = await CliApplication.RunAsync(
        [
            "profile", "export",
            "--game", "valorant",
            "--format", "yaml",
            "--db", _databasePath
        ]);

        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task Export_RefusesAnUnapprovedGame()
    {
        var exit = await CliApplication.RunAsync(
        [
            "profile", "export",
            "--game", "cs2",
            "--db", _databasePath
        ]);

        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task Revisions_ListsTheSavedCopies()
    {
        await SeedAsync(
            Approved("prf_first", "valorant", 0.90, 0),
            Approved("prf_second", "valorant", 0.95, 1));

        var exit = await CliApplication.RunAsync(
            ["profile", "revisions", "--game", "valorant", "--db", _databasePath]);

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task Clone_WritesASecondGameId()
    {
        await SeedAsync(Approved("prf_first", "valorant", 0.98, 0));

        var exit = await CliApplication.RunAsync(
        [
            "profile", "clone",
            "--game", "valorant",
            "--as", "valorant-casual",
            "--db", _databasePath
        ]);

        Assert.Equal(0, exit);

        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        var clone = await store.GetApprovedProfileAsync("valorant-casual");
        Assert.NotNull(clone);
        Assert.Equal(0.98, clone!.Profile.DirectionalGains[0]);
        Assert.True(clone.IsManuallyEdited);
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
