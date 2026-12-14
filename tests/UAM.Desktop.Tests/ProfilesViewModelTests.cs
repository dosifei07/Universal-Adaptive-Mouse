using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

public sealed class ProfilesViewModelTests
{
    private static (ProfilesViewModel Vm, FakeProfileService Service) Create(
        params ApprovedProfile[] profiles)
    {
        var service = new FakeProfileService();
        service.Items.AddRange(profiles);

        return (new ProfilesViewModel(service, Path.Combine(Path.GetTempPath(), "uam-export-tests")), service);
    }

    [Fact]
    public async Task Load_ShowsOnlyTheLatestApprovedProfilePerGame()
    {
        var (vm, _) = Create(
            Samples.Approved("old", "valorant", minutesAgo: 60),
            Samples.Approved("new", "valorant", minutesAgo: 5, edited: true),
            Samples.Approved("cs", "cs2", minutesAgo: 30));

        await vm.OnActivatedAsync();

        Assert.Equal(2, vm.Profiles.Count);
        Assert.Equal(new[] { "valorant", "cs2" }, vm.Profiles.Select(x => x.GameId).ToList());
        Assert.True(vm.Profiles[0].IsManuallyEdited);
        Assert.Equal("new", vm.Profiles[0].Approved.Id);
    }

    [Fact]
    public async Task NoApprovedProfiles_ShowsEmptyState()
    {
        var (vm, _) = Create();

        await vm.RefreshAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasSelection);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadFailure_IsReported()
    {
        var (vm, service) = Create();
        service.ListHandler = _ => Task.FromException<IReadOnlyList<ApprovedProfile>>(
            new IOException("db unreadable"));

        await vm.RefreshAsync();

        Assert.Equal("db unreadable", vm.ErrorMessage);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task SelectingAProfile_SuggestsAnExportFileNameFromTheProfile()
    {
        var (vm, _) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();

        vm.SelectedProfile = vm.Profiles[0];

        Assert.EndsWith(".json", vm.ExportPath);
        Assert.Contains("uam-profile-valorant-", vm.ExportPath);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_UsesTheServiceAndReportsTheRealPath()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.ExportPath = Path.Combine(Path.GetTempPath(), "x", "profile.json");

        await vm.ExportAsync();

        Assert.Single(service.ExportCalls);
        Assert.Equal("valorant", service.ExportCalls[0].GameId);
        Assert.Equal(vm.ExportPath, service.ExportCalls[0].Path);
        Assert.Contains("profile.json", vm.StatusMessage);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Export_Failure_IsShownWithoutASuccessMessage()
    {
        var (vm, service) = Create(Samples.Approved("p1"));
        service.ExportFailure = new UnauthorizedAccessException("denied");
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];

        await vm.ExportAsync();

        Assert.Equal("denied", vm.ErrorMessage);
        Assert.False(vm.HasStatusMessage);
    }

    [Fact]
    public async Task Export_IsUnavailableWithoutAPath()
    {
        var (vm, service) = Create(Samples.Approved("p1"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.ExportPath = "  ";

        await vm.ExportAsync();

        Assert.False(vm.CanExport);
        Assert.Empty(service.ExportCalls);
    }

    [Fact]
    public async Task SelectingAProfile_AnnouncesThatEditingAndExportBecameAvailable()
    {
        var (vm, _) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();

        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.SelectedProfile = vm.Profiles[0];

        Assert.True(vm.CanBeginEdit);
        Assert.True(vm.CanExport);
        Assert.Contains(nameof(vm.CanBeginEdit), changed);
        Assert.Contains(nameof(vm.CanExport), changed);
    }

    [Fact]
    public async Task ChangingAGain_AnnouncesThatSaveBecameAvailable()
    {
        var (vm, _) = await Editing();

        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.EditDirectionalGains[0].Gain = 0.97;

        Assert.True(vm.CanSaveEdit);
        Assert.Contains(nameof(vm.CanSaveEdit), changed);
    }

    // ---- Editing -----------------------------------------------------

    private static async Task<(ProfilesViewModel Vm, FakeProfileService Service)> Editing()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.BeginEdit();
        return (vm, service);
    }

    [Fact]
    public async Task BeginEdit_LoadsEditorsFromTheProfile_WithNoChanges()
    {
        var (vm, _) = await Editing();

        Assert.True(vm.IsEditing);
        Assert.Equal(8, vm.EditDirectionalGains.Count);
        Assert.Equal(3, vm.EditSpeedGains.Count);
        Assert.Equal(0.98, vm.EditDirectionalGains[0].Gain);
        Assert.Equal(800, vm.EditDpi);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.SaveEditCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChangingAGain_MarksUnsavedChangesAndEnablesSave()
    {
        var (vm, _) = await Editing();

        vm.EditDirectionalGains[0].Gain = 0.97;

        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.SaveEditCommand.CanExecute(null));
        Assert.True(vm.EditDirectionalGains[0].HasChanged);
    }

    [Fact]
    public async Task Save_SendsEditedGainsToTheServiceAndLeavesOthersUntouched()
    {
        var (vm, service) = await Editing();
        vm.EditDirectionalGains[2].Gain = 1.01;
        vm.EditSpeedGains[0].Gain = 0.995;
        vm.EditDpi = 1600;

        await vm.SaveEditAsync();

        var (gameId, profile) = Assert.Single(service.SaveCalls);
        Assert.Equal("valorant", gameId);
        Assert.Equal(1.01, profile.DirectionalGains[2]);
        Assert.Equal(0.98, profile.DirectionalGains[0]);
        Assert.Equal(0.995, profile.SpeedGains[SpeedBand.Slow]);
        Assert.Equal(0.99, profile.SpeedGains[SpeedBand.Medium]);
        Assert.Equal(1600, profile.Dpi);
        Assert.Equal(0.4, profile.InGameSensitivity);

        Assert.False(vm.IsEditing);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.HasStatusMessage);
        Assert.Equal("valorant", vm.SelectedProfile?.GameId);
        Assert.True(vm.SelectedProfile!.IsManuallyEdited);
        Assert.Single(vm.Profiles);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task Save_RejectsGainsThatAreNotPositiveNumbers(double invalid)
    {
        var (vm, service) = await Editing();
        vm.EditDirectionalGains[0].Gain = invalid;

        await vm.SaveEditAsync();

        Assert.Empty(service.SaveCalls);
        Assert.True(vm.HasError);
        Assert.True(vm.IsEditing);
        Assert.False(vm.EditorIsValid);
    }

    [Fact]
    public async Task Save_Failure_KeepsTheEditorOpenSoNothingIsLost()
    {
        var (vm, service) = await Editing();
        service.SaveFailure = new InvalidOperationException("No approved profile");
        vm.EditDirectionalGains[0].Gain = 0.97;

        await vm.SaveEditAsync();

        Assert.Equal("No approved profile", vm.ErrorMessage);
        Assert.True(vm.IsEditing);
        Assert.Equal(0.97, vm.EditDirectionalGains[0].Gain);
        Assert.False(vm.HasStatusMessage);
    }

    [Fact]
    public async Task DiscardEdit_ClosesTheEditorWithoutSaving()
    {
        var (vm, service) = await Editing();
        vm.EditDirectionalGains[0].Gain = 0.5;

        vm.DiscardEdit();

        Assert.False(vm.IsEditing);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Empty(service.SaveCalls);
        Assert.Empty(vm.EditDirectionalGains);
    }

    [Fact]
    public async Task WhileEditing_SelectionCannotChangeAndExportAndRefreshAreBlocked()
    {
        var (vm, service) = Create(
            Samples.Approved("p1", "valorant"),
            Samples.Approved("p2", "cs2", minutesAgo: 10));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.BeginEdit();
        var editing = vm.SelectedProfile;

        vm.SelectedProfile = vm.Profiles[1];
        await vm.ExportAsync();
        await vm.RefreshAsync();

        Assert.Same(editing, vm.SelectedProfile);
        Assert.Empty(service.ExportCalls);
        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.False(vm.RefreshCommand.CanExecute(null));
        Assert.True(vm.IsEditing);
    }

    [Fact]
    public async Task OnlyAnUnsavedEdit_BlocksLeavingThePage()
    {
        var (vm, _) = await Editing();
        Assert.False(vm.HasUnsavedChanges);

        vm.EditDirectionalGains[0].Gain = 0.9;
        Assert.True(vm.HasUnsavedChanges);

        vm.DiscardEdit();
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ProfilesPage_IsBlockedFromLeavingByTheShell()
    {
        var (vm, _) = await Editing();
        vm.EditDirectionalGains[0].Gain = 0.9;

        var pages = StubPage.All().Where(x => x.Key != PageKey.Profiles).Cast<PageViewModelBase>().ToList();
        pages.Add(vm);
        var main = new MainViewModel(pages);
        await main.NavigateAsync(PageKey.Profiles);

        var allowed = await main.NavigateAsync(PageKey.Dashboard);

        Assert.False(allowed);
        Assert.Equal(PageKey.Profiles, main.CurrentKey);
    }

    // ---- Export formats ---------------------------------------------

    [Fact]
    public async Task ChoosingAFormat_ChangesTheSuggestedExtension()
    {
        var (vm, _) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        Assert.EndsWith(".json", vm.ExportPath);

        vm.SelectedExportFormat = vm.ExportFormats
            .Single(x => x.Format == ProfileExportFormat.Toml);

        Assert.EndsWith(".toml", vm.ExportPath);
    }

    [Fact]
    public async Task Export_SendsTheChosenFormat()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.SelectedExportFormat = vm.ExportFormats
            .Single(x => x.Format == ProfileExportFormat.Ini);
        vm.ExportPath = Path.Combine(Path.GetTempPath(), "x", "profile.ini");

        await vm.ExportAsync();

        Assert.Equal(ProfileExportFormat.Ini, Assert.Single(service.ExportFormats));
        Assert.Contains("INI", vm.StatusMessage);
    }

    // ---- Clone --------------------------------------------------------

    [Fact]
    public async Task Clone_IsUnavailableUntilANewGameIdIsTyped()
    {
        var (vm, _) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];

        Assert.False(vm.CanClone);

        vm.CloneGameId = "valorant-casual";
        Assert.True(vm.CanClone);

        vm.CloneGameId = "VALORANT";
        Assert.False(vm.CanClone);
    }

    [Fact]
    public async Task Clone_CallsTheServiceAndSelectsTheNewProfile()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant"));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        vm.CloneGameId = "valorant-casual";

        await vm.CloneAsync();

        var call = Assert.Single(service.CloneCalls);
        Assert.Equal(("valorant", "valorant-casual"), call);
        Assert.Equal("valorant-casual", vm.SelectedProfile?.GameId);
        Assert.Equal(string.Empty, vm.CloneGameId);
        Assert.Contains("Cloned", vm.StatusMessage);
    }

