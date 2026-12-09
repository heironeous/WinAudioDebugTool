using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>One channel slider in the Settings tab's "Channel balance" section (per-channel scalar 0–100% via
/// <c>IAudioEndpointVolume</c>).</summary>
public sealed class ChannelBalanceViewModel : INotifyPropertyChanged
{
    public ChannelBalanceViewModel(int index, string name, double percent)
    {
        Index = index;
        _name = name;
        _volumePercent = Math.Round(Math.Clamp(percent, 0, 100));
    }

    public int Index { get; }

    private string _name;
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
        }
    }

    private double _volumePercent;
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            value = Math.Round(Math.Clamp(value, 0, 100));
            if (_volumePercent == value) return;
            _volumePercent = value;
            OnPropertyChanged();
            EditedByUser?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? EditedByUser;

    /// <summary>Updates the slider from Windows without raising <see cref="EditedByUser"/>.</summary>
    public void ApplyExternal(double percent)
    {
        percent = Math.Round(Math.Clamp(percent, 0, 100));
        if (_volumePercent == percent) return;
        _volumePercent = percent;
        OnPropertyChanged(nameof(VolumePercent));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
