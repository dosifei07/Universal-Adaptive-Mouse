using UAM.Input.Linux;

namespace UAM.Input.Tests;

public sealed class LinuxInputTests
{
    private static readonly LinuxInputEvent RelX = new(2, 0, 3);
    private static readonly LinuxInputEvent RelY = new(2, 1, -4);
    private static readonly LinuxInputEvent SynReport = new(0, 0, 0);
    private static readonly LinuxInputEvent LeftButton =
        new(1, LinuxBtnLeft, 1);

    private const ushort LinuxBtnLeft = 0x110;

    [Fact]
    public void BatcherCombinesBothAxesIntoOneMovement()
    {
        var batcher = new EvdevFrameBatcher();

        Assert.Null(batcher.Append(RelX));
        Assert.Null(batcher.Append(RelY));

        var frame = batcher.Append(SynReport);

        Assert.NotNull(frame);
        Assert.Equal(3, frame!.DeltaX);
        Assert.Equal(-4, frame.DeltaY);
        Assert.True(frame.HasMovement);
        Assert.Empty(frame.PassThrough);
    }

    [Fact]
    public void BatcherPassesButtonsThrough()
    {
        var batcher = new EvdevFrameBatcher();

        batcher.Append(LeftButton);
        var frame = batcher.Append(SynReport);

        Assert.NotNull(frame);
        Assert.False(frame!.HasMovement);
        Assert.Single(frame.PassThrough);
        Assert.Equal(1, frame.PassThrough[0].Value);
    }

    [Fact]
    public void BatcherStartsFreshAfterAFrame()
    {
        var batcher = new EvdevFrameBatcher();

        batcher.Append(RelX);
        batcher.Append(SynReport);

        var frame = batcher.Append(SynReport);

        Assert.NotNull(frame);
        Assert.Equal(0, frame!.DeltaX);
        Assert.False(frame.HasMovement);
    }

    [Fact]
    public void DroppedEventsDiscardTheAccumulatedMovement()
    {
        var batcher = new EvdevFrameBatcher();

        batcher.Append(RelX);
        Assert.Null(batcher.Append(new LinuxInputEvent(0, 3, 0)));

        var frame = batcher.Append(SynReport);

        Assert.NotNull(frame);
        Assert.False(frame!.HasMovement);
    }

    [Theory]
    [InlineData("sober")]
    [InlineData("Sober")]
    [InlineData("org.vinegarhq.Sober")]
    [InlineData("/usr/bin/sober")]
    public void BoundaryMatchesAProcessOrAppName(string expected)
    {
        var application = new ForegroundApplication
        {
            AppId = "sober",
            ProcessName = "sober",
            ProcessId = 1234
        };

        Assert.True(application.Matches(expected));
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("notepad")]
    public void BoundaryMatchesAnImageNameWithoutItsSuffix(string expected)
    {
        var application = new ForegroundApplication
        {
            ProcessName = "notepad.exe",
            ProcessId = 1234
        };

        Assert.True(application.Matches(expected));
    }

    [Fact]
    public void BoundaryMatchesAProcessId()
    {
        var application = new ForegroundApplication
        {
            AppId = "sober",
            ProcessId = 4242
        };

        Assert.True(application.Matches("4242"));
    }

    [Fact]
    public void AnotherApplicationDoesNotMatch()
    {
        var application = new ForegroundApplication
        {
            AppId = "firefox",
            ProcessName = "firefox",
            ProcessId = 10
        };

        Assert.False(application.Matches("sober"));
        Assert.False(application.Matches(string.Empty));
    }

    [Fact]
    public void GlobalProbeReportsThatItIsUnavailable()
    {
        using var probe = new GlobalForegroundWindowProbe("No compositor query.");

        Assert.False(probe.IsAvailable);
        Assert.Null(probe.Current());
        Assert.Equal(GlobalForegroundWindowProbe.GlobalModeText, probe.Description);
    }

    [Fact]
    public void AdapterReportsTheHostHonestly()
    {
        var status = new LinuxInputTransformationAdapter().Status;

        Assert.False(string.IsNullOrWhiteSpace(status.Detail));

        if (OperatingSystem.IsLinux())
        {
            Assert.Equal("linux", status.Platform);
        }
        else
        {
            Assert.False(status.IsAvailable);
        }
    }
}
