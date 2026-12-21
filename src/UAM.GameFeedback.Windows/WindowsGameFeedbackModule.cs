using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using UAM.GameFeedback;
using UAM.Input;
using UAM.Input.Windows;

namespace UAM.GameFeedback.Windows;

/// <summary>
/// Windows game feedback module. Per-process capture records one game process
/// tree through the WASAPI process-loopback virtual device. System-wide
/// capture records the default playback device and needs the explicit warning.
/// Raw audio is never written to disk, logged or sent over the network.
/// </summary>
public sealed class WindowsGameFeedbackModule : IGameFeedbackModule
{
    /// <summary>First Windows build that supports process loopback capture.</summary>
    public const int MinimumProcessLoopbackBuild = 20348;

    public string Platform => "windows";

    public bool IsSupported => OperatingSystem.IsWindows();

    public GameFeedbackAudioSourceInfo GetSourceInfo(
        GameFeedbackAudioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!OperatingSystem.IsWindows())
        {
            return Unavailable(
                request.Kind,
                "Windows loopback capture is available only on Windows.");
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

            if (Environment.OSVersion.Version.Build < MinimumProcessLoopbackBuild)
            {
                return Unavailable(
                    request.Kind,
                    "Per-process loopback needs Windows 10 build 20348 or later.");
            }

            return new GameFeedbackAudioSourceInfo
            {
                IsAvailable = true,
                Description = $"{process} (per-process loopback)",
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
            ? "default playback device"
            : request.SourceHint.Trim();

        return new GameFeedbackAudioSourceInfo
        {
            IsAvailable = true,
            Description = $"{source} (system-wide loopback)",
            Kind = GameFeedbackAudioSourceKind.SystemWide
        };
    }

    public IGameFeedbackAudioSource CreateAudioSource(
        GameFeedbackAudioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new WindowsLoopbackAudioSource(request, GetSourceInfo(request));
    }

    public IPhysicalTriggerSource? CreateTriggerSource() =>
        OperatingSystem.IsWindows()
            ? new WindowsPhysicalTriggerSource()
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
}

internal sealed class WindowsLoopbackAudioSource : IGameFeedbackAudioSource
{
    private const int AudioClientShareModeShared = 0;
    private const int AudioClientStreamFlagsLoopback = 0x00020000;
    private const int AudioClientStreamFlagsAutoConvert = unchecked((int)0x80000000);
    private const int AudioClientStreamFlagsSrcDefaultQuality = 0x00000010;
    private const int StreamFlags = AudioClientStreamFlagsLoopback |
        AudioClientStreamFlagsAutoConvert |
        AudioClientStreamFlagsSrcDefaultQuality;
    private const long BufferDurationHns = 10_000_000;
    private const int RenderEndpoint = 0;
    private const int ConsoleRole = 0;
    private const int CoinitMultithreaded = 0;
    private const uint BufferFlagsSilent = 0x00000002;
    private const ushort WaveFormatPcm = 1;
    private const string ProcessLoopbackDevice = "VAD\\Process_Loopback";
    private const int ActivationTypeProcessLoopback = 1;
    private const int ProcessLoopbackModeIncludeTree = 0;
    private const int ProcessLoopbackUnsupportedHresult = unchecked((int)0x80070057);

    private static readonly Guid MmDeviceEnumeratorClsid =
        new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    private static readonly Guid AudioClientIid =
        new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

    private static readonly Guid AudioCaptureClientIid =
        new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    private readonly GameFeedbackAudioRequest _request;
    private readonly object _lifecycleGate = new();
    private Thread? _thread;
    private volatile bool _running;
    private TaskCompletionSource<Exception?>? _ready;

