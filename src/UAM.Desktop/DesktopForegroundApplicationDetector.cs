using UAM.Input;
using UAM.Input.Linux;
using UAM.Input.Windows;

namespace UAM.Desktop;

/// <summary>
/// Looks up the foreground application on this host for the transformation
/// boundary picker. Linux uses the same display-server probe as a session;
/// Windows reads the foreground window's process image name. Other platforms
/// return a clear refusal instead of guessing.
/// </summary>
internal sealed class DesktopForegroundApplicationDetector :
    IForegroundApplicationDetector
{
    public string Description => OperatingSystem.IsWindows()
        ? "Windows foreground window (process name)."
        : OperatingSystem.IsLinux()
            ? "Linux foreground window (desktop app id or process name)."
            : "Current-window detection is available on Windows and Linux only.";

    public ForegroundApplicationDetection Detect()
    {
        if (OperatingSystem.IsWindows())
        {
            var application = WindowsForegroundApplicationProbe.Current();

            return application is null
                ? new ForegroundApplicationDetection
                {
                    FailureReason =
                        "Windows did not report a foreground window. Open " +
                        "the game or application, then try again."
                }
                : new ForegroundApplicationDetection
                {
                    Application = application
                };
        }

        if (OperatingSystem.IsLinux())
        {
            using var probe = LinuxForegroundWindowProbe.Create();

            if (probe is GlobalForegroundWindowProbe global)
            {
                return new ForegroundApplicationDetection
                {
                    FailureReason =
                        "The front window cannot be read on this desktop: " +
                        global.Detail +
                        " Enter the process or app id by hand."
                };
            }

            if (!probe.IsAvailable)
            {
                return new ForegroundApplicationDetection
                {
                    FailureReason =
                        "The front window cannot be read on this desktop. " +
                        "Enter the process or app id by hand."
                };
            }

            var application = probe.Current();

            return application is null
                ? new ForegroundApplicationDetection
                {
                    FailureReason =
                        "The compositor did not report a foreground window. " +
                        "Open the game or application, then try again."
                }
                : new ForegroundApplicationDetection
                {
                    Application = new ForegroundApplicationInfo
                    {
                        AppId = application.AppId,
                        ProcessName = application.ProcessName,
                        ProcessId = application.ProcessId
                    }
                };
        }

        return new ForegroundApplicationDetection
        {
            FailureReason =
                "Current-window detection is available on Windows and Linux " +
                "only. Enter the process or app id by hand."
        };
    }
}
