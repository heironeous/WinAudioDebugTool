using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>A paired speaker + microphone belonging to the same physical headset or USB dongle (matched by <c>DEVPKEY_Device_ContainerId</c>).</summary>
public sealed record HeadsetPair(DeviceInfo Output, DeviceInfo Input);

/// <summary>Pairs output and input endpoints by <c>DEVPKEY_Device_ContainerId</c> while ignoring the built-in PC container.</summary>
public static class HeadsetPairing
{
    /// <summary>The container Windows assigns to every built-in PC audio endpoint (speakers, headphone jack, internal mic).</summary>
    public static readonly Guid ComputerContainerId = new("00000000-0000-0000-ffff-ffffffffffff");

    /// <summary>Returns the paired active microphone + speaker for <paramref name="selected"/>, or null if it has no active counterpart in the same physical container.</summary>
    public static HeadsetPair? FindPairFor(DeviceInfo? selected, IEnumerable<DeviceInfo> allDevices)
    {
        if (selected is null || selected.State != DeviceConnectionState.Active) return null;
        if (selected.ContainerId is not { } cid || cid == Guid.Empty || cid == ComputerContainerId) return null;

        var oppositeDirection = selected.Direction == AudioDirection.Output
            ? AudioDirection.Input
            : AudioDirection.Output;

        var counterpart = allDevices
            .Where(d => d.Direction == oppositeDirection
                && d.State == DeviceConnectionState.Active
                && d.ContainerId == cid)
            .OrderByDescending(d => d.IsDefaultCommunicationsDevice)
            .ThenByDescending(d => d.IsDefaultDevice)
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        if (counterpart is null) return null;

        return selected.Direction == AudioDirection.Output
            ? new HeadsetPair(selected, counterpart)
            : new HeadsetPair(counterpart, selected);
    }
}
