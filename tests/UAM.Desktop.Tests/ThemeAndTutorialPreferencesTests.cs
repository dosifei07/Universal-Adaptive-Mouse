using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.Theming;
using UAM.Desktop.Tutorial;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

public sealed class ThemePreferencesTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(),
        "uam-theme-tests-" + Guid.NewGuid().ToString("N"));

    public ThemePreferencesTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void BuiltInThemesAllParseAndHaveUniqueIds()
    {
        Assert.NotEmpty(ThemeCatalog.All);
        Assert.Equal(
            ThemeCatalog.All.Count,
            ThemeCatalog.All.Select(x => x.Id).Distinct().Count());

        foreach (var theme in ThemeCatalog.All)
        {
            Assert.True(theme.IsValid(), theme.Id);
            Assert.False(theme.IsCustom);
        }
    }

    [Fact]
    public void InvalidHexIsRejected()
    {
        Assert.False((ThemeCatalog.All[0] with { Accent = "not-a-colour" }).IsValid());
    }

    [Fact]
    public void SelectionAndCustomPalettesRoundTrip()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var custom = ThemeCatalog.All[0] with
        {
            Id = "custom-test",
            Name = "My palette",
            Description = "Custom light palette",
            IsCustom = true,
            Accent = "#112233"
        };

        var store = ThemePreferences.ForDatabase(databasePath);
        store.Save(custom.Id, [custom]);

        var loaded = ThemePreferences.ForDatabase(databasePath);

        Assert.Equal(custom.Id, loaded.CurrentId);
        var theme = Assert.Single(loaded.CustomThemes);
        Assert.Equal("My palette", theme.Name);
        Assert.Equal("#112233", theme.Accent);
        Assert.True(theme.IsCustom);
    }

    [Fact]
    public void BrokenFileFallsBackToDefaults()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, ThemePreferences.FileName),
            "{ this is not json");

        var loaded = ThemePreferences.ForDatabase(databasePath);

        Assert.Null(loaded.CurrentId);
        Assert.Empty(loaded.CustomThemes);
    }

    [Fact]
    public void UnparseableCustomPaletteIsDropped()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var invalid = ThemeCatalog.All[0] with
        {
            Id = "custom-bad",
            Name = "Bad",
            IsCustom = true,
            Card = "nope"
        };

        ThemePreferences.ForDatabase(databasePath).Save("custom-bad", [invalid]);

        var loaded = ThemePreferences.ForDatabase(databasePath);

        Assert.Empty(loaded.CustomThemes);
    }
}

public sealed class TutorialPreferencesTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(),
        "uam-tutorial-tests-" + Guid.NewGuid().ToString("N"));

    public TutorialPreferencesTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void FreshInstallShowsTheTourOnce()
    {
        var databasePath = Path.Combine(_folder, "uam.db");

        var first = TutorialPreferences.ForDatabase(databasePath);
        Assert.False(first.HasSeenTutorial);

        first.MarkSeen();

        var second = TutorialPreferences.ForDatabase(databasePath);
        Assert.True(second.HasSeenTutorial);
    }

    [Fact]
    public void BrokenFileShowsTheTourAgain()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, TutorialPreferences.FileName),
            "not json");

        Assert.False(
            TutorialPreferences.ForDatabase(databasePath).HasSeenTutorial);
    }

    [Fact]
    public void TourStepsCoverEverySuggestedPage()
    {
        Assert.Equal(7, TutorialContent.Steps.Count);
        Assert.All(TutorialContent.Steps, step =>
        {
            Assert.False(string.IsNullOrWhiteSpace(step.Title));
            Assert.False(string.IsNullOrWhiteSpace(step.Body));
        });

        var pages = TutorialContent.Steps
            .Where(x => x.OpenPage is not null)
            .Select(x => x.OpenPage!.Value)
            .ToHashSet();

        Assert.Contains(PageKey.Integrations, pages);
        Assert.Contains(PageKey.Analysis, pages);
        Assert.Contains(PageKey.Optimization, pages);
        Assert.Contains(PageKey.Profiles, pages);
        Assert.Contains(PageKey.Settings, pages);
    }
}
