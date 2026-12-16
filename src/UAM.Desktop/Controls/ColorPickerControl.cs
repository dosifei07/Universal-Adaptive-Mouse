using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace UAM.Desktop.Controls;

/// <summary>
/// A small self-contained HSV picker: a saturation/value square, a hue strip
/// and a preview swatch. It is drawn by hand so the app keeps no extra package
/// dependency, and it speaks the same <c>#RRGGBB</c> hex values as the theme
/// editor's text fields.
/// </summary>
public sealed class ColorPickerControl : UserControl
{
    private const double SquareWidth = 236;
    private const double SquareHeight = 150;
    private const double HueHeight = 18;

    private readonly Canvas _satVal;
    private readonly Border _hueLayer;
    private readonly Border _hueBackdrop;
    private readonly Canvas _hueBar;
    private readonly Ellipse _satValThumb;
    private readonly Ellipse _hueThumb;
    private readonly Border _preview;
    private readonly TextBlock _readout;

    private double _hue;
    private double _saturation;
    private double _value;
    private bool _updating;

    /// <summary>Raised when the user picks a new colour in the control.</summary>
    public event EventHandler? ColorChanged;

    public ColorPickerControl()
    {
        _satVal = new Canvas
        {
            Width = SquareWidth,
            Height = SquareHeight,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Cross)
        };

