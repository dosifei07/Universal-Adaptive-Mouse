using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

public sealed class ExperimentalModeTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly string _settingsPath;

    public ExperimentalModeTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "uam-experimental-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _settingsPath = ExperimentalModePaths.ForDatabase(_databasePath);
    }

    [Fact]
    public async Task AimlabsImportIsRefusedWithoutExperimentalMode()
    {
        var experimental = new FileExperimentalModeService(_settingsPath);
        var service = CreateImportService(experimental);

        await Assert.ThrowsAsync<ProviderNotPermittedException>(
            () => service.ImportDocumentAsync(
                Document(ProviderRegistry.Aimlabs),
                Hash(ProviderRegistry.Aimlabs)));
    }

    [Fact]
    public async Task AimlabsImportIsAllowedOnlyAfterTheOptIn()
    {
        var experimental = new FileExperimentalModeService(_settingsPath);
        await experimental.SetEnabledAsync(
            true,
            ExperimentalModeNotice.AimlabsWarning,
            new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc));

        var service = CreateImportService(experimental);

        var result = await service.ImportDocumentAsync(
            Document(ProviderRegistry.Aimlabs),
            Hash(ProviderRegistry.Aimlabs));

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(2, result.SavedCount);
        Assert.Equal(ProviderRegistry.Aimlabs, result.Document.Provider);
    }

    [Fact]
    public async Task ExperimentalModeNeverAdmitsANotPermittedProvider()
    {
        var experimental = new FileExperimentalModeService(_settingsPath);
        await experimental.SetEnabledAsync(
            true,
            ExperimentalModeNotice.AimlabsWarning,
            new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc));

        var policy = new ExperimentalProviderImportPolicy(experimental);
        var riot = ProviderRegistry.Get(ProviderRegistry.RiotTelemetry);

        Assert.False(policy.CanImport(riot));
        Assert.NotNull(policy.OverrideReason(
            ProviderRegistry.Get(ProviderRegistry.Aimlabs)));
        Assert.Null(policy.OverrideReason(riot));
    }

    [Fact]
    public async Task AuthorizationOverrideIsAuditedAndOnlyWhileEnabled()
    {
        var experimental = new FileExperimentalModeService(_settingsPath);
        var store = new ExperimentalModeAuthorizationStore(
            CodeDefinedProviderAuthorizationStore.Instance,
            experimental);

        var before = store.Find(ProviderRegistry.Aimlabs)!;
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            before.ScopeState(
                ProviderPermissionScope.CanonicalTrainingImport,
                DateTime.UtcNow));

        await experimental.SetEnabledAsync(
            true,
            ExperimentalModeNotice.AimlabsWarning,
            new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc));

        var after = store.Find(ProviderRegistry.Aimlabs)!;
        var now = new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(after.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            now));
        Assert.Contains(
            after.Audit,
            entry => entry.Reason is not null &&
                     entry.Reason.Contains(
                         "Experimental Mode",
                         StringComparison.Ordinal));
        Assert.Contains(
            "uam-experimental.json",
            after.EvidenceFor(ProviderPermissionScope.CanonicalTrainingImport));

        await experimental.SetEnabledAsync(
            false,
            null,
            new DateTime(2026, 5, 3, 0, 0, 0, DateTimeKind.Utc));

        var disabled = store.Find(ProviderRegistry.Aimlabs)!;
        Assert.False(disabled.IsAuthorized(
            ProviderPermissionScope.CanonicalTrainingImport,
            now));
    }

    [Fact]
    public async Task SettingsPersistAndReload()
    {
        var first = new FileExperimentalModeService(_settingsPath);
        var acknowledgedAt =
            new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc);

        await first.SetEnabledAsync(
            true,
            ExperimentalModeNotice.AimlabsWarning,
            acknowledgedAt);

        var second = new FileExperimentalModeService(_settingsPath);
        var loaded = await second.LoadAsync();

        Assert.True(loaded.Enabled);
        Assert.True(loaded.AimlabsTermsAcknowledged);
        Assert.True(loaded.AllowsAimlabsImport);
        Assert.Equal(acknowledgedAt, loaded.AcknowledgedAtUtc);
        Assert.Equal(
            ExperimentalModeNotice.AimlabsWarning,
            loaded.Acknowledgement);
    }

    [Fact]
    public async Task EnablingWithoutAcknowledgementIsRefused()
    {
        var service = new FileExperimentalModeService(_settingsPath);

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.SetEnabledAsync(
                true,
                null,
                new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc)));

        Assert.False(service.Current.Enabled);
    }

    [Fact]
    public async Task ACraftedSettingsFileCannotGrantAccess()
    {
        File.WriteAllText(
            _settingsPath,
            """
            {
              "schemaVersion": 1,
              "enabled": true,
              "aimlabsTermsAcknowledged": true
            }
            """);

        var service = new FileExperimentalModeService(_settingsPath);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.LoadAsync());
        Assert.False(service.Current.AllowsAimlabsImport);
    }

    [Fact]
    public async Task SettingsViewModel_RequiresAcknowledgementThenEnables()
    {
        var experimental = new FileExperimentalModeService(_settingsPath);
        var vm = new SettingsViewModel(
            new UamApplicationOptions { DatabasePath = _databasePath },
            new FakeDashboardService(),
            experimental);
        await vm.RefreshAsync();

        Assert.False(vm.IsAimlabsImportEnabled);
        Assert.Equal("Experimental Mode: off", vm.ExperimentalModeStatus);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => vm.EnableExperimentalModeAsync());

        vm.AcknowledgeAimlabsWarning = true;
        Assert.True(vm.EnableExperimentalModeCommand.CanExecute(null));

        await vm.EnableExperimentalModeAsync();

        Assert.True(vm.IsExperimentalModeEnabled);
        Assert.True(vm.IsAimlabsImportEnabled);
        Assert.Contains("Aimlabs replay imports are enabled", vm.ExperimentalModeStatus);
        Assert.False(vm.AcknowledgeAimlabsWarning);

        await vm.DisableExperimentalModeAsync();

        Assert.False(vm.IsExperimentalModeEnabled);
        Assert.False(vm.IsAimlabsImportEnabled);
    }

    [Fact]
    public void SettingsViewModel_ListsAllThreeInputModesHonestly()
    {
        var vm = new SettingsViewModel(
            new UamApplicationOptions { DatabasePath = _databasePath },
            new FakeDashboardService());

        Assert.Equal(3, vm.InputModes.Count);
        Assert.All(
            vm.InputModes.Where(x =>
                x.ModeName != "InputTransformation"),
            x => Assert.False(x.ModifiesInput));
        Assert.Contains(
            vm.InputModes,
            x => x.ModeName == "InputTransformation" &&
                 !x.ModifiesInput);
    }

    private ImportService CreateImportService(
        FileExperimentalModeService experimental)
    {
        var store = new ExperimentalModeAuthorizationStore(
            CodeDefinedProviderAuthorizationStore.Instance,
            experimental);
        var policy = new ExperimentalProviderImportPolicy(experimental);

        return new ImportService(
            new TrainingStoreFactory(_databasePath),
            store,
            importPolicy: policy);
    }

    private static TrainingDocument Document(string provider) => new()
    {
        Provider = provider,
        CaptureMethod = "experimental-test",
        SourceSessionId = $"session-{provider}",
        Observations =
        [
            Observation(0),
            Observation(1)
        ]
    };

    private static TrainingObservation Observation(int index) => new()
    {
        SessionId = "session-aimlabs",
        GameId = ProviderRegistry.Aimlabs,
        ScenarioId = "gridshot",
        TimestampUtc = new DateTime(2026, 5, 1, 9, 0, index, DateTimeKind.Utc),
        DirectionDegrees = 90,
        SpeedPixelsPerSecond = 400,
        SignedErrorRatio = 0.05,
        AcquisitionTimeMs = 250,
        Hit = true,
        MovementKind = MovementKind.Flick
    };

    private static string Hash(string provider)
    {
        return TrainingDocumentJson.ComputeContentHash(
            TrainingDocumentJson.Serialize(Document(provider)));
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
