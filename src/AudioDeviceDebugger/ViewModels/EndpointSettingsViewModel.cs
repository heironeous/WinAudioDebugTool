using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>Which setting the user changed in the Settings tab.</summary>
public enum EndpointSetting
{
    Format,
    ExclusiveAllowed,
    ExclusivePriority,
    Enhancements,
}

/// <summary>
/// The Settings tab's endpoint section: shared-mode format, exclusive mode and audio enhancements of the selected
/// device. Setting a property from the UI raises <see cref="EditedByUser"/> (MainViewModel applies it and reloads);
/// <see cref="Update"/> refreshes the values without raising it.
/// </summary>
public sealed class EndpointSettingsViewModel : INotifyPropertyChanged
{
    private EndpointSettings _settings;
    private bool _isUpdating;

    public EndpointSettingsViewModel(EndpointSettings settings, bool isOutput)
    {
        _settings = settings;
        IsOutput = isOutput;
        Update(settings);
    }

    /// <summary>Raised when the user changes a setting; the view model already shows the new value.</summary>
    public event EventHandler<EndpointSetting>? EditedByUser;

    public string DeviceId => _settings.DeviceId;
    public bool IsOutput { get; }

    public IReadOnlyList<EndpointFormat> Formats => _settings.Formats;

    /// <summary>The device's current format as it is stored (what <see cref="SelectedFormat"/> goes back to on an error).</summary>
    public EndpointFormat? CurrentFormat => _settings.Format;

    private EndpointFormat? _selectedFormat;

