using System.Reflection;
using Avalonia.Controls;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// The view locator is the only thing that pairs a page view model with its
/// view. A wrong lookup replaces the page with the "Not Found" placeholder
/// instead of failing loudly, so every page is resolved here.
/// </summary>
public sealed class ViewLocatorTests
{
    private static readonly Assembly ViewModelsAssembly = typeof(MainViewModel).Assembly;

    private static readonly Assembly DesktopAssembly = typeof(ViewLocator).Assembly;

    /// <summary>
    /// The concrete page view models the shell is built from. MainViewModel
    /// requires one page per navigation destination.
    /// </summary>
    public static TheoryData<string> PageViewModels()
    {
        var data = new TheoryData<string>();

        foreach (var type in ViewModelsAssembly
                     .GetTypes()
                     .Where(x => !x.IsAbstract && typeof(PageViewModelBase).IsAssignableFrom(x))
                     .OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            data.Add(type.FullName!);
        }

        return data;
    }

    [Fact]
    public void TheShellHasOnePageViewModelPerDestination()
    {
        Assert.Equal(
            NavigationCatalog.Items.Count,
            ViewModelsAssembly
                .GetTypes()
                .Count(x => !x.IsAbstract && typeof(PageViewModelBase).IsAssignableFrom(x)));
    }

    [Theory]
    [MemberData(nameof(PageViewModels))]
    public void EveryPageViewModelResolvesToItsView(string viewModelTypeName)
    {
        var viewModelType = ViewModelsAssembly.GetType(viewModelTypeName, throwOnError: true)!;
        var expectedName =
            "UAM.Desktop.Views.Pages." +
            viewModelType.Name.Replace("ViewModel", "View", StringComparison.Ordinal);

        var viewType = ViewLocator.ResolveView(viewModelType);

        Assert.NotNull(viewType);
        Assert.Equal(expectedName, viewType!.FullName);
        Assert.Same(DesktopAssembly, viewType.Assembly);
        Assert.True(typeof(Control).IsAssignableFrom(viewType));

        // The type must really exist in the built assembly, not just match by
        // the name the locator computed.
        Assert.NotNull(DesktopAssembly.GetType(expectedName, throwOnError: false));
    }
}
