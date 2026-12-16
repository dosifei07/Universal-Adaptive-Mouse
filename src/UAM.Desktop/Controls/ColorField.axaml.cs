using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace UAM.Desktop.Controls;

/// <summary>
/// A hex colour entry with a live swatch. The theme editor binds each token to
/// one of these, so a typo is visible before the palette is saved. Clicking the
/// swatch opens an HSV picker that stays in sync with the hex text.
/// </summary>
public partial class ColorField : UserControl
{
    public static readonly StyledProperty<string> ValueProperty =
        AvaloniaProperty.Register<ColorField, string>(
            nameof(Value),
            defaultValue: string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<ColorField, string>(
            nameof(Label),
            defaultValue: string.Empty);

    private readonly ColorPickerControl _picker = new();
    private Flyout? _flyout;
    private bool _syncing;
    private bool _pickerSyncing;

    public ColorField()
    {
        InitializeComponent();
        UpdateValue();
        UpdateLabel();
    }

    public string Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>Raised when the user or the editor changes the hex value.</summary>
    public event EventHandler? ValueChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ValueProperty)
        {
            UpdateValue();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (change.Property == LabelProperty)
        {
            UpdateLabel();
        }
    }

    private void UpdateLabel()
    {
        LabelText.Text = Label;
        AutomationProperties.SetName(ValueBox, Label);
        AutomationProperties.SetName(
            SwatchButton,
            string.IsNullOrWhiteSpace(Label)
                ? "Open the colour picker"
                : $"Open the colour picker for {Label}");
    }

    private void UpdateValue()
    {
        _syncing = true;

        if (ValueBox.Text != Value)
        {
            ValueBox.Text = Value;
        }

        if (Color.TryParse(Value, out var color))
        {
            Swatch.Background = new SolidColorBrush(color);

            if (!_pickerSyncing)
            {
                _picker.SetColor(color, notify: false);
            }
        }
        else
        {
            Swatch.Background = null;
        }

        _syncing = false;
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        Value = ValueBox.Text ?? string.Empty;
    }

    private void OnSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (Color.TryParse(Value, out var color))
        {
            _picker.SetColor(color, notify: false);
        }

        if (_flyout is null)
        {
            _picker.ColorChanged += OnPickerColorChanged;
            _flyout = new Flyout
            {
                Content = _picker,
                Placement = PlacementMode.BottomEdgeAlignedRight
            };
        }

        if (_flyout.IsOpen)
        {
            _flyout.Hide();
        }
        else
        {
            _flyout.ShowAt(SwatchButton);
        }
    }

    private void OnPickerColorChanged(object? sender, EventArgs e)
    {
        _pickerSyncing = true;
        try
        {
            // Writing Value updates the hex box and fires ValueChanged, which
            // is what the theme editor listens to for its live preview.
            Value = _picker.Hex;
        }
        finally
        {
            _pickerSyncing = false;
        }
    }
}
