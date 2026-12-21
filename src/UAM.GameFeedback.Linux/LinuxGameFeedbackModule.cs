using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using UAM.GameFeedback;
using UAM.Input;
using UAM.Input.Linux;

namespace UAM.GameFeedback.Linux;

/// <summary>
/// Linux game feedback module. Per-process capture records one application's
/// PipeWire playback stream. System-wide capture records the default output
/// monitor and needs the explicit warning because it includes every sound on
/// that output. Raw audio stays in a small in-memory buffer and is never
/// written to disk.
/// </summary>
public sealed class LinuxGameFeedbackModule : IGameFeedbackModule
{
    public string Platform => "linux";

    public bool IsSupported =>
        OperatingSystem.IsLinux() &&
        FindExecutable("pw-record") is not null;

    public GameFeedbackAudioSourceInfo GetSourceInfo(
        GameFeedbackAudioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!OperatingSystem.IsLinux())
        {
            return Unavailable(
                request.Kind,
                "Linux audio capture is available only on Linux.");
        }

        if (FindExecutable("pw-record") is null)
        {
            return Unavailable(
                request.Kind,
                "No PipeWire capture tool (pw-record) was found. Install " +
                "pipewire-bin or wireplumber tools.");
        }

        if (request.Kind == GameFeedbackAudioSourceKind.PerProcess)
        {
            var process = request.TargetProcessName?.Trim();

            if (string.IsNullOrWhiteSpace(process))
            {
                return Unavailable(
                    request.Kind,
                    "Enter a game process name for per-process capture.");
            }

            if (FindExecutable("pw-dump") is null)
            {
                return Unavailable(
                    request.Kind,
                    "Per-process capture needs the PipeWire tool pw-dump.");
            }

            return new GameFeedbackAudioSourceInfo
            {
                IsAvailable = true,
                Description = $"{process} (per-process PipeWire stream)",
                Kind = GameFeedbackAudioSourceKind.PerProcess
            };
        }

        if (!request.SystemAudioAcknowledged)
        {
            return Unavailable(
                request.Kind,
                "System-wide capture includes other audio such as voice " +
                "chat or music. Accept the system audio warning to use it.");
        }

        var source = string.IsNullOrWhiteSpace(request.SourceHint)
            ? "default output monitor"
            : request.SourceHint.Trim();

        if (string.IsNullOrWhiteSpace(request.SourceHint) &&
            FindExecutable("pactl") is null)
        {
            return Unavailable(
                request.Kind,
                "System-wide default monitor capture needs pactl to resolve " +
                "the default output, or enter an audio source name.");
        }