    // ---- Revisions ----------------------------------------------------

    private static ProfileRevision Revision(string id, double sector0)
    {
        return new ProfileRevision
        {
            Id = id,
            GameId = "valorant",
            Profile = Samples.Profile(sector0Gain: sector0),
            SourceProfileId = "prf_old",
            RecommendationId = "rec_old",
            CreatedAtUtc = Samples.Now.AddMinutes(-30)
        };
    }

    [Fact]
    public async Task SelectingAProfile_LoadsItsSavedCopies()
    {
        var (vm, service) = Create(
            Samples.Approved("p1", "valorant"),
            Samples.Approved("p2", "cs2", minutesAgo: 10));
        service.Revisions.Add(Revision("rev_1", 0.95));
        await vm.RefreshAsync();

        vm.SelectedProfile = vm.Profiles.Single(x => x.GameId == "valorant");
        await vm.LoadRevisionsAsync();

        Assert.True(vm.HasRevisions);
        Assert.Equal("rev_1", Assert.Single(vm.Revisions).Id);
        Assert.False(vm.CanRevertRevision);
    }

    [Fact]
    public async Task Revert_RestoresTheChosenCopy()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant", sector0Gain: 1.0));
        service.Revisions.Add(Revision("rev_1", 0.95));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        await vm.LoadRevisionsAsync();

