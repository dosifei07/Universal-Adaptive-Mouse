using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;

namespace UAM.Desktop.Controls;

/// <summary>
/// A small decorative icon drawn from the <c>Icon.*</c> geometry resources in
/// <c>Theming/Icons.axaml</c>. Icons are supplementary: every navigation entry
/// and action keeps its text label, and the control never takes focus or
/// pointer input and stays raw in the accessibility tree.
/// </summary>
public sealed class AppIcon : Control
{
    /// <summary>Geometry resource key suffix, for example "Dashboard".</summary>
    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<AppIcon, string?>(nameof(IconKey));

    /// <summary>Edge length of the icon in device-independent pixels.</summary>
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<AppIcon, double>(nameof(Size), 18d);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<AppIcon, IBrush?>(nameof(Foreground));

    private const double ViewBoxSize = 256d;

    static AppIcon()
    {
        AffectsMeasure<AppIcon>(SizeProperty);
        AffectsRender<AppIcon>(IconKeyProperty, SizeProperty, ForegroundProperty);
        FocusableProperty.OverrideDefaultValue<AppIcon>(false);
        IsHitTestVisibleProperty.OverrideDefaultValue<AppIcon>(false);
    }

    public AppIcon()
    {
        // Decorative: screen readers skip it; the surrounding control owns the
        // accessible name.
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The geometry currently resolved for <see cref="IconKey"/>.</summary>
    public Geometry? Geometry { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = double.IsNaN(Size) || Size <= 0 ? 18d : Size;
        return new Size(size, size);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IconKeyProperty)
        {
            UpdateGeometry();
        }
    }

    private void UpdateGeometry()
    {
        Geometry = null;

        if (string.IsNullOrWhiteSpace(IconKey))
        {
            InvalidateVisual();
            return;
        }

        if (Avalonia.Application.Current is { } application &&
            application.TryFindResource("Icon." + IconKey, out var resource) &&
            resource is Geometry geometry)
        {
            Geometry = geometry;
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Geometry is not { } geometry)
        {
            UpdateGeometry();

            if (Geometry is not { } resolved)
            {
                return;
            }

            geometry = resolved;
        }

        var brush = Foreground;

        if (brush is null &&
            Avalonia.Application.Current is { } application &&
            application.TryFindResource("TextSecondaryBrush", out var resource) &&
            resource is IBrush fallback)
        {
            brush = fallback;
        }

        if (brush is null)
        {
            return;
        }

        var size = double.IsNaN(Size) || Size <= 0 ? 18d : Size;
        var scale = size / ViewBoxSize;

        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new RawAutomationPeer(this);

    private sealed class RawAutomationPeer : ControlAutomationPeer
    {
        public RawAutomationPeer(Control owner)
            : base(owner)
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Image;

        protected override bool IsControlElementCore() => false;

        protected override bool IsContentElementCore() => false;
    }
}