        return new GameFeedbackAudioSourceInfo
        {
            IsAvailable = true,
            Description = $"{source} (system-wide monitor)",
            Kind = GameFeedbackAudioSourceKind.SystemWide
        };
    }

    public IGameFeedbackAudioSource CreateAudioSource(
        GameFeedbackAudioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new LinuxPipeWireAudioSource(
            request,
            GetSourceInfo(request));
    }

    public IPhysicalTriggerSource? CreateTriggerSource() =>
        OperatingSystem.IsLinux()
            ? new LinuxPhysicalTriggerSource()
            : null;

    private static GameFeedbackAudioSourceInfo Unavailable(
        GameFeedbackAudioSourceKind kind,
        string reason) => new()
    {
        IsAvailable = false,
        Description = "Unavailable",
        Kind = kind,
        UnavailableReason = reason
    };

    internal static string? FindExecutable(string name)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }

            var candidate = Path.Combine(folder, name);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private sealed class LinuxPipeWireAudioSource : IGameFeedbackAudioSource
    {
        private readonly GameFeedbackAudioRequest _request;
        private Process? _process;
        private CancellationTokenSource? _stop;
        private Task? _reader;

        public LinuxPipeWireAudioSource(
            GameFeedbackAudioRequest request,
            GameFeedbackAudioSourceInfo info)
        {
            _request = request;
            Info = info;
        }

        public GameFeedbackAudioSourceInfo Info { get; }

        public event Action? SourceChanged
        {
            add { }
            remove { }
        }

        public event Action<long>? Gap;

        public event Action<string>? Failed;

        public async Task StartAsync(
            Action<ReadOnlyMemory<float>> onFrame,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(onFrame);

            if (!Info.IsAvailable)
            {
                throw new InvalidOperationException(Info.UnavailableReason);
            }

            var pwRecord = FindExecutable("pw-record")
                ?? throw new InvalidOperationException(Info.UnavailableReason);
            var target = Info.Kind == GameFeedbackAudioSourceKind.PerProcess
                ? await ResolveProcessStreamAsync(
                    _request.TargetProcessName?.Trim() ?? string.Empty,
                    cancellationToken).ConfigureAwait(false)
                : ResolveMonitorTarget(_request.SourceHint);

            var startInfo = new ProcessStartInfo
            {
                FileName = pwRecord,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add("--raw");
            startInfo.ArgumentList.Add("--rate=48000");
            startInfo.ArgumentList.Add("--channels=1");
            startInfo.ArgumentList.Add("--format=f32");
            startInfo.ArgumentList.Add("--target=" + target);
            startInfo.ArgumentList.Add("-");

            var process = new Process { StartInfo = startInfo };

            if (!process.Start())
            {
                process.Dispose();
                throw new InvalidOperationException(
                    "The PipeWire audio capture could not start.");
            }

            // Drain stderr without logging audio content; only the process
            // leaving is reported as a failed capture.
            _ = process.StandardError.ReadToEndAsync();
            _stop = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            _process = process;
            var token = _stop.Token;
            var stream = process.StandardOutput.BaseStream;
            _reader = Task.Run(
                () => ReadLoop(stream, onFrame, token),
                CancellationToken.None);

            await Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                _stop?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (_process is { } process)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or
                        System.ComponentModel.Win32Exception)
                {
                }
            }

            if (_reader is { } reader)
            {
                try
                {
                    await reader.WaitAsync(
                        TimeSpan.FromSeconds(2),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is TimeoutException or OperationCanceledException)
                {
                }
            }

            _process?.Dispose();
            _process = null;
            _stop?.Dispose();
            _stop = null;
            _reader = null;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
        }

        private static string ResolveMonitorTarget(string? sourceHint)
        {
            if (!string.IsNullOrWhiteSpace(sourceHint))
            {
                return sourceHint.Trim();
            }

            var pactl = FindExecutable("pactl")
                ?? throw new InvalidOperationException(
                    "The default output monitor could not be resolved: pactl " +
                    "was not found.");

            var sink = RunCapture(pactl, "get-default-sink").Trim();

            if (string.IsNullOrWhiteSpace(sink))
            {
                throw new InvalidOperationException(
                    "The default output monitor could not be resolved.");
            }

            return sink + ".monitor";
        }

        private static async Task<string> ResolveProcessStreamAsync(
            string processName,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(processName))
            {
                throw new InvalidOperationException(
                    "A game process name is required for per-process capture.");
            }

            var pwDump = FindExecutable("pw-dump")
                ?? throw new InvalidOperationException(
                    "Per-process capture needs the PipeWire tool pw-dump.");

            var deadline = Environment.TickCount64 + 5000;
            string? lastReason = null;

            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var processIds = PhysicalProcessLookup.FindProcessIds(processName);

                if (processIds.Count > 0)
                {
                    var tree = PhysicalProcessLookup.ExpandProcessTree(processIds);
                    var serial = FindStreamSerial(pwDump, tree, processName);

                    if (serial is not null)
                    {
                        return serial;
                    }

                    lastReason =
                        $"Process '{processName}' has no active audio output " +
                        "stream yet.";
                }
                else
                {
                    lastReason =
                        $"Process '{processName}' was not found. Start the game " +
                        "before starting capture.";
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            throw new InvalidOperationException(
                lastReason ?? $"Process '{processName}' was not found.");
        }

        private static string? FindStreamSerial(
            string pwDump,
            IReadOnlySet<int> processTree,
            string processName)
        {
            var target = processName.Trim();

            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                target = target[..^4];
            }

            string json;

            try
            {
                json = RunCapture(pwDump);
            }
            catch (Exception)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(json);

                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                foreach (var node in document.RootElement.EnumerateArray())
                {
                    if (node.ValueKind != JsonValueKind.Object ||
                        !node.TryGetProperty("type", out var type) ||
                        type.GetString() != "PipeWire:Interface:Node")
                    {
                        continue;
                    }

                    if (!node.TryGetProperty("info", out var info) ||
                        !info.TryGetProperty("props", out var props))
                    {
                        continue;
                    }

                    if (GetString(props, "media.class") != "Stream/Output/Audio")
                    {
                        continue;
                    }

                    var pidText = GetString(props, "application.process.id");
                    bool matches;

                    if (int.TryParse(pidText, NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var pid))
                    {
                        matches = processTree.Contains(pid);
                    }
                    else
                    {
                        // Some clients do not publish a process id. Match
                        // their published binary or application name only
                        // when the id is absent.
                        matches = MatchesName(
                                GetString(props, "application.process.binary"),
                                target) ||
                            MatchesName(
                                GetString(props, "application.name"),
                                target);
                    }

                    if (!matches)
                    {
                        continue;
                    }

                    var serial = GetString(props, "object.serial");

                    if (!string.IsNullOrWhiteSpace(serial))
                    {
                        return serial;
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }

            return null;
        }

        private static bool MatchesName(string? value, string target)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();

            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^4];
            }

            return string.Equals(
                trimmed,
                target,
                StringComparison.OrdinalIgnoreCase);
        }

        private static string? GetString(JsonElement props, string name)
        {
            if (!props.TryGetProperty(name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        private static string RunCapture(string fileName, params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException(
                    $"'{Path.GetFileName(fileName)}' could not be started.");

            var output = process.StandardOutput.ReadToEnd();

            if (!process.WaitForExit(2000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                }

                return string.Empty;
            }

            return process.ExitCode == 0 ? output : string.Empty;
        }

        private void ReadLoop(
            Stream stream,
            Action<ReadOnlyMemory<float>> onFrame,
            CancellationToken token)
        {
            var bytes = new byte[GameFeedbackFormat.FrameSamples * sizeof(float)];
            var pending = new List<byte>(bytes.Length);
            var buffer = new byte[8192];
            var lastFrameAt = Environment.TickCount64;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    var read = stream.Read(buffer, 0, buffer.Length);

                    if (read <= 0)
                    {
                        if (!token.IsCancellationRequested)
                        {
                            Failed?.Invoke("Audio capture ended unexpectedly.");
                        }

                        return;
                    }

                    pending.AddRange(buffer.AsSpan(0, read));

                    while (pending.Count >= bytes.Length)
                    {
                        var frame = new float[GameFeedbackFormat.FrameSamples];
                        var frameBytes = pending.ToArray();

                        for (var index = 0; index < frame.Length; index++)
                        {
                            frame[index] = BitConverter.ToSingle(
                                frameBytes,
                                index * sizeof(float));
                        }

                        pending.RemoveRange(0, bytes.Length);

                        var now = Environment.TickCount64;

                        if (now - lastFrameAt > 500)
                        {
                            Gap?.Invoke(now - lastFrameAt);
                        }

                        lastFrameAt = now;
                        onFrame(frame);
                    }
                }
            }
            catch (Exception exception) when (
                exception is IOException or ObjectDisposedException or
                    InvalidOperationException)
            {
                if (!token.IsCancellationRequested)
                {
                    Failed?.Invoke(
                        "Audio capture stopped: " + exception.Message);
                }
            }
        }
    }
}

