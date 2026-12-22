using System.Xml.Linq;
using Avalonia.Input;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The shell's shortcuts are declared as gesture text, which the XAML
/// compiler does not check. An unparsable gesture would leave a binding that
/// never fires, so the strings are parsed here with the same parser Avalonia
/// uses at runtime. Every sidebar destination has its own shortcut, so a
/// keyboard user can reach all thirteen pages without tabbing through the
/// sidebar.
/// </summary>
public sealed class MainWindowShortcutTests
{
    [Fact]
    public void EveryKeyBindingGestureParses()
    {
        var gestures = LoadGestures();

        Assert.NotEmpty(gestures);

        foreach (var gesture in gestures)
        {
            var parsed = KeyGesture.Parse(gesture);

            Assert.NotNull(parsed);
        }

        Assert.Contains("Ctrl+R", gestures);
        Assert.Contains("Escape", gestures);
    }

    [Fact]
    public void EveryNavigationPageHasItsOwnParsableShortcutInTheWindow()
    {
        var gestures = LoadGestures();
        var shortcuts = NavigationCatalog.Items
            .Select(item => NavigationCatalog.ShortcutFor(item.Key))
            .ToList();

        // 13 destinations, each with a distinct gesture.
        Assert.Equal(13, shortcuts.Distinct(StringComparer.Ordinal).Count());
        Assert.All(shortcuts, shortcut =>
        {
            Assert.NotNull(KeyGesture.Parse(shortcut));
            Assert.Contains(shortcut, gestures);
        });

        // The first and last destinations pin the two numbering ranges.
        Assert.Equal("Ctrl+1", NavigationCatalog.ShortcutFor(PageKey.Dashboard));
        Assert.Equal("Ctrl+9", NavigationCatalog.ShortcutFor(PageKey.Assistant));
        Assert.Equal("Ctrl+Shift+1", NavigationCatalog.ShortcutFor(PageKey.Input));
        Assert.Equal("Ctrl+Shift+4", NavigationCatalog.ShortcutFor(PageKey.Settings));
    }

    [Fact]
    public void EveryNavigationShortcutCarriesTheCatalogPageKey()
    {
        var navigation = LoadKeyBindings()
            .Where(x => (x.Attribute("Command")?.Value ?? string.Empty)
                .EndsWith("NavigateShortcutCommand}", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(NavigationCatalog.Items.Count, navigation.Count);

        foreach (var item in NavigationCatalog.Items)
        {
            var binding = Assert.Single(navigation, x =>
                string.Equals(
                    x.Attribute("Gesture")?.Value,
                    NavigationCatalog.ShortcutFor(item.Key),
                    StringComparison.Ordinal));

            Assert.Equal(item.Key.ToString(), binding.Attribute("CommandParameter")?.Value);
        }
    }

    [Fact]
    public void TheShortcutCommandsExistOnTheShellViewModel()
    {
        var expected = new[]
        {
            nameof(MainViewModel.NavigateShortcutCommand),
            nameof(MainViewModel.RefreshCurrentPageCommand),
            nameof(MainViewModel.CancelCurrentActionCommand)
        };

        var commands = LoadCommands();

        Assert.Equal(3, commands.Distinct(StringComparer.Ordinal).Count());

        foreach (var binding in commands)
        {
            Assert.Contains(
                expected,
                name => binding.EndsWith(name, StringComparison.Ordinal));
        }
    }

    /// <summary>The command name in a <c>{Binding Name}</c> expression.</summary>
    private static List<string> LoadCommands()
    {
        return LoadKeyBindings()
            .Select(x => x.Attribute("Command")?.Value ?? string.Empty)
            .Select(value => value.Split('.').Last().Trim('}', ' '))
            .ToList();
    }

    private static List<string> LoadGestures()
    {
        return LoadKeyBindings()
            .Select(x => x.Attribute("Gesture")?.Value)
            .Where(x => x is not null)
            .Select(x => x!)
            .ToList();
    }

    private static List<XElement> LoadKeyBindings()
    {
        return LoadMainWindow()
            .Descendants()
            .Where(x => x.Name.LocalName == "KeyBinding")
            .ToList();
    }

    private static XDocument LoadMainWindow()
    {
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "MainWindow.axaml");

        return XDocument.Load(path);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UAM.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not find the repository root (UAM.slnx) above " +
            AppContext.BaseDirectory + ".");
    }
}
