using System.IO;
using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class UserPreferencesTests
{
    [Fact]
    public void Preferences_roundtrip_serialize_and_file_save_load()
    {
        var original = new UserPreferences
        {
            WindowWidth = 1400,
            WindowHeight = 900,
            WindowLeft = 100,
            WindowTop = 50,
            IsMaximized = true,
            DeviceListHeightStar = 1.5,
            DetailsHeightStar = 2.5,
            SidePanelWidthStar = 3.2,
            LastOpenSidePanel = "Events",
            ShowUnpluggedDevices = true,
            ShowDisabledDevices = true,
            ShowNotPresentDevices = false,
            GroupByDevice = true,
            AutoMonitorSelectedMic = false,
            EventShowVolume = false,
            EventSelectedDeviceOnly = false,
            ThemePreference = "Dark",
        };

        string tmp = Path.Combine(Path.GetTempPath(), $"aud-prefs-{Guid.NewGuid():N}.json");
        try
        {
            UserPreferencesService.Save(original, tmp);
            var loaded = UserPreferencesService.Load(tmp);
            Assert.Equal(original, loaded);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void Deserialize_returns_defaults_on_corrupt_json()
    {
        var prefs = UserPreferencesService.Deserialize("{not valid json");
        Assert.True(prefs.AutoMonitorSelectedMic);
        Assert.True(prefs.EventShowDevices);
        Assert.True(prefs.EventSelectedDeviceOnly);
        Assert.Equal("System", prefs.ThemePreference);
    }

    [Fact]
    public void ClampWindowBounds_pulls_offscreen_window_back_onto_virtual_desktop()
    {
        var (l, t, w, h) = UserPreferencesService.ClampWindowBounds(
            left: 3500, top: -200, width: 1200, height: 800,
            screenLeft: 0, screenTop: 0, screenWidth: 1920, screenHeight: 1080);

        Assert.Equal(720, l);
        Assert.Equal(0, t);
        Assert.Equal(1200, w);
        Assert.Equal(800, h);
    }
}