        _hueLayer = new Border
        {
            Width = SquareWidth,
            Height = SquareHeight,
            IsHitTestVisible = false
        };
        var saturationLayer = new Border
        {
            Width = SquareWidth,
            Height = SquareHeight,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Colors.White, 0),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)
                }
            }
        };
        var valueLayer = new Border
        {
            Width = SquareWidth,
            Height = SquareHeight,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                    new GradientStop(Colors.Black, 1)
                }
            }
        };

        _satValThumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            IsHitTestVisible = false
        };
        _satValThumb.Fill = Brushes.Transparent;

        _satVal.Children.Add(_hueLayer);
        _satVal.Children.Add(saturationLayer);
        _satVal.Children.Add(valueLayer);
        _satVal.Children.Add(_satValThumb);
        _satVal.PointerPressed += OnSatValPressed;
        _satVal.PointerMoved += OnSatValMoved;
        _satVal.Focusable = true;
        _satVal.KeyDown += OnSatValKeyDown;
        AutomationProperties.SetName(_satVal, "Saturation and brightness");
        AutomationProperties.SetHelpText(
            _satVal,
            "Use the arrow keys to change saturation and brightness.");

        _hueBar = new Canvas
        {
            Width = SquareWidth,
            Height = HueHeight,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        _hueBackdrop = new Border
        {
            Width = SquareWidth,
            Height = HueHeight,
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(255, 0, 0), 0),
                    new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6),
                    new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6),
                    new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6),
                    new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6),
                    new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6),
                    new GradientStop(Color.FromRgb(255, 0, 0), 1)
                }
            }
        };
        _hueThumb = new Ellipse
        {
            Width = 16,
            Height = HueHeight + 4,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        _hueBar.Children.Add(_hueBackdrop);
        _hueBar.Children.Add(_hueThumb);
        _hueBar.PointerPressed += OnHuePressed;
        _hueBar.PointerMoved += OnHueMoved;
        _hueBar.Focusable = true;
        _hueBar.KeyDown += OnHueKeyDown;
        AutomationProperties.SetName(_hueBar, "Hue strip");
        AutomationProperties.SetHelpText(
            _hueBar,
            "Use the left and right arrow keys to change hue.");

        _preview = new Border
        {
            Width = 44,
            Height = 24,
            CornerRadius = new CornerRadius(5),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1)
        };
        _readout = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("monospace"),
            FontSize = 12
        };
        AutomationProperties.SetName(_readout, "Current colour hex value");
        AutomationProperties.SetLiveSetting(_readout, AutomationLiveSetting.Polite);

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children =
            {
                _preview,
                _readout
            }
        };
        Grid.SetColumn(_readout, 1);

        var hint = new TextBlock
        {
            Text = "Drag inside the square for saturation and brightness, " +
                "drag the strip for hue, or focus either area and use the arrow keys.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Opacity = 0.75
        };

        Content = new StackPanel
        {
            Spacing = 8,
            Width = SquareWidth,
            Children =
            {
                _satVal,
                _hueBar,
                footer,
                hint
            }
        };

        SetColor(Colors.Gray, notify: false);
    }

    private void OnSatValKeyDown(object? sender, KeyEventArgs e)
    {
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.05 : 0.01;
        var handled = true;

        switch (e.Key)
        {
            case Key.Left:
                _saturation = Math.Clamp(_saturation - step, 0, 1);
                break;
            case Key.Right:
                _saturation = Math.Clamp(_saturation + step, 0, 1);
                break;
            case Key.Down:
                _value = Math.Clamp(_value - step, 0, 1);
                break;
            case Key.Up:
                _value = Math.Clamp(_value + step, 0, 1);
                break;
            case Key.Home:
                _saturation = 0;
                break;
            case Key.End:
                _saturation = 1;
                break;
            default:
                handled = false;
                break;
        }

        if (!handled)
        {
            return;
        }

        e.Handled = true;
        UpdateVisuals();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnHueKeyDown(object? sender, KeyEventArgs e)
    {
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 15 : 3;
        var handled = true;

        switch (e.Key)
        {
            case Key.Left:
                _hue = (_hue - step + 360) % 360;
                break;
            case Key.Right:
                _hue = (_hue + step) % 360;
                break;
            case Key.Home:
                _hue = 0;
                break;
            case Key.End:
                _hue = 359;
                break;
            default:
                handled = false;
                break;
        }

        if (!handled)
        {
            return;
        }

        e.Handled = true;
        UpdateVisuals();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The currently selected colour (opaque RGB).</summary>
    public Color Color => HsvToColor(_hue, _saturation, _value);

    /// <summary>The current colour as an uppercase <c>#RRGGBB</c> string.</summary>
    public string Hex => ToHex(Color);

    /// <summary>
    /// Moves the picker to <paramref name="color"/> without raising
    /// <see cref="ColorChanged"/>; used to mirror the hex text box.
    /// </summary>
    public void SetColor(Color color, bool notify = true)
    {
        var hsv = ColorToHsv(color);

        // A grey has no meaningful hue, so keep the strip where the user left
        // it instead of snapping back to red.
        if (hsv.S > 0.0001)
        {
            _hue = hsv.H;
        }

        _saturation = hsv.S;
        _value = hsv.V;
        UpdateVisuals();

        if (notify)
        {
            ColorChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSatValPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_satVal).Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(_satVal);
            PickSatVal(e.GetPosition(_satVal));
        }
    }

    private void OnSatValMoved(object? sender, PointerEventArgs e)
    {
        if (e.GetCurrentPoint(_satVal).Properties.IsLeftButtonPressed)
        {
            PickSatVal(e.GetPosition(_satVal));
        }
    }

    private void PickSatVal(Point point)
    {
        _saturation = Math.Clamp(point.X / SquareWidth, 0, 1);
        _value = Math.Clamp(1 - point.Y / SquareHeight, 0, 1);
        UpdateVisuals();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnHuePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_hueBar).Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(_hueBar);
            PickHue(e.GetPosition(_hueBar));
        }
    }

    private void OnHueMoved(object? sender, PointerEventArgs e)
    {
        if (e.GetCurrentPoint(_hueBar).Properties.IsLeftButtonPressed)
        {
            PickHue(e.GetPosition(_hueBar));
        }
    }

    private void PickHue(Point point)
    {
        _hue = Math.Clamp(point.X / SquareWidth, 0, 1) * 360;
        UpdateVisuals();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateVisuals()
    {
        if (_updating)
        {
            return;
        }

        _updating = true;
        try
        {
            var hueColor = HsvToColor(_hue, 1, 1);
            _hueLayer.Background = new SolidColorBrush(hueColor);

            Canvas.SetLeft(_satValThumb, _saturation * SquareWidth - _satValThumb.Width / 2);
            Canvas.SetTop(_satValThumb, (1 - _value) * SquareHeight - _satValThumb.Height / 2);
            _satValThumb.Fill = new SolidColorBrush(Color);

            Canvas.SetLeft(_hueThumb, _hue / 360 * SquareWidth - _hueThumb.Width / 2);
            Canvas.SetTop(_hueThumb, -2);

            _preview.Background = new SolidColorBrush(Color);
            _readout.Text = Hex;
        }
        finally
        {
            _updating = false;
        }
    }

    internal static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static (double H, double S, double V) ColorToHsv(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double hue;

        if (delta <= 0.000001)
        {
            hue = 0;
        }
        else if (max == r)
        {
            hue = 60 * (((g - b) / delta) % 6);
        }
        else if (max == g)
        {
            hue = 60 * (((b - r) / delta) + 2);
        }
        else
        {
            hue = 60 * (((r - g) / delta) + 4);
        }

        if (hue < 0)
        {
            hue += 360;
        }

        return (hue, max <= 0 ? 0 : delta / max, max);
    }

    internal static Color HsvToColor(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);

        double c = value * saturation;
        double h = hue / 60.0;
        double x = c * (1 - Math.Abs((h % 2) - 1));
        double r1 = 0, g1 = 0, b1 = 0;

        if (h < 1) { r1 = c; g1 = x; }
        else if (h < 2) { r1 = x; g1 = c; }
        else if (h < 3) { g1 = c; b1 = x; }
        else if (h < 4) { g1 = x; b1 = c; }
        else if (h < 5) { r1 = x; b1 = c; }
        else { r1 = c; b1 = x; }

        double m = value - c;
        return Color.FromRgb(
            (byte)Math.Round((r1 + m) * 255),
            (byte)Math.Round((g1 + m) * 255),
            (byte)Math.Round((b1 + m) * 255));
    }
}
