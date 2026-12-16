using Microsoft.Data.Sqlite;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Data;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 4 and 5: import history, exclusion undo/bulk, archive, atomic deletes
/// and database health/maintenance through the real SQLite store and the
/// Settings page view model.
/// </summary>
public sealed class DataManagementAndMaintenanceTests : IDisposable
{
    private static readonly DateTime Start =
        new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-data-management-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;
    private readonly UamApplicationOptions _options;
    private readonly TrainingStoreFactory _factory;

    public DataManagementAndMaintenanceTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _options = new UamApplicationOptions { DatabasePath = _databasePath };
        _factory = new TrainingStoreFactory(_databasePath);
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

    private static TrainingObservation Observation(
        string sessionId,
        int index,
        DateTime? at = null,
        string gameId = "valorant") => new()
    {
        SessionId = sessionId,
        GameId = gameId,
        ScenarioId = "gridshot",
        TimestampUtc = (at ?? Start).AddSeconds(index),
        DirectionDegrees = 0,
        SpeedPixelsPerSecond = 650,
        SignedErrorRatio = 0.1,
        AcquisitionTimeMs = 300,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private async Task<ImportResult> ImportAsync(
        string sessionId,
        int count,
        DateTime? at = null,
        string? contentSalt = null)
    {
        var observations = Enumerable.Range(0, count)
            .Select(i => Observation(sessionId, i, at))
            .ToList();
        var document = new TrainingDocument
        {
            Provider = ProviderRegistry.CanonicalJson,
            CaptureMethod = "unit-test",
            SourceSessionId = sessionId,
            Observations = observations
        };
        var service = new ImportService(_factory);
        return await service.ImportContentAsync(
            TrainingDocumentJson.Serialize(document) + (contentSalt ?? string.Empty));
    }

    [Fact]
    public async Task ImportHistory_ShowsExactCountsAndDeleteImportIsAtomic()
    {
        var imported = await ImportAsync("session-a", 5);
        await ImportAsync("session-b", 3);
        var service = new DataManagementService(_factory);
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options),
            dataManagement: service);

        await vm.OnActivatedAsync();

        Assert.Equal(2, vm.ImportHistory.Count);
        var row = vm.ImportHistory.Single(x => x.SourceSessionId == "session-a");
        Assert.Equal(5, row.StoredCount);
        Assert.Contains("5 stored", row.CountsText);

        await vm.DeleteImportAsync(row.Id, confirmed: false);
        Assert.True(vm.HasError);
        Assert.Equal(8, (await service.GetSessionsAsync())
            .Sum(x => x.ObservationCount));

        await vm.DeleteImportAsync(row.Id, confirmed: true);

