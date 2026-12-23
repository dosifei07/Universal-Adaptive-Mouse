using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using UAM.Application;
using UAM.Desktop.Theming;
using UAM.Desktop.ViewModels;
using UAM.Desktop.Views;
using UAM.Desktop.Views.Pages;

namespace UAM.Desktop.Tests;

/// <summary>
/// Liquid Glass is opt-in per surface through explicit style classes. These
/// headless checks cover the approved surfaces, the surfaces that must stay
/// flat, and that a flat theme resolves the glass resources to the original
/// flat values.
/// </summary>
public sealed class LiquidGlassHeadlessTests
{
    private static void ResetThemeService()
    {
        ThemeService.Instance.SetSolidSurfaces(false);
        ThemeService.Instance.SetReducedMotion(false);

        var current = ThemeService.Instance.Current;

        if (current.IsCustom)
        {
            ThemeService.Instance.DeleteCustomTheme(current.Id);
        }

        ThemeService.Instance.Apply(ThemeService.Instance.Themes[0].Id);
    }

    private static object? Resource(string key)
    {
        Avalonia.Application.Current!.TryFindResource(key, out var value);
        return value;
    }

    private static Window ShowInWindow(Control content)
    {
        var window = new Window
        {
            Width = 1400,
            Height = 1600,
            Content = content
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaFact]
    public void DashboardKpiTilesAndSettingsCardsReceiveGlassStyling()
    {
        var folder = Path.Combine(
            Path.GetTempPath(),
            "uam-glass-pages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            Assert.True(ThemeService.Instance.Apply("glass-dark"));

            var dashboard = new DashboardView
            {
                DataContext = new DashboardViewModel(new FakeDashboardService())
            };
            var settings = new SettingsView
            {
                DataContext = new SettingsViewModel(
                    new UamApplicationOptions
                    {
                        DatabasePath = Path.Combine(folder, "uam.db")
                    },
                    new FakeDashboardService())
            };
            var window = ShowInWindow(new StackPanel
            {
                Children = { dashboard, settings }
            });

            try
            {
                Dispatcher.UIThread.RunJobs();

                var dashboardCards = dashboard.GetLogicalDescendants()
                    .OfType<Border>()
                    .Where(x => x.Classes.Contains("glass-card"))
                    .ToList();
                var settingsCards = settings.GetLogicalDescendants()
                    .OfType<Border>()
                    .Where(x => x.Classes.Contains("glass-card"))
                    .ToList();

                Assert.Equal(5, dashboardCards.Count);
                Assert.Equal(8, settingsCards.Count);

                foreach (var card in dashboardCards.Concat(settingsCards))
                {
                    Assert.Contains("card", card.Classes);
                    Assert.Equal(new CornerRadius(17), card.CornerRadius);

                    var background = Assert.IsType<SolidColorBrush>(card.Background);
                    Assert.InRange(background.Color.A, (byte)180, (byte)235);

                    var border = Assert.IsType<SolidColorBrush>(card.BorderBrush);
                    Assert.Equal((byte)0x24, border.Color.A);
                    Assert.Equal((byte)0xFF, border.Color.R);
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            ResetThemeService();

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [AvaloniaFact]
    public void HistoryTableAndAnalysisSectorsStayFlat()
    {
        try
        {
            Assert.True(ThemeService.Instance.Apply("glass-light"));

            var history = new HistoryViewModel(new FakeHistoryService());
            var analysis = new AnalysisViewModel(new FakeAnalysisService());
            HeadlessTestApp.Wait(analysis.RefreshAsync());

            var historyView = new HistoryView { DataContext = history };
            var analysisView = new AnalysisView { DataContext = analysis };
            var window = ShowInWindow(new StackPanel
            {
                Children = { historyView, analysisView }
            });

            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.DoesNotContain(
                    historyView.GetLogicalDescendants().OfType<Border>(),
                    x => x.Classes.Contains("glass-card"));

                var tableCard = historyView.GetLogicalDescendants()
                    .OfType<Border>()
                    .Single(x => x.Classes.Contains("flush")
                        && x.Classes.Contains("card"));
                Assert.Equal(new CornerRadius(14), tableCard.CornerRadius);
                Assert.Equal((byte)255, Assert.IsType<SolidColorBrush>(
                    tableCard.Background).Color.A);

                Assert.DoesNotContain(
                    analysisView.GetLogicalDescendants().OfType<Border>(),
                    x => x.Classes.Contains("glass-card"));

                var sectors = analysisView.GetLogicalDescendants()
                    .OfType<Border>()
                    .Where(x => x.Width == 148)
                    .ToList();
                Assert.Equal(16, sectors.Count);
                Assert.All(sectors, sector =>
                    Assert.Equal(new CornerRadius(12), sector.CornerRadius));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            ResetThemeService();
        }
    }

    [AvaloniaFact]
    public void GlassThemeRendersTheSharedShellWithoutExceptions()
    {
        try
        {
            Assert.True(ThemeService.Instance.Apply("glass-dark"));

            var main = new MainViewModel(StubPage.All());
            var window = new MainWindow { DataContext = main };

            window.Show();

            try
            {
                Dispatcher.UIThread.RunJobs();

                var backdrop = window.GetLogicalDescendants()
                    .OfType<Control>()
                    .Any(x => x is Panel { Background: LinearGradientBrush });
                Assert.True(backdrop);

                Assert.Equal(
                    new CornerRadius(999),
                    Resource("GlassNavRadius"));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            ResetThemeService();
        }
    }

    [AvaloniaFact]
    public void FlatThemeResolvesGlassResourcesToTheOriginalValues()
    {
        try
        {
            Assert.True(ThemeService.Instance.Apply("graphite"));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("CardBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassCardBrush")).Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("SurfaceBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassSurfaceBrush")).Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("BorderBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassBorderBrush")).Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("AccentBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassActionBrush")).Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("AccentSoftBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassPillBrush")).Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(Resource("AppBackgroundBrush")).Color,
                Assert.IsType<SolidColorBrush>(Resource("GlassBackdropBrush")).Color);

            Assert.Equal(new CornerRadius(14), Resource("GlassCardRadius"));
            Assert.Equal(new CornerRadius(999), Resource("GlassPillRadius"));
            Assert.Equal(new CornerRadius(10), Resource("GlassNavRadius"));
            Assert.Equal(new CornerRadius(8), Resource("GlassInputRadius"));
            Assert.Equal(new CornerRadius(8), Resource("GlassActionRadius"));
            Assert.Equal(
                BoxShadows.Parse(GlassPalette.FlatCardShadow),
                Assert.IsType<BoxShadows>(Resource("GlassCardShadow")));
        }
        finally
        {
            ResetThemeService();
        }
    }
}
