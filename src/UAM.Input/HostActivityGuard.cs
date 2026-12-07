using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UAM.Input;

/// <summary>Which input-transforming activity currently owns the host.</summary>
public enum HostInputActivity
{
    /// <summary>Nothing is transforming input.</summary>
    None,

    /// <summary>A study session or UAM Lab block is capturing a participant.</summary>
    StudySession,

    /// <summary>An input transformation hook is running.</summary>
    InputTransformation
}

/// <summary>The recorded owner of the host input-transforming activity.</summary>
public sealed record HostActivityState
{
    public required HostInputActivity Activity { get; init; }

    /// <summary>Session id or application boundary that owns the activity.</summary>
    public required string OwnerId { get; init; }

    public required int ProcessId { get; init; }

    /// <summary>Checked with the id, so a recycled process id is not "live".</summary>
    public required string ProcessName { get; init; }

    /// <summary>
    /// How many transformations have been started against this host activity
    /// file. A study session reads it before and after its block, so a
    /// transformation that started and stopped during the block is still
    /// detectable.
    /// </summary>
    public long TransformationStarts { get; init; }

    public bool IsActive => Activity != HostInputActivity.None;

    public static HostActivityState Idle { get; } = new()
    {
        Activity = HostInputActivity.None,
        OwnerId = string.Empty,
        ProcessId = 0,
        ProcessName = string.Empty
    };
}

/// <summary>The outcome of asking for the host input-transforming activity.</summary>
public sealed record HostActivityReservation
{
    public required bool Acquired { get; init; }

    /// <summary>
    /// Why the reservation failed, naming the activity that holds it. Empty
    /// when it was acquired.
    /// </summary>
    public required string Message { get; init; }
}

/// <summary>
/// Enforces one input-transforming activity at a time. A study session and an
/// input transformation must never overlap: a hook scaling movement under a
/// running block would corrupt the data without any tag, and starting a block
/// under a running hook would capture transformed movement. The lease is a
/// file so the CLI and the desktop app see each other.
/// </summary>
public interface IHostActivityGuard
{
    /// <summary>Reads the current owner without changing it.</summary>
    HostActivityState Read();

    /// <summary>
    /// Takes the activity for <paramref name="ownerId"/>. Re-taking it for the
    /// same activity and owner is idempotent. A live owner of the other activity
    /// refuses, and the message names it.
    /// </summary>
    HostActivityReservation Acquire(
        HostInputActivity activity,
        string ownerId);

    /// <summary>Releases the activity only if this activity and owner hold it.</summary>
    void Release(HostInputActivity activity, string ownerId);

    /// <summary>Transformations started against this activity file so far.</summary>
    long TransformationStarts { get; }
}

/// <summary>
/// File-backed <see cref="IHostActivityGuard"/>, kept beside the database the
/// way the experimental-mode settings are. The file is opened exclusively for
/// each change, so two processes cannot both take the lease. A record whose
/// process is gone is stale and may be taken; the transformation counter is
/// preserved across releases so a study session can still detect a
/// transformation that ran during its block.
/// </summary>
public sealed class FileHostActivityGuard : IHostActivityGuard
{
    /// <summary>The lease file name, beside the database.</summary>
    public const string FileName = "uam-input-activity.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;

    public FileHostActivityGuard(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
    }

    /// <summary>The lease path for a database path, beside its file.</summary>
    public static string ForDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var fullPath = System.IO.Path.GetFullPath(databasePath);
        var directory = System.IO.Path.GetDirectoryName(fullPath);