        Assert.False(vm.HasError);
        Assert.Contains("5", vm.StatusMessage);
        var remaining = await service.GetSessionsAsync();
        var session = Assert.Single(remaining);
        Assert.Equal("session-b", session.SessionId);
        Assert.Single(vm.ImportHistory);
    }

    [Fact]
    public async Task SettingsUi_ShowsConfirmationBeforeDeletingImport()
    {
        await ImportAsync("session-a", 4);
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options),
            dataManagement: new DataManagementService(_factory));
        await vm.OnActivatedAsync();

        var item = Assert.Single(vm.ImportHistory);
        await item.DeleteCommand.ExecuteAsync(null);

        Assert.True(vm.HasPendingConfirmation);
        Assert.Contains("4 observation(s)", vm.PendingConfirmationText);
        Assert.Contains("cannot be undone", vm.PendingConfirmationText);

        vm.CancelPendingCommand.Execute(null);
        Assert.False(vm.HasPendingConfirmation);
        Assert.Single(await new DataManagementService(_factory).GetImportsAsync());

        await item.DeleteCommand.ExecuteAsync(null);
        await vm.ConfirmPendingCommand.ExecuteAsync(null);

        Assert.False(vm.HasPendingConfirmation);
        Assert.Empty(await new DataManagementService(_factory).GetImportsAsync());
        Assert.Empty(vm.ImportHistory);
    }

    [Fact]
    public async Task BulkExclude_Undo_AndDeleteSession_KeepExactCounts()
    {
        await ImportAsync("session-a", 5);
        await ImportAsync("session-b", 3);
        var service = new DataManagementService(_factory);

        var excluded = await service.BulkExcludeAsync(
            ["session-a", "session-b"],
            "operator-interrupted\nnot-a-real-reason");

        Assert.Equal(8, excluded);
        var sessions = await service.GetSessionsAsync();
        Assert.All(sessions, s => Assert.True(s.HasExclusions));

        var restored = await service.UndoExclusionAsync("session-a");
        Assert.Equal(5, restored);
        sessions = await service.GetSessionsAsync();
        var a = sessions.Single(x => x.SessionId == "session-a");
        Assert.False(a.HasExclusions);
        Assert.True(sessions.Single(x => x.SessionId == "session-b").HasExclusions);

        var deleted = await service.DeleteSessionAsync("session-b");
        Assert.Equal(3, deleted.ObservationsDeleted);
        Assert.Equal(1, deleted.ImportRecordsDeleted);
        var left = Assert.Single(await service.GetSessionsAsync());
        Assert.Equal("session-a", left.SessionId);
    }

    [Fact]
    public async Task SettingsViewModel_CanExcludeUndoAndDeleteSessionThroughConfirmation()
    {
        await ImportAsync("session-a", 6);
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options),
            dataManagement: new DataManagementService(_factory));
        await vm.OnActivatedAsync();

        vm.ExclusionReasonText = "distracted";
        await vm.BulkExcludeAsync(["session-a"], "distracted");
        Assert.False(vm.HasError);
        Assert.Contains("Excluded 6", vm.StatusMessage);

        await vm.UndoExclusionAsync("session-a");
        Assert.Contains("Restored 6", vm.StatusMessage);

        var row = Assert.Single(vm.SessionHistory);
        await row.DeleteCommand.ExecuteAsync(null);
        Assert.Contains("6 observation(s)", vm.PendingConfirmationText);
        await vm.ConfirmPendingCommand.ExecuteAsync(null);
        Assert.Empty(vm.SessionHistory);
        Assert.Equal("Included", row.ExcludedText);
    }

    [Fact]
    public async Task ArchiveOldData_WritesCompleteArchiveThenDeletesOnlyOldSessions()
    {
        await ImportAsync("old-session", 4, Start.AddYears(-2));
        await ImportAsync("new-session", 3, Start);
        var service = new DataManagementService(_factory);
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options),
            dataManagement: service);
        await vm.OnActivatedAsync();

        var archivePath = Path.Combine(_directory, "archive.json");
        await vm.ArchiveOldDataAsync(Start.AddYears(-1), archivePath, confirmed: false);
        Assert.True(vm.HasError);
        Assert.False(File.Exists(archivePath));

        await vm.ArchiveOldDataAsync(Start.AddYears(-1), archivePath, confirmed: true);

        Assert.False(vm.HasError);
        Assert.True(File.Exists(archivePath));
        Assert.Contains("Archived 1 session(s) and 4 observation(s)", vm.StatusMessage);

        var json = await File.ReadAllTextAsync(archivePath);
        Assert.Contains("old-session", json);
        Assert.DoesNotContain("new-session", json);
        Assert.True(new FileInfo(archivePath).Length > 0);

        var left = await service.GetSessionsAsync();
        var remaining = Assert.Single(left);
        Assert.Equal("new-session", remaining.SessionId);
        Assert.Equal(3, remaining.ObservationCount);
        var imports = await service.GetImportsAsync();
        Assert.Equal("new-session", Assert.Single(imports).Record.SourceSessionId);
    }

    [Fact]
    public async Task ConfirmArchiveCommand_ListsCountsBeforeArchiving()
    {
        await ImportAsync("old-session", 2, Start.AddYears(-2));
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: new DatabaseMaintenanceService(_options),
            dataManagement: new DataManagementService(_factory));
        await vm.OnActivatedAsync();
        vm.ArchiveCutoffText = "2025-01-01";
        vm.ArchiveDestinationPath = Path.Combine(_directory, "ui-archive.json");

        await vm.RequestArchiveOldDataCommand.ExecuteAsync(null);

        Assert.True(vm.HasPendingConfirmation);
        Assert.Contains("1 session(s) and 2 observation(s)", vm.PendingConfirmationText!);
        Assert.Contains("2025-01-01", vm.PendingConfirmationText);
        Assert.False(File.Exists(vm.ArchiveDestinationPath));

        await vm.ConfirmPendingCommand.ExecuteAsync(null);
        Assert.True(File.Exists(vm.ArchiveDestinationPath));
        Assert.True(new FileInfo(vm.ArchiveDestinationPath).Length > 0);
    }

    [Fact]
    public async Task Health_ReportsSizesLastBackupAndQuickCheck()
    {
        await ImportAsync("session-a", 4);
        var maintenance = new DatabaseMaintenanceService(_options);
        var backup = await maintenance.BackupAsync(
            Path.Combine(_directory, "uam-backup-20260101-120000.db"));

        var health = await maintenance.GetHealthAsync();

        Assert.True(health.DatabaseExists);
        Assert.True(health.QuickCheckOk);
        Assert.Equal("ok", health.QuickCheckMessage);
        Assert.True(health.DatabaseBytes > 0);
        Assert.True(health.WalBytes >= 0);
        Assert.Equal(1, health.SessionCount);
        Assert.Equal(4, health.ObservationCount);
        Assert.Equal(backup, health.LastBackupPath);
        Assert.NotNull(health.LastBackupUtc);
        Assert.Contains("healthy", health.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Maintenance_ActionsRunSafelyAndShowThroughSettingsViewModel()
    {
        await ImportAsync("session-a", 40);
        var maintenance = new DatabaseMaintenanceService(_options);
        var vm = new SettingsViewModel(
            _options,
            new FakeDashboardService(),
            maintenance: maintenance);
        await vm.OnActivatedAsync();

        Assert.True(vm.HasHealth);
        Assert.StartsWith("ok", vm.QuickCheckText, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual("—", vm.DatabaseSizeText);

        await vm.CheckpointWalAsync();
        Assert.False(vm.HasError);
        Assert.Contains("Checkpointed", vm.StatusMessage);

        await vm.AnalyzeDatabaseAsync();
        Assert.Contains("ANALYZE", vm.StatusMessage);

        await vm.VacuumAsync();
        Assert.Contains("Rebuilt", vm.StatusMessage);

        await vm.OptimizeDatabaseAsync();
        Assert.Contains("Checkpointed", vm.StatusMessage);
        Assert.Contains("ANALYZE", vm.StatusMessage);
        Assert.Contains("Rebuilt", vm.StatusMessage);
    }

    [Fact]
    public async Task ReadOnlyDatabase_IsReportedWithActionableGuidance()
    {
        await ImportAsync("session-a", 3);
        var maintenance = new DatabaseMaintenanceService(_options);
        File.SetAttributes(_databasePath, FileAttributes.ReadOnly);

        try
        {
            var health = await maintenance.GetHealthAsync();
            Assert.True(health.DatabaseExists);
            Assert.True(health.IsReadOnly);
            Assert.Contains("read-only", health.Summary, StringComparison.OrdinalIgnoreCase);

            var vm = new SettingsViewModel(
                _options,
                new FakeDashboardService(),
                maintenance: maintenance);
            await vm.OnActivatedAsync();
            Assert.True(vm.HasHealthWarning);
            Assert.Contains("read-only", vm.HealthWarning, StringComparison.OrdinalIgnoreCase);

            var error = await Assert.ThrowsAsync<DatabaseMaintenanceException>(
                () => maintenance.VacuumAsync());
            Assert.Contains("read-only", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no changes were made", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.SetAttributes(_databasePath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void SqliteFailures_AreTranslatedIntoActionableMessages()
    {
        var full = DatabaseMaintenanceService.TranslateSqliteFailure(
            new SqliteException("database or disk is full", 13),
            "import the file");
        Assert.Contains("disk is full", full.Message);
        Assert.Contains("No partial change", full.Message);

        var readOnly = DatabaseMaintenanceService.TranslateSqliteFailure(
            new SqliteException("attempt to write a readonly database", 8),
            "vacuum");
        Assert.Contains("read-only", readOnly.Message);
        Assert.Contains("permissions", readOnly.Message);

        var busy = DatabaseMaintenanceService.TranslateSqliteFailure(
            new SqliteException("database is locked", 5),
            "vacuum");
        Assert.Contains("busy", busy.Message);
        Assert.Contains("Close other", busy.Message);
    }

    [Fact]
    public async Task MaintenanceOnMissingDatabase_IsActionable()
    {
        var maintenance = new DatabaseMaintenanceService(_options);
        var health = await maintenance.GetHealthAsync();

        Assert.False(health.DatabaseExists);
        Assert.False(health.QuickCheckOk);
        Assert.Contains("No local database", health.Summary);

        var error = await Assert.ThrowsAsync<DatabaseMaintenanceException>(
            () => maintenance.CheckpointWalAsync());
        Assert.Contains("nothing to maintain", error.Message);
    }
}
