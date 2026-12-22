using System.Collections.ObjectModel;
using UAM.Desktop.Shared.Mvvm;
using UAM.Desktop.Shared.Navigation;

namespace UAM.Desktop.ViewModels;

/// <summary>One labelled choice in the crosshair shape picker.</summary>
public sealed record CrosshairShapeOption(CrosshairShape Value, string Label);

/// <summary>One saved crosshair in the preset picker.</summary>
public sealed record CrosshairPresetItem(string Id, string Name);

/// <summary>One labelled choice in the overlay mode picker.</summary>
public sealed record CrosshairOverlayModeOption(CrosshairOverlayMode Value, string Label);

/// <summary>One monitor in the overlay monitor picker.</summary>
public sealed record CrosshairMonitorOption(int? Index, string Label, bool IsPrimary);

/// <summary>
/// The dedicated crosshair page. Changes are clamped, saved beside the local
/// database and shared with the UAM Lab 2D flick grid. The crosshair is drawn
/// inside UAM, can be exported as a PNG, and can also be shown in an optional
/// click-through overlay window on Windows and X11 Linux. The overlay is off
/// until the user asks for it, changes no input and does not alter the OS
/// pointer or capture the screen.
/// </summary>
public sealed class CrosshairViewModel : PageViewModelBase
{
    private readonly CrosshairPreferences _preferences;
    private readonly ICrosshairImageWriter? _imageWriter;
    private readonly ICrosshairOverlay? _overlay;
    private bool _syncing;
    private bool _isOverlayVisible;
    private string? _overlayStatusMessage;
    private string? _overlayErrorMessage;
    private CrosshairPresetItem? _selectedPreset;
    private string _newPresetName = string.Empty;
    private string? _presetStatusMessage;
    private string? _exportStatusMessage;
    private string? _exportErrorMessage;
    private CrosshairShapeOption _selectedShapeOption;
    private string _colorHex;
    private string _outlineColorHex;
    private decimal? _length;
    private decimal? _gap;
    private decimal? _thickness;
    private decimal? _dotSize;
    private decimal? _outlineThickness;
    private decimal? _opacity;
    private decimal? _offsetX;
    private decimal? _offsetY;
    private CrosshairOverlayModeOption _selectedOverlayModeOption;
    private CrosshairMonitorOption? _selectedOverlayMonitor;

    public CrosshairViewModel(
        CrosshairPreferences? preferences = null,
        ICrosshairImageWriter? imageWriter = null,
        ICrosshairOverlay? overlay = null)
        : base(PageKey.Crosshair)
    {
        _preferences = preferences ?? CrosshairPreferences.CreateInMemory();
        _imageWriter = imageWriter;
        _overlay = overlay;

        if (_overlay is not null)
        {
            _overlay.VisibilityChanged += OnOverlayVisibilityChanged;
        }

        ShapeOptions =
        [
            new(CrosshairShape.Cross, "Cross"),
            new(CrosshairShape.Dot, "Dot"),
            new(CrosshairShape.Circle, "Circle"),
            new(CrosshairShape.CrossWithDot, "Cross + dot")
        ];

        _selectedShapeOption = ShapeOptions[0];
        _colorHex = CrosshairSettings.DefaultColor;
        _outlineColorHex = CrosshairSettings.DefaultOutlineColor;
        _length = ToDecimal(CrosshairSettings.Default.Length);
        _gap = ToDecimal(CrosshairSettings.Default.Gap);
        _thickness = ToDecimal(CrosshairSettings.Default.Thickness);
        _dotSize = ToDecimal(CrosshairSettings.Default.DotSize);
        _outlineThickness = ToDecimal(CrosshairSettings.Default.OutlineThickness);
        _opacity = ToDecimal(CrosshairSettings.Default.Opacity);
        _offsetX = 0;
        _offsetY = 0;

        OverlayModeOptions =
        [
            new(CrosshairOverlayMode.Center, "Centre of monitor"),
            new(CrosshairOverlayMode.FollowCursor, "Follow cursor")
        ];
        _selectedOverlayModeOption = OverlayModeOptions[0];
        OverlayMonitors.Add(new CrosshairMonitorOption(
            null,
            "Primary monitor",
            true));
        _selectedOverlayMonitor = OverlayMonitors[0];

        ResetCommand = new RelayCommand(Reset);
        SavePresetCommand = new RelayCommand(SavePreset, () => !IsBusy);
        DeletePresetCommand = new RelayCommand(
            DeleteSelectedPreset,
            () => SelectedPreset is not null);
        UpdatePresetCommand = new RelayCommand(
            UpdateSelectedPreset,
            () => SelectedPreset is not null);
        ToggleOverlayCommand = new RelayCommand(ToggleOverlay);
        ApplySettings(_preferences.Current);
    }