    public WindowsLoopbackAudioSource(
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

    public Task StartAsync(
        Action<ReadOnlyMemory<float>> onFrame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onFrame);

        if (!Info.IsAvailable)
        {
            return Task.FromException(
                new InvalidOperationException(Info.UnavailableReason));
        }

        TaskCompletionSource<Exception?> ready;

        lock (_lifecycleGate)
        {
            if (_thread is not null)
            {
                return Task.CompletedTask;
            }

            ready = new TaskCompletionSource<Exception?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ready = ready;
            _running = true;
            _thread = new Thread(() => Run(onFrame, ready))
            {
                IsBackground = true,
                Name = "uam-game-feedback-audio"
            };
            _thread.Start();
        }

        return ready.Task.WaitAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Thread? thread;

        lock (_lifecycleGate)
        {
            _running = false;
            thread = _thread;
            _thread = null;
        }

        if (thread is not null)
        {
            try
            {
                await Task.Run(
                    () => thread.Join(TimeSpan.FromSeconds(2)),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private void Run(
        Action<ReadOnlyMemory<float>> onFrame,
        TaskCompletionSource<Exception?> ready)
    {
        if (!OperatingSystem.IsWindows())
        {
            ready.TrySetResult(new PlatformNotSupportedException(
                Info.UnavailableReason));
            return;
        }

        var initialized = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IActivateAudioInterfaceAsyncOperation? operation = null;
        nint formatPointer = 0;
        var reportedReady = false;

        try
        {
            var hr = Native.CoInitializeEx(0, CoinitMultithreaded);
            initialized = hr >= 0;

            if (Info.Kind == GameFeedbackAudioSourceKind.PerProcess)
            {
                var processId = ResolveProcessId(
                    _request.TargetProcessName?.Trim() ?? string.Empty);
                client = ActivateProcessLoopback(processId, out operation);
            }
            else
            {
                var enumeratorType = Type.GetTypeFromCLSID(MmDeviceEnumeratorClsid)
                    ?? throw new InvalidOperationException(
                        "The Windows audio device enumerator is unavailable.");
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(
                    enumeratorType)!;

                Check(enumerator.GetDefaultAudioEndpoint(
                    RenderEndpoint,
                    ConsoleRole,
                    out device), "No default playback device is available.");

                var clientGuid = AudioClientIid;
                Check(device.Activate(ref clientGuid, 23, 0, out var clientObject),
                    "The playback device audio client could not be activated.");
                client = (IAudioClient)clientObject;
            }

            // Both modes ask WASAPI to convert to 48 kHz mono 16-bit PCM, so
            // the same in-memory converter handles every device mix format.
            var format = new WaveFormatEx
            {
                FormatTag = WaveFormatPcm,
                Channels = 1,
                SamplesPerSecond = GameFeedbackFormat.SampleRate,
                BlockAlign = sizeof(short),
                BitsPerSample = 16,
                AverageBytesPerSecond =
                    GameFeedbackFormat.SampleRate * sizeof(short)
            };

            formatPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
            Marshal.StructureToPtr(format, formatPointer, false);

            Check(client.Initialize(
                AudioClientShareModeShared,
                StreamFlags,
                BufferDurationHns,
                0,
                formatPointer,
                0), "The loopback audio stream could not start.");

            var captureGuid = AudioCaptureClientIid;
            Check(client.GetService(ref captureGuid, out var captureObject),
                "The loopback capture service is unavailable.");
            capture = (IAudioCaptureClient)captureObject;

            Check(client.Start(), "The loopback audio stream could not start.");

            ready.TrySetResult(null);
            reportedReady = true;

            var converter = new MonoFrameConverter(
                1,
                16,
                GameFeedbackFormat.SampleRate,
                onFrame);
            var lastPacketAt = Environment.TickCount64;
            var gapReported = false;

            while (_running)
            {
                var next = capture.GetNextPacketSize(out var packetFrames);

                if (next < 0)
                {
                    throw new InvalidOperationException(
                        "Audio loopback capture failed with code " + next + ".");
                }

                if (packetFrames == 0)
                {
                    var idle = Environment.TickCount64 - lastPacketAt;

                    if (idle > 500 && !gapReported)
                    {
                        gapReported = true;
                        Gap?.Invoke(idle);
                    }

                    Thread.Sleep(10);
                    continue;
                }

                gapReported = false;
                lastPacketAt = Environment.TickCount64;

                Check(capture.GetBuffer(
                    out var data,
                    out var frames,
                    out var flags,
                    out _,
                    out _), "Audio loopback buffer read failed.");

                if (frames > 0 && data != 0)
                {
                    converter.Process(
                        data,
                        (int)frames,
                        WaveFormatPcm,
                        (flags & BufferFlagsSilent) != 0);
                }

                Check(capture.ReleaseBuffer(frames),
                    "Audio loopback buffer release failed.");
            }

            client.Stop();
        }
        catch (Exception exception)
        {
            if (!reportedReady)
            {
                ready.TrySetResult(exception);
            }
            else if (_running)
            {
                Failed?.Invoke(
                    "Audio capture stopped: " + exception.Message);
            }
        }
        finally
        {
            if (formatPointer != 0)
            {
                Marshal.FreeHGlobal(formatPointer);
            }

            if (operation is not null)
            {
                Marshal.FinalReleaseComObject(operation);
            }

            if (capture is not null)
            {
                Marshal.FinalReleaseComObject(capture);
            }

            if (client is not null)
            {
                Marshal.FinalReleaseComObject(client);
            }

            if (device is not null)
            {
                Marshal.FinalReleaseComObject(device);
            }

            if (enumerator is not null)
            {
                Marshal.FinalReleaseComObject(enumerator);
            }

            if (initialized)
            {
                Native.CoUninitialize();
            }
        }
    }

    private static int ResolveProcessId(string processName)
    {
        var trimmed = processName.Trim();
        var withoutExtension = trimmed.EndsWith(
            ".exe",
            StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;

        if (int.TryParse(trimmed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var directPid))
        {
            return directPid;
        }

        var deadline = Environment.TickCount64 + 5000;

        while (Environment.TickCount64 < deadline)
        {
            var processes = Process.GetProcessesByName(withoutExtension);

            if (processes.Length == 0)
            {
                processes = Process.GetProcessesByName(trimmed);
            }

            if (processes.Length > 0)
            {
                var pid = processes[0].Id;

                foreach (var process in processes)
                {
                    process.Dispose();
                }

                return pid;
            }

            Thread.Sleep(250);
        }

        throw new InvalidOperationException(
            $"Process '{processName}' was not found. Start the game before " +
            "starting capture.");
    }

    private static IAudioClient ActivateProcessLoopback(
        int processId,
        out IActivateAudioInterfaceAsyncOperation operation)
    {
        var activation = new AudioClientActivationParams
        {
            ActivationType = ActivationTypeProcessLoopback,
            TargetProcessId = (uint)processId,
            ProcessLoopbackMode = ProcessLoopbackModeIncludeTree
        };
        var activationPointer = Marshal.AllocHGlobal(
            Marshal.SizeOf<AudioClientActivationParams>());
        Marshal.StructureToPtr(activation, activationPointer, false);

        var blob = new BlobPropVariant
        {
            Vt = 65, // VT_BLOB
            Size = (uint)Marshal.SizeOf<AudioClientActivationParams>(),
            Data = activationPointer
        };
        var blobPointer = Marshal.AllocHGlobal(Marshal.SizeOf<BlobPropVariant>());
        Marshal.StructureToPtr(blob, blobPointer, false);

        var iid = AudioClientIid;
        var handler = new ActivationCompletion();

        try
        {
            var hr = Native.ActivateAudioInterfaceAsync(
                ProcessLoopbackDevice,
                ref iid,
                blobPointer,
                handler,
                out operation);

            Marshal.ThrowExceptionForHR(hr);

            if (!handler.Completed.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException(
                    "Windows did not finish opening the game's audio stream " +
                    "within 10 seconds.");
            }

            CheckOperation(operation, out var activated);
            return activated;
        }
        catch (EntryPointNotFoundException exception)
        {
            throw new InvalidOperationException(
                "Per-process loopback is not supported on this Windows build.",
                exception);
        }
        finally
        {
            Marshal.FreeHGlobal(blobPointer);
            Marshal.FreeHGlobal(activationPointer);
            handler.Dispose();
        }
    }

    private static void CheckOperation(
        IActivateAudioInterfaceAsyncOperation operation,
        out IAudioClient client)
    {
        var hr = operation.GetActivateResult(out var activateResult, out var activated);

        if (hr < 0)
        {
            throw new InvalidOperationException(
                "The process-loopback audio activation failed " +
                $"(0x{hr:X8}).");
        }

        if (activateResult < 0)
        {
            if (activateResult == ProcessLoopbackUnsupportedHresult)
            {
                throw new InvalidOperationException(
                    "Per-process loopback needs Windows 10 build 20348 or later.");
            }

            throw new InvalidOperationException(
                "The game's audio stream could not be opened " +
                $"(0x{activateResult:X8}).");
        }

        client = activated as IAudioClient
            ?? throw new InvalidOperationException(
                "Windows returned no audio client for the game process.");
    }

    private static void Check(int hr, string message)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException(
                message + $" (0x{hr:X8})");
        }
    }

    /// <summary>
    /// Converts device mix packets to 48 kHz mono frames in memory. It keeps
    /// only one partial frame and a short resampling tail: no audio history.
    /// </summary>
    private sealed class MonoFrameConverter
    {
        private readonly int _channels;
        private readonly int _bits;
        private readonly double _step;
        private readonly Action<ReadOnlyMemory<float>> _onFrame;
        private readonly float[] _frame = new float[GameFeedbackFormat.FrameSamples];
        private readonly List<float> _pending = [];

        private int _fill;
        private double _nextPosition;

        public MonoFrameConverter(
            int channels,
            int bits,
            int sampleRate,
            Action<ReadOnlyMemory<float>> onFrame)
        {
            _channels = channels;
            _bits = bits;
            _step = sampleRate > 0
                ? sampleRate / (double)GameFeedbackFormat.SampleRate
                : 1.0;
            _onFrame = onFrame;
        }

        public void Process(nint data, int frames, ushort formatTag, bool silent)
        {
            var isFloat = _bits == 32 &&
                (formatTag == 3 || formatTag == 0xFFFE);

            for (var frame = 0; frame < frames; frame++)
            {
                double sum = 0;

                if (!silent)
                {
                    for (var channel = 0; channel < _channels; channel++)
                    {
                        var index = (frame * _channels) + channel;

                        if (isFloat)
                        {
                            sum += Marshal.PtrToStructure<float>(
                                data + (index * 4));
                        }
                        else
                        {
                            sum += Marshal.PtrToStructure<short>(
                                data + (index * 2)) / 32768.0;
                        }
                    }
                }

                _pending.Add((float)(sum / _channels));

                while (_nextPosition + 1 < _pending.Count)
                {
                    var index = (int)_nextPosition;
                    var fraction = _nextPosition - index;
                    var value = _pending[index] +
                        ((_pending[index + 1] - _pending[index]) *
                         (float)fraction);

                    _frame[_fill++] = value;

                    if (_fill == _frame.Length)
                    {
                        _fill = 0;
                        _onFrame(_frame.ToArray());
                    }

                    _nextPosition += _step;
                }

                var consume = (int)Math.Floor(_nextPosition) - 1;

                if (consume > 0)
                {
                    consume = Math.Min(consume, _pending.Count - 1);
                    _pending.RemoveRange(0, consume);
                    _nextPosition -= consume;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint AverageBytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlobPropVariant
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public uint Size;
        public nint Data;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivationCompletion :
        IActivateAudioInterfaceCompletionHandler,
        IAgileObject,
        IDisposable
    {
        public ManualResetEventSlim Completed { get; } = new();

        public int ActivateCompleted(
            IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            Completed.Set();
            return 0;
        }

        public void Dispose()
        {
            Completed.Dispose();
        }
    }

    [ComImport]
    [Guid("41E7D1AD-D85E-4BEE-9B67-33C81E60EE86")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(
            IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(
            out int activateResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);

        int GetDefaultAudioEndpoint(
            int dataFlow,
            int role,
            out IMMDevice device);

        int GetDevice(string id, out IMMDevice device);

        int RegisterEndpointNotificationCallback(nint client);

        int UnregisterEndpointNotificationCallback(nint client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(
            ref Guid iid,
            int clsCtx,
            nint activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object iface);

        int OpenPropertyStore(int access, out nint store);

        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        int GetState(out int state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(
            int shareMode,
            int streamFlags,
            long bufferDuration,
            long periodicity,
            nint format,
            nint sessionGuid);

        int GetBufferSize(out uint frames);

        int GetStreamLatency(out long latency);

        int GetCurrentPadding(out uint frames);

        int IsFormatSupported(int shareMode, nint format, out nint closest);

        int GetMixFormat(out nint format);

        int GetDevicePeriod(out long defaultPeriod, out long minPeriod);

        int Start();

        int Stop();

        int Reset();

        int SetEventHandle(nint handle);

        int GetService(
            ref Guid iid,
            [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(
            out nint data,
            out uint frames,
            out uint flags,
            out long devicePosition,
            out long qpcPosition);

        int ReleaseBuffer(uint frames);

        int GetNextPacketSize(out uint frames);
    }

    private static class Native
    {
        [DllImport("ole32.dll")]
        internal static extern int CoInitializeEx(nint reserved, int coinit);

        [DllImport("ole32.dll")]
        internal static extern void CoUninitialize();

        [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            ref Guid riid,
            nint activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IActivateAudioInterfaceAsyncOperation activationOperation);
    }
}
