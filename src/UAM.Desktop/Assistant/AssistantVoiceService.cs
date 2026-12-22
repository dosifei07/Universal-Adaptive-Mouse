using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop;

/// <summary>
/// Local playback for the optional assistant. The lines are pre-recorded once
/// on the user's machine into &lt;voiceFolder&gt;/lines/ with a bank.json
/// manifest. This service only validates the bank and plays the matching WAV
/// with a local audio player. It never starts a model, uses the network,
/// writes a temporary file or changes input.
/// </summary>
public sealed class AssistantVoiceService : IAssistantVoiceService
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFilename = 0x20000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly object _gate = new();
    private Process? _player;
    private CancellationTokenSource? _playbackCts;
    private bool _stopRequested;
    private bool _disposed;

    public AssistantVoiceStatus CheckStatus(string voiceFolder)
    {
        var folder = voiceFolder?.Trim() ?? string.Empty;

        if (folder.Length == 0)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice folder is not set.",
                "Enter the folder that holds the pre-recorded voice bank (lines/bank.json).");
        }

        if (!Directory.Exists(folder))
        {
            return new AssistantVoiceStatus(
                false,
                "Voice folder not found.",
                $"{folder} does not exist.");
        }

        var total = AssistantVoiceLines.Count;
        var linesFolder = Path.Combine(folder, "lines");
        var bankPath = Path.Combine(linesFolder, "bank.json");

        if (!File.Exists(bankPath))
        {
            return new AssistantVoiceStatus(
                false,
                $"Voice bank incomplete — missing {total} of {total} lines.",
                $"No lines/bank.json in {folder}. Record the bank once with " +
                "scripts/generate-assistant-voice-bank.py on this computer.");
        }

        BankDocument? bank;

        try
        {
            bank = JsonSerializer.Deserialize<BankDocument>(
                File.ReadAllText(bankPath),
                JsonOptions);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — bank.json could not be read.",
                exception.Message);
        }

        if (bank is null)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — bank.json is empty.",
                $"The file {bankPath} has no bank data.");
        }

        if (bank.BankVersion != AssistantVoiceLines.BankVersion)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — bank version not supported.",
                $"bank.json has bankVersion {bank.BankVersion}; this build needs " +
                $"{AssistantVoiceLines.BankVersion}. Record the bank again.");
        }

        if (bank.Pitch != AssistantVoiceLines.Pitch)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — bank pitch is not -4.",
                $"bank.json has pitch {bank.Pitch}; all lines must be recorded at " +
                $"pitch {AssistantVoiceLines.Pitch}. Record the bank again.");
        }

        if (bank.SampleRate != AssistantVoiceLines.SampleRate)
        {
            return new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — bank sample rate is not 48000.",
                $"bank.json has sampleRate {bank.SampleRate}; all lines must be 48 kHz " +
                "PCM16 mono WAV. Record the bank again.");
        }

        var byId = new Dictionary<string, BankLine>(StringComparer.Ordinal);
        var extra = new List<string>();

        foreach (var entry in bank.Lines ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                continue;
            }

            if (AssistantVoiceLines.Find(entry.Id) is null)
            {
                extra.Add(entry.Id);
                continue;
            }

            byId[entry.Id] = entry;
        }

        var missing = new List<string>();
        var unreadable = new List<string>();

        foreach (var line in AssistantVoiceLines.All)
        {
            if (!byId.TryGetValue(line.Id, out var entry))
            {
                missing.Add(line.Id);
                continue;
            }

            if (!string.Equals(entry.File, line.File, StringComparison.Ordinal) ||
                !IsReadableWav(
                    Path.Combine(linesFolder, line.File),
                    AssistantVoiceLines.SampleRate))
            {
                unreadable.Add(line.Id);
            }
        }

        if (missing.Count > 0 || unreadable.Count > 0 || extra.Count > 0)
        {
            var absent = missing.Concat(unreadable).Distinct().ToList();
            var summary = absent.Count > 0
                ? $"Voice bank incomplete — missing {FormatList(absent)}"
                : $"Voice bank incomplete — extra lines: {FormatList(extra)}";
            var details = new List<string>();

            if (missing.Count > 0)
            {
                details.Add($"Missing lines: {string.Join(", ", missing)}.");
            }

            if (unreadable.Count > 0)
            {
                details.Add($"Unreadable WAV files: {string.Join(", ", unreadable)}.");
            }

            if (extra.Count > 0)
            {
                details.Add($"Extra lines not in this build: {string.Join(", ", extra)}.");
            }

            details.Add(
                "Record the bank again with scripts/generate-assistant-voice-bank.py.");

            return new AssistantVoiceStatus(
                false,
                summary,
                string.Join(" ", details));
        }

        var model = string.IsNullOrWhiteSpace(bank.Model)
            ? "local model"
            : bank.Model;

        return new AssistantVoiceStatus(
            true,
            $"Voice bank ready: {total} of {total} lines.",
            $"Recorded from {model} at pitch {AssistantVoiceLines.Pitch}. " +
            "Audio plays only when you press a button on this page.");
    }

    public async Task<AssistantVoiceResult> PlayLineAsync(
        string lineId,
        string voiceFolder,
        CancellationToken cancellationToken = default,
        AssistantVoiceStatus? validatedStatus = null)
    {
        if (_disposed)
        {
            return new AssistantVoiceResult(false, "The voice assistant is closed.");
        }

        var line = AssistantVoiceLines.Find(lineId);

        if (line is null)
        {
            return new AssistantVoiceResult(
                false,
                "That line is not in this build's voice line list.");
        }

        var folder = voiceFolder?.Trim() ?? string.Empty;
        var status = validatedStatus is { IsReady: true }
            ? validatedStatus
            : CheckStatus(folder);

        if (!status.IsReady)
        {
            return new AssistantVoiceResult(false, $"{status.Summary} {status.Detail}".Trim());
        }

        lock (_gate)
        {
            _stopRequested = false;
        }

        try
        {
            var wav = Path.Combine(folder, "lines", line.File);
            var playback = await PlayAsync(wav, cancellationToken).ConfigureAwait(false);

            return new AssistantVoiceResult(playback.Success, playback.Message);
        }
        catch (OperationCanceledException)
        {
            return new AssistantVoiceResult(true, "Stopped speaking.");
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
                System.ComponentModel.Win32Exception)
        {
            if (IsStopRequested())
            {
                return new AssistantVoiceResult(true, "Stopped speaking.");
            }

            return new AssistantVoiceResult(
                false,
                "Voice playback failed: " + exception.Message);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? playback;

        lock (_gate)
        {
            _stopRequested = true;
            playback = _playbackCts;

            if (_player is { } player)
            {
                KillProcess(player);
            }

            if (OperatingSystem.IsWindows())
            {
                StopWindowsSound();
            }
        }

        CancelPlayback(playback);
    }

    public void Dispose()
    {
        CancellationTokenSource? playback;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopRequested = true;
            playback = _playbackCts;

            if (_player is { } player)
            {
                KillProcess(player);
                _player = null;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            StopWindowsSound();
        }

        CancelPlayback(playback);
    }

    private static void CancelPlayback(CancellationTokenSource? playback)
    {
        if (playback is null)
        {
            return;
        }

        try
        {
            playback.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The playback already finished and released its source.
        }
    }

    /// <summary>
    /// True only for a PCM16, mono, 48 kHz WAV with audio data. A short or
    /// differently encoded file is rejected before playback.
    /// </summary>
    private static bool IsReadableWav(string path, int expectedSampleRate) =>
        TryReadWavData(path, expectedSampleRate, out _);

    private static bool TryReadWavData(
        string path,
        int expectedSampleRate,
        out long dataBytes)
    {
        dataBytes = 0;

        try
        {
            var info = new FileInfo(path);

            if (!info.Exists || info.Length < 44)
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

            if (stream.Length < 12)
            {
                return false;
            }

            var riff = reader.ReadBytes(4);
            reader.ReadUInt32();
            var wave = reader.ReadBytes(4);

            if (riff.Length != 4 || wave.Length != 4 ||
                riff[0] != (byte)'R' || riff[1] != (byte)'I' ||
                riff[2] != (byte)'F' || riff[3] != (byte)'F' ||
                wave[0] != (byte)'W' || wave[1] != (byte)'A' ||
                wave[2] != (byte)'V' || wave[3] != (byte)'E')
            {
                return false;
            }

            var hasFormat = false;
            long dataSize = 0;

            while (stream.Position + 8 <= stream.Length)
            {
                var idBytes = reader.ReadBytes(4);

                if (idBytes.Length != 4)
                {
                    break;
                }

                var size = reader.ReadUInt32();
                var id = Encoding.ASCII.GetString(idBytes);
                var chunkEnd = stream.Position + size + (size & 1u);

                if (id == "fmt ")
                {
                    if (size < 16 || stream.Position + 16 > stream.Length)
                    {
                        return false;
                    }

                    var format = reader.ReadUInt16();
                    var channels = reader.ReadUInt16();
                    var sampleRate = reader.ReadUInt32();
                    reader.ReadUInt32();
                    reader.ReadUInt16();
                    var bitsPerSample = reader.ReadUInt16();

                    if (format != 1 || channels != 1 ||
                        sampleRate != (uint)expectedSampleRate ||
                        bitsPerSample != 16)
                    {
                        return false;
                    }

                    hasFormat = true;
                }
                else if (id == "data")
                {
                    if (size == 0)
                    {
                        return false;
                    }

                    dataSize = size;
                }

                if (chunkEnd < stream.Position || chunkEnd > stream.Length)
                {
                    // A chunk that claims bytes past the end of the file is
                    // truncated, not a valid WAV.
                    return false;
                }

                stream.Position = (long)chunkEnd;

                if (hasFormat && dataSize > 0)
                {
                    dataBytes = dataSize;
                    return true;
                }
            }

            return false;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return false;
        }
    }

    private static string FormatList(IReadOnlyList<string> ids)
    {
        const int limit = 6;
        var listed = string.Join(", ", ids.Take(limit));

        return ids.Count > limit
            ? $"{listed} (+{ids.Count - limit} more)"
            : listed;
    }

    private async Task<(bool Success, string Message)> PlayAsync(
        string wav,
        CancellationToken cancellationToken)
    {
        if (IsStopRequested())
        {
            return (true, "Stopped speaking.");
        }

        if (OperatingSystem.IsWindows())
        {
            return await PlayWindowsAsync(wav, cancellationToken).ConfigureAwait(false);
        }

        var player = FindAudioPlayer();

        if (player is null)
        {
            return (false,
                "No audio player was found. Install PipeWire (pw-play) or " +
                "PulseAudio (paplay) to hear the assistant.");
        }

        var start = new ProcessStartInfo(player.Value.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in player.Value.PrefixArguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.ArgumentList.Add(wav);

        var process = new Process { StartInfo = start };

        lock (_gate)
        {
            if (_stopRequested)
            {
                return (true, "Stopped speaking.");
            }

            if (!process.Start())
            {
                return (false, "The audio player could not start.");
            }

            _player = process;
        }

        var exitCode = 0;

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                _stopRequested = true;
                KillProcess(process);
            }

            return (true, "Stopped speaking.");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_player, process))
                {
                    _player = null;
                }
            }

            process.Dispose();
        }

        if (IsStopRequested())
        {
            return (true, "Stopped speaking.");
        }

        if (exitCode != 0)
        {
            return (false,
                $"The audio player exited with code {exitCode.ToString(CultureInfo.InvariantCulture)}.");
        }

        return (true, "The line was read aloud.");
    }

    private async Task<(bool Success, string Message)> PlayWindowsAsync(
        string wav,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return (true, "Stopped speaking.");
        }

        if (!TryReadWavData(wav, AssistantVoiceLines.SampleRate, out var dataBytes))
        {
            return (false, "The voice line file could not be read.");
        }

        // A linked source lets Stop() wake the duration wait as well as stop
        // the sound; cancellation through the call token still works too.
        using var playbackCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        using var registration = playbackCts.Token.Register(() =>
        {
            lock (_gate)
            {
                StopWindowsSound();
            }
        });

        bool started;

        // Start the sound while holding the gate, so Stop() cannot run
        // before the sound begins. SndAsync returns at once, so the lock
        // is held only for the start call.
        lock (_gate)
        {
            if (_stopRequested || cancellationToken.IsCancellationRequested)
            {
                return (true, "Stopped speaking.");
            }

            _playbackCts = playbackCts;
            started = PlaySound(
                wav,
                IntPtr.Zero,
                SndFilename | SndAsync | SndNoDefault);
        }

        try
        {
            if (!started)
            {
                return (false, "Windows could not play the voice line.");
            }

            var duration = TimeSpan.FromSeconds(
                (double)dataBytes /
                (AssistantVoiceLines.SampleRate * 2.0));

            try
            {
                await Task.Delay(duration, playbackCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // StopWindowsSound already stopped the sound.
            }

            if (IsStopRequested() || cancellationToken.IsCancellationRequested)
            {
                return (true, "Stopped speaking.");
            }

            return (true, "The line was read aloud.");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_playbackCts, playbackCts))
                {
                    _playbackCts = null;
                }
            }
        }
    }

    private bool IsStopRequested()
    {
        lock (_gate)
        {
            return _stopRequested;
        }
    }

    private static void KillProcess(Process process)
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
                System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // The process already ended.
        }
    }

    private static (string Path, string[] PrefixArguments)? FindAudioPlayer()
    {
        var candidates = new (string Name, string[] Arguments)[]
        {
            ("pw-play", []),
            ("paplay", []),
            ("aplay", ["-q"]),
            ("ffplay", ["-nodisp", "-autoexit", "-loglevel", "quiet"])
        };

        foreach (var candidate in candidates)
        {
            var resolved = FindOnPath(candidate.Name);

            if (resolved is not null)
            {
                return (resolved, candidate.Arguments);
            }
        }

        return null;
    }

    private static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        foreach (var directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, name);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(
        string? pszSound,
        IntPtr hmod,
        uint fdwSound);

    private static void StopWindowsSound()
    {
        if (OperatingSystem.IsWindows())
        {
            PlaySound(null, IntPtr.Zero, 0);
        }
    }

    private sealed class BankDocument
    {
        public int BankVersion { get; set; }

        public int Pitch { get; set; }

        public int SampleRate { get; set; }

        public string? Model { get; set; }

        public List<BankLine>? Lines { get; set; }
    }

    private sealed class BankLine
    {
        public string? Id { get; set; }

        public string? File { get; set; }

        public double Seconds { get; set; }
    }
}
