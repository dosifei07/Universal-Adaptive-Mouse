using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Automatic local backups: one dated copy per day beside the database, a
/// visible retention limit that only ever removes older automatic copies, and
/// an explicit off switch that stops both writing and cleanup.
/// </summary>
public sealed class AutomaticBackupTests : IDisposable
{
    private static readonly DateTime Day =
        new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-auto-backup-tests",
        Guid.NewGuid().ToString("N"));

    public AutomaticBackupTests()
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

    private DatabaseMaintenanceService Service =>
        new(new UamApplicationOptions { DatabasePath = DatabasePath });

    private async Task SeedAsync()
    {
        await using var store = new TrainingStore(DatabasePath);
        await store.InitializeAsync();
        await store.SaveObservationsAsync(
        [
            new TrainingObservation
            {
                SessionId = "session-a",
                GameId = "valorant",
                ScenarioId = "gridshot",
                TimestampUtc = Day,
                DirectionDegrees = 0,
                SpeedPixelsPerSecond = 650,
                SignedErrorRatio = 0.1,
                AcquisitionTimeMs = 300,
                Hit = true,
                MovementKind = MovementKind.Flick
            }
        ]);
    }

    private string[] AutomaticFiles() =>
        Directory.GetFiles(_directory, "uam-backup-auto-*.db")
            .Select(Path.GetFileName)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray()!;

    [Fact]
    public async Task Enabled_WritesOneDatedCopyPerDay()
    {
        await SeedAsync();
        var service = Service;

        var first = service.EnsureAutomaticBackup(enabled: true, 5, Day);

        Assert.True(first.Enabled);
        Assert.True(first.Created);
        Assert.Equal("uam-backup-auto-20261220-090000.db", Path.GetFileName(first.BackupPath));
        Assert.True(File.Exists(first.BackupPath));

        // The copy is a readable database with the stored session.
        await using (var store = new TrainingStore(first.BackupPath!))
        {
            Assert.Single(await store.GetSessionsAsync());
        }

        var sameDay = service.EnsureAutomaticBackup(enabled: true, 5, Day.AddHours(2));

        Assert.False(sameDay.Created);
        Assert.Null(sameDay.BackupPath);
        Assert.Single(AutomaticFiles());

        var nextDay = service.EnsureAutomaticBackup(enabled: true, 5, Day.AddDays(1));

        Assert.True(nextDay.Created);
        Assert.Equal(2, AutomaticFiles().Length);
    }

    [Fact]
    public async Task Retention_RemovesOnlyOlderAutomaticCopiesBeyondTheLimit()
    {
        await SeedAsync();
        var service = Service;

        var manual = Path.Combine(_directory, "uam-backup-20260101-000000.db");
        var beforeUpgrade = Path.Combine(_directory, "uam-backup-before-1.2.2-20260101-000000.db");
        var replaced = Path.Combine(_directory, "uam-backup-replaced-20260101-000000.db");
        var exported = Path.Combine(_directory, "my-export.db");

        foreach (var keep in new[] { manual, beforeUpgrade, replaced, exported })
        {
            File.WriteAllText(keep, "user file");
        }

        var removedTotal = 0;

        for (var day = 0; day < 5; day++)
        {
            removedTotal += service
                .EnsureAutomaticBackup(enabled: true, 3, Day.AddDays(day))
                .RemovedBackups.Count;
        }

        var remaining = AutomaticFiles();

        Assert.Equal(3, remaining.Length);
        Assert.Equal(
            [
                "uam-backup-auto-20261222-090000.db",
                "uam-backup-auto-20261223-090000.db",
                "uam-backup-auto-20261224-090000.db"
            ],
            remaining);
        Assert.Equal(2, removedTotal);

        // Manual, upgrade, restore-safety and exported files are never touched.
        Assert.True(File.Exists(manual));
        Assert.True(File.Exists(beforeUpgrade));
        Assert.True(File.Exists(replaced));
        Assert.True(File.Exists(exported));
    }

    [Fact]
    public async Task Disabled_WritesNothingAndRemovesNothing()
    {
        await SeedAsync();
        var service = Service;

        for (var day = 0; day < 4; day++)
        {
            service.EnsureAutomaticBackup(enabled: true, 1, Day.AddDays(day));
        }

        Assert.Single(AutomaticFiles());

        var result = service.EnsureAutomaticBackup(enabled: false, 1, Day.AddDays(5));

        Assert.False(result.Enabled);
        Assert.False(result.Created);
        Assert.Empty(result.RemovedBackups);
        Assert.Single(AutomaticFiles());
        Assert.Contains("off", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RetentionLimit_IsClampedToTheAllowedRange()
    {
        await SeedAsync();
        var service = Service;

        for (var day = 0; day < 4; day++)
        {
            service.EnsureAutomaticBackup(enabled: true, 0, Day.AddDays(day));
        }

        // 0 clamps up to the minimum of 1.
        Assert.Single(AutomaticFiles());

        for (var day = 0; day < 25; day++)
        {
            service.EnsureAutomaticBackup(enabled: true, 500, Day.AddDays(10 + day));
        }

        // 500 clamps down to the maximum of 20.
        Assert.Equal(20, AutomaticFiles().Length);
    }

    [Fact]
    public async Task MissingDatabase_DoesNothingAndDiscardsNoBackup()
    {
        var service = Service;

        var result = service.EnsureAutomaticBackup(enabled: true, 2, Day);

        Assert.False(result.Created);
        Assert.Empty(AutomaticFiles());
        Assert.Contains("No database", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Preferences_DefaultToOnWithFiveCopiesAndPersistChanges()
    {
        var path = DatabasePath;
        var preferences = BackupPreferences.ForDatabase(path);

        Assert.True(preferences.AutomaticBackupsEnabled);
        Assert.Equal(5, preferences.RetentionLimit);

        preferences.SetRetentionLimit(8);
        preferences.SetAutomaticBackupsEnabled(false);

        var reloaded = BackupPreferences.ForDatabase(path);

        Assert.False(reloaded.AutomaticBackupsEnabled);
        Assert.Equal(8, reloaded.RetentionLimit);

        reloaded.SetRetentionLimit(999);
        Assert.Equal(BackupPreferences.MaximumRetentionLimit, reloaded.RetentionLimit);

        reloaded.SetRetentionLimit(-4);
        Assert.Equal(BackupPreferences.MinimumRetentionLimit, reloaded.RetentionLimit);
    }

    [Fact]
    public void Preferences_BrokenFileFallsBackToDefaults()
    {
        File.WriteAllText(
            Path.Combine(_directory, BackupPreferences.FileName),
            "{not json");

        var preferences = BackupPreferences.ForDatabase(DatabasePath);

        Assert.True(preferences.AutomaticBackupsEnabled);
        Assert.Equal(5, preferences.RetentionLimit);
    }

    [Fact]
    public void DataPage_ToggleAndLimitAreVisibleAndPersisted()
    {
        var preferences = BackupPreferences.CreateInMemory();
        var viewModel = new DataViewModel(
            new UamApplicationOptions { DatabasePath = DatabasePath },
            new FakeDashboardService(),
            maintenance: null,
            dataManagement: null,
            backupPreferences: preferences);

        Assert.True(viewModel.AutomaticBackupsEnabled);
        Assert.Equal(5m, viewModel.AutomaticBackupRetention);
        Assert.Contains("newest 5", viewModel.AutomaticBackupSummaryText, StringComparison.Ordinal);
        Assert.Contains("keep 5 automatic copies", viewModel.AutomaticBackupLimitText, StringComparison.Ordinal);

        viewModel.AutomaticBackupRetention = 3;

        Assert.Equal(3, preferences.RetentionLimit);
        Assert.Equal(3m, viewModel.AutomaticBackupRetention);
        Assert.Contains("newest 3", viewModel.AutomaticBackupSummaryText, StringComparison.Ordinal);

        viewModel.AutomaticBackupsEnabled = false;

        Assert.False(preferences.AutomaticBackupsEnabled);
        Assert.False(viewModel.AutomaticBackupsEnabled);
        Assert.Contains("off", viewModel.AutomaticBackupSummaryText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No automatic copy", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}
