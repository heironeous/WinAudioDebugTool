using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>ViewModel for the Capture / Recordings side panel: A/B takes, duration, record-only, and playback target.</summary>
public sealed class RecordingsPanelViewModel : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<int> DurationOptions = [3, 5, 10, 0];

    private int _recordingDurationSeconds = 5;
    private bool _recordOnly;
    private string? _playbackOutputDeviceId;
    private bool _showRecordings;
    private string _summary = "";
    private string _description = "";

    public ObservableCollection<TakeRowViewModel> Takes { get; } = new();

    public int RecordingDurationSeconds
    {
        get => _recordingDurationSeconds;
        set
        {
            if (SetField(ref _recordingDurationSeconds, value))
            {
                OnPropertyChanged(nameof(RecordingDurationLabel));
            }
        }
    }

    public TimeSpan RecordingDurationSpan =>
        _recordingDurationSeconds <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(_recordingDurationSeconds);

    public string RecordingDurationLabel => FormatDuration(_recordingDurationSeconds);

    public static string FormatDuration(int seconds) => seconds <= 0 ? "Manual stop" : $"{seconds} s";

    public bool RecordOnly
    {
        get => _recordOnly;
        set => SetField(ref _recordOnly, value);
    }

    public string? PlaybackOutputDeviceId
    {
        get => _playbackOutputDeviceId;
        set => SetField(ref _playbackOutputDeviceId, value);
    }

    public bool ShowRecordings
    {
        get => _showRecordings;
        set => SetField(ref _showRecordings, value);
    }

    public string Summary
    {
        get => _summary;
        set => SetField(ref _summary, value);
    }

    public string Description
    {
        get => _description;
        set => SetField(ref _description, value);
    }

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
