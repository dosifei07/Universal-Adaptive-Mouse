using System.Diagnostics;
using UAM.Input;

namespace UAM.Desktop;

/// <summary>
/// Reads the process names of running applications for the boundary picker.
/// It is a convenience list only: the picked name is still checked by the same
/// boundary policy and matcher as a typed name.
/// </summary>
internal sealed class DesktopRunningApplicationCatalog : IRunningApplicationCatalog
{
    private static readonly HashSet<string> Skipped = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Idle", "swapper", "kthreadd"
    };

    private readonly string _selfProcessName = CurrentProcessName();

    public IReadOnlyList<string> ListProcessNames()
    {
        if (OperatingSystem.IsLinux())
        {
            return ListLinuxProcessNames();
        }

        try
        {
            var names = new List<string>();

            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.HasExited)
                    {
                        continue;
                    }

                    var name = process.ProcessName?.Trim();

                    if (string.IsNullOrEmpty(name) ||
                        Skipped.Contains(name) ||
                        string.Equals(
                            name,
                            _selfProcessName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    names.Add(name);
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or
                        NotSupportedException or
                        System.ComponentModel.Win32Exception)
                {
                    // A process that ended between listing and reading is skipped.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return names
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                NotSupportedException or
                System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads /proc directly on Linux. Kernel threads have an empty command
    /// line, so they are left out. The short comm name is used instead of the
    /// long titles some applications set on their process.
    /// </summary>
    private IReadOnlyList<string> ListLinuxProcessNames()
    {
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selfPid = Environment.ProcessId;

            foreach (var directory in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(directory), out var pid) ||
                    pid == selfPid)
                {
                    continue;
                }

                try
                {
                    using (var commandLine = File.OpenRead(
                        Path.Combine(directory, "cmdline")))
                    {
                        if (commandLine.ReadByte() < 0)
                        {
                            continue;
                        }
                    }

                    var name = File.ReadAllText(Path.Combine(directory, "comm")).Trim();

                    if (name.Length == 0 ||
                        name.Contains('/') ||
                        name.Contains(' ') ||
                        Skipped.Contains(name) ||
                        string.Equals(
                            name,
                            _selfProcessName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    names.Add(name);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    // A process that ended while it was listed is skipped.
                }
            }

            return names
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string CurrentProcessName()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return current.ProcessName;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NotSupportedException)
        {
            return string.Empty;
        }
    }
}
