using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UAM.Application;
using UAM.Core.Models;
using UAM.Data;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// Item 5: generic CSV/table import with explicit column mapping and a
/// preview. The preview must never store anything, and the actual import must
/// go through the same canonical validation and duplicate detection as JSON.
/// </summary>
public sealed class TableImportTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly TrainingStoreFactory _factory;
    private readonly ImportService _imports;
    private readonly TableImportService _tables;

    public TableImportTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "uam-table-import-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
        _factory = new TrainingStoreFactory(_databasePath);
        _imports = new ImportService(_factory);
        _tables = new TableImportService(_imports);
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

    private const string Csv =
        "session,game,scenario,timestamp,direction,speed,error,acquisition,hit,kind,participant,trial,block\n" +
        "s-1,valorant,gridshot,2026-12-01T12:00:00Z,90,650,0.1,300,true,flick,p1,0,0\n" +
        "s-1,valorant,gridshot,2026-12-01T12:00:01Z,180,700,-0.2,280,hit,tracking,,1,0\n" +
        "s-2,aimlabs,gridshot,2026-12-01T13:00:00Z,45,500,0.3,410,miss,micro,p2,0,0\n" +
        "bad,valorant,gridshot,2026-12-01T13:00:00Z,abc,500,0.3,410,true,flick,,0,0\n";

    [Fact]
    public void Parse_ReadsQuotedFieldsAndDetectsSemicolonAndTabDelimiters()
    {
        var semicolon = TableImportService.Parse(
            "session;game;scenario;note\n" +
            "s-1;valorant;gridshot;\"a;b, \"\"quoted\"\"\"\n");

        Assert.Equal(';', semicolon.Delimiter);
        Assert.Equal(4, semicolon.Columns.Count);
        Assert.Equal("a;b, \"quoted\"", Assert.Single(semicolon.Rows)[3]);

        var tab = TableImportService.Parse(
            "\uFEFFsession\tgame\tscenario\ns-1\tvalorant\tgridshot\n\n");
        Assert.Equal('\t', tab.Delimiter);
        Assert.Equal(["session", "game", "scenario"], tab.Columns);
        Assert.Single(tab.Rows);
    }

    [Fact]
    public void Parse_RejectsEmptyFilesAndKeepsHeaderOnlyTablesEmpty()
    {
        Assert.Throws<TableImportException>(() => TableImportService.Parse("  \n "));

        var headerOnly = TableImportService.Parse("session,game\n\n");
        Assert.Equal(["session", "game"], headerOnly.Columns);
        Assert.Empty(headerOnly.Rows);
    }

    [Fact]
    public void GuessMapping_MatchesHeaderAliasesAndLeavesUnknownColumnsUnmapped()
    {
        var guess = TrainingTableService_Schema(
            ["Session ID", "Game", "Scenario", "Direction (deg)", "Speed px/s",
             "Error ratio", "Time to hit (ms)", "Hit", "mystery"]);

        Assert.Equal(0, guess[TrainingTableField.SessionId]);
        Assert.Equal(1, guess[TrainingTableField.GameId]);
        Assert.Equal(2, guess[TrainingTableField.ScenarioId]);
        Assert.Equal(3, guess[TrainingTableField.DirectionDegrees]);
        Assert.Equal(4, guess[TrainingTableField.SpeedPixelsPerSecond]);
        Assert.Equal(5, guess[TrainingTableField.SignedErrorRatio]);
        Assert.Equal(6, guess[TrainingTableField.AcquisitionTimeMs]);
        Assert.Equal(7, guess[TrainingTableField.Hit]);
        Assert.Null(guess[TrainingTableField.TimestampUtc]);
        Assert.Null(guess[TrainingTableField.MovementKind]);
        Assert.Empty(guess.MissingRequiredFields());
    }

    private static TableColumnMapping TrainingTableService_Schema(IReadOnlyList<string> columns) =>
        TableImportService.GuessMapping(columns);

    [Fact]
    public void Preview_ShowsMappedRowsAndErrorsWithoutStoringAnything()
    {
        var table = TableImportService.Parse(Csv);
        var mapping = TableImportService.GuessMapping(table.Columns);

        var preview = TableImportService.Preview(table, mapping, previewRowCount: 3);

        Assert.True(preview.CanImport);
        Assert.Equal(4, preview.TotalRowCount);
        Assert.Equal(3, preview.ValidRowCount);
        Assert.Equal(1, preview.InvalidRowCount);
        Assert.Equal(3, preview.Rows.Count);
        Assert.All(preview.Rows, row => Assert.True(row.IsValid));
        Assert.Contains("session=s-1", preview.Rows[0].Summary);
        Assert.Contains("kind=Tracking", preview.Rows[1].Summary);

        var full = TableImportService.Preview(table, mapping, previewRowCount: 10);
        var bad = full.Rows[3];
        Assert.False(bad.IsValid);
        Assert.Equal(5, bad.LineNumber);
        Assert.Contains(bad.Errors, x => x.Contains("Direction", StringComparison.Ordinal));
        Assert.Contains("3 of 4 row(s) are valid", full.SummaryText);
    }

    [Fact]
    public void Preview_RefusesToImportUntilEveryRequiredFieldIsMapped()
    {
        var table = TableImportService.Parse(Csv);
        var mapping = TableImportService.GuessMapping(table.Columns)
            .With(TrainingTableField.GameId, null)
            .With(TrainingTableField.SignedErrorRatio, null);

        var preview = TableImportService.Preview(table, mapping);

        Assert.False(preview.CanImport);
        Assert.Equal(
            [TrainingTableField.GameId, TrainingTableField.SignedErrorRatio],
            preview.MissingRequiredFields);
        Assert.Contains("Game id", preview.SummaryText);
        Assert.Throws<TableImportException>(
            () => TableImportService.BuildDocuments(table, mapping));
    }

    [Fact]
    public void Preview_ReportsBadHitTimestampAndMovementKindValues()
    {
        var table = TableImportService.Parse(
            "session,game,scenario,timestamp,direction,speed,error,acquisition,hit,kind\n" +
            "s-1,valorant,gridshot,yesterday,0,600,0.1,300,maybe,warp\n");
        var mapping = TableImportService.GuessMapping(table.Columns);

        var preview = TableImportService.Preview(table, mapping);

        Assert.False(preview.CanImport);
        var errors = Assert.Single(preview.Rows).Errors;
        Assert.Contains(errors, x => x.Contains("Timestamp", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("Hit", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("Movement kind", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_GroupsRowsBySessionValidatesAndStoresThroughCanonicalPath()
    {
        var table = TableImportService.Parse(Csv);
        var mapping = TableImportService.GuessMapping(table.Columns);

        var result = await _tables.ImportAsync(table, mapping);

        Assert.Equal(2, result.Documents.Count);
        Assert.Equal(2, result.ImportedDocuments);
        Assert.Equal(3, result.SavedCount);
        Assert.Equal(1, result.SkippedInvalidRows);
        Assert.Contains("Imported 3 observation(s)", result.Message);
        Assert.Contains("1 invalid row(s) were skipped", result.Message);

        Assert.All(result.Documents, document =>
        {
            Assert.Equal(ProviderRegistry.CanonicalJson, document.Provider);
            Assert.Equal("table-import", document.CaptureMethod);
        });

        await using var store = new TrainingStore(_databasePath);
        var sessions = await store.GetSessionsAsync();
        Assert.Equal(2, sessions.Count);
        Assert.Contains(sessions, x => x.SessionId == "s-1");
        Assert.Contains(sessions, x => x.SessionId == "s-2");

        var records = await store.GetImportRecordsAsync();
        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.Equal("table-import", record.CaptureMethod));
    }

    [Fact]
    public async Task Import_SameTableAgainIsDuplicateAndStoresNothingNew()
    {
        var table = TableImportService.Parse(Csv);
        var mapping = TableImportService.GuessMapping(table.Columns);

        await _tables.ImportAsync(table, mapping);
        var second = await _tables.ImportAsync(table, mapping);

        Assert.Equal(2, second.DuplicateDocuments);
        Assert.Equal(0, second.SavedCount);
        Assert.Equal(0, second.ImportedDocuments);
        Assert.Contains("already imported", second.Message);

        await using var store = new TrainingStore(_databasePath);
        Assert.Equal(2, (await store.GetSessionsAsync()).Count);
        Assert.Equal(2, (await store.GetImportRecordsAsync()).Count);
    }

    [Fact]
    public async Task Import_ReadsOnlyTheFileAndLeavesItUnchanged()
    {
        var path = Path.Combine(_directory, "table.csv");
        await File.WriteAllTextAsync(path, Csv);
        var before = await File.ReadAllBytesAsync(path);

        var table = await TableImportService.ReadFileAsync(path);
        var result = await _tables.ImportAsync(
            table,
            TableImportService.GuessMapping(table.Columns));

        Assert.Equal(2, result.ImportedDocuments);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ViewModel_LoadsTableGuessesMappingAndImportsAfterPreview()
    {
        var path = Path.Combine(_directory, "table.csv");
        await File.WriteAllTextAsync(path, Csv);
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService(),
            importService: _imports);

        Assert.False(vm.HasTableLoaded);
        Assert.False(vm.CanRunTableImport);

        await vm.LoadTableFileAsync(path);

        Assert.True(vm.HasTableLoaded);
        Assert.False(vm.HasTableError);
        Assert.Equal(TrainingTableSchema.Fields.Count, vm.TableMappings.Count);
        Assert.True(vm.HasTableInvalidRows);
        Assert.True(vm.CanRunTableImport);
        Assert.Equal("4 row(s), 13 column(s), comma-separated.", vm.TableFileSummary);
        Assert.Equal(4, vm.TablePreviewRows.Count);

        // Nothing is stored by loading or previewing.
        await using (var store = await _factory.CreateAsync())
        {
            Assert.Empty(await store.GetSessionsAsync());
            Assert.Empty(await store.GetImportRecordsAsync());
        }

        await vm.ImportMappedTableAsync();

        Assert.False(vm.HasTableError);
        Assert.True(vm.HasTableStatusMessage);
        Assert.Contains("Imported 3 observation(s)", vm.TableStatusMessage);

        await using (var store = await _factory.CreateAsync())
        {
            Assert.Equal(2, (await store.GetSessionsAsync()).Count);
        }
    }

    [Fact]
    public async Task ViewModel_ClearingARequiredMappingDisablesImportAndShowsTheReason()
    {
        var path = Path.Combine(_directory, "table.csv");
        await File.WriteAllTextAsync(path, Csv);
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService(),
            importService: _imports);

        await vm.LoadTableFileAsync(path);
        var game = vm.TableMappings.Single(x => x.Field == TrainingTableField.GameId);
        game.SelectedChoice = game.Choices[0];

        Assert.False(vm.CanRunTableImport);
        Assert.Contains("Game id", vm.TablePreviewSummary);
        Assert.True(vm.HasTableError == false);

        await vm.ImportMappedTableAsync();

        Assert.True(vm.HasTableError);
        Assert.Contains("Game id", vm.TableErrorMessage);
        Assert.False(vm.HasTableStatusMessage);

        // Mapping the column again makes the import available and clears
        // the refusal on the next attempt.
        game.SelectedChoice = game.Choices.Single(x => x.Index == 1);
        Assert.True(vm.CanRunTableImport);
    }

    [Fact]
    public async Task ViewModel_MissingFileReportsTheFailureWithoutCrashing()
    {
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService(),
            importService: _imports);

        await vm.LoadTableFileAsync(Path.Combine(_directory, "missing.csv"));

        Assert.False(vm.HasTableLoaded);
        Assert.True(vm.HasTableError);
        Assert.Empty(vm.TableMappings);
        Assert.False(vm.CanRunTableImport);
    }

    [AvaloniaFact]
    public async Task IntegrationsPage_RendersMappingPreviewAndImportStatusHeadlessly()
    {
        var path = Path.Combine(_directory, "table.csv");
        await File.WriteAllTextAsync(path, Csv);
        var vm = new IntegrationsViewModel(
            null,
            null,
            new StubStudySessionAttemptService(),
            importService: _imports);
        var view = new IntegrationsView { DataContext = vm };
        var window = new Window
        {
            Width = 1400,
            Height = 3200,
            Content = view
        };

        window.Show();

        try
        {
            await vm.LoadTableFileAsync(path);
            Dispatcher.UIThread.RunJobs();

            var previewSummary = view.FindControl<TextBlock>("TablePreviewSummaryText")!;
            Assert.Contains("3 of 4 row(s) are valid", previewSummary.Text);

            var combos = view.GetLogicalDescendants()
                .OfType<ComboBox>()
                .Where(x => (AutomationProperties.GetName(x) ?? string.Empty)
                    .StartsWith("Map the ", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(TrainingTableSchema.Fields.Count, combos.Count);
            Assert.All(combos, x => Assert.NotNull(x.SelectedItem));

            var import = view.GetLogicalDescendants()
                .OfType<Button>()
                .Single(x => AutomationProperties.GetName(x) == "Import mapped table rows");
            Assert.True(import.IsEffectivelyEnabled);

            await vm.ImportMappedTableAsync();
            Dispatcher.UIThread.RunJobs();

            var status = view.FindControl<TextBlock>("TableStatusMessageText")!;
            Assert.True(status.IsVisible);
            Assert.Contains("Imported 3 observation(s)", status.Text);

            var error = view.FindControl<TextBlock>("TableErrorMessageText")!;
            Assert.False(error.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