        vm.SelectedRevision = vm.Revisions[0];
        Assert.True(vm.CanRevertRevision);

        await vm.RevertRevisionAsync();

        var call = Assert.Single(service.RestoreCalls);
        Assert.Equal(("valorant", "rev_1"), call);
        Assert.Equal(0.95, vm.SelectedProfile?.Profile.DirectionalGains[0]);
        Assert.Contains("Restored", vm.StatusMessage);
    }

    [Fact]
    public async Task Revert_IsUnavailableWithoutAChosenCopy()
    {
        var (vm, service) = Create(Samples.Approved("p1", "valorant"));
        service.Revisions.Add(Revision("rev_1", 0.95));
        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles[0];
        await vm.LoadRevisionsAsync();

        await vm.RevertRevisionAsync();

        Assert.Empty(service.RestoreCalls);
        Assert.False(vm.RevertRevisionCommand.CanExecute(null));
    }

    // ---- Mixing -------------------------------------------------------

    [Fact]
    public async Task Mix_IsUnavailableUntilTwoDifferentProfilesAndATargetAreChosen()
    {
        var (vm, _) = Create(
            Samples.Approved("p1", "valorant"),
            Samples.Approved("p2", "cs2", minutesAgo: 10));
        await vm.RefreshAsync();

        Assert.False(vm.CanMix);

        vm.MixFirstProfile = vm.Profiles.Single(x => x.GameId == "valorant");
        vm.MixSecondProfile = vm.MixFirstProfile;
        Assert.False(vm.CanMix);

        vm.MixSecondProfile = vm.Profiles.Single(x => x.GameId == "cs2");
        vm.MixTargetGameId = "cs2";
        Assert.False(vm.CanMix);

        vm.MixTargetGameId = "valorant-mixed";
        Assert.True(vm.CanMix);
    }

    [Fact]
    public async Task Mix_UsesTheServiceAndSelectsTheNewProfile()
    {
        var (vm, service) = Create(
            Samples.Approved("p1", "valorant", sector0Gain: 1.0),
            Samples.Approved("p2", "cs2", minutesAgo: 10, sector0Gain: 0.8));
        await vm.RefreshAsync();
        vm.MixFirstProfile = vm.Profiles.Single(x => x.GameId == "valorant");
        vm.MixSecondProfile = vm.Profiles.Single(x => x.GameId == "cs2");
        vm.MixWeight = 0.25;
        vm.MixTargetGameId = "valorant-mixed";

        await vm.MixProfilesAsync();

        var call = Assert.Single(service.MixCalls);
        Assert.Equal(("valorant", "cs2", 0.25, "valorant-mixed"), call);
        Assert.Equal(string.Empty, vm.MixTargetGameId);
        Assert.Equal("valorant-mixed", vm.SelectedProfile?.GameId);
        Assert.Contains("Mixed", vm.StatusMessage);
        Assert.Equal(0.85, vm.SelectedProfile!.Profile.DirectionalGains[0], 6);
    }

    [Fact]
    public async Task Mix_Failure_IsReportedWithoutASuccessMessage()
    {
        var (vm, service) = Create(
            Samples.Approved("p1", "valorant"),
            Samples.Approved("p2", "cs2", minutesAgo: 10));
        service.MixFailure = new IOException("db unreadable");
        await vm.RefreshAsync();
        vm.MixFirstProfile = vm.Profiles.Single(x => x.GameId == "valorant");
        vm.MixSecondProfile = vm.Profiles.Single(x => x.GameId == "cs2");
        vm.MixTargetGameId = "mixed";

        await vm.MixProfilesAsync();

        Assert.Equal("db unreadable", vm.ErrorMessage);
        Assert.False(vm.HasStatusMessage);
    }
}
