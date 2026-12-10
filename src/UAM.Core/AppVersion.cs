using System.Reflection;

namespace UAM.Core;

/// <summary>
/// The one place a printed version comes from. <c>Directory.Build.props</c>
/// sets the assembly version, so a banner reads it instead of hardcoding a
/// number that goes stale at the next tag.
/// </summary>
public static class AppVersion
{
    /// <summary>Major.Minor.Build of an assembly, for a banner.</summary>
    public static string Of(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return assembly.GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "unknown";
    }

    /// <summary>For example <c>UAM v1.1.0</c>.</summary>
    public static string Banner(Assembly assembly, string product)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(product);

        return $"{product} v{Of(assembly)}";
    }
}
