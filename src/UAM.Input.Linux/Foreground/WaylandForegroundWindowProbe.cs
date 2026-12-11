using System.Text.Json;

namespace UAM.Input.Linux;

/// <summary>
/// Reads the front window on Wayland through the compositor's own tool. Each
/// compositor has its own interface, and some expose no way to ask, so the
/// probe is built only when the host has an answer.
/// </summary>
internal sealed class WaylandForegroundWindowProbe : IForegroundWindowProbe
{
    private readonly Func<ForegroundApplication?> _read;

    private WaylandForegroundWindowProbe(
        string description,
        Func<ForegroundApplication?> read)
    {
        Description = description;
        _read = read;
    }

    public string Description { get; }

    public bool IsAvailable => true;

    public ForegroundApplication? Current()
    {
        try
        {
            return _read();
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or
            ArgumentException)
        {
            return null;
        }
    }

    public void Dispose()
    {
    }

    /// <summary>
    /// Picks the probe for this compositor, or null when it cannot be asked.
    /// <paramref name="reason"/> explains a null result.
    /// </summary>
    public static WaylandForegroundWindowProbe? TryCreate(out string reason)
    {
        if (!string.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE")) &&
            ForegroundCommand.Exists("hyprctl"))
        {
            reason = "Hyprland (hyprctl activewindow).";
            return new WaylandForegroundWindowProbe(
                "Hyprland (hyprctl activewindow)",
                ReadHyprland);
        }

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SWAYSOCK")) &&
            ForegroundCommand.Exists("swaymsg"))
        {
            reason = "Sway (swaymsg get_tree).";
            return new WaylandForegroundWindowProbe(
                "Sway (swaymsg get_tree)",
                ReadSway);
        }

        if (IsKde() && ForegroundCommand.Exists("kdotool"))
        {
            reason = "KDE Plasma (kdotool).";
            return new WaylandForegroundWindowProbe(
                "KDE Plasma (kdotool)",
                ReadKde);
        }

        reason = IsKde()
            ? "KDE Plasma does not expose the active window (kdotool is not " +
              "installed), so the boundary applies to all applications."
            : IsGnome()
                ? "GNOME Shell does not expose the active window to an " +
                  "application, so the boundary applies to all applications."
                : "This compositor does not expose the active window, so the " +
                  "boundary applies to all applications.";

        return null;
    }

    private static bool IsKde() =>
        Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")
            ?.Contains("KDE", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsGnome() =>
        Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")
            ?.Contains("GNOME", StringComparison.OrdinalIgnoreCase) == true;

    private static ForegroundApplication? ReadHyprland()
    {
        var output = ForegroundCommand.Run("hyprctl", "activewindow", "-j");

        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var appId = ReadString(root, "initialClass") ?? ReadString(root, "class");
        var processId = ReadInt(root, "pid");

        return new ForegroundApplication
        {
            AppId = appId,
            ProcessId = processId,
            ProcessName = processId is { } id ? ProcessNameReader.Read(id) : null
        };
    }

    private static ForegroundApplication? ReadSway()
    {
        var output = ForegroundCommand.Run("swaymsg", "-t", "get_tree", "-r");

        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        using var document = JsonDocument.Parse(output);

        return FindFocused(document.RootElement);
    }

    /// <summary>Walks the sway container tree for the focused leaf.</summary>
    private static ForegroundApplication? FindFocused(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (ReadBool(node, "focused") == true)
        {
            var appId = ReadString(node, "app_id");
            var processId = ReadInt(node, "pid");

            return new ForegroundApplication
            {
                AppId = appId,
                ProcessId = processId,
                ProcessName = processId is { } id
                    ? ProcessNameReader.Read(id)
                    : null
            };
        }

        foreach (var childName in new[] { "nodes", "floating_nodes" })
        {
            if (!node.TryGetProperty(childName, out var children) ||
                children.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var child in children.EnumerateArray())
            {
                var found = FindFocused(child);

                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// kdotool is the only KDE command that can name the active window without
    /// a D-Bus scripting session. It works on Plasma 5 and 6.
    /// </summary>
    private static ForegroundApplication? ReadKde()
    {
        var window = ForegroundCommand.Run("kdotool", "getactivewindow")?.Trim();

        if (string.IsNullOrEmpty(window))
        {
            return null;
        }

        var className = ForegroundCommand.Run(
            "kdotool",
            "getwindowclassname",
            window)?.Trim();

        return new ForegroundApplication
        {
            AppId = string.IsNullOrWhiteSpace(className) ? null : className
        };
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) ||
            value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return value.TryGetInt32(out var number) ? number : null;
    }

    private static bool? ReadBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}

/// <summary>Builds the probe this display server can answer with.</summary>
public static class LinuxForegroundWindowProbe
{
    public static IForegroundWindowProbe Create()
    {
        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        var wayland =
            string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(
                Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

        if (wayland)
        {
            var probe = WaylandForegroundWindowProbe.TryCreate(out var reason);

            return probe is null
                ? new GlobalForegroundWindowProbe(reason)
                : probe;
        }

        var x11 = X11ForegroundWindowProbe.TryCreate(out var x11Detail);

        return x11 is null
            ? new GlobalForegroundWindowProbe(x11Detail)
            : x11;
    }
}
