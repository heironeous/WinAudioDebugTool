using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>One of the Settings tab's hardware controls: a volume (or boost) node's level as a dB slider, or an AGC /
/// mute / loudness node as a switch. Like the session rows, a user change raises <see cref="EditedByUser"/> and holds
/// off re-read values for a moment, so a read taken before the change reached the driver doesn't snap it back.</summary>
public sealed class HardwareControlViewModel : INotifyPropertyChanged
{
    internal static readonly TimeSpan UserEditHold = TimeSpan.FromSeconds(1.5);

    private HardwareControl _control;
    private readonly Func<DateTime> _clock;
    private DateTime _heldUntil;

    public HardwareControlViewModel(HardwareControl control, Func<DateTime>? clock = null)
    {
        _control = control;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public event EventHandler? EditedByUser;

    public string GlobalId => _control.GlobalId;
    public TopologyControlKind Kind => _control.Kind;
    public string Name => _control.Name;

    public bool IsLevel => Kind == TopologyControlKind.Volume;
    public bool IsSwitch => !IsLevel;

    public double MinDb => _control.MinDb;
    public double MaxDb => _control.MaxDb;
    public double StepDb => _control.StepDb > 0 ? _control.StepDb : 0.5;
    public double LargeStepDb => Math.Max(3.0, StepDb);
    /// <summary>True for coarse discrete-step sliders such as Realtek Mic Boost (0 / +10 / +20 / +30 dB).</summary>
    public bool HasCoarseStep => _control.StepDb >= 1.0;

    /// <summary>The node's level in dB (all channels), snapped to the driver's step.</summary>
    public double LevelDb
    {
        get => _control.LevelDb;
        set
        {
            float snapped = Snap(value);
            if (snapped == _control.LevelDb) return;
            _control = _control with { LevelDb = snapped };
            _heldUntil = _clock() + UserEditHold;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LevelText));
            EditedByUser?.Invoke(this, EventArgs.Empty);
        }
    }

    public string LevelText => TopologyFormat.Db(_control.LevelDb);

    public string RangeText => $"{TopologyFormat.Db(_control.MinDb)} to {TopologyFormat.Db(_control.MaxDb)}";

    /// <summary>Mute: muted; AGC and loudness: on.</summary>
    public bool IsOn
    {
        get => _control.Enabled;
        set
        {
            if (value == _control.Enabled) return;
            _control = _control with { Enabled = value };
            _heldUntil = _clock() + UserEditHold;
            OnPropertyChanged();
            EditedByUser?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SwitchLabel => Kind switch
    {
        TopologyControlKind.Mute => Name.Contains("mute", StringComparison.OrdinalIgnoreCase) ? Name : $"{Name}: mute",
        TopologyControlKind.AutoGainControl => $"{Name}: automatic gain control (AGC)",
        TopologyControlKind.Loudness => $"{Name}: loudness",
        _ => Name,
    };

    /// <summary>The control with the values shown now (what gets applied).</summary>
    public HardwareControl Current => _control;

    /// <summary>Set while MainViewModel applies a change; edits meanwhile are applied afterwards, latest value only.</summary>
    internal bool IsApplying { get; set; }
    internal bool HasPendingEdit { get; set; }

    /// <summary>Takes a freshly read value, unless the user changed this control a moment ago.</summary>
    public void Update(HardwareControl fresh)
    {
        if (_clock() < _heldUntil || IsApplying) return;
        bool levelChanged = fresh.LevelDb != _control.LevelDb, onChanged = fresh.Enabled != _control.Enabled;
        _control = fresh;
        if (levelChanged)
        {
            OnPropertyChanged(nameof(LevelDb));
            OnPropertyChanged(nameof(LevelText));
        }
        if (onChanged) OnPropertyChanged(nameof(IsOn));
    }

    private float Snap(double value)
    {
        value = Math.Clamp(value, _control.MinDb, _control.MaxDb);
        double step = _control.StepDb > 0 ? _control.StepDb : 0.5;
        return (float)Math.Clamp(_control.MinDb + Math.Round((value - _control.MinDb) / step) * step, _control.MinDb, _control.MaxDb);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
