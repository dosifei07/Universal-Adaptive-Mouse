using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Views.Pages;

public partial class InputView : UserControl
{
    // The counters move on the hook thread and a study session can start or end
    // on another page, so the page re-reads the transformation state while it
    // is open instead of asking the user to reload.
    private readonly DispatcherTimer _stateTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(750)
    };

    private InputViewModel? _scrollingViewModel;

    public InputView()
    {
        InitializeComponent();
        _stateTimer.Tick += (_, _) => ViewModel?.RefreshTransformationState();

        // The running-app list is a small scroll area inside the page scroll.
        // When the list cannot move further in the wheel direction, pass the
        // wheel to the page so it never traps the wheel.
        RunningAppsScroll.AddHandler(
            PointerWheelChangedEvent,
            OnRunningAppsPointerWheel,
            RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // A mode card can ask the page to scroll to the transformation card.
        // The scroll lives in the view, so the card raises an event.
        if (_scrollingViewModel is { } previous)
        {
            previous.TransformationControlsRequested -= OnTransformationControlsRequested;
        }

        _scrollingViewModel = ViewModel;

        if (_scrollingViewModel is not null)
        {
            _scrollingViewModel.TransformationControlsRequested +=
                OnTransformationControlsRequested;
        }

        // Show the current refusal immediately, not after the first tick.
        ViewModel?.RefreshTransformationState();
        _stateTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(
        VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _stateTimer.Stop();

        if (_scrollingViewModel is { } viewModel)
        {
            viewModel.TransformationControlsRequested -= OnTransformationControlsRequested;
            _scrollingViewModel = null;
        }
    }

    private void OnTransformationControlsRequested(object? sender, EventArgs e)
    {
        TransformationCard.BringIntoView();
    }

    private void OnRunningAppsPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.Y;

        if (delta == 0)
        {
            return;
        }

        var maxInside = Math.Max(
            0,
            RunningAppsScroll.Extent.Height - RunningAppsScroll.Viewport.Height);
        var canScrollInside = delta > 0
            ? RunningAppsScroll.Offset.Y > 0.5
            : RunningAppsScroll.Offset.Y < maxInside - 0.5;

        if (canScrollInside)
        {
            return;
        }

        var maxPage = Math.Max(
            0,
            PageScroll.Extent.Height - PageScroll.Viewport.Height);
        var target = Math.Clamp(PageScroll.Offset.Y - delta * 48, 0, maxPage);
        PageScroll.Offset = PageScroll.Offset.WithY(target);
        e.Handled = true;
    }

    private InputViewModel? ViewModel => DataContext as InputViewModel;
}
