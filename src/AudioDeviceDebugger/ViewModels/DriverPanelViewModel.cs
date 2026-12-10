using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.ViewModels;

/// <summary>ViewModel for the Driver side panel: hardware/driver/USB/APO/latency/topology inventory for the selected endpoint.</summary>
public sealed class DriverPanelViewModel : INotifyPropertyChanged
{
    private DeviceInventory? _inventory;

    public DeviceInventory? Inventory
    {
        get => _inventory;
        set
        {
            if (SetField(ref _inventory, value))
            {
                OnPropertyChanged(nameof(HasInventory));
                OnPropertyChanged(nameof(EndpointName));
            }
        }
    }

    public bool HasInventory => _inventory is not null;

    public string EndpointName => _inventory?.EndpointName ?? "Select a device.";

    public string? FormatForCopy() => _inventory?.ToText();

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