        return System.IO.Path.Combine(
            string.IsNullOrWhiteSpace(directory) ? "." : directory,
            FileName);
    }

    public long TransformationStarts => Read().TransformationStarts;

    public HostActivityState Read()
    {
        try
        {
            using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);

            var state = ReadFrom(stream);

            return state is { } live && IsLive(live) ? live : AsIdle(state);
        }
        catch (IOException)
        {
            // Missing (no activity yet) or a change in flight; the caller
            // re-reads on its next evaluation.
            return HostActivityState.Idle;
        }
        catch (JsonException)
        {
            // An unreadable record cannot be trusted to name an owner; the
            // acquire path rewrites it, so it never grants anything.
            return HostActivityState.Idle;
        }
    }

    public HostActivityReservation Acquire(
        HostInputActivity activity,
        string ownerId)
    {
        if (activity == HostInputActivity.None)
        {
            throw new ArgumentOutOfRangeException(
                nameof(activity),
                "Acquiring the host activity needs a concrete activity.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        EnsureDirectory();

        using var stream = OpenExclusive();
        var current = ReadFrom(stream);

        if (current is { } state &&
            IsLive(state) &&
            !(state.Activity == activity &&
              string.Equals(state.OwnerId, ownerId.Trim(), StringComparison.Ordinal)))
        {
            return new HostActivityReservation
            {
                Acquired = false,
                Message = RefusalMessage(state, activity)
            };
        }

        var process = Process.GetCurrentProcess();

        Write(stream, new HostActivityState
        {
            Activity = activity,
            OwnerId = ownerId.Trim(),
            ProcessId = process.Id,
            ProcessName = process.ProcessName,
            TransformationStarts = (current?.TransformationStarts ?? 0) +
                                   (activity == HostInputActivity.InputTransformation
                                       ? 1
                                       : 0)
        });

        return new HostActivityReservation
        {
            Acquired = true,
            Message = string.Empty
        };
    }

    public void Release(HostInputActivity activity, string ownerId)
    {
        if (activity == HostInputActivity.None ||
            string.IsNullOrWhiteSpace(ownerId))
        {
            return;
        }

        try
        {
            using var stream = OpenExclusive();
            var current = ReadFrom(stream);

            if (current is not { } state ||
                state.Activity != activity ||
                !string.Equals(state.OwnerId, ownerId.Trim(), StringComparison.Ordinal))
            {
                return;
            }

            Write(stream, AsIdle(state));
        }
        catch (IOException)
        {
            // The next holder rewrites the file; a failed release never grants
            // the lease to anyone.
        }
    }

    /// <summary>Keeps the transformation counter when clearing the owner.</summary>
    private static HostActivityState AsIdle(HostActivityState? state) =>
        HostActivityState.Idle with
        {
            TransformationStarts = state?.TransformationStarts ?? 0
        };

    private static string RefusalMessage(
        HostActivityState state,
        HostInputActivity requested)
    {
        return requested == HostInputActivity.InputTransformation
            ? $"A study session ({state.OwnerId}) is running, so input " +
              "transformation cannot be started. Stop or abort the session first."
            : $"Input transformation is running for '{state.OwnerId}', so a " +
              "study session cannot start. Stop the transformation first.";
    }

    private void EnsureDirectory()
    {
        var directory = System.IO.Path.GetDirectoryName(_path);

        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private FileStream OpenExclusive()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(
                    _path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static HostActivityState? ReadFrom(FileStream stream)
    {
        stream.Position = 0;

        using var reader = new StreamReader(stream, leaveOpen: true);
        var json = reader.ReadToEnd();

        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HostActivityState>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Write(FileStream stream, HostActivityState state)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(state, JsonOptions));

        stream.SetLength(0);
        stream.Position = 0;
        stream.Write(bytes);
        stream.Flush();
    }

    /// <summary>
    /// True when the recorded process still exists. A crashed or killed
    /// process leaves a stale record that must not block the host forever.
    /// </summary>
    private static bool IsLive(HostActivityState state)
    {
        if (state.Activity == HostInputActivity.None)
        {
            return false;
        }

        if (state.ProcessId == Environment.ProcessId)
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById(state.ProcessId);

            return !process.HasExited &&
                   string.Equals(
                       process.ProcessName,
                       state.ProcessName,
                       StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>
/// Refuses an application boundary that names UAM's own process: the hook would
/// then transform the very window that runs the study, and any UAM activity
/// would feed its own movement back into the experiment.
/// </summary>
public static class TransformationBoundaryPolicy
{
    private static readonly string[] ProductProcesses =
    [
        "uam.desktop",
        "uam.cli",
        "uam.input.harness"
    ];

    /// <summary>
    /// True when the boundary names UAM itself, with or without a path and an
    /// <c>.exe</c> suffix, in any case.
    /// </summary>
    public static bool NamesUamItself(string? boundary)
    {
        if (string.IsNullOrWhiteSpace(boundary))
        {
            return false;
        }

        var trimmed = boundary.Trim();

        // Both separators are honoured, so a Windows path is recognised when
        // the check runs on any host.
        var separator = trimmed.LastIndexOfAny(['/', '\\']);
        var name = separator >= 0 ? trimmed[(separator + 1)..] : trimmed;

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        using var current = Process.GetCurrentProcess();

        if (string.Equals(
                name,
                current.ProcessName,
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ProductProcesses.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
