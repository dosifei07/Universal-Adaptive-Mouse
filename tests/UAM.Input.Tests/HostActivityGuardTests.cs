using System.Text.Json;
using UAM.Input;

namespace UAM.Input.Tests;

/// <summary>
/// The host may run one input-transforming activity at a time: a study session
/// (or Lab block) and an input transformation must never overlap, because a
/// hook scaling movement under a study session would corrupt the data without
/// any tag. The lease is a file so a transformation started by the CLI is
/// visible to the desktop app and vice versa.
/// </summary>
public sealed class HostActivityGuardTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-activity-guard-tests",
        Guid.NewGuid().ToString("N"));

    private string LeasePath => Path.Combine(_directory, "uam-input-activity.json");

    public HostActivityGuardTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private FileHostActivityGuard Guard() => new(LeasePath);

    [Fact]
    public void ATransformLeaseIsRefusedWhileAStudyLeaseIsHeld()
    {
        var guard = Guard();

        Assert.True(
            guard.Acquire(
                HostInputActivity.StudySession,
                "calibration-1").Acquired);

        var refusal = guard.Acquire(
            HostInputActivity.InputTransformation,
            "notepad.exe");

        Assert.False(refusal.Acquired);
        Assert.Contains("study session", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("calibration-1", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Stop", refusal.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AStudyLeaseIsRefusedWhileATransformLeaseIsHeld()
    {
        var guard = Guard();

        Assert.True(
            guard.Acquire(
                HostInputActivity.InputTransformation,
                "notepad.exe").Acquired);

        var refusal = guard.Acquire(
            HostInputActivity.StudySession,
            "calibration-1");

        Assert.False(refusal.Acquired);
        Assert.Contains(
            "input transformation",
            refusal.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notepad.exe", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondGuardSeesTheLeaseAndTheReleaseFreesIt()
    {
        var first = Guard();
        first.Acquire(
            HostInputActivity.StudySession,
            "calibration-1");

        // A second instance stands in for another process reading the same file.
        var second = Guard();
        var state = second.Read();

        Assert.Equal(HostInputActivity.StudySession, state.Activity);
        Assert.Equal("calibration-1", state.OwnerId);

        second.Release(HostInputActivity.StudySession, "calibration-1");

        Assert.False(Guard().Read().IsActive);
        Assert.True(
            Guard().Acquire(
                HostInputActivity.InputTransformation,
                "notepad.exe").Acquired);
    }

    [Fact]
    public void ALockLeftByADeadProcessIsReclaimed()
    {
        // A crash must not block–the next study session forever: a lease whose
        // process is gone is stale, not active.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            LeasePath,
            JsonSerializer.Serialize(new
            {
                activity = "StudySession",
                ownerId = "crashed-session",
                processId = 999_999,
                processName = "uam.desktop",
                transformationStarts = 0
            }));

        Assert.False(Guard().Read().IsActive);
        Assert.True(
            Guard().Acquire(
                HostInputActivity.InputTransformation,
                "notepad.exe").Acquired);
    }

    [Fact]
    public void AReleasingAnotherOwnersLeaseLeavesItInPlace()
    {
        var guard = Guard();
        guard.Acquire(
            HostInputActivity.StudySession,
            "calibration-1");

        guard.Release(HostInputActivity.InputTransformation, "notepad.exe");

        Assert.Equal(HostInputActivity.StudySession, guard.Read().Activity);
    }

    [Fact]
    public void EachTransformationAcquireAdvancesTheStartCounter()
    {
        var guard = Guard();
        Assert.Equal(0, guard.Read().TransformationStarts);

        guard.Acquire(
            HostInputActivity.InputTransformation,
            "notepad.exe");
        guard.Release(HostInputActivity.InputTransformation, "notepad.exe");

        guard.Acquire(
            HostInputActivity.InputTransformation,
            "notepad.exe");

        // A study session reads this before and after its block to detect a
        // transformation that started during it, even if it already stopped.
        Assert.Equal(2, Guard().Read().TransformationStarts);
    }

    [Fact]
    public void TheDefaultLeasePathSitsBesideTheDatabase()
    {
        var path = FileHostActivityGuard.ForDatabase(
            Path.Combine(_directory, "uam.db"));

        Assert.Equal(
            Path.Combine(_directory, FileHostActivityGuard.FileName),
            path);
    }

    [Theory]
    [InlineData("UAM.Desktop")]
    [InlineData("uam.desktop")]
    [InlineData("UAM.Desktop.exe")]
    [InlineData(@"C:\tools\UAM.Desktop.exe")]
    [InlineData("UAM.Cli.exe")]
    [InlineData("uam.cli")]
    public void AUamProcessMayNotBeTheBoundary(string boundary)
    {
        Assert.True(TransformationBoundaryPolicy.NamesUamItself(boundary));
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("RobloxPlayerBeta.exe")]
    [InlineData("my-uam-notes.exe")]
    [InlineData("")]
    public void AnotherApplicationMayBeTheBoundary(string boundary)
    {
        Assert.False(TransformationBoundaryPolicy.NamesUamItself(boundary));
    }
}
