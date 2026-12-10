using System.Xml.Linq;
using Avalonia.Input;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The shell's two shortcuts are declared as gesture text, which the XAML
/// compiler does not check. An unparsable gesture would leave a binding that
/// never fires, so the strings are parsed here with the same parser Avalonia
/// uses at runtime.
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
    public void TheShortcutCommandsExistOnTheShellViewModel()
    {
        var expected = new[]
        {
            nameof(MainViewModel.RefreshCurrentPageCommand),
            nameof(MainViewModel.CancelCurrentActionCommand)
        };

        Assert.Equal(expected.Length, LoadCommands().Count);

        foreach (var binding in LoadCommands())
        {
            Assert.Contains(
                expected,
                name => binding.EndsWith(name, StringComparison.Ordinal));
        }
    }

    /// <summary>The command name in a <c>{Binding Name}</c> expression.</summary>
    private static List<string> LoadCommands()
    {
        return LoadMainWindow()
            .Descendants()
            .Where(x => x.Name.LocalName == "KeyBinding")
            .Select(x => x.Attribute("Command")?.Value ?? string.Empty)
            .Select(value => value.Split('.').Last().Trim('}', ' '))
            .ToList();
    }

    private static List<string> LoadGestures()
    {
        return LoadMainWindow()
            .Descendants()
            .Where(x => x.Name.LocalName == "KeyBinding")
            .Select(x => x.Attribute("Gesture")?.Value)
            .Where(x => x is not null)
            .Select(x => x!)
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
