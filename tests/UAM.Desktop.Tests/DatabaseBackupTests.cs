using Microsoft.Data.Sqlite;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The local-data safety net: a copy before a new version opens the database,
/// an export to a chosen path, and a restore that keeps the file it replaces.
/// </summary>
public sealed class DatabaseBackupTests : IDisposable
{
    private static readonly DateTime Now =
        new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory;
    private readonly string _databasePath;
    private readonly UamApplicationOptions _options;

    public DatabaseBackupTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "uam-backup-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _options = new UamApplicationOptions { DatabasePath = _databasePath };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A file still held by a test host is not a failure.
        }
    }

    private static TrainingObservation Observation(string sessionId, int index) => new()
    {
        SessionId = sessionId,
        GameId = "valorant",
        ScenarioId = "gridshot",
        TimestampUtc = Now.AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.12,
        AcquisitionTimeMs = 320,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private async Task SeedAsync(string sessionId, int count = 3)
    {
        await using var store = new TrainingStore(_databasePath);
        await store.InitializeAsync();

        await store.SaveObservationsAsync(
            Enumerable.Range(0, count)
                .Select(index => Observation(sessionId, index))
                .ToList());
    }

    private static async Task<int> SessionCountAsync(string databasePath)
    {
        await using var store = new TrainingStore(databasePath);
        return (await store.GetSessionsAsync()).Count;
    }

    [Fact]
    public async Task FirstStartAfterAnUpgradeCopiesTheFileAndRecordsTheVersion()
    {
        await SeedAsync("session-a");

        var service = new DatabaseMaintenanceService(_options);
        var backup = service.EnsureUpgradeBackup("1.2.2");

        Assert.NotNull(backup);
        Assert.True(File.Exists(backup));
        Assert.Equal(1, await SessionCountAsync(backup!));
        Assert.Equal(
            "1.2.2",
            File.ReadAllText(
                DatabaseMaintenanceService.VersionMarkerPathFor(_databasePath)));
    }

    [Fact]
    public async Task ASecondStartOfTheSameVersionCopiesNothing()
    {
        await SeedAsync("session-a");

        var service = new DatabaseMaintenanceService(_options);
        Assert.NotNull(service.EnsureUpgradeBackup("1.2.2"));
        Assert.Null(service.EnsureUpgradeBackup("1.2.2"));

        Assert.Single(BackupFiles());
    }

    [Fact]
    public async Task ANewerVersionCopiesTheFileAgainAndNamesTheOldOne()
    {
        await SeedAsync("session-a");

        var service = new DatabaseMaintenanceService(_options);
        service.EnsureUpgradeBackup("1.2.2");
        var second = service.EnsureUpgradeBackup("1.3.0");

        Assert.NotNull(second);
        Assert.Contains(
            "before-1.2.2",
            Path.GetFileName(second),
            StringComparison.Ordinal);
        Assert.Equal(2, BackupFiles().Length);
    }

    [Fact]
    public async Task AFirstStartWithoutAVersionMarkerStillCopiesTheFile()
    {
        await SeedAsync("session-a");

        var backup = new DatabaseMaintenanceService(_options)
            .EnsureUpgradeBackup("1.2.2");

        // Every install that predates this feature has no marker, so the
        // previous version is unknown and the copy says so.
        Assert.NotNull(backup);
        Assert.Contains(
            "before-previous",
            Path.GetFileName(backup),
            StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingDatabaseIsNotAnUpgrade()
    {
        Assert.Null(
            new DatabaseMaintenanceService(_options).EnsureUpgradeBackup("1.2.2"));
        Assert.False(
            File.Exists(DatabaseMaintenanceService.VersionMarkerPathFor(_databasePath)));
    }

    [Fact]
    public async Task ExportWritesACopyThatOpensWithTheSameRows()
    {
        await SeedAsync("session-a", 4);

        var viewModel = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options));

        var target = Path.Combine(_directory, "exported", "my-data.db");
        await viewModel.ExportDataAsync(target);

        Assert.False(viewModel.HasError);
        Assert.Contains("Exported your data to", viewModel.StatusMessage);
        Assert.Equal(4, (await SavedRowsAsync(target)));
        Assert.Equal(4, (await SavedRowsAsync(_databasePath)));
    }

    [Fact]
    public async Task RestoreReplacesTheDataAndKeepsTheFileItReplaced()
    {
        await SeedAsync("session-a");
        var service = new DatabaseMaintenanceService(_options);
        var copy = await service.BackupAsync(Path.Combine(_directory, "copy.db"));

        await SeedAsync("session-b");

        var result = await service.RestoreAsync(copy);

        Assert.Equal(1, result.SessionCount);
        Assert.NotNull(result.ReplacedCopyPath);
        Assert.True(File.Exists(result.ReplacedCopyPath!));

        // The live file is the restored copy, and the kept file holds what the
        // restore took away.
        Assert.Equal(1, await SessionCountAsync(_databasePath));
        Assert.Equal(2, await SessionCountAsync(result.ReplacedCopyPath!));
    }

    [Fact]
    public async Task RestoreThroughThePageNamesTheKeptCopy()
    {
        await SeedAsync("session-a");
        var service = new DatabaseMaintenanceService(_options);
        var copy = await service.BackupAsync(Path.Combine(_directory, "copy.db"));
        await SeedAsync("session-b");

        var viewModel = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: service);

        await viewModel.RestoreDataAsync(copy);

        Assert.False(viewModel.HasError);
        Assert.Contains("Restored your data from", viewModel.StatusMessage);
        Assert.Contains("is kept as", viewModel.StatusMessage);
        Assert.Contains("Restart UAM", viewModel.StatusMessage);
    }

    [Fact]
    public async Task RestoreRefusesAFileThatIsNotADatabaseAndKeepsTheLiveOne()
    {
        await SeedAsync("session-a");
        var junk = Path.Combine(_directory, "notes.db");
        await File.WriteAllTextAsync(junk, "not a database");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new DatabaseMaintenanceService(_options).RestoreAsync(junk));

        Assert.Contains("not a readable SQLite database", error.Message);
        Assert.Equal(1, await SessionCountAsync(_databasePath));
    }

    [Fact]
    public async Task RestoreRefusesADatabaseWithoutTheAppTables()
    {
        await SeedAsync("session-a");

        var other = Path.Combine(_directory, "other.db");
        await using (var connection = new SqliteConnection($"Data Source={other}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE SomethingElse (Id TEXT)";
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new DatabaseMaintenanceService(_options).RestoreAsync(other));

        Assert.Contains("'TrainingSessions'", error.Message);
        Assert.Equal(1, await SessionCountAsync(_databasePath));
    }

    [Fact]
    public async Task RestoreForgetsTheVersionMarkerSoTheNextStartCopiesTheFile()
    {
        await SeedAsync("session-a");
        var service = new DatabaseMaintenanceService(_options);
        var copy = await service.BackupAsync(Path.Combine(_directory, "copy.db"));
        service.EnsureUpgradeBackup("1.2.2");

        await service.RestoreAsync(copy);

        Assert.False(
            File.Exists(DatabaseMaintenanceService.VersionMarkerPathFor(_databasePath)));
        Assert.NotNull(service.EnsureUpgradeBackup("1.2.2"));
    }

    [Fact]
    public void TheUpgradeCopyIsShownInSettings()
    {
        var viewModel = new SettingsViewModel(
            _options with { UpgradeBackupPath = "/tmp/uam-backup-before-1.2.1.db" },
            new FakeDashboardService());

        Assert.True(viewModel.HasUpgradeBackup);
        Assert.Contains(
            "/tmp/uam-backup-before-1.2.1.db",
            viewModel.UpgradeBackupMessage);
    }

    [Fact]
    public void SettingsHidesTheUpgradeCopyWhenThereIsNone()
    {
        var viewModel = new SettingsViewModel(_options, new FakeDashboardService());

        Assert.False(viewModel.HasUpgradeBackup);
        Assert.Empty(viewModel.UpgradeBackupMessage);
    }

    private string[] BackupFiles()
    {
        return Directory.GetFiles(
            _directory,
            "uam-backup-*.db",
            SearchOption.TopDirectoryOnly);
    }

    private static async Task<int> SavedRowsAsync(string databasePath)
    {
        await using var store = new TrainingStore(databasePath);
        await store.InitializeAsync();
        return (await store.LoadObservationsAsync()).Count;
    }
}
