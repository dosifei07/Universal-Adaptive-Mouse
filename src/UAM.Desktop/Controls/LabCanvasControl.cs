using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Controls;

/// <summary>
/// The first-party Lab canvas. The OS cursor is hidden and all pointer movement
/// is treated as relative deltas with timestamps; <see cref="LabPointerSurface"/>
/// applies the frozen gains and clamps the drawn cursor to the canvas. The
/// control never reads the target position to choose a gain.
/// </summary>
/// <remarks>
/// Hosted on top of the Lab canvas in <c>IntegrationsView</c>: the target is
/// drawn by the view, the own cursor and its trajectory by this control. A
/// click records the own cursor's position, not the OS pointer's, and hands the
/// timestamped trajectory since the previous click to the view model.
/// </remarks>
public sealed class LabCanvasControl : Control
{
    private readonly Stopwatch _clock = new();
    private LabPointerSurface? _surface;
    private LabViewModel? _lab;
    private Point? _lastPosition;
    private int _trajectoryCheckpoint;
    private LabGainSet _gains = LabGainSet.Neutral();
    private double _window = MotionGainTransform.DefaultWindowMilliseconds;

    public LabCanvasControl()
    {
        Cursor = new Cursor(StandardCursorType.None);
        ClipToBounds = true;
        _clock.Start();
    }

    /// <summary>The running Lab session this canvas feeds.</summary>
    public LabViewModel? Lab
    {
        get => _lab;
        set
        {
            if (ReferenceEquals(_lab, value))
            {
                return;
            }

            if (_lab is not null)
            {
                _lab.PropertyChanged -= OnLabPropertyChanged;
            }

            _lab = value;

            if (_lab is not null)
            {
                _lab.PropertyChanged += OnLabPropertyChanged;
                SyncGains();
            }

            ResetSurface();
        }
    }

    /// <summary>The session surface, created from the arranged canvas size.</summary>
    public LabPointerSurface? Surface => _surface;

    /// <summary>Drops the surface so the next layout starts a fresh session.</summary>
    public void ResetSurface()
    {
        _surface = null;
        _lastPosition = null;
        _trajectoryCheckpoint = 0;

        InvalidateVisual();
        InvalidateArrange();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);

        var width = Math.Max(size.Width, 1);
        var height = Math.Max(size.Height, 1);

        // The mapping is session state, not layout state. Keep the surface
        // created at the session's locked size so a page resize cannot move
        // the targets or the cursor in the middle of a block.
        if (_surface is null)
        {
            var mapping = _lab?.CanvasMapping ??
                          LabCanvasMapping.ForCanvas(width, height);

            _surface = new LabPointerSurface(
                mapping,
                new MotionGainTransform(
                    _gains,
                    windowMilliseconds: _window),
                (mapping.Canvas.Left + mapping.Canvas.Right) / 2,
                (mapping.Canvas.Top + mapping.Canvas.Bottom) / 2);

            _lastPosition = null;
            _trajectoryCheckpoint = 0;
        }

        return size;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_surface is null)
        {
            return;
        }

        var position = e.GetPosition(this);

        if (_lastPosition is { } last)
        {
            _surface.ApplyDelta(
                position.X - last.X,
                position.Y - last.Y,
                _clock.Elapsed.TotalMilliseconds);

            InvalidateVisual();
        }

        _lastPosition = position;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _lastPosition = null;
        base.OnPointerExited(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (_surface is null || _lab is null || !_lab.HasCurrentTarget)
        {
            return;
        }

        var trajectory = _surface.Trajectory
            .Skip(_trajectoryCheckpoint)
            .ToList();

        _trajectoryCheckpoint = _surface.Trajectory.Count;

        _lab.RecordClick(
            _surface.Cursor.X,
            _surface.Cursor.Y,
            trajectory);

        e.Handled = true;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        context.DrawRectangle(
            Brushes.Transparent,
            null,
            new Rect(Bounds.Size));

        if (_surface is null)
        {
            return;
        }

        context.DrawEllipse(
            Brushes.White,
            new Pen(Brushes.Black, 1),
            new Point(_surface.Cursor.X, _surface.Cursor.Y),
            4,
            4);
    }

    private void OnLabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not LabViewModel lab)
        {
            return;
        }

        if (e.PropertyName == nameof(LabViewModel.SessionId))
        {
            ResetSurface();
        }
        else if (e.PropertyName is
                 nameof(LabViewModel.CurrentAppliedGains) or
                 nameof(LabViewModel.CurrentGainWindowMilliseconds))
        {
            SyncGains();
        }
    }

    private void SyncGains()
    {
        _gains = _lab?.CurrentAppliedGains ?? LabGainSet.Neutral();
        _window = _lab?.CurrentGainWindowMilliseconds ??
                  MotionGainTransform.DefaultWindowMilliseconds;

        _surface?.UpdateTransform(
            new MotionGainTransform(
                _gains,
                windowMilliseconds: _window));
    }
}
