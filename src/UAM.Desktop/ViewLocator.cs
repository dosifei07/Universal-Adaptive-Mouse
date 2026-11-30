using System;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop;

/// <summary>
/// Given a view model, returns the corresponding view if possible. Views are
/// named after their view model with the ViewModel suffix swapped for View,
/// and are looked up by that simple name in Views.Pages, then in Views.
/// </summary>
[RequiresUnreferencedCode(
    "Default implementation of ViewLocator involves reflection which may be trimmed away.",
    Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
public class ViewLocator : IDataTemplate
{
    private const string PagesNamespace = "UAM.Desktop.Views.Pages";

    private const string ViewsNamespace = "UAM.Desktop.Views";

    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        var type = ResolveView(param.GetType());

        if (type != null)
        {
            return (Control)Activator.CreateInstance(type)!;
        }

        return new TextBlock { Text = "Not Found: " + ViewName(param.GetType()) };
    }

    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }

    /// <summary>
    /// The view type for a view model: its simple name with the ViewModel
    /// suffix swapped for View, looked up in Views.Pages and then Views of
    /// this assembly. Returns null when no view exists.
    /// </summary>
    public static Type? ResolveView(Type viewModelType)
    {
        ArgumentNullException.ThrowIfNull(viewModelType);

        var name = ViewName(viewModelType);
        var assembly = typeof(ViewLocator).Assembly;

        return assembly.GetType(PagesNamespace + "." + name, throwOnError: false)
            ?? assembly.GetType(ViewsNamespace + "." + name, throwOnError: false);
    }

    private static string ViewName(Type viewModelType)
    {
        return viewModelType.Name.Replace(
            "ViewModel",
            "View",
            StringComparison.Ordinal);
    }
}
