using System.Diagnostics;
using AudioDeviceDebugger.Interop;

namespace AudioDeviceDebugger.Services;

public enum WindowsSettingTarget
{
    SoundControlPanel,
    SoundSettings,
    MicrophonePrivacy,
    CameraPrivacy,
    BluetoothSettings,
    DeviceManager,
    SelectedDeviceProperties,
}

public sealed record LaunchSpec(string FileName, string Arguments, bool UseShellExecute);

/// <summary>Opens the Windows audio/device tools users frequently jump to while debugging: Sound control panel
/// (<c>mmsys.cpl</c>), Windows Sound settings, Microphone privacy, Bluetooth settings, Device Manager, and the
/// selected device's Device Manager properties dialog.</summary>
public static class WindowsSettingsLauncher
{
    /// <summary>Builds the process launch specification for <paramref name="target"/> (pure, unit-testable).</summary>
    public static LaunchSpec? BuildSpec(WindowsSettingTarget target, bool isInput = false, string? deviceInstanceId = null) => target switch
    {
        WindowsSettingTarget.SoundControlPanel => new LaunchSpec("control.exe", isInput ? "mmsys.cpl,,1" : "mmsys.cpl,,0", UseShellExecute: true),
        WindowsSettingTarget.SoundSettings => new LaunchSpec("ms-settings:sound", "", UseShellExecute: true),
        WindowsSettingTarget.MicrophonePrivacy => new LaunchSpec("ms-settings:privacy-microphone", "", UseShellExecute: true),
        WindowsSettingTarget.CameraPrivacy => new LaunchSpec("ms-settings:privacy-webcam", "", UseShellExecute: true),
        WindowsSettingTarget.BluetoothSettings => new LaunchSpec("ms-settings:bluetooth", "", UseShellExecute: true),
        WindowsSettingTarget.DeviceManager => new LaunchSpec("devmgmt.msc", "", UseShellExecute: true),
        WindowsSettingTarget.SelectedDeviceProperties when !string.IsNullOrWhiteSpace(deviceInstanceId) =>
            new LaunchSpec("rundll32.exe", $"devmgr.dll,DeviceProperties_RunDLL /DeviceID \"{deviceInstanceId}\"", UseShellExecute: false),
        _ => null,
    };

    /// <summary>Finds the PnP instance ID of the audio device behind <paramref name="endpointId"/> (or the endpoint
    /// node itself if no parent exists).</summary>
    public static string? ResolveDeviceInstanceId(string? endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return null;
        try
        {
            var endpoint = DeviceNode.Find(@"SWD\MMDEVAPI\" + endpointId);
            return endpoint?.Parent()?.InstanceId ?? endpoint?.InstanceId;
        }
        catch
        {
            return null;
        }
    }

    public static void Open(WindowsSettingTarget target, bool isInput = false, string? endpointId = null)
    {
        string? instanceId = target == WindowsSettingTarget.SelectedDeviceProperties
            ? ResolveDeviceInstanceId(endpointId)
            : null;
        var spec = BuildSpec(target, isInput, instanceId)
            ?? throw new InvalidOperationException("No Device Manager entry was found for the selected endpoint.");

        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = spec.FileName,
            Arguments = spec.Arguments,
            UseShellExecute = spec.UseShellExecute,
        });
    }
}
