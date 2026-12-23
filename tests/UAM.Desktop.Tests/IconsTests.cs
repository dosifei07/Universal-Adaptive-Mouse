using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using UAM.Desktop.Controls;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;

namespace UAM.Desktop.Tests;

/// <summary>
/// Checks the Infinity-Gen-Icons subset: every navigation item names an icon,
/// the keys are unique, and the sidebar renders all of them with geometry.
/// </summary>
public sealed class IconsTests
{
    [Fact]
    public void EveryNavigationItemHasANonEmptyUniqueIconKey()
    {
        Assert.Equal(13, NavigationCatalog.Items.Count);

        Assert.All(NavigationCatalog.Items, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.IconKey));
            Assert.DoesNotContain('.', item.IconKey);
        });

        Assert.Equal(
            NavigationCatalog.Items.Count,
            NavigationCatalog.Items.Select(x => x.IconKey).Distinct().Count());
    }

    [AvaloniaFact]
    public void SidebarIconsRenderWithGeometryAndBoundsAndKeepAutomationNames()
    {
        var main = new MainViewModel(StubPage.All());
        var window = new MainWindow { DataContext = main };

        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var navButtons = window.GetLogicalDescendants()
                .OfType<Button>()
                .Where(x => x.Classes.Contains("nav"))
                .ToList();

            Assert.Equal(NavigationCatalog.Items.Count, navButtons.Count);

            foreach (var item in main.NavigationItems)
            {
                var button = navButtons.Single(x =>
                    AutomationProperties.GetName(x) == item.Title);

                var icon = button.GetLogicalDescendants()
                    .OfType<AppIcon>()
                    .Single();

                Assert.Equal(item.IconKey, icon.IconKey);
                Assert.NotNull(icon.Geometry);
                Assert.True(icon.Bounds.Width > 0, $"{item.IconKey} has no width.");
                Assert.True(icon.Bounds.Height > 0, $"{item.IconKey} has no height.");
                Assert.False(icon.Focusable);
                Assert.False(icon.IsHitTestVisible);
                Assert.True(
                    Avalonia.Application.Current!.TryFindResource(
                        "Icon." + item.IconKey,
                        out var resource) && resource is Geometry);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ActionIconKeysResolveToGeometry()
    {
        foreach (var key in new[]
                 {
                     "Help", "Refresh", "Search", "Warning", "Download",
                     "Upload", "Close", "Check", "Trash", "Copy"
                 })
        {
            Assert.True(
                Avalonia.Application.Current!.TryFindResource(
                    "Icon." + key,
                    out var resource),
                $"Icon.{key} is missing.");
            Assert.IsAssignableFrom<Geometry>(resource);
        }
    }

    [AvaloniaFact]
    public void AppIconIsDecorativeInTheAccessibilityTree()
    {
        var icon = new AppIcon { IconKey = "Dashboard" };
        var window = new Window { Width = 60, Height = 60, Content = icon };

        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var peer = ControlAutomationPeer.CreatePeerForElement(icon);

            Assert.NotNull(peer);
            Assert.False(peer!.IsControlElement());
            Assert.False(peer.IsContentElement());
        }
        finally
        {
            window.Close();
        }
    }
}