    public IReadOnlyList<CrosshairShapeOption> ShapeOptions { get; }

    public IReadOnlyList<CrosshairOverlayModeOption> OverlayModeOptions { get; }

    /// <summary>The monitors the overlay can cover, refreshed when the page opens.</summary>
    public ObservableCollection<CrosshairMonitorOption> OverlayMonitors { get; } = [];

    public ObservableCollection<CrosshairPresetItem> Presets { get; } = [];

    /// <summary>Centred on the chosen monitor, or following the pointer there.</summary>
    public CrosshairOverlayModeOption SelectedOverlayModeOption
    {
        get => _selectedOverlayModeOption;
        set
        {
            if (value is null ||
                !SetProperty(ref _selectedOverlayModeOption, value))
            {
                return;
            }

            CommitOverlayPlacement();
        }
    }

    /// <summary>The monitor the overlay covers.</summary>
    public CrosshairMonitorOption? SelectedOverlayMonitor
    {
        get => _selectedOverlayMonitor;
        set
        {
            if (value is null ||
                !SetProperty(ref _selectedOverlayMonitor, value))
            {
                return;
            }

            CommitOverlayPlacement();
        }
    }

    /// <summary>The placement used the next time the overlay is shown.</summary>
    public CrosshairOverlayPlacement OverlayPlacement => new()
    {
        Mode = _selectedOverlayModeOption.Value,
        MonitorIndex = _selectedOverlayMonitor?.Index
    };

    public string OverlayPlacementText
    {
        get
        {
            var monitor = _selectedOverlayMonitor?.Label ?? "Primary monitor";

            return _selectedOverlayModeOption.Value == CrosshairOverlayMode.FollowCursor
                ? $"Overlay placement: {monitor}, crosshair follows the pointer while it is on that monitor."
                : $"Overlay placement: {monitor}, crosshair at the centre.";
        }
    }

    public RelayCommand ResetCommand { get; }

    public RelayCommand SavePresetCommand { get; }

    public RelayCommand DeletePresetCommand { get; }

    public RelayCommand UpdatePresetCommand { get; }

    public RelayCommand ToggleOverlayCommand { get; }

    /// <summary>True when this host can show the click-through overlay.</summary>
    public bool CanShowOverlay => _overlay is { IsSupported: true };

    /// <summary>Why the overlay is unavailable, or a short help line.</summary>
    public string OverlaySupportMessage => _overlay switch
    {
        null => "The crosshair overlay is not configured in this build.",
        { IsSupported: true } =>
            "The overlay covers the chosen monitor, stays on top and lets clicks through.",
        _ => _overlay.UnsupportedReason ??
             "The crosshair overlay is not available on this host."
    };

    public bool IsOverlayVisible => _isOverlayVisible;

    public string OverlayButtonText => _isOverlayVisible
        ? "Stop overlay"
        : "Show overlay";

