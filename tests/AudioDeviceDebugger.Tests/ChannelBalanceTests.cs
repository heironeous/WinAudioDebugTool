using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public class ChannelBalanceTests
{
    [Fact]
    public void Imbalance_requires_at_least_two_channels_differing_by_threshold()
    {
        Assert.False(ChannelBalance.HasImbalance(null));
        Assert.False(ChannelBalance.HasImbalance([0.5f]));
        Assert.False(ChannelBalance.HasImbalance([0.80f, 0.81f]));
        Assert.True(ChannelBalance.HasImbalance([1.0f, 0.25f]));
        Assert.True(ChannelBalance.HasImbalance([0.5f, 0.5f, 0.45f, 0.5f]));
    }

    [Fact]
    public void Labels_prefer_speaker_layout_then_LR_for_stereo_then_channel_numbers()
    {
        var layout = new[] { new SpeakerChannel(0, "FL", "Front Left", false), new SpeakerChannel(1, "FR", "Front Right", false) };
        Assert.Equal("FL", ChannelBalance.Label(0, 2, layout));
        Assert.Equal("FR", ChannelBalance.Label(1, 2, layout));
        Assert.Equal("L", ChannelBalance.Label(0, 2));
        Assert.Equal("R", ChannelBalance.Label(1, 2));
        Assert.Equal("Ch 3", ChannelBalance.Label(2, 4));
    }

    [Fact]
    public void DescribeImbalance_formats_each_channel_and_returns_null_when_balanced()
    {
        Assert.Null(ChannelBalance.DescribeImbalance([0.5f, 0.5f]));
        Assert.Equal("L 100%, R 20%", ChannelBalance.DescribeImbalance([1.0f, 0.2f]));
    }

    [Fact]
    public void BalancedTarget_picks_the_loudest_channel()
    {
        Assert.Equal(0.8f, ChannelBalance.BalancedTarget([0.2f, 0.8f]), precision: 3);
        Assert.Equal(0f, ChannelBalance.BalancedTarget([]));
    }

    [Fact]
    public void ChannelBalanceViewModel_raises_event_only_on_user_edits()
    {
        var vm = new ChannelBalanceViewModel(0, "FL", 50);
        int edits = 0;
        vm.EditedByUser += (_, _) => edits++;

        vm.ApplyExternal(75);
        Assert.Equal(75, vm.VolumePercent);
        Assert.Equal(0, edits);

        vm.VolumePercent = 40.4;
        Assert.Equal(40, vm.VolumePercent);
        Assert.Equal(1, edits);
    }

    [Fact]
    public void DeviceRowViewModel_exposes_channel_imbalance_from_volume_state()
    {
        var row = new DeviceRowViewModel(new DeviceInfo
        {
            Id = "dev-1",
            FriendlyName = "Speakers",
            Direction = AudioDirection.Output,
            State = DeviceConnectionState.Active,
        });

        row.ApplyVolumeState(new EndpointVolumeState(0.8f, false, [0.8f, 0.8f]));
        Assert.False(row.IsChannelImbalanced);
        Assert.Null(row.ChannelImbalanceText);

        row.ApplyVolumeState(new EndpointVolumeState(0.8f, false, [0.8f, 0.2f]));
        Assert.True(row.IsChannelImbalanced);
        Assert.Equal("L 80%, R 20%", row.ChannelImbalanceText);
    }
}
