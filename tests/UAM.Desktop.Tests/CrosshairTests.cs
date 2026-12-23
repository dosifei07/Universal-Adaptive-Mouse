using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using UAM.Desktop.Controls;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

public sealed class CrosshairTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(),
        "uam-crosshair-tests",
        Guid.NewGuid().ToString("N"));

    public CrosshairTests()
    {
        Directory.CreateDirectory(_folder);
    }

    [Fact]
    public void SettingsClampToDrawableRangesAndFallBackToDefaultColours()
    {
        var settings = new CrosshairSettings
        {
            Shape = (CrosshairShape)99,
            Color = "not-a-colour",
            OutlineColor = "00ff00",
            Length = 999,
            Gap = -5,
            Thickness = double.NaN,
            Opacity = 200,
            OffsetX = -500
        }.Normalize();

        var defaults = CrosshairSettings.Default;

        Assert.Equal(defaults.Shape, settings.Shape);
        Assert.Equal(CrosshairSettings.DefaultColor, settings.Color);
        Assert.Equal(CrosshairSettings.DefaultColor, settings.OutlineColor);
        Assert.Equal(CrosshairSettings.MaximumLength, settings.Length);
        Assert.Equal(CrosshairSettings.MinimumGap, settings.Gap);
        Assert.Equal(defaults.Thickness, settings.Thickness);
        Assert.Equal(CrosshairSettings.MaximumOpacity, settings.Opacity);
        Assert.Equal(CrosshairSettings.MinimumOffset, settings.OffsetX);
    }

    [Fact]
    public void PreferencesSaveAndReloadBesideTheDatabase()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var store = CrosshairPreferences.ForDatabase(databasePath);
        var changed = 0;
        store.Changed += (_, _) => changed++;

        store.Save(new CrosshairSettings
        {
            Shape = CrosshairShape.CrossWithDot,
            Color = "#ff8800",
            Gap = 8,
            DotSize = 5
        });

        var reloaded = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(1, changed);
        Assert.Equal(CrosshairShape.CrossWithDot, reloaded.Current.Shape);
        Assert.Equal("#FF8800", reloaded.Current.Color);
        Assert.Equal(8, reloaded.Current.Gap);
        Assert.Equal(5, reloaded.Current.DotSize);
    }

    [Fact]
    public void BrokenPreferencesFileLeavesTheDefaultCrosshair()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, CrosshairPreferences.FileName),
            "not json");

        Assert.Equal(
            CrosshairSettings.Default,
            CrosshairPreferences.ForDatabase(databasePath).Current);
    }

    [Fact]
    public void ViewModelSavesValidChangesAndKeepsTheLastColourForBadText()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var preferences = CrosshairPreferences.ForDatabase(databasePath);
        var viewModel = new CrosshairViewModel(preferences);

        viewModel.ColorHex = "#112233";
        viewModel.Gap = 12;
        viewModel.ColorHex = "bad";

        Assert.True(viewModel.HasColorError);
        Assert.Equal("#112233", viewModel.Crosshair.Color);
        Assert.Equal(12, viewModel.Crosshair.Gap);
        Assert.Equal("#112233", preferences.Current.Color);

        viewModel.ResetCommand.Execute(null);

        Assert.Equal(CrosshairSettings.Default, preferences.Current);
        Assert.False(viewModel.HasColorError);
    }

    [AvaloniaFact]
    public void LabGridUsesTheSharedCrosshairAndUpdatesWhenItChanges()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        var lab = new LabViewModel(
            service: null,
            crosshairPreferences: preferences);
        var notifications = 0;
        lab.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LabViewModel.Crosshair))
            {
                notifications++;
            }
        };

        preferences.Save(new CrosshairSettings
        {
            Shape = CrosshairShape.Circle,
            Color = "#00AAFF"
        });

        Assert.Equal(CrosshairShape.Circle, lab.Crosshair.Shape);
        Assert.Equal("#00AAFF", lab.Crosshair.Color);
        Assert.Equal(1, notifications);

        var canvas = new LabCanvasControl { Lab = lab };
        Assert.Equal(CrosshairShape.Circle, canvas.Crosshair!.Shape);
    }

    [Fact]
    public void PresetsSaveReloadSwitchUpdateAndDelete()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var preferences = CrosshairPreferences.ForDatabase(databasePath);
        var green = preferences.CreatePreset(
            "Green",
            new CrosshairSettings { Color = "#00FF00", Gap = 4 });
        var blue = preferences.CreatePreset(
            "Blue",
            new CrosshairSettings
            {
                Shape = CrosshairShape.Dot,
                Color = "#0000FF",
                Gap = 10
            });

        Assert.Equal(2, preferences.Presets.Count);
        Assert.Equal(blue.Id, preferences.ActivePresetId);

        var reloaded = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(["Green", "Blue"], reloaded.Presets.Select(x => x.Name));
        Assert.Equal(blue.Id, reloaded.ActivePresetId);
        Assert.Equal(CrosshairShape.Dot, reloaded.Current.Shape);

        Assert.True(reloaded.SelectPreset(green.Id));
        Assert.Equal(4, reloaded.Current.Gap);

        // Saving current edits leaves saved presets alone until updated.
        reloaded.Save(new CrosshairSettings { Color = "#00FF00", Gap = 7 });
        Assert.Equal(4, reloaded.Presets.Single(x => x.Id == green.Id).Settings.Gap);

        Assert.True(reloaded.UpdatePreset(
            green.Id,
            new CrosshairSettings { Color = "#00FF00", Gap = 7 }));

        var afterEdit = CrosshairPreferences.ForDatabase(databasePath);
        Assert.Equal(7, afterEdit.Presets.Single(x => x.Id == green.Id).Settings.Gap);
        Assert.Equal(10, afterEdit.Presets.Single(x => x.Id == blue.Id).Settings.Gap);

        Assert.True(afterEdit.DeletePreset(green.Id));
        Assert.Null(afterEdit.ActivePresetId);
        Assert.Equal(7, afterEdit.Current.Gap);
        Assert.Single(afterEdit.Presets);
    }

    [Fact]
    public void PresetNamesGetDefaultsAndNumberSuffixes()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        var first = preferences.CreatePreset("  ", CrosshairSettings.Default);
        var second = preferences.CreatePreset("Crosshair", CrosshairSettings.Default);
        var third = preferences.CreatePreset("crosshair", CrosshairSettings.Default);

        Assert.Equal("Crosshair", first.Name);
        Assert.Equal("Crosshair (2)", second.Name);
        Assert.Equal("crosshair (3)", third.Name);
    }

    [Fact]
    public void LegacyCrosshairFileStillLoadsTheCurrentSettings()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, CrosshairPreferences.FileName),
            """{"shape":"Circle","color":"#112233","gap":9}""");

        var preferences = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(CrosshairShape.Circle, preferences.Current.Shape);
        Assert.Equal("#112233", preferences.Current.Color);
        Assert.Equal(9, preferences.Current.Gap);
        Assert.Empty(preferences.Presets);
    }

    [Fact]
    public void ViewModelSavesSwitchesAndDeletesPresets()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        var viewModel = new CrosshairViewModel(preferences);

        viewModel.ColorHex = "#FF0000";
        viewModel.NewPresetName = "Red";
        viewModel.SavePresetCommand.Execute(null);

        viewModel.ColorHex = "#0000FF";
        viewModel.Gap = 9;
        viewModel.NewPresetName = "Blue";
        viewModel.SavePresetCommand.Execute(null);

        Assert.Equal(2, viewModel.Presets.Count);
        Assert.Equal("Blue", viewModel.SelectedPreset!.Name);
        Assert.Equal(9, viewModel.Crosshair.Gap);
        Assert.Equal("#FF0000", preferences.Presets.Single(x => x.Name == "Red").Settings.Color);

        viewModel.SelectedPreset = viewModel.Presets[0];
        Assert.Equal("#FF0000", viewModel.Crosshair.Color);

        // Editing changes the current crosshair, and Update preset saves it.
        viewModel.Gap = 5;
        Assert.Equal(4, preferences.Presets.Single(x => x.Name == "Red").Settings.Gap);
        viewModel.UpdatePresetCommand.Execute(null);
        Assert.Equal(5, preferences.Presets.Single(x => x.Name == "Red").Settings.Gap);

        viewModel.DeletePresetCommand.Execute(null);
        Assert.Single(viewModel.Presets);
        Assert.Null(viewModel.SelectedPreset);
        Assert.Equal("#FF0000", viewModel.Crosshair.Color);
    }

    [AvaloniaFact]
    public void ExporterWritesTransparentPngWithFillAndOutlineAtExpectedPixels()
    {
        var settings = new CrosshairSettings
        {
            Shape = CrosshairShape.Cross,
            Color = "#FF0000",
            OutlineColor = "#0000FF",
            Length = 10,
            Gap = 4,
            Thickness = 2,
            OutlineThickness = 2,
            Opacity = 100
        };
        var path = Path.Combine(_folder, "cross.png");

        CrosshairImageExporter.SavePng(settings, path);

        Assert.True(File.Exists(path));
        var raw = File.ReadAllBytes(path);
        Assert.True(raw.Length > 0, "empty png: " + raw.Length);

        using var bitmap = SKBitmap.Decode(raw);

        Assert.NotNull(bitmap);
        Assert.Equal(CrosshairImageExporter.GetCanvasSize(settings), new Avalonia.PixelSize(bitmap.Width, bitmap.Height));
        Assert.True(bitmap.Width > 0 && bitmap.Height > 0);

        // Corners and the centre gap stay transparent.
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).Alpha);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).Alpha);

        var center = bitmap.Width / 2;

        // Right arm fill: gap 4 + half the arm length inside the fill.
        var fill = bitmap.GetPixel(center + 4 + 5, center);

        Assert.Equal(255, fill.Alpha);
        Assert.True(fill.Red > 230 && fill.Green < 20 && fill.Blue < 20, fill.ToString());

        // Two pixels above the arm is its outline.
        var outline = bitmap.GetPixel(center + 4 + 5, center - 2);

        Assert.Equal(255, outline.Alpha);
        Assert.True(outline.Blue > 230 && outline.Red < 20, outline.ToString());
    }

    [AvaloniaFact]
    public void ExporterOpacityAffectsAlpha()
    {
        var path = Path.Combine(_folder, "half.png");

        CrosshairImageExporter.SavePng(
            new CrosshairSettings
            {
                Shape = CrosshairShape.Cross,
                Color = "#FF0000",
                OutlineThickness = 0,
                Opacity = 50
            },
            path);

        using var bitmap = SKBitmap.Decode(path);
        var center = bitmap.Width / 2;
        var pixel = bitmap.GetPixel(center + 4 + 5, center);

        Assert.InRange(pixel.Alpha, 110, 145);
    }

    [AvaloniaFact]
    public void ExporterKeepsTheOffsetAndGrowsTheCanvas()
    {
        var settings = new CrosshairSettings
        {
            Shape = CrosshairShape.Cross,
            Color = "#00FF00",
            OutlineThickness = 0,
            OffsetX = 10,
            OffsetY = 0
        };
        var path = Path.Combine(_folder, "offset.png");

        CrosshairImageExporter.SavePng(settings, path);

        using var bitmap = SKBitmap.Decode(path);
        var center = bitmap.Width / 2;

        // The crosshair origin is the canvas centre; the right arm moved right
        // by the offset while the canvas grew to hold it.
        Assert.Equal(0, bitmap.GetPixel(center + 4 + 5, center).Alpha);
        Assert.Equal(255, bitmap.GetPixel(center + 10 + 4 + 5, center).Alpha);
        Assert.Equal(0, bitmap.GetPixel(center - 4 - 5, center).Alpha);
        Assert.Equal(
            CrosshairImageExporter.GetCanvasSize(settings),
            new Avalonia.PixelSize(bitmap.Width, bitmap.Height));
    }

    [AvaloniaFact]
    public void ExporterScaleMultipliesCanvasAndDrawing()
    {
        var settings = new CrosshairSettings
        {
            Shape = CrosshairShape.Cross,
            Color = "#FF0000",
            OutlineThickness = 0,
            Length = 10,
            Gap = 4,
            Thickness = 2
        };
        var single = CrosshairImageExporter.GetCanvasSize(settings);
        var doubled = CrosshairImageExporter.GetCanvasSize(settings, 2);

        Assert.Equal((single.Width * 2) - 1, doubled.Width);

        var path = Path.Combine(_folder, "scaled.png");

        CrosshairImageExporter.SavePng(settings, path, 2);

        using var bitmap = SKBitmap.Decode(path);
        var center = bitmap.Width / 2;

        Assert.Equal(doubled.Width, bitmap.Width);
        Assert.Equal(255, bitmap.GetPixel(center + ((4 + 5) * 2), center).Alpha);
        Assert.Equal(0, bitmap.GetPixel(center + 4, center).Alpha);
    }

    [AvaloniaFact]
    public void ExporterDrawsCircleAndCrossWithDot()
    {
        var circlePath = Path.Combine(_folder, "circle.png");

        CrosshairImageExporter.SavePng(
            new CrosshairSettings
            {
                Shape = CrosshairShape.Circle,
                Color = "#00FFFF",
                Length = 10,
                Thickness = 4,
                OutlineThickness = 0
            },
            circlePath);

        using (var circle = SKBitmap.Decode(circlePath))
        {
            var center = circle.Width / 2;

            Assert.True(circle.GetPixel(center + 10, center).Alpha > 0);
            Assert.Equal(0, circle.GetPixel(center, center).Alpha);
            Assert.Equal(0, circle.GetPixel(0, 0).Alpha);
        }

        var bothPath = Path.Combine(_folder, "both.png");

        CrosshairImageExporter.SavePng(
            new CrosshairSettings
            {
                Shape = CrosshairShape.CrossWithDot,
                Color = "#FF0000",
                DotSize = 4,
                OutlineThickness = 0
            },
            bothPath);

        using (var both = SKBitmap.Decode(bothPath))
        {
            var center = both.Width / 2;

            Assert.Equal(255, both.GetPixel(center, center).Alpha);
            Assert.Equal(255, both.GetPixel(center + 4 + 5, center).Alpha);
        }
    }

    [AvaloniaFact]
    public void ExporterHandlesNormalizeBoundaryValues()
    {
        var path = Path.Combine(_folder, "extreme.png");

        CrosshairImageExporter.SavePng(
            new CrosshairSettings
            {
                Shape = CrosshairShape.CrossWithDot,
                Length = 9999,
                Gap = 9999,
                Thickness = 9999,
                DotSize = 9999,
                OutlineThickness = 0,
                Opacity = 0,
                OffsetX = 9999,
                OffsetY = -9999
            },
            path);

        using var bitmap = SKBitmap.Decode(path);

        Assert.NotNull(bitmap);
        Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
        Assert.True(bitmap.Width < 1000 && bitmap.Height < 1000);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).Alpha);
    }

    [Fact]
    public void ViewModelExportWritesThroughTheWriterAndReportsStatus()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        var writer = new FakeWriter();
        var viewModel = new CrosshairViewModel(preferences, writer);
        var path = Path.Combine(_folder, "out.png");

        viewModel.NewPresetName = "Green: dot/1";
        viewModel.ColorHex = "#00FF00";
        viewModel.SavePresetCommand.Execute(null);

        Assert.True(viewModel.CanExportPng);
        Assert.Equal("Green- dot-1.png", viewModel.SuggestedExportFileName);
        Assert.True(viewModel.ExportPng(path));
        Assert.Equal(path, writer.LastPath);
        Assert.Equal(viewModel.Crosshair, writer.LastSettings);
        Assert.True(viewModel.HasExportStatusMessage);
        Assert.Contains(path, viewModel.ExportStatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.HasExportErrorMessage);
    }

    [Fact]
    public void ViewModelExportReportsWriterFailuresAndMissingWriter()
    {
        var writer = new FakeWriter { Failure = new IOException("disk full") };
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            writer);

        Assert.False(viewModel.ExportPng(Path.Combine(_folder, "out.png")));
        Assert.False(viewModel.HasExportStatusMessage);
        Assert.Contains("disk full", viewModel.ExportErrorMessage, StringComparison.Ordinal);

        var unconfigured = new CrosshairViewModel(CrosshairPreferences.CreateInMemory());

        Assert.False(unconfigured.CanExportPng);
        Assert.False(unconfigured.ExportPng(Path.Combine(_folder, "out.png")));
        Assert.Contains("not configured", unconfigured.ExportErrorMessage, StringComparison.Ordinal);
        Assert.Equal("crosshair.png", unconfigured.SuggestedExportFileName);

        unconfigured.ReportExportFailure("picker closed");
        Assert.Equal("picker closed", unconfigured.ExportErrorMessage);
    }

    [Fact]
    public void ViewModelShowsUpdatesAndStopsTheOverlay()
    {
        var overlay = new FakeOverlay();
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: overlay);

        Assert.True(viewModel.CanShowOverlay);
        Assert.False(viewModel.IsOverlayVisible);
        Assert.Equal("Show overlay", viewModel.OverlayButtonText);

        viewModel.ToggleOverlayCommand.Execute(null);

        Assert.True(viewModel.IsOverlayVisible);
        Assert.True(overlay.IsVisible);
        Assert.Equal("Stop overlay", viewModel.OverlayButtonText);
        Assert.Equal(viewModel.Crosshair, overlay.LastSettings);
        Assert.True(viewModel.HasOverlayStatusMessage);
        Assert.False(viewModel.HasOverlayErrorMessage);

        viewModel.Gap = 14;

        Assert.Equal(14, overlay.LastSettings!.Gap);

        viewModel.ToggleOverlayCommand.Execute(null);

        Assert.False(viewModel.IsOverlayVisible);
        Assert.False(overlay.IsVisible);
        Assert.Equal("Show overlay", viewModel.OverlayButtonText);
        Assert.Contains("stopped", viewModel.OverlayStatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ViewModelFollowsAnOverlayClosedOutsideThePage()
    {
        var overlay = new FakeOverlay();
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: overlay);

        viewModel.ToggleOverlay();
        Assert.True(viewModel.IsOverlayVisible);

        overlay.CloseUnexpectedly("The X11 display closed.");

        Assert.False(viewModel.IsOverlayVisible);
        Assert.Equal("Show overlay", viewModel.OverlayButtonText);
        Assert.Equal("The X11 display closed.", viewModel.OverlayErrorMessage);
        Assert.False(viewModel.HasOverlayStatusMessage);
    }

    [Fact]
    public void ViewModelReportsOverlayFailuresAndUnsupportedHosts()
    {
        var failing = new FakeOverlay
        {
            ShowError = "The X11 server has no SHAPE extension."
        };
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: failing);

        viewModel.ToggleOverlay();

        Assert.False(viewModel.IsOverlayVisible);
        Assert.False(failing.IsVisible);
        Assert.Equal("The X11 server has no SHAPE extension.", viewModel.OverlayErrorMessage);
        Assert.False(viewModel.HasOverlayStatusMessage);

        var unsupported = new FakeOverlay
        {
            Supported = false,
            Reason = "Wayland cannot make the overlay click-through."
        };
        var blocked = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: unsupported);

        Assert.False(blocked.CanShowOverlay);
        Assert.Equal(
            "Wayland cannot make the overlay click-through.",
            blocked.OverlaySupportMessage);

        var unconfigured = new CrosshairViewModel(CrosshairPreferences.CreateInMemory());

        Assert.False(unconfigured.CanShowOverlay);
        Assert.Contains(
            "not configured",
            unconfigured.OverlaySupportMessage,
            StringComparison.Ordinal);
        unconfigured.ToggleOverlay();
        Assert.False(unconfigured.IsOverlayVisible);
        Assert.Contains("not configured", unconfigured.OverlayErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void OverlayPlacementSavesAndReloadsWithTheCrosshairPreferences()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var preferences = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(CrosshairOverlayPlacement.Default, preferences.OverlayPlacement);

        preferences.SaveOverlayPlacement(new CrosshairOverlayPlacement
        {
            Mode = CrosshairOverlayMode.FollowCursor,
            MonitorIndex = 2
        });

        var reloaded = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(CrosshairOverlayMode.FollowCursor, reloaded.OverlayPlacement.Mode);
        Assert.Equal(2, reloaded.OverlayPlacement.MonitorIndex);
        Assert.Equal(CrosshairSettings.Default, reloaded.Current);
    }

    [Fact]
    public void OlderPreferencesFileWithoutPlacementUsesTheCentredPrimaryDefault()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, CrosshairPreferences.FileName),
            """
            {
              "current": { "shape": "Dot", "color": "#00FF00", "gap": 6 },
              "presets": []
            }
            """);

        var preferences = CrosshairPreferences.ForDatabase(databasePath);

        Assert.Equal(CrosshairShape.Dot, preferences.Current.Shape);
        Assert.Equal(CrosshairOverlayPlacement.Default, preferences.OverlayPlacement);
    }

    [Fact]
    public void PlacementNormalizesUnknownValuesAndNegativeMonitors()
    {
        var normalized = new CrosshairOverlayPlacement
        {
            Mode = (CrosshairOverlayMode)99,
            MonitorIndex = -3
        }.Normalize();

        Assert.Equal(CrosshairOverlayMode.Center, normalized.Mode);
        Assert.Null(normalized.MonitorIndex);
    }

    [Fact]
    public void ViewModelListsMonitorsAndSavesPlacementChanges()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var preferences = CrosshairPreferences.ForDatabase(databasePath);
        var overlay = new FakeOverlay
        {
            Monitors =
            [
                new CrosshairMonitorInfo(0, "Monitor 1 (primary) - 1920x1080", true),
                new CrosshairMonitorInfo(1, "Monitor 2 - 2560x1440", false)
            ]
        };
        var viewModel = new CrosshairViewModel(preferences, overlay: overlay);

        viewModel.RefreshOverlayMonitors();

        Assert.Equal(2, viewModel.OverlayMonitors.Count);
        Assert.Equal(0, viewModel.SelectedOverlayMonitor!.Index);
        Assert.Equal(CrosshairOverlayMode.Center, viewModel.SelectedOverlayModeOption.Value);
        Assert.Contains("centre", viewModel.OverlayPlacementText, StringComparison.OrdinalIgnoreCase);

        viewModel.SelectedOverlayMonitor = viewModel.OverlayMonitors[1];
        viewModel.SelectedOverlayModeOption = viewModel.OverlayModeOptions.Single(x =>
            x.Value == CrosshairOverlayMode.FollowCursor);

        Assert.Equal(CrosshairOverlayMode.FollowCursor, preferences.OverlayPlacement.Mode);
        Assert.Equal(1, preferences.OverlayPlacement.MonitorIndex);
        Assert.Contains("Monitor 2", viewModel.OverlayPlacementText);
        Assert.Contains("follows", viewModel.OverlayPlacementText, StringComparison.OrdinalIgnoreCase);

        // The saved placement survives a reload and a monitor refresh.
        var reloaded = CrosshairPreferences.ForDatabase(databasePath);
        var second = new CrosshairViewModel(reloaded, overlay: overlay);
        second.RefreshOverlayMonitors();

        Assert.Equal(CrosshairOverlayMode.FollowCursor, second.SelectedOverlayModeOption.Value);
        Assert.Equal(1, second.SelectedOverlayMonitor!.Index);
    }

    [Fact]
    public void ViewModelFallsBackToThePrimaryMonitorWhenTheSavedMonitorIsGone()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        preferences.SaveOverlayPlacement(new CrosshairOverlayPlacement
        {
            Mode = CrosshairOverlayMode.Center,
            MonitorIndex = 5
        });
        var overlay = new FakeOverlay
        {
            Monitors =
            [
                new CrosshairMonitorInfo(0, "Monitor 1 (primary) - 1920x1080", true),
                new CrosshairMonitorInfo(1, "Monitor 2 - 1280x720", false)
            ]
        };
        var viewModel = new CrosshairViewModel(preferences, overlay: overlay);

        viewModel.RefreshOverlayMonitors();

        Assert.True(viewModel.SelectedOverlayMonitor!.IsPrimary);
        Assert.Equal(0, viewModel.SelectedOverlayMonitor.Index);
        Assert.Equal(5, preferences.OverlayPlacement.MonitorIndex);
    }

    [Fact]
    public void ViewModelWithoutMonitorListOffersThePrimaryMonitorOnly()
    {
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: new FakeOverlay());

        viewModel.RefreshOverlayMonitors();

        var monitor = Assert.Single(viewModel.OverlayMonitors);
        Assert.Null(monitor.Index);
        Assert.True(monitor.IsPrimary);
    }

    [Fact]
    public void ViewModelShowsFollowCursorOnTheChosenMonitorAndUpdatesWhileVisible()
    {
        var preferences = CrosshairPreferences.CreateInMemory();
        var overlay = new FakeOverlay
        {
            Monitors =
            [
                new CrosshairMonitorInfo(0, "Monitor 1 (primary) - 1920x1080", true),
                new CrosshairMonitorInfo(1, "Monitor 2 - 2560x1440", false)
            ],
            PlacementNote = "Saved monitor 9 is not connected."
        };
        var viewModel = new CrosshairViewModel(preferences, overlay: overlay);
        viewModel.RefreshOverlayMonitors();
        viewModel.SelectedOverlayMonitor = viewModel.OverlayMonitors[1];
        viewModel.SelectedOverlayModeOption = viewModel.OverlayModeOptions.Single(x =>
            x.Value == CrosshairOverlayMode.FollowCursor);

        viewModel.ToggleOverlay();

        Assert.True(viewModel.IsOverlayVisible);
        Assert.Equal(CrosshairOverlayMode.FollowCursor, overlay.LastPlacement!.Mode);
        Assert.Equal(1, overlay.LastPlacement.MonitorIndex);
        Assert.Contains("Monitor 2", viewModel.OverlayStatusMessage);
        Assert.Contains("follows the pointer", viewModel.OverlayStatusMessage);
        Assert.Contains("Saved monitor 9 is not connected.", viewModel.OverlayStatusMessage);

        viewModel.SelectedOverlayMonitor = viewModel.OverlayMonitors[0];
        viewModel.SelectedOverlayModeOption = viewModel.OverlayModeOptions.Single(x =>
            x.Value == CrosshairOverlayMode.Center);

        Assert.Equal(2, overlay.Updates);
        Assert.Equal(CrosshairOverlayMode.Center, overlay.LastPlacement!.Mode);
        Assert.Equal(0, overlay.LastPlacement.MonitorIndex);

        viewModel.ToggleOverlay();

        Assert.False(viewModel.IsOverlayVisible);
    }

    [AvaloniaFact]
    public void CrosshairPageExposesOverlayModeAndMonitorPickers()
    {
        var viewModel = new CrosshairViewModel(
            CrosshairPreferences.CreateInMemory(),
            overlay: new FakeOverlay
            {
                Monitors =
                [
                    new CrosshairMonitorInfo(0, "Monitor 1 (primary) - 1920x1080", true),
                    new CrosshairMonitorInfo(1, "Monitor 2 - 1280x720", false)
                ]
            });
        viewModel.RefreshOverlayMonitors();

        var view = new CrosshairView { DataContext = viewModel };
        var window = new Window
        {
            Width = 900,
            Height = 1400,
            Content = view
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var combos = view.GetVisualDescendants()
                .OfType<ComboBox>()
                .ToList();
            var mode = combos.Single(x =>
                AutomationProperties.GetName(x) == "Crosshair overlay mode");
            var monitor = combos.Single(x =>
                AutomationProperties.GetName(x) == "Crosshair overlay monitor");

            Assert.Equal(2, mode.ItemCount);
            Assert.Equal(2, monitor.ItemCount);

            mode.SelectedIndex = 1;
            monitor.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(CrosshairOverlayMode.FollowCursor, viewModel.OverlayPlacement.Mode);
            Assert.Equal(1, viewModel.OverlayPlacement.MonitorIndex);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CrosshairPageSlidersBindToTheSameValuesAsTheNumberBoxes()
    {
        var viewModel = new CrosshairViewModel(CrosshairPreferences.CreateInMemory());
        var view = new CrosshairView { DataContext = viewModel };
        var window = new Window
        {
            Width = 900,
            Height = 900,
            Content = view
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var sliders = view.GetVisualDescendants()
                .OfType<Slider>()
                .ToList();

            Assert.Equal(8, sliders.Count);

            var length = sliders.Single(x =>
                AutomationProperties.GetName(x) == "Crosshair arm length slider");
            var gap = sliders.Single(x =>
                AutomationProperties.GetName(x) == "Crosshair centre gap slider");

            length.Value = 25;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(25, viewModel.Length);
            Assert.Equal(25, viewModel.Crosshair.Length);

            viewModel.Gap = 12;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(12, gap.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(null, "crosshair")]
    [InlineData("  ", "crosshair")]
    [InlineData("My Dot", "My Dot")]
    [InlineData("a/b:c*d?", "a-b-c-d")]
    [InlineData("..hidden..", "hidden")]
    public void ExportFileNamesAreSanitized(string? name, string expected)
    {
        Assert.Equal(expected, CrosshairViewModel.SanitizeFileName(name));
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

    private sealed class FakeOverlay : ICrosshairOverlay
    {
        public bool Supported { get; init; } = true;

        public string? Reason { get; init; }

        public string? ShowError { get; init; }

        public IReadOnlyList<CrosshairMonitorInfo> Monitors { get; init; } = [];

        public string? PlacementNote { get; init; }

        public bool IsVisible { get; private set; }

        public CrosshairSettings? LastSettings { get; private set; }

        public CrosshairOverlayPlacement? LastPlacement { get; private set; }

        public int Updates { get; private set; }

        public string? LastError { get; private set; }

        public event EventHandler? VisibilityChanged;

        public bool IsSupported => Supported;

        public string? UnsupportedReason => Reason;

        public bool TryShow(
            CrosshairSettings settings,
            CrosshairOverlayPlacement placement,
            out string? error)
        {
            if (!Supported)
            {
                LastError = Reason;
                error = Reason;
                return false;
            }

            if (ShowError is not null)
            {
                LastError = ShowError;
                error = ShowError;
                return false;
            }

            LastSettings = settings;
            LastPlacement = placement;
            IsVisible = true;
            LastError = null;
            error = null;
            return true;
        }

        public void Update(
            CrosshairSettings settings,
            CrosshairOverlayPlacement placement)
        {
            LastSettings = settings;
            LastPlacement = placement;
            Updates++;
        }

        public void Hide()
        {
            IsVisible = false;
            LastError = null;
        }

        public void CloseUnexpectedly(string? error = null)
        {
            IsVisible = false;
            LastError = error;
            VisibilityChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            IsVisible = false;
        }
    }

    private sealed class FakeWriter : ICrosshairImageWriter
    {
        public Exception? Failure { get; init; }

        public string? LastPath { get; private set; }

        public CrosshairSettings? LastSettings { get; private set; }

        public void WritePng(CrosshairSettings settings, string destinationPath)
        {
            LastPath = destinationPath;
            LastSettings = settings;

            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }
}
