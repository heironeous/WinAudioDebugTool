using System.Collections.ObjectModel;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public class MiniMeterTests
{
    private static DeviceRowViewModel MakeRow(
        string id,
        string name,
        AudioDirection direction,
        DeviceConnectionState state = DeviceConnectionState.Active,
        bool isDefault = false)
    {
        var info = new DeviceInfo
        {
            Id = id,
            FriendlyName = name,
            Direction = direction,
            State = state,
            IsDefaultDevice = isDefault,
            IsDefaultCommunicationsDevice = false,
            IsDefaultConsoleDevice = isDefault,
            IsDefaultMultimediaDevice = isDefault,
        };
        return new DeviceRowViewModel(info);
    }

    [Fact]
    public void MiniMeterViewModel_shows_only_active_devices_ordered_outputs_then_inputs()
    {
        var source = new ObservableCollection<DeviceRowViewModel>
        {
            MakeRow("in-1", "Mic Z", AudioDirection.Input),
            MakeRow("out-inactive", "Unplugged Headphones", AudioDirection.Output, DeviceConnectionState.Unplugged),
            MakeRow("out-2", "Speakers B", AudioDirection.Output),
            MakeRow("out-def", "Speakers A", AudioDirection.Output, isDefault: true),
            MakeRow("in-def", "Default Mic", AudioDirection.Input, isDefault: true),
            MakeRow("in-dis", "Disabled Mic", AudioDirection.Input, DeviceConnectionState.Disabled),
        };

        using var vm = new MiniMeterViewModel(source);

        Assert.True(vm.HasActiveDevices);
        Assert.Equal("2 outputs · 2 inputs", vm.SummaryText);
        Assert.Equal(
            ["out-def", "out-2", "in-def", "in-1"],
            vm.ActiveDevices.Select(d => d.Device.Id).ToArray());
    }

    [Fact]
    public void MiniMeterViewModel_updates_when_source_collection_changes()
    {
        var source = new ObservableCollection<DeviceRowViewModel>();
        using var vm = new MiniMeterViewModel(source);

        Assert.False(vm.HasActiveDevices);
        Assert.Equal("No active audio devices", vm.SummaryText);

        var speakers = MakeRow("out-1", "Speakers", AudioDirection.Output, isDefault: true);
        source.Add(speakers);

        Assert.True(vm.HasActiveDevices);
        Assert.Single(vm.ActiveDevices);
        Assert.Equal("1 output · 0 inputs", vm.SummaryText);

        source.Remove(speakers);
        Assert.Empty(vm.ActiveDevices);
        Assert.False(vm.HasActiveDevices);
    }

    [Fact]
    public void MiniMeterViewModel_toggles_always_on_top_flag_and_tooltip()
    {
        var source = new ObservableCollection<DeviceRowViewModel>();
        using var vm = new MiniMeterViewModel(source);

        Assert.True(vm.IsAlwaysOnTop);
        Assert.Contains("Pinned", vm.PinToolTip);

        vm.IsAlwaysOnTop = false;
        Assert.False(vm.IsAlwaysOnTop);
        Assert.Contains("Not pinned", vm.PinToolTip);
    }
}
