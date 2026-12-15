using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UAM.Application;
using UAM.Data;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// Renders the real Profiles page against a SQLite file and drives the mixing
/// card: the mixed row is stored as a manually edited profile.
/// </summary>
public sealed class ProfilesHeadlessTests
{
    [AvaloniaFact]
    public void MixCard_CreatesASavedManuallyEditedProfile()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-headless-profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var databasePath = Path.Combine(folder, "uam.db");
        var factory = new TrainingStoreFactory(databasePath);

        try
        {
            HeadlessTestApp.Wait(SeedAsync(factory));

            var service = new ProfileService(
                factory,
                new UamApplicationOptions { DatabasePath = databasePath });
            var vm = new ProfilesViewModel(service, Path.Combine(folder, "exports"));
            var view = new ProfilesView { DataContext = vm };
            var window = new Window
            {
                Width = 1200,
                Height = 1000,
                Content = view
            };

            window.Show();

            try
            {
                Dispatcher.UIThread.RunJobs();
                HeadlessTestApp.Wait(vm.RefreshAsync());
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(2, vm.Profiles.Count);

                vm.MixFirstProfile = vm.Profiles.Single(x => x.GameId == "valorant");
                vm.MixSecondProfile = vm.Profiles.Single(x => x.GameId == "cs2");
                vm.MixWeight = 0.71;
                vm.MixTargetGameId = "valorant-mixed";
                Dispatcher.UIThread.RunJobs();

                var mixButton = view.GetLogicalDescendants()
                    .OfType<Button>()
                    .Single(x => string.Equals(x.Content as string, "Mix profiles"));

                Assert.True(mixButton.IsEffectivelyEnabled);

                HeadlessTestApp.Wait(vm.MixCommand.ExecuteAsync(null));
                Dispatcher.UIThread.RunJobs();

                var mixed = vm.Profiles.Single(x => x.GameId == "valorant-mixed");
                Assert.True(mixed.IsManuallyEdited);
                Assert.Equal(0.71 * 1.0 + 0.29 * 0.8, mixed.Profile.DirectionalGains[0], 6);
                Assert.Equal("valorant-mixed", vm.SelectedProfile?.GameId);

                var saved = HeadlessTestApp.Wait(service.GetProfileAsync("valorant-mixed"));
                Assert.NotNull(saved);
                Assert.True(saved!.IsManuallyEdited);
                Assert.Equal(0.71 * 1.0 + 0.29 * 0.8, saved.Profile.DirectionalGains[0], 6);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task SeedAsync(TrainingStoreFactory factory)
    {
        await using var store = await factory.CreateAsync();
        await store.SaveApprovedProfileAsync(
            Samples.Approved("prf_v", "valorant", sector0Gain: 1.0));
        await store.SaveApprovedProfileAsync(
            Samples.Approved("prf_c", "cs2", minutesAgo: 10, sector0Gain: 0.8));
    }
}
