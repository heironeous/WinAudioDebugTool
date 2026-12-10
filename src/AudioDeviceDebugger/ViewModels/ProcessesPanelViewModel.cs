using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>ViewModel for the Processes side panel: per-device or cross-device audio sessions and summary text.</summary>
public sealed class ProcessesPanelViewModel : INotifyPropertyChanged
{
    private bool _showAllDevices;
    private bool _showSessions;
    private string _summary = "";

    public ObservableCollection<SessionRowViewModel> Sessions { get; } = new();

    public bool ShowAllDevices
    {
        get => _showAllDevices;
        set
        {
            if (SetField(ref _showAllDevices, value))
            {
                OnPropertyChanged(nameof(SecondaryHeader));
            }
        }
    }

    public bool ShowSessions
    {
        get => _showSessions;
        set => SetField(ref _showSessions, value);
    }

    public string Summary
    {
        get => _summary;
        set => SetField(ref _summary, value);
    }

    public string SecondaryHeader => _showAllDevices ? "DEVICE" : "PROCESS · PID";

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
