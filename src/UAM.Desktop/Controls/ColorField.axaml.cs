using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;

namespace UAM.Desktop.Controls;

/// <summary>
/// A hex colour entry with a live swatch. The theme editor binds each token to
/// one of these, so a typo is visible before the palette is saved.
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

    private bool _syncing;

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
    }

    private void UpdateValue()
    {
        _syncing = true;

        if (ValueBox.Text != Value)
        {
            ValueBox.Text = Value;
        }

        Swatch.Background = Color.TryParse(Value, out var color)
            ? new SolidColorBrush(color)
            : null;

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
}
