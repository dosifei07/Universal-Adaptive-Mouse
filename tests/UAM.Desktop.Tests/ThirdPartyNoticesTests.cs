using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using UAM.Application;
using UAM.Desktop.Shared;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// Checks that the licence and third-party notices are embedded in the desktop
/// assembly and shown on the Settings page, so the single-file Windows build
/// carries them without extra files.
/// </summary>
public sealed class ThirdPartyNoticesTests
{
    [Fact]
    public void EmbeddedNoticesHoldTheLicenceAndTheIconAttribution()
    {
        var text = ThirdPartyNotices.Text;

        Assert.Contains("MIT License", text, StringComparison.Ordinal);
        Assert.Contains("Infinity-Gen-Icons", text, StringComparison.Ordinal);
        Assert.Contains("leoerdman", text, StringComparison.Ordinal);
        Assert.Contains("d3ec6386a57197d50503a88d19838c4cb1a0e460", text, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2026 Infinity Gen", text, StringComparison.Ordinal);
        Assert.Contains("Third-party notices", text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void SettingsPageShowsTheNoticesInAnExpander()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-notices-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            var view = new SettingsView
            {
                DataContext = new SettingsViewModel(
                    new UamApplicationOptions
                    {
                        DatabasePath = Path.Combine(folder, "uam.db")
                    },
                    new FakeDashboardService())
            };

            var notices = Assert.Single(
                view.GetLogicalDescendants().OfType<TextBox>(),
                x => x.Name == "NoticesText");

            Assert.True(notices.IsReadOnly);
            Assert.Equal(ThirdPartyNotices.Text, notices.Text);
            Assert.Contains(
                "Infinity-Gen-Icons",
                notices.Text,
                StringComparison.Ordinal);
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
}
