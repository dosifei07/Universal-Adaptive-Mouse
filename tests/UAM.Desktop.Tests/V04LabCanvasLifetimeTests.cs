using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Controls;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// A Lab canvas is replaced on every navigation. Only a canvas that is in the
/// visual tree may listen to the long-lived Lab view model, so attaching and
/// detaching repeatedly must leave exactly one subscription and a detached
/// canvas must not observe a running session. Re-attaching mid-session joins
/// it without turning the reattachment itself into a confinement failure.
/// </summary>
public sealed class V04LabCanvasLifetimeTests
{
    private const string ConfinedDetail = "X11 pointer capture and recentre.";

    [AvaloniaFact]
    public void AttachAndDetachRepeatedlyLeavesExactlyOneSubscription()
    {
        var lab = RunningLab();
        var canvas = new LabCanvasControl { Lab = lab };

        for (var index = 0; index < 8; index++)
        {
            Attach(canvas);
            Detach(canvas);
        }

        Attach(canvas);

        Assert.Same(lab, canvas.Lab);
        Assert.Equal(1, SubscriberCount(lab, canvas));

        lab.StartSession();

        Assert.True(lab.IsRunning);
        Assert.Equal(1, SubscriberCount(lab, canvas));
    }

    [AvaloniaFact]
    public void ADetachedCanvasTakesNoPartInARunningSession()
    {
        var lab = RunningLab();
        var detached = new LabCanvasControl { Lab = lab };

        Attach(detached);
        Detach(detached);

        Assert.Null(detached.Lab);
        Assert.Equal(0, SubscriberCount(lab, detached));

        var attached = new LabCanvasControl { Lab = lab };
        Attach(attached);

        lab.StartSession();

        Assert.True(lab.IsRunning);
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.Equal(0, SubscriberCount(lab, detached));
        Assert.Equal(1, SubscriberCount(lab, attached));

        Detach(attached);
        Detach(detached);
    }

    [AvaloniaFact]
    public void ReattachingMidSessionJoinsItWithoutTagging()
    {
        var lab = RunningLab();
        var canvas = new LabCanvasControl { Lab = lab };

        Attach(canvas);
        Detach(canvas);

        lab.StartSession();

        Assert.True(lab.IsRunning);

        // Reattach during the block without assigning the Lab again.
        Attach(canvas);

        Assert.Same(lab, canvas.Lab);
        Assert.Equal(1, SubscriberCount(lab, canvas));
        Assert.False(lab.HasPointerConfinementWarning);
        Assert.False(lab.IsPointerConfinementActive);

        Detach(canvas);
    }

    [AvaloniaFact]
    public void DetachingWhileConfinementIsActiveStillTagsTheBlock()
    {
        var lab = RunningLab();
        var canvas = new LabCanvasControl { Lab = lab };

        lab.StartSession();
        Attach(canvas);

        var state = (LabPointerConfinementState)typeof(LabCanvasControl)
            .GetField("_confinement", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(canvas)!;

        state.Started(ConfinedDetail);

        Assert.Null(canvas.Surface);

        Detach(canvas);

        Assert.True(lab.HasPointerConfinementWarning);
        Assert.Contains(
            "left the visual tree",
            lab.PointerConfinementWarning,
            StringComparison.OrdinalIgnoreCase);
    }

    private static LabViewModel RunningLab() => new(
        new UnusedLabService(),
        new StubAccelerationProbe(PointerAccelerationState.Disabled));

    private static void Attach(LabCanvasControl canvas) => Invoke(
        canvas,
        "OnAttachedToVisualTree");

    private static void Detach(LabCanvasControl canvas) => Invoke(
        canvas,
        "OnDetachedFromVisualTree");

    private static void Invoke(LabCanvasControl canvas, string name)
    {
        var method = typeof(LabCanvasControl).GetMethod(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var args = (VisualTreeAttachmentEventArgs)
            RuntimeHelpers.GetUninitializedObject(
                typeof(VisualTreeAttachmentEventArgs));

        method.Invoke(canvas, [args]);
    }

    private static int SubscriberCount(LabViewModel lab, LabCanvasControl canvas)
    {
        var field = typeof(ObservableObject).GetField(
            "PropertyChanged",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        var handler = (PropertyChangedEventHandler?)field.GetValue(lab);

        return handler?.GetInvocationList()
            .Count(x => ReferenceEquals(x.Target, canvas)) ?? 0;
    }

    private sealed class StubAccelerationProbe(PointerAccelerationState state)
        : IPointerAccelerationProbe
    {
        public PointerAccelerationState Read() => state;
    }

    private sealed class UnusedLabService : ILabSessionService
    {
        public Task<LabSessionResult> CompleteAsync(
            LabSessionCapture capture,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
