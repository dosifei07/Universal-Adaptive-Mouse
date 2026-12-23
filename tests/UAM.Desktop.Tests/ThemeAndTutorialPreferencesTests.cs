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

    [Fact]
    public void InputLabelRoundTripsAndFallsBackForOlderPalettes()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var custom = ThemeCatalog.All[0] with
        {
            Id = "custom-label",
            Name = "Labelled",
            IsCustom = true,
            InputLabel = "#112233"
        };

        ThemePreferences.ForDatabase(databasePath).Save(custom.Id, [custom]);
        var loaded = Assert.Single(
            ThemePreferences.ForDatabase(databasePath).CustomThemes);

        Assert.Equal("#112233", loaded.InputLabel);

        // A palette written before the token existed has no InputLabel; it is
        // still valid and the service falls back to the muted text colour.
        var older = ThemeCatalog.All[0] with { InputLabel = string.Empty };
        Assert.True(older.IsValid());
    }

    [Fact]
    public void ThemeTransferRoundTripsEveryToken()
    {
        var original = ThemeCatalog.All[3] with
        {
            Id = "custom-shared",
            Name = "Shared",
            IsCustom = true,
            InputLabel = "#ABCDEF"
        };

        var json = ThemeTransfer.Serialize(original);
        var loaded = ThemeTransfer.Deserialize(json);

        Assert.Equal(original.Name, loaded.Name);
        Assert.Equal(original.Accent, loaded.Accent);
        Assert.Equal(original.InputLabel, loaded.InputLabel);
        Assert.Equal(original.Background, loaded.Background);
        Assert.True(loaded.IsCustom);
    }

    [Fact]
    public void ThemeTransferRejectsAFileThatIsNotATheme()
    {
        Assert.Throws<InvalidDataException>(
            () => ThemeTransfer.Deserialize("{\"hello\":true}"));
        Assert.Throws<InvalidDataException>(
            () => ThemeTransfer.Deserialize("not json"));
        Assert.Throws<InvalidDataException>(
            () => ThemeTransfer.Deserialize(string.Empty));
    }

    [Fact]
    public void ContrastWarnsAboutTextThatBlendsIntoTheCard()
    {
        var low = ThemeCatalog.All[0] with
        {
            TextPrimary = "#FFFFFF",
            Card = "#F7F7F7"
        };

        Assert.Contains(
            ThemeContrast.FindIssues(low),
            issue => issue.StartsWith("Primary text on cards", StringComparison.Ordinal));

        var readable = ThemeCatalog.All[0] with
        {
            TextPrimary = "#111111",
            Card = "#FFFFFF",
            TextSecondary = "#333333",
            TextMuted = "#555555",
            InputLabel = "#444444",
            AccentText = "#FFFFFF",
            Accent = "#1D4ED8",
            Success = "#166534",
            Warning = "#92400E",
            Danger = "#B91C1C"
        };

        Assert.DoesNotContain(
            ThemeContrast.FindIssues(readable),
            issue => issue.StartsWith("Primary text on cards", StringComparison.Ordinal));
    }

    [Fact]
    public void ContrastRatioMatchesTheKnownBlackAndWhiteValue()
    {
        Assert.Equal(
            21.0,
            ThemeContrast.ContrastRatio(
                Avalonia.Media.Colors.Black,
                Avalonia.Media.Colors.White),
            3);
    }

    [Fact]
    public void ExistingSixThemesRemainFlatAndTwoGlassThemesShip()
    {
        var flat = ThemeCatalog.All.Where(x => x.Material == ThemeMaterial.Flat).ToList();
        var glass = ThemeCatalog.All.Where(x => x.Material == ThemeMaterial.LiquidGlass).ToList();

        Assert.Equal(6, flat.Count);
        Assert.Equal(
            new[] { "glass-dark", "glass-light" },
            glass.Select(x => x.Id).OrderBy(x => x).ToArray());
        Assert.Contains(
            glass,
            x => x.Name == "Liquid Glass Light" && !x.IsDark);
        Assert.Contains(
            glass,
            x => x.Name == "Liquid Glass Dark" && x.IsDark);
    }

    [Fact]
    public void GlassThemesAreValidAndPassTheContrastChecks()
    {
        foreach (var theme in ThemeCatalog.All.Where(
                     x => x.Material == ThemeMaterial.LiquidGlass))
        {
            Assert.True(theme.IsValid(), theme.Id);
            Assert.Empty(ThemeContrast.FindIssues(theme));
        }
    }

    [Fact]
    public void OlderThemeFilesWithoutMaterialLoadAsFlat()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var custom = ThemeCatalog.All[0] with
        {
            Id = "custom-old",
            Name = "Old palette",
            IsCustom = true
        };

        ThemePreferences.ForDatabase(databasePath).Save(custom.Id, [custom]);

        var path = Path.Combine(_folder, ThemePreferences.FileName);
        var withoutMaterial = string.Join(
            "\n",
            File.ReadAllLines(path).Where(line => !line.Contains("\"material\"", StringComparison.Ordinal)));
        File.WriteAllText(path, withoutMaterial);

        var loaded = ThemePreferences.ForDatabase(databasePath);
        var stored = Assert.Single(loaded.CustomThemes);

        Assert.Equal(ThemeMaterial.Flat, stored.Material);

        // The transfer envelope is compatible in the same way.
        var exported = ThemeTransfer.Serialize(custom);
        var exportedWithoutMaterial = string.Join(
            "\n",
            exported.Split('\n').Where(line => !line.Contains("\"material\"", StringComparison.Ordinal)));

        Assert.Equal(
            ThemeMaterial.Flat,
            ThemeTransfer.Deserialize(exportedWithoutMaterial).Material);
    }

    [Fact]
    public void MaterialRoundTripsThroughPreferencesAndTransfer()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var custom = ThemeCatalog.All[0] with
        {
            Id = "custom-glass",
            Name = "Glass copy",
            IsCustom = true,
            Material = ThemeMaterial.LiquidGlass
        };

        ThemePreferences.ForDatabase(databasePath).Save(custom.Id, [custom]);
        var loaded = Assert.Single(
            ThemePreferences.ForDatabase(databasePath).CustomThemes);
        Assert.Equal(ThemeMaterial.LiquidGlass, loaded.Material);

        var transfer = ThemeTransfer.Deserialize(ThemeTransfer.Serialize(custom));
        Assert.Equal(ThemeMaterial.LiquidGlass, transfer.Material);
    }

    [Fact]
    public void EffectFlagsDefaultToFalseAndRoundTrip()
    {
        var databasePath = Path.Combine(_folder, "uam.db");

        var fresh = ThemePreferences.ForDatabase(databasePath);
        Assert.False(fresh.SolidSurfaces);
        Assert.False(fresh.ReducedMotion);

        fresh.Save("graphite", [], solidSurfaces: true, reducedMotion: true);
        var saved = ThemePreferences.ForDatabase(databasePath);
        Assert.True(saved.SolidSurfaces);
        Assert.True(saved.ReducedMotion);

        // An older file with neither field keeps both defaults.
        File.WriteAllText(
            Path.Combine(_folder, ThemePreferences.FileName),
            "{\"currentId\":\"graphite\"}");
        var old = ThemePreferences.ForDatabase(databasePath);
        Assert.False(old.SolidSurfaces);
        Assert.False(old.ReducedMotion);
    }

    [Fact]
    public void BrokenEffectsFileFallsBackToFlatDefaults()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, ThemePreferences.FileName),
            "{\"solidSurfaces\":\"yes\",\"reducedMotion\":true}");

        var loaded = ThemePreferences.ForDatabase(databasePath);

        Assert.False(loaded.SolidSurfaces);
        Assert.True(loaded.ReducedMotion);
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
    public void RemembersTheCurrentStepWithoutMarkingTheTourSeen()
    {
        var databasePath = Path.Combine(_folder, "uam.db");

        var preferences = TutorialPreferences.ForDatabase(databasePath);
        preferences.RecordStep(4);

        var reopened = TutorialPreferences.ForDatabase(databasePath);
        Assert.False(reopened.HasSeenTutorial);
        Assert.Equal(4, reopened.LastStepIndex);
    }

    [Fact]
    public void RecentBoundariesKeepNewestFirstWithoutDuplicates()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var preferences = TransformationBoundaryPreferences.ForDatabase(databasePath);

        for (var i = 0; i < 12; i++)
        {
            preferences.Record($"app-{i}");
        }

        Assert.Equal(
            TransformationBoundaryPreferences.MaximumRecent,
            preferences.Recent.Count);
        Assert.Equal("app-11", preferences.Recent[0]);

        preferences.Record("APP-8");

        Assert.Equal("APP-8", preferences.Recent[0]);
        Assert.Equal(
            1,
            preferences.Recent.Count(x =>
                string.Equals(x, "app-8", StringComparison.OrdinalIgnoreCase)));

        var reloaded = TransformationBoundaryPreferences.ForDatabase(databasePath);
        Assert.Equal("APP-8", reloaded.Recent[0]);
    }

    [Fact]
    public void BrokenRecentBoundariesFileFallsBackToEmpty()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, TransformationBoundaryPreferences.FileName),
            "not json");

        Assert.Empty(
            TransformationBoundaryPreferences.ForDatabase(databasePath).Recent);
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
