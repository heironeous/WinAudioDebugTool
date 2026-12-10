using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class HeadsetPairingTests
{
    private static DeviceInfo MakeDevice(
        string id,
        string name,
        AudioDirection direction,
        Guid? containerId,
        DeviceConnectionState state = DeviceConnectionState.Active,
        bool isDefault = false,
        bool isComms = false) => new()
    {
        Id = id,
        FriendlyName = name,
        Direction = direction,
        State = state,
        ContainerId = containerId,
        IsDefaultDevice = isDefault,
        IsDefaultCommunicationsDevice = isComms,
    };

    [Fact]
    public void Pairs_ActiveOutputAndInput_SharingPhysicalContainerId()
    {
        var headsetContainer = Guid.NewGuid();
        var speaker = MakeDevice("out-1", "Jabra Evolve3 75", AudioDirection.Output, headsetContainer);
        var mic = MakeDevice("in-1", "Jabra Evolve3 75 Mic", AudioDirection.Input, headsetContainer);
        var builtInMic = MakeDevice("in-pc", "Internal Mic", AudioDirection.Input, HeadsetPairing.ComputerContainerId);

        var all = new[] { speaker, mic, builtInMic };

        var fromOutput = HeadsetPairing.FindPairFor(speaker, all);
        var fromInput = HeadsetPairing.FindPairFor(mic, all);

        Assert.NotNull(fromOutput);
        Assert.Equal("out-1", fromOutput!.Output.Id);
        Assert.Equal("in-1", fromOutput.Input.Id);
        Assert.Equal(fromOutput, fromInput);
    }

    [Fact]
    public void NeverPairs_BuiltInComputerContainer()
    {
        var speaker = MakeDevice("out-pc", "Speakers", AudioDirection.Output, HeadsetPairing.ComputerContainerId);
        var mic = MakeDevice("in-pc", "Mic Array", AudioDirection.Input, HeadsetPairing.ComputerContainerId);

        Assert.Null(HeadsetPairing.FindPairFor(speaker, [speaker, mic]));
        Assert.Null(HeadsetPairing.FindPairFor(mic, [speaker, mic]));
    }

    [Fact]
    public void IgnoresInactiveCounterparts_AndPrefersCommsDefault()
    {
        var container = Guid.NewGuid();
        var speaker = MakeDevice("out-1", "Headset", AudioDirection.Output, container);
        var disabledMic = MakeDevice("in-off", "Headset Mic Old", AudioDirection.Input, container, DeviceConnectionState.Disabled);
        var secondaryMic = MakeDevice("in-2", "Headset Mic Aux", AudioDirection.Input, container);
        var commsMic = MakeDevice("in-1", "Headset Mic Comms", AudioDirection.Input, container, isComms: true);

        var pair = HeadsetPairing.FindPairFor(speaker, [speaker, disabledMic, secondaryMic, commsMic]);
        Assert.NotNull(pair);
        Assert.Equal("in-1", pair!.Input.Id);

        Assert.Null(HeadsetPairing.FindPairFor(speaker, [speaker, disabledMic]));
    }
}
