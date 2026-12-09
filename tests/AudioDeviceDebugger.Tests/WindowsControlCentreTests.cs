using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public class WindowsControlCentreTests
{
    [Fact]
    public void DeviceInfo_distinguishes_standard_pair_from_diverged_console_and_multimedia()
    {
        var both = new DeviceInfo
        {
            Id = "1", FriendlyName = "Speakers", Direction = AudioDirection.Output, State = DeviceConnectionState.Active,
            IsDefaultDevice = true, IsDefaultConsoleDevice = true, IsDefaultMultimediaDevice = true,
        };
        Assert.True(both.IsDefaultStandardPair);
        Assert.False(both.IsDefaultConsoleOnly);
        Assert.False(both.IsDefaultMultimediaOnly);

        var consoleOnly = new DeviceInfo
        {
            Id = "2", FriendlyName = "Headset", Direction = AudioDirection.Output, State = DeviceConnectionState.Active,
            IsDefaultDevice = true, IsDefaultConsoleDevice = true, IsDefaultMultimediaDevice = false,
        };
        Assert.False(consoleOnly.IsDefaultStandardPair);
        Assert.True(consoleOnly.IsDefaultConsoleOnly);
        Assert.False(consoleOnly.IsDefaultMultimediaOnly);

        var multimediaOnly = new DeviceInfo
        {
            Id = "3", FriendlyName = "Monitor", Direction = AudioDirection.Output, State = DeviceConnectionState.Active,
            IsDefaultDevice = true, IsDefaultConsoleDevice = false, IsDefaultMultimediaDevice = true,
        };
        Assert.False(multimediaOnly.IsDefaultStandardPair);
        Assert.False(multimediaOnly.IsDefaultConsoleOnly);
        Assert.True(multimediaOnly.IsDefaultMultimediaOnly);

        // Legacy DTOs setting only IsDefaultDevice still behave as the standard pair.
        var legacy = new DeviceInfo
        {
            Id = "4", FriendlyName = "Legacy", Direction = AudioDirection.Output, State = DeviceConnectionState.Active,
            IsDefaultDevice = true,
        };
        Assert.True(legacy.IsDefaultStandardPair);
    }

    [Fact]
    public void SessionRow_switches_secondary_column_for_all_devices_mode()
    {
        var info = new AudioSessionInfo
        {
            Key = "sess-1",
            DeviceId = "dev-mic",
            ProcessId = 42,
            AppName = "Webex",
            ProcessName = "CiscoCollabHost",
            State = AudioSessionActivity.Active,
        };
        var row = new SessionRowViewModel(info, isOutput: false, deviceName: "Headset Mic", showDeviceName: false);

        Assert.Equal("dev-mic|sess-1", row.RowKey);
        Assert.Equal(AudioDirection.Input, row.Direction);
        Assert.Equal("CiscoCollabHost.exe · 42", row.SecondaryColumnText);

        row.SetDeviceDisplay("Headset Mic", showDeviceName: true);
        Assert.Equal("In · Headset Mic", row.SecondaryColumnText);
        Assert.Contains("Device: Headset Mic (input)", row.ToolTip);
    }

    [Fact]
    public void AppVolumeDetail_formats_app_name_and_range()
    {
        Assert.Equal("Spotify volume 100 % → 60 %", MainViewModel.AppVolumeDetail("Spotify", 100, 60, 60, 100));
        Assert.Equal("Spotify volume 100 % → 100 % (dipped to 40 %)", MainViewModel.AppVolumeDetail("Spotify", 100, 100, 40, 100));
    }

    [Theory]
    [InlineData(1u, WindowsServiceState.Stopped, false, "Stopped")]
    [InlineData(4u, WindowsServiceState.Running, true, "Running")]
    [InlineData(2u, WindowsServiceState.StartPending, false, "Starting…")]
    [InlineData(99u, WindowsServiceState.Unknown, false, "Unknown")]
    public void AudioServiceStatus_maps_win32_states(uint raw, WindowsServiceState expected, bool running, string text)
    {
        var state = WindowsAudioServiceControl.MapState(raw);
        Assert.Equal(expected, state);
        var status = new AudioServiceStatus("Audiosrv", "Windows Audio", state, ProcessId: 500);
        Assert.Equal(running, status.IsRunning);
        Assert.Equal(text, status.StateText);
        Assert.Contains("PID: 500", status.ToolTip);
    }

    [Fact]
    public void GhostEndpointService_builds_mmdevapi_instance_id() =>
        Assert.Equal(@"SWD\MMDEVAPI\{0.0.0.00000000}.{abc}",
            GhostEndpointService.DeviceInstanceIdFor("{0.0.0.00000000}.{abc}"));

    [Fact]
    public void WindowsSettingsLauncher_builds_specs_for_every_shortcut()
    {
        Assert.Equal(new LaunchSpec("control.exe", "mmsys.cpl,,0", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.SoundControlPanel, isInput: false));
        Assert.Equal(new LaunchSpec("control.exe", "mmsys.cpl,,1", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.SoundControlPanel, isInput: true));
        Assert.Equal(new LaunchSpec("ms-settings:sound", "", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.SoundSettings));
        Assert.Equal(new LaunchSpec("ms-settings:privacy-microphone", "", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.MicrophonePrivacy));
        Assert.Equal(new LaunchSpec("ms-settings:bluetooth", "", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.BluetoothSettings));
        Assert.Equal(new LaunchSpec("devmgmt.msc", "", true),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.DeviceManager));
        Assert.Equal(new LaunchSpec("rundll32.exe", @"devmgr.dll,DeviceProperties_RunDLL /DeviceID ""USB\VID_0B0E&PID_2E56\123""", false),
            WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.SelectedDeviceProperties, deviceInstanceId: @"USB\VID_0B0E&PID_2E56\123"));
        Assert.Null(WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.SelectedDeviceProperties, deviceInstanceId: null));
    }
}