    public EndpointFormat? SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            // The ComboBox writes null while its items are replaced; that is no choice.
            if (value is null || Equals(_selectedFormat, value)) return;
            _selectedFormat = value;
            OnPropertyChanged();
            if (!_isUpdating) EditedByUser?.Invoke(this, EndpointSetting.Format);
        }
    }

    public bool CanChangeFormat => !IsBusy && Formats.Count > 1;

    public string FormatNote => _settings.Format is null
        ? "Windows has no format stored for this device."
        : Formats.Count <= 1
            ? "The driver offers no other format (in use exclusively by an app, or a fixed-format device such as a Bluetooth headset)."
            : $"Windows mixes all apps' sound at this rate and depth{(IsOutput ? " before the driver plays it" : "")}. Apps' streams on this device restart when it changes.";

    public EndpointFormat? DriverDefaultFormat => _settings.DriverDefaultFormat;

    public string DriverDefaultText => _settings.DriverDefaultFormat is { } f ? $"Driver default: {f.Label}" : "Driver default: unknown";

    /// <summary>"Restore default": only when the driver's default differs from the current format.</summary>
    public bool CanRestoreDefault => !IsBusy && _settings.DriverDefaultFormat is { } d && !d.SameChoiceAs(_settings.Format);

    private bool _exclusiveAllowed;

    public bool ExclusiveAllowed
    {
        get => _exclusiveAllowed;
        set
        {
            if (_exclusiveAllowed == value) return;
            _exclusiveAllowed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanChangeExclusivePriority));
            if (!_isUpdating) EditedByUser?.Invoke(this, EndpointSetting.ExclusiveAllowed);
        }
    }

    private bool _exclusivePriority;

    public bool ExclusivePriority
    {
        get => _exclusivePriority;
        set
        {
            if (_exclusivePriority == value) return;
            _exclusivePriority = value;
            OnPropertyChanged();
            if (!_isUpdating) EditedByUser?.Invoke(this, EndpointSetting.ExclusivePriority);
        }
    }

    /// <summary>Priority only matters while exclusive mode is allowed (Windows greys it out too).</summary>
    public bool CanChangeExclusivePriority => !IsBusy && _exclusiveAllowed;

    private bool _enhancementsEnabled;

    public bool EnhancementsEnabled
    {
        get => _enhancementsEnabled;
        set
        {
            if (_enhancementsEnabled == value) return;
            _enhancementsEnabled = value;
            OnPropertyChanged();
            if (!_isUpdating) EditedByUser?.Invoke(this, EndpointSetting.Enhancements);
        }
    }

    public bool HasEffects => _settings.HasEffects;

    public bool CanChangeEnhancements => !IsBusy && HasEffects;

    public string EnhancementsNote => HasEffects
        ? "The driver's effects (APOs; see the Driver tab). Off is the same as Windows' \"Audio enhancements: Off\"; apps' streams on this device restart."
        : "No effects are registered for this device, so there is nothing to switch off.";

    // ---- Spatial sound (WinRT SpatialAudioDeviceConfiguration, outputs only) -------------------------------------

    public bool HasSpatialAudioSection => IsOutput;

    public SpatialAudioState? SpatialAudio => _settings.SpatialAudio;

    public bool IsSpatialAudioActive => _settings.SpatialAudio?.IsActive == true;

    public string SpatialAudioStatusText => _settings.SpatialAudio switch
    {
        null => "Unavailable",
        { IsSupported: false } => "Not supported",
        var s when s.ActiveDiffersFromDefault => $"{s.ActiveFormatName} (default: {s.DefaultFormatName})",
        var s => s.ActiveFormatName,
    };

    public string SpatialAudioNote => _settings.SpatialAudio switch
    {
        null => "Could not query Windows Spatial Audio configuration for this endpoint.",
        { IsSupported: false } => "This output does not support Windows Spatial Sound.",
        { SupportedFormats.Count: 0 } => "No spatial sound encoders are available for this endpoint. Configure in Windows Sound settings.",
        var s => $"Available: {string.Join(", ", s.SupportedFormats)}. Windows restricts changing spatial sound to Windows Sound settings or the codec's own app.",
    };

    // ---- Per-channel volume balance -------------------------------------------------------------------------------

    /// <summary>Per-channel volume sliders (0–100%) when the endpoint has 2+ channels.</summary>
    public ObservableCollection<ChannelBalanceViewModel> ChannelBalances { get; } = new();

    /// <summary>Raised when the user moves one of <see cref="ChannelBalances"/>.</summary>
    public event EventHandler<ChannelBalanceViewModel>? ChannelBalanceEdited;

    public bool HasChannelBalance => ChannelBalances.Count >= 2;

    private bool _isChannelImbalanced;
    public bool IsChannelImbalanced
    {
        get => _isChannelImbalanced;
        private set
        {
            if (_isChannelImbalanced == value) return;
            _isChannelImbalanced = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCenterBalance));
        }
    }

    public bool CanCenterBalance => IsIdle && _isChannelImbalanced;

    private string? _channelImbalanceText;
    public string? ChannelImbalanceText
    {
        get => _channelImbalanceText;
        private set
        {
            if (_channelImbalanceText == value) return;
            _channelImbalanceText = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Shows per-channel levels (in place when the channel count matches, so a slider being dragged isn't
    /// replaced).</summary>
    public void SetChannelVolumes(IReadOnlyList<float>? levels, IReadOnlyList<SpeakerChannel>? layout = null)
    {
        if (levels is null || levels.Count < 2)
        {
            foreach (var old in ChannelBalances) old.EditedByUser -= OnChannelBalanceEdited;
            ChannelBalances.Clear();
            IsChannelImbalanced = false;
            ChannelImbalanceText = null;
            OnPropertyChanged(nameof(HasChannelBalance));
            return;
        }

        if (ChannelBalances.Count == levels.Count)
        {
            for (int i = 0; i < levels.Count; i++)
            {
                ChannelBalances[i].Name = ChannelBalance.Label(i, levels.Count, layout);
                ChannelBalances[i].ApplyExternal(levels[i] * 100.0);
            }
        }
        else
        {
            foreach (var old in ChannelBalances) old.EditedByUser -= OnChannelBalanceEdited;
            ChannelBalances.Clear();
            for (int i = 0; i < levels.Count; i++)
            {
                var row = new ChannelBalanceViewModel(i, ChannelBalance.Label(i, levels.Count, layout), levels[i] * 100.0);
                row.EditedByUser += OnChannelBalanceEdited;
                ChannelBalances.Add(row);
            }
            OnPropertyChanged(nameof(HasChannelBalance));
        }

        UpdateImbalanceStatus(levels, layout);
    }

    private void UpdateImbalanceStatus(IReadOnlyList<float> levels, IReadOnlyList<SpeakerChannel>? layout)
    {
        IsChannelImbalanced = ChannelBalance.HasImbalance(levels);
        string? desc = ChannelBalance.DescribeImbalance(levels, layout);
        ChannelImbalanceText = desc is null ? null : $"Channels are unbalanced ({desc}). Click Center balance to equalize them.";
    }

    private void OnChannelBalanceEdited(object? sender, EventArgs e)
    {
        if (sender is ChannelBalanceViewModel channel) ChannelBalanceEdited?.Invoke(this, channel);
    }

    // ---- Hardware controls (device topology) ----------------------------------------------------------------------

    /// <summary>The driver's volume / boost levels and AGC / mute / loudness switches; empty until read.</summary>
    public ObservableCollection<HardwareControlViewModel> HardwareControls { get; } = new();

    /// <summary>Raised when the user changes one of <see cref="HardwareControls"/>.</summary>
    public event EventHandler<HardwareControlViewModel>? HardwareControlEdited;

    private string _hardwareNote = "Reading the device topology...";

    public string HardwareNote
    {
        get => _hardwareNote;
        private set
        {
            if (_hardwareNote == value) return;
            _hardwareNote = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Shows the controls read from the device topology (null with <paramref name="error"/> if that failed).
    /// The same controls as before are updated in place, so a slider being dragged isn't replaced.</summary>
    public void SetHardwareControls(IReadOnlyList<HardwareControl>? controls, string? error = null)
    {
        controls ??= [];
        HardwareNote = error is not null ? $"Couldn't read the device topology: {error}"
            : controls.Count == 0 ? "The driver exposes no volume, boost, mute, AGC or loudness controls for this device."
            : IsOutput
                ? "The driver's own controls, as on the Levels tab of the Sound control panel. The volume slider and mute in the list drive one of them."
                : "The driver's own controls, as on the Levels tab of the Sound control panel. Boost and AGC change what every app records; the volume slider and mute in the list drive one of them.";

        if (controls.Select(c => (c.GlobalId, c.Kind)).SequenceEqual(HardwareControls.Select(c => (c.GlobalId, c.Kind))))
        {
            for (int i = 0; i < controls.Count; i++) HardwareControls[i].Update(controls[i]);
            return;
        }

        foreach (var old in HardwareControls) old.EditedByUser -= OnHardwareControlEdited;
        HardwareControls.Clear();
        foreach (var control in controls)
        {
            var row = new HardwareControlViewModel(control);
            row.EditedByUser += OnHardwareControlEdited;
            HardwareControls.Add(row);
        }
    }

    private void OnHardwareControlEdited(object? sender, EventArgs e)
    {
        if (sender is HardwareControlViewModel control) HardwareControlEdited?.Invoke(this, control);
    }

    private bool _isBusy;

    /// <summary>A change is being applied: the controls are disabled until it is done.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (_isBusy == value) return;
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(CanChangeFormat));
            OnPropertyChanged(nameof(CanRestoreDefault));
            OnPropertyChanged(nameof(CanChangeExclusivePriority));
            OnPropertyChanged(nameof(CanChangeEnhancements));
            OnPropertyChanged(nameof(CanCenterBalance));
        }
    }

    public bool IsIdle => !_isBusy;

    /// <summary>Shows freshly read settings of the same device, without raising <see cref="EditedByUser"/>.</summary>
    public void Update(EndpointSettings settings)
    {
        _isUpdating = true;
        try
        {
            _settings = settings;
            OnPropertyChanged(nameof(Formats));
            OnPropertyChanged(nameof(CurrentFormat));
            SelectedFormat = settings.Formats.FirstOrDefault(f => f.SameChoiceAs(settings.Format));
            if (SelectedFormat is null && _selectedFormat is not null)
            {
                _selectedFormat = null;
                OnPropertyChanged(nameof(SelectedFormat));
            }
            ExclusiveAllowed = settings.ExclusiveAllowed;
            ExclusivePriority = settings.ExclusivePriority;
            EnhancementsEnabled = settings.EnhancementsEnabled;
            foreach (var name in new[] { nameof(CanChangeFormat), nameof(FormatNote), nameof(DriverDefaultFormat),
                         nameof(DriverDefaultText), nameof(CanRestoreDefault), nameof(CanChangeExclusivePriority),
                         nameof(HasEffects), nameof(CanChangeEnhancements), nameof(EnhancementsNote),
                         nameof(SpatialAudio), nameof(IsSpatialAudioActive), nameof(SpatialAudioStatusText),
                         nameof(SpatialAudioNote) })
            {
                OnPropertyChanged(name);
            }
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
