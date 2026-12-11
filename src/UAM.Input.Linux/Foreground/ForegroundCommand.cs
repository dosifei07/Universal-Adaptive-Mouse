using System.Diagnostics;

namespace UAM.Input.Linux;

/// <summary>Runs a small desktop command and returns its output.</summary>
internal static class ForegroundCommand
{
    /// <summary>
    /// Runs <paramref name="fileName"/> and returns its standard output. null
    /// means the command is missing, failed, or did not answer in time.
    /// </summary>
    public static string? Run(string fileName, params string[] arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            if (!process.Start())
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();

            if (!process.WaitForExit(700) || process.ExitCode != 0)
            {
                return null;
            }

            return output;
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or
            InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>True when the command exists on the PATH.</summary>
    public static bool Exists(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");

        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        foreach (var directory in path.Split(Path.PathSeparator))
        {
            if (directory.Length == 0)
            {
                continue;
            }

            try
            {
                if (File.Exists(Path.Combine(directory, fileName)))
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry is not a reason to fail detection.
            }
        }

        return false;
    }
}
