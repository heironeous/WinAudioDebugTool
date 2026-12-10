using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>
/// ViewModel for the floating always-on-top mini meter window. Mirrors every active <see cref="DeviceRowViewModel"/>
/// from the main device list (outputs first, then inputs, defaults prioritized) so live dB bars and mute controls
/// stay synchronized automatically.
/// </summary>
public sealed class MiniMeterViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ObservableCollection<DeviceRowViewModel> _source;
    private readonly HashSet<DeviceRowViewModel> _watchedRows = new();
    private bool _isAlwaysOnTop = true;
    private bool _disposed;

    public MiniMeterViewModel(ObservableCollection<DeviceRowViewModel> sourceDevices)
    {
        _source = sourceDevices;
        _source.CollectionChanged += OnSourceCollectionChanged;
        SyncRowSubscriptions();
        Refresh();
    }

    public ObservableCollection<DeviceRowViewModel> ActiveDevices { get; } = new();

    public bool IsAlwaysOnTop
    {
        get => _isAlwaysOnTop;
        set
        {
            if (_isAlwaysOnTop == value) return;
            _isAlwaysOnTop = value;
            OnPropertyChanged(nameof(IsAlwaysOnTop));
            OnPropertyChanged(nameof(PinToolTip));
        }
    }

    public string PinToolTip => _isAlwaysOnTop
        ? "Pinned on top of other windows (click to unpin)"
        : "Not pinned on top (click to keep always on top)";

    public bool HasActiveDevices => ActiveDevices.Count > 0;

    public string SummaryText
    {
        get
        {
            int outputs = ActiveDevices.Count(d => d.IsOutput);
            int inputs = ActiveDevices.Count - outputs;
            if (ActiveDevices.Count == 0) return "No active audio devices";
            return $"{outputs} output{(outputs == 1 ? "" : "s")} · {inputs} input{(inputs == 1 ? "" : "s")}";
        }
    }

    public void Refresh()
    {
        var ordered = _source
            .Where(r => r.IsActive)
            .OrderByDescending(r => r.IsOutput)
            .ThenByDescending(r => r.Device.IsDefaultDevice || r.Device.IsDefaultCommunicationsDevice)
            .ThenBy(r => r.Device.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var desiredSet = ordered.ToHashSet();
        for (int i = ActiveDevices.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(ActiveDevices[i]))
            {
                ActiveDevices.RemoveAt(i);
            }
        }

        for (int i = 0; i < ordered.Count; i++)
        {
            var row = ordered[i];
            int existing = ActiveDevices.IndexOf(row);
            if (existing < 0)
            {
                ActiveDevices.Insert(i, row);
            }
            else if (existing != i)
            {
                ActiveDevices.Move(existing, i);
            }
        }

        OnPropertyChanged(nameof(HasActiveDevices));
        OnPropertyChanged(nameof(SummaryText));
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;
        SyncRowSubscriptions();
        Refresh();
    }

    private void SyncRowSubscriptions()
    {
        var current = _source.ToHashSet();
        foreach (var old in _watchedRows.Where(r => !current.Contains(r)).ToList())
        {
            old.PropertyChanged -= OnRowPropertyChanged;
            _watchedRows.Remove(old);
        }
        foreach (var row in current)
        {
            if (_watchedRows.Add(row))
            {
                row.PropertyChanged += OnRowPropertyChanged;
            }
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is nameof(DeviceRowViewModel.IsActive) or nameof(DeviceRowViewModel.Device))
        {
            Refresh();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.CollectionChanged -= OnSourceCollectionChanged;
        foreach (var row in _watchedRows)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
        }
        _watchedRows.Clear();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
