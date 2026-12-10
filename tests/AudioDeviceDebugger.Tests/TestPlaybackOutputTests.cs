using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public sealed class TestPlaybackOutputTests
{
    [Fact]
    public void ResolvePlaybackOutputDeviceId_returns_id_when_active_and_falls_back_to_null_otherwise()
    {
        var outputs = new[]
        {
            new DeviceInfo { Id = "{0.0.0}.{1}", FriendlyName = "Speakers", Direction = AudioDirection.Output, State = DeviceConnectionState.Active, IsDefaultDevice = true },
            new DeviceInfo { Id = "{0.0.0}.{2}", FriendlyName = "Headphones", Direction = AudioDirection.Output, State = DeviceConnectionState.Active },
        };

        Assert.Null(MainViewModel.ResolvePlaybackOutputDeviceId(null, outputs));
        Assert.Equal("{0.0.0}.{2}", MainViewModel.ResolvePlaybackOutputDeviceId("{0.0.0}.{2}", outputs));
        Assert.Equal("Headphones", MainViewModel.FormatPlaybackOutputLabel("{0.0.0}.{2}", outputs));

        // Disconnected/missing output gracefully falls back to Windows default.
        Assert.Null(MainViewModel.ResolvePlaybackOutputDeviceId("{0.0.0}.{999}", outputs));
        Assert.Equal("Default output", MainViewModel.FormatPlaybackOutputLabel("{0.0.0}.{999}", outputs));
    }
}