    public string OverlayStatusMessage
    {
        get => _overlayStatusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _overlayStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasOverlayStatusMessage));
            }
        }
    }

    public bool HasOverlayStatusMessage =>
        !string.IsNullOrWhiteSpace(_overlayStatusMessage);

    public string OverlayErrorMessage
    {
        get => _overlayErrorMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _overlayErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasOverlayErrorMessage));
            }
        }
    }

    public bool HasOverlayErrorMessage =>
        !string.IsNullOrWhiteSpace(_overlayErrorMessage);

    /// <summary>The selected saved preset, or null when none is selected.</summary>
    public CrosshairPresetItem? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (!SetProperty(ref _selectedPreset, value))
            {
                return;
            }

            DeletePresetCommand.RaiseCanExecuteChanged();
            UpdatePresetCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(SuggestedExportFileName));

            if (_syncing || value is null)
            {
                return;
            }

            if (_preferences.SelectPreset(value.Id))
            {
                PresetStatusMessage = $"Applied preset '{value.Name}'.";
                ApplySettings(_preferences.Current);
            }
        }
    }

    /// <summary>The name typed for a new preset.</summary>
    public string NewPresetName
    {
        get => _newPresetName;
        set => SetProperty(ref _newPresetName, value ?? string.Empty);
    }

    public string PresetStatusMessage
    {
        get => _presetStatusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _presetStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasPresetStatusMessage));
            }
        }
    }

    public bool HasPresetStatusMessage =>
        !string.IsNullOrWhiteSpace(_presetStatusMessage);

    /// <summary>Suggested PNG name: the active preset name, or "crosshair".</summary>
    public string SuggestedExportFileName =>
        SanitizeFileName(_selectedPreset?.Name) + ".png";

    public bool CanExportPng => _imageWriter is not null;

    public string ExportStatusMessage
    {
        get => _exportStatusMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _exportStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasExportStatusMessage));
            }
        }
    }

    public bool HasExportStatusMessage =>
        !string.IsNullOrWhiteSpace(_exportStatusMessage);

    public string ExportErrorMessage
    {
        get => _exportErrorMessage ?? string.Empty;
        private set
        {
            if (SetProperty(ref _exportErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasExportErrorMessage));
            }
        }
    }

    public bool HasExportErrorMessage =>
        !string.IsNullOrWhiteSpace(_exportErrorMessage);

    /// <summary>
    /// Writes the current crosshair as a transparent PNG to the chosen path.
    /// The view chooses the path; the view model reports success or failure.
    /// </summary>
    public bool ExportPng(string destinationPath)
    {
        ExportStatusMessage = string.Empty;
        ExportErrorMessage = string.Empty;

        if (_imageWriter is null)
        {
            ExportErrorMessage = "PNG export is not configured in this build.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            ExportErrorMessage = "Choose a file name for the PNG.";
            return false;
        }

        try
        {
            _imageWriter.WritePng(Crosshair, destinationPath.Trim());
            ExportStatusMessage = $"Exported the crosshair to {destinationPath.Trim()}.";
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
                InvalidOperationException or ArgumentException or NotSupportedException)
        {
            ExportErrorMessage = "Could not export the crosshair: " + exception.Message;
            return false;
        }
    }

    /// <summary>Shows why an export the view performed could not complete.</summary>
    public void ReportExportFailure(string message)
    {
        ExportStatusMessage = string.Empty;
        ExportErrorMessage = message;
    }

    /// <summary>
    /// Uses the preset name as a file name: keeps letters, digits, spaces,
    /// '-', '_' and '.', replaces other characters with '-', and falls back
    /// to "crosshair" when nothing usable remains.
    /// </summary>
    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "crosshair";
        }

        var builder = new System.Text.StringBuilder();

        foreach (var character in name.Trim())
        {
            if (char.IsLetterOrDigit(character) ||
                character is ' ' or '-' or '_' or '.')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append('-');
            }
        }

        var cleaned = builder
            .ToString()
            .Trim(' ', '.', '-', '_')
            .Trim();

        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80].Trim();
        }

        return cleaned.Length == 0 ? "crosshair" : cleaned;
    }

    /// <summary>The effective crosshair the preview and Lab grid draw now.</summary>
    public CrosshairSettings Crosshair { get; private set; } =
        CrosshairSettings.Default;

    public CrosshairShapeOption SelectedShapeOption
    {
        get => _selectedShapeOption;
        set
        {
            if (value is null || SetProperty(ref _selectedShapeOption, value))
            {
                Commit();
            }
        }
    }

    public string ColorHex
    {
        get => _colorHex;
        set
        {
            if (SetProperty(ref _colorHex, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasColorError));
                Commit();
            }
        }
    }

    public string OutlineColorHex
    {
        get => _outlineColorHex;
        set
        {
            if (SetProperty(ref _outlineColorHex, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasColorError));
                Commit();
            }
        }
    }

    public bool HasColorError =>
        !CrosshairSettings.IsValidHexColor(_colorHex) ||
        !CrosshairSettings.IsValidHexColor(_outlineColorHex);

    public string ColorErrorText =>
        "Enter a six-digit hex colour, for example #00FF00.";

    public decimal? Length
    {
        get => _length;
        set
        {
            if (SetProperty(ref _length, value))
            {
                Commit();
            }
        }
    }

    public decimal? Gap
    {
        get => _gap;
        set
        {
            if (SetProperty(ref _gap, value))
            {
                Commit();
            }
        }
    }

    public decimal? Thickness
    {
        get => _thickness;
        set
        {
            if (SetProperty(ref _thickness, value))
            {
                Commit();
            }
        }
    }

    public decimal? DotSize
    {
        get => _dotSize;
        set
        {
            if (SetProperty(ref _dotSize, value))
            {
                Commit();
            }
        }
    }

    public decimal? OutlineThickness
    {
        get => _outlineThickness;
        set
        {
            if (SetProperty(ref _outlineThickness, value))
            {
                Commit();
            }
        }
    }

    public decimal? Opacity
    {
        get => _opacity;
        set
        {
            if (SetProperty(ref _opacity, value))
            {
                Commit();
            }
        }
    }

    public decimal? OffsetX
    {
        get => _offsetX;
        set
        {
            if (SetProperty(ref _offsetX, value))
            {
                Commit();
            }
        }
    }

    public decimal? OffsetY
    {
        get => _offsetY;
        set
        {
            if (SetProperty(ref _offsetY, value))
            {
                Commit();
            }
        }
    }

    public override async Task OnActivatedAsync(
        CancellationToken cancellationToken = default)
    {
        await LoadLatestAsync(
            _ => Task.FromResult(_preferences.Current),
            ApplySettings,
            cancellationToken);

        RefreshOverlayMonitors();
    }

    /// <summary>
    /// Re-reads the monitor list from the overlay host and applies the saved
    /// placement. A saved monitor that is gone falls back to the primary
    /// monitor; if the overlay is open it is moved there at once.
    /// </summary>
    public void RefreshOverlayMonitors()
    {
        var reported = _overlay is { IsSupported: true }
            ? _overlay.Monitors
            : [];

        var options = reported.Count > 0
            ? reported
                .Select(x => new CrosshairMonitorOption(
                    x.Index,
                    x.Label,
                    x.IsPrimary))
                .ToList()
            : [new CrosshairMonitorOption(null, "Primary monitor", true)];

        var stored = _preferences.OverlayPlacement.Normalize();

        _syncing = true;
        try
        {
            if (!OverlayMonitors.SequenceEqual(options))
            {
                OverlayMonitors.Clear();

                foreach (var option in options)
                {
                    OverlayMonitors.Add(option);
                }
            }

            _selectedOverlayModeOption =
                OverlayModeOptions.FirstOrDefault(x => x.Value == stored.Mode) ??
                OverlayModeOptions[0];

            // A saved index that no longer exists falls back to the primary
            // monitor rather than an arbitrary screen.
            _selectedOverlayMonitor =
                stored.MonitorIndex is { } index
                    ? OverlayMonitors.FirstOrDefault(x => x.Index == index)
                    : null;
            _selectedOverlayMonitor ??=
                OverlayMonitors.FirstOrDefault(x => x.IsPrimary) ??
                OverlayMonitors[0];
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(SelectedOverlayModeOption));
        OnPropertyChanged(nameof(SelectedOverlayMonitor));
        OnPropertyChanged(nameof(OverlayPlacement));
        OnPropertyChanged(nameof(OverlayPlacementText));
        UpdateOverlayIfVisible();
    }

    private void CommitOverlayPlacement()
    {
        if (_syncing)
        {
            return;
        }

        _preferences.SaveOverlayPlacement(OverlayPlacement);
        OnPropertyChanged(nameof(OverlayPlacement));
        OnPropertyChanged(nameof(OverlayPlacementText));
        UpdateOverlayIfVisible();
    }

    /// <summary>
    /// Shows or stops the click-through crosshair overlay. A failure is shown
    /// on the page and never leaves a normal window covering the screen.
    /// </summary>
    public void ToggleOverlay()
    {
        if (_overlay is null)
        {
            OverlayStatusMessage = string.Empty;
            OverlayErrorMessage = "The crosshair overlay is not configured in this build.";
            return;
        }

        if (_isOverlayVisible)
        {
            _overlay.Hide();
            SetOverlayVisible(false);
            OverlayErrorMessage = string.Empty;
            OverlayStatusMessage = "Crosshair overlay stopped.";
            return;
        }

        var placement = OverlayPlacement;

        if (_overlay.TryShow(Crosshair, placement, out var error))
        {
            SetOverlayVisible(true);
            OverlayErrorMessage = string.Empty;

            var monitor = _selectedOverlayMonitor?.Label ?? "Primary monitor";
            var mode = placement.Mode == CrosshairOverlayMode.FollowCursor
                ? " It follows the pointer while the pointer is on that monitor."
                : string.Empty;
            var note = string.IsNullOrWhiteSpace(_overlay.PlacementNote)
                ? string.Empty
                : " " + _overlay.PlacementNote;

            OverlayStatusMessage =
                $"Crosshair overlay is on over {monitor}.{mode} It ignores the " +
                $"mouse and keyboard.{note}";
            return;
        }

        SetOverlayVisible(false);
        OverlayStatusMessage = string.Empty;
        OverlayErrorMessage = string.IsNullOrWhiteSpace(error)
            ? "The crosshair overlay could not start."
            : error!;
    }

    private void OnOverlayVisibilityChanged(object? sender, EventArgs e)
    {
        if (_overlay is null)
        {
            return;
        }

        var visible = _overlay.IsVisible;

        if (_isOverlayVisible == visible)
        {
            return;
        }

        SetOverlayVisible(visible);

        if (visible)
        {
            return;
        }

        var error = _overlay.LastError;

        if (!string.IsNullOrWhiteSpace(error))
        {
            OverlayStatusMessage = string.Empty;
            OverlayErrorMessage = error;
        }
        else
        {
            OverlayErrorMessage = string.Empty;
            OverlayStatusMessage = "Crosshair overlay stopped.";
        }
    }

    private void SetOverlayVisible(bool visible)
    {
        if (_isOverlayVisible == visible)
        {
            return;
        }

        _isOverlayVisible = visible;
        OnPropertyChanged(nameof(IsOverlayVisible));
        OnPropertyChanged(nameof(OverlayButtonText));
    }

    private void UpdateOverlayIfVisible()
    {
        if (_isOverlayVisible)
        {
            _overlay?.Update(Crosshair, OverlayPlacement);
        }
    }

    private void Reset()
    {
        _preferences.Save(CrosshairSettings.Default);
        PresetStatusMessage = string.Empty;
        ApplySettings(_preferences.Current);
    }

    private void SavePreset()
    {
        var preset = _preferences.CreatePreset(
            _newPresetName,
            _preferences.Current);

        NewPresetName = string.Empty;
        PresetStatusMessage = $"Saved preset '{preset.Name}'.";
        ApplySettings(_preferences.Current);
    }

    private void DeleteSelectedPreset()
    {
        if (SelectedPreset is not { } selected)
        {
            return;
        }

        if (_preferences.DeletePreset(selected.Id))
        {
            PresetStatusMessage = $"Deleted preset '{selected.Name}'.";
            ApplySettings(_preferences.Current);
        }
    }

    private void UpdateSelectedPreset()
    {
        if (SelectedPreset is not { } selected)
        {
            return;
        }

        if (_preferences.UpdatePreset(selected.Id, _preferences.Current))
        {
            PresetStatusMessage = $"Updated preset '{selected.Name}'.";
            ApplySettings(_preferences.Current);
        }
    }

    private void Commit()
    {
        if (_syncing)
        {
            return;
        }

        var previous = _preferences.Current;

        var settings = new CrosshairSettings
        {
            Shape = _selectedShapeOption?.Value ?? CrosshairShape.Cross,
            Color = CrosshairSettings.IsValidHexColor(_colorHex)
                ? _colorHex
                : previous.Color,
            OutlineColor = CrosshairSettings.IsValidHexColor(_outlineColorHex)
                ? _outlineColorHex
                : previous.OutlineColor,
            Length = FromDecimal(_length, previous.Length),
            Gap = FromDecimal(_gap, previous.Gap),
            Thickness = FromDecimal(_thickness, previous.Thickness),
            DotSize = FromDecimal(_dotSize, previous.DotSize),
            OutlineThickness = FromDecimal(
                _outlineThickness, previous.OutlineThickness),
            Opacity = FromDecimal(_opacity, previous.Opacity),
            OffsetX = FromDecimal(_offsetX, previous.OffsetX),
            OffsetY = FromDecimal(_offsetY, previous.OffsetY)
        }.Normalize();

        if (settings != _preferences.Current)
        {
            _preferences.Save(settings);
            Crosshair = _preferences.Current;
            OnPropertyChanged(nameof(Crosshair));
            UpdateOverlayIfVisible();
        }
    }

    private void ApplySettings(CrosshairSettings settings)
    {
        var normalized = settings.Normalize();

        _syncing = true;
        try
        {
            _selectedShapeOption =
                ShapeOptions.FirstOrDefault(x => x.Value == normalized.Shape) ??
                ShapeOptions[0];
            _colorHex = normalized.Color;
            _outlineColorHex = normalized.OutlineColor;
            _length = ToDecimal(normalized.Length);
            _gap = ToDecimal(normalized.Gap);
            _thickness = ToDecimal(normalized.Thickness);
            _dotSize = ToDecimal(normalized.DotSize);
            _outlineThickness = ToDecimal(normalized.OutlineThickness);
            _opacity = ToDecimal(normalized.Opacity);
            _offsetX = ToDecimal(normalized.OffsetX);
            _offsetY = ToDecimal(normalized.OffsetY);
            Crosshair = normalized;

            var expected = _preferences.Presets
                .Select(x => new CrosshairPresetItem(x.Id, x.Name))
                .ToList();

            if (!Presets.SequenceEqual(expected))
            {
                Presets.Clear();

                foreach (var preset in expected)
                {
                    Presets.Add(preset);
                }
            }

            _selectedPreset = Presets.FirstOrDefault(x =>
                x.Id == _preferences.ActivePresetId);
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(Crosshair));
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(SuggestedExportFileName));
        DeletePresetCommand.RaiseCanExecuteChanged();
        UpdatePresetCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedShapeOption));
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(OutlineColorHex));
        OnPropertyChanged(nameof(HasColorError));
        OnPropertyChanged(nameof(Length));
        OnPropertyChanged(nameof(Gap));
        OnPropertyChanged(nameof(Thickness));
        OnPropertyChanged(nameof(DotSize));
        OnPropertyChanged(nameof(OutlineThickness));
        OnPropertyChanged(nameof(Opacity));
        OnPropertyChanged(nameof(OffsetX));
        OnPropertyChanged(nameof(OffsetY));
        UpdateOverlayIfVisible();
    }

    protected override void OnBusyChanged()
    {
        SavePresetCommand.RaiseCanExecuteChanged();
    }

    private static decimal? ToDecimal(double value) =>
        double.IsFinite(value) ? (decimal)value : null;

    private static double FromDecimal(decimal? value, double fallback) =>
        value is { } number ? (double)number : fallback;
}