internal static class PhysicalProcessLookup
{
    public static IReadOnlyList<int> FindProcessIds(string name)
    {
        var trimmed = name.Trim();
        var withoutExtension = trimmed.EndsWith(
            ".exe",
            StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
        var results = new List<int>();

        if (int.TryParse(trimmed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var directPid))
        {
            return [directPid];
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var matches = string.Equals(
                        process.ProcessName,
                        trimmed,
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(
                        process.ProcessName,
                        withoutExtension,
                        StringComparison.OrdinalIgnoreCase);

                if (matches)
                {
                    results.Add(process.Id);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return results;
    }

    public static IReadOnlySet<int> ExpandProcessTree(IReadOnlyList<int> roots)
    {
        var children = new Dictionary<int, List<int>>();
        var directory = new DirectoryInfo("/proc");

        try
        {
            foreach (var entry in directory.EnumerateDirectories())
            {
                if (!int.TryParse(entry.Name, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var pid))
                {
                    continue;
                }

                var parent = ReadParentPid(entry.FullName);

                if (parent <= 0)
                {
                    continue;
                }

                if (!children.TryGetValue(parent, out var list))
                {
                    list = [];
                    children[parent] = list;
                }

                list.Add(pid);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }

        var result = new HashSet<int>();

        void Add(int pid)
        {
            if (!result.Add(pid))
            {
                return;
            }

            if (children.TryGetValue(pid, out var list))
            {
                foreach (var child in list)
                {
                    Add(child);
                }
            }
        }

        foreach (var root in roots)
        {
            Add(root);
        }

        return result;
    }

    private static int ReadParentPid(string processDirectory)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(processDirectory, "stat"));
            var end = text.LastIndexOf(')');

            if (end < 0 || end + 2 >= text.Length)
            {
                return 0;
            }

            var fields = text[(end + 2)..].Split(' ', 4);

            return fields.Length >= 2 &&
                int.TryParse(fields[1], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var parent)
                ? parent
                : 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
