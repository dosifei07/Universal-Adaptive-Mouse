using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The Aimlabs page reads replay files the user already has. These tests cover
/// the folder scan and the Experimental Mode gate around importing; the Avro
/// decode itself is covered by the research test project.
/// </summary>
public sealed class AimlabsLocalReplayTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-aimlabs-local-tests",
        Guid.NewGuid().ToString("N"));

    public AimlabsLocalReplayTests()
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
            // A locked temp file must not fail the test run.
        }
    }

    [Fact]
    public void FindReplaysReturnsOnlyAvroFiles()
    {
        Replay("first.avro");
        Replay("second.avro");
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "not a replay");

        var found = AimlabsLocalData.FindReplays(_directory);

        Assert.Equal(2, found.Count);
        Assert.All(found, path => Assert.EndsWith(".avro", path));
    }

    [Fact]
    public void AMissingFolderYieldsNoReplays()
    {
        var found = AimlabsLocalData.FindReplays(
            Path.Combine(_directory, "does-not-exist"));

        Assert.Empty(found);
    }

    [Fact]
    public async Task ImportIsRefusedWhileExperimentalModeIsOff()
    {
        var module = new FakeModule(available: true, enabled: false);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");

        await viewModel.ImportAimlabsReplaysAsync();

        Assert.Equal(0, module.ImportCalls);
        Assert.Contains("Experimental Mode", viewModel.AimlabsStatusMessage);
    }

    [Fact]
    public async Task AnUnavailableModuleCannotScanOrImport()
    {
        var module = new FakeModule(available: false, enabled: false);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");

        await viewModel.ScanAimlabsReplaysAsync();
        await viewModel.ImportAimlabsReplaysAsync();

        Assert.False(viewModel.IsAimlabsModuleAvailable);
        Assert.Equal(0, module.ImportCalls);
        Assert.Contains("not included in this build", viewModel.AimlabsStatusMessage);
    }

    [Fact]
    public async Task ImportSendsEveryScannedReplayThroughTheModule()
    {
        var module = new FakeModule(available: true, enabled: true);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");
        Replay("two.avro");

        await viewModel.ImportAimlabsReplaysAsync();

        Assert.Equal(2, module.ImportCalls);
        Assert.Equal(2, viewModel.AimlabsReplayCount);
        Assert.Contains("Imported 1", viewModel.AimlabsStatusMessage);
        Assert.Contains("1 duplicates", viewModel.AimlabsStatusMessage);
    }

    [Fact]
    public async Task AFolderWithNoReplaysReportsZero()
    {
        var module = new FakeModule(available: true, enabled: true);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        await viewModel.ScanAimlabsReplaysAsync();

        Assert.Equal(0, viewModel.AimlabsReplayCount);
        Assert.Contains("No .avro", viewModel.AimlabsStatusMessage);
    }

    [Fact]
    public async Task ImportRescansTheFolderInsteadOfReusingAnEarlierScan()
    {
        var module = new FakeModule(available: true, enabled: true);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");
        await viewModel.ScanAimlabsReplaysAsync();
        Assert.Equal(1, viewModel.AimlabsReplayCount);

        // A replay written after the scan is still imported, because the
        // import reads the folder again rather than trusting the last scan.
        Replay("two.avro");

        await viewModel.ImportAimlabsReplaysAsync();

        Assert.Equal(2, module.ImportCalls);
        Assert.Equal(2, viewModel.AimlabsReplayCount);
    }

    [Fact]
    public async Task ImportUsesTheFolderThatIsCurrentlyShown()
    {
        var other = Path.Combine(_directory, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "elsewhere.avro"), "synthetic");

        var module = new FakeModule(available: true, enabled: true);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");
        Replay("two.avro");
        await viewModel.ScanAimlabsReplaysAsync();
        Assert.Equal(2, viewModel.AimlabsReplayCount);

        viewModel.AimlabsDataFolder = other;

        await viewModel.ImportAimlabsReplaysAsync();

        Assert.Equal(1, module.ImportCalls);
        Assert.Equal(1, viewModel.AimlabsReplayCount);
    }

    [Fact]
    public async Task ActivatingThePageRescansTheFolder()
    {
        var module = new FakeModule(available: true, enabled: true);
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService(),
            aimlabs: module)
        {
            AimlabsDataFolder = _directory
        };

        Replay("one.avro");
        await viewModel.OnActivatedAsync();
        Assert.Equal(1, viewModel.AimlabsReplayCount);

        Replay("two.avro");
        await viewModel.OnActivatedAsync();

        Assert.Equal(2, viewModel.AimlabsReplayCount);
    }

    [Fact]
    public async Task ActivationWithoutAnExperimentalBuildScansNothing()
    {
        var viewModel = new IntegrationsViewModel(
            labService: null,
            healthService: null,
            attemptService: new StubStudySessionAttemptService());

        await viewModel.OnActivatedAsync();

        Assert.Equal(string.Empty, viewModel.AimlabsStatusMessage);
        Assert.Equal(0, viewModel.AimlabsReplayCount);
    }

    private void Replay(string fileName)
    {
        File.WriteAllText(Path.Combine(_directory, fileName), "synthetic");
    }

    private sealed class FakeModule(bool available, bool enabled) :
        IAimlabsExperimentalModule
    {
        private readonly FakeTrainingImport _trainingImport = new();

        public int ImportCalls => _trainingImport.Calls;

        public bool IsAvailable { get; } = available;

        public bool IsEnabled { get; } = enabled;

        public IProviderImportPolicy ImportPolicy =>
            DefaultProviderImportPolicy.Instance;

        public IProviderAuthorizationStore AuthorizationStore =>
            CodeDefinedProviderAuthorizationStore.Instance;

        public IImportService ImportService =>
            throw new NotSupportedException("The page does not use this.");

        public IAimlabsReplayTrainingImportService TrainingImport =>
            _trainingImport;

        private sealed class FakeTrainingImport : IAimlabsReplayTrainingImportService
        {
            private int _calls;

            public int Calls => _calls;

            public Task<TrainingDocument> BuildDocumentAsync(
                string replayPath,
                AimlabsReplayImportOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException("The page imports directly.");
            }

            public Task<ImportResult> ImportAsync(
                string replayPath,
                AimlabsReplayImportOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                _calls++;

                return Task.FromResult(new ImportResult
                {
                    Outcome = _calls == 1
                        ? ImportOutcome.Imported
                        : ImportOutcome.Duplicate,
                    // The page only reads Outcome, so the document itself is
                    // not material to this test.
                    Document = null!,
                    SavedCount = _calls == 1 ? 3 : 0
                });
            }
        }
    }
}
