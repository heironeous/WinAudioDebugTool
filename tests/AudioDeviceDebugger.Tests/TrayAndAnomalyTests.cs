using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Tests;

public sealed class TrayAndAnomalyTests
{
    [Fact]
    public void AnomalyDetector_flags_unexpected_default_change_and_ignores_self_request()
    {
        var detector = new AudioAnomalyDetector();
        var t0 = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        // Self-initiated change within window produces no alert.
        detector.RecordSelfDefaultRequest(AudioDirection.Output, t0);
        Assert.Null(detector.EvaluateDefaultChange(AudioDirection.Output, "{0.0.0}.{1}", "Speakers", "Headset", 1, t0.AddSeconds(1)));

        // External HDMI monitor hijack after window triggers alert with display title.
        var alert = detector.EvaluateDefaultChange(AudioDirection.Output, "{0.0.0}.{2}", "ASUS VP28U", "Headset", 9, t0.AddSeconds(5));
        Assert.NotNull(alert);
        Assert.Contains("Display hijacked", alert.Title);
        Assert.Contains("ASUS VP28U", alert.Message);
        Assert.Contains("was Headset", alert.Message);

        // Cooldown prevents duplicate spam for the same device within 5 s.
        Assert.Null(detector.EvaluateDefaultChange(AudioDirection.Output, "{0.0.0}.{2}", "ASUS VP28U", "Headset", 9, t0.AddSeconds(6)));
    }

    [Fact]
    public void AnomalyDetector_flags_mid_stream_mic_drop_only_when_apps_are_streaming()
    {
        var detector = new AudioAnomalyDetector();
        var t0 = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        // No active apps -> no alert.
        Assert.Null(detector.EvaluateDeviceDrop("{0.0.1}.{1}", "Jabra Mic", AudioDirection.Input, DeviceConnectionState.Unplugged, [], t0));

        // Active state -> no alert.
        Assert.Null(detector.EvaluateDeviceDrop("{0.0.1}.{1}", "Jabra Mic", AudioDirection.Input, DeviceConnectionState.Active, ["Webex"], t0));

        // Drop while Webex is streaming -> alert.
        var alert = detector.EvaluateDeviceDrop("{0.0.1}.{1}", "Jabra Mic", AudioDirection.Input, DeviceConnectionState.Unplugged, ["Webex", "Teams"], t0);
        Assert.NotNull(alert);
        Assert.Contains("Microphone dropped", alert.Title);
        Assert.Contains("Jabra Mic", alert.Message);
        Assert.Contains("Webex", alert.Message);
    }

    [Fact]
    public void BackgroundPreferences_persists_flags_and_autostart_in_registry()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string appKey = $@"Software\AudioDeviceDebugger.Tests\{suffix}\App";
        string runKey = $@"Software\AudioDeviceDebugger.Tests\{suffix}\Run";
        try
        {
            var prefs = new BackgroundPreferences(appKey, runKey, () => @"C:\Tools\AudioDeviceDebugger.exe");
            Assert.False(prefs.MinimizeToTray);
            Assert.False(prefs.CloseToTray);
            Assert.False(prefs.StartWithWindows);
            Assert.False(prefs.NotifyOnAnomalies);
            Assert.False(prefs.NotifyOnMicAccess);

            prefs.MinimizeToTray = true;
            prefs.CloseToTray = true;
            prefs.StartWithWindows = true;
            prefs.NotifyOnAnomalies = true;
            prefs.NotifyOnMicAccess = true;

            var reloaded = new BackgroundPreferences(appKey, runKey, () => @"C:\Tools\AudioDeviceDebugger.exe");
            Assert.True(reloaded.MinimizeToTray);
            Assert.True(reloaded.CloseToTray);
            Assert.True(reloaded.StartWithWindows);
            Assert.True(reloaded.NotifyOnAnomalies);
            Assert.True(reloaded.NotifyOnMicAccess);

            using (var rk = Registry.CurrentUser.OpenSubKey(runKey))
            {
                Assert.Equal("\"C:\\Tools\\AudioDeviceDebugger.exe\" --minimized", rk?.GetValue(BackgroundPreferences.RunValueName));
            }

            reloaded.StartWithWindows = false;
            Assert.False(reloaded.StartWithWindows);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\AudioDeviceDebugger.Tests\{suffix}", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void AnomalyDetector_raises_mic_access_alert_with_cooldown()
    {
        var detector = new AudioAnomalyDetector();
        var t0 = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);

        var alert = detector.EvaluateMicAccessStart("{0.0.1}.{1}", "Intel Mic Array", "Webex", 4242, t0);
        Assert.NotNull(alert);
        Assert.False(alert.IsWarning);
        Assert.Contains("Webex", alert.Title);
        Assert.Contains("Intel Mic Array", alert.Message);
        Assert.Contains("4242", alert.Message);

        // Same app+device within cooldown is suppressed.
        Assert.Null(detector.EvaluateMicAccessStart("{0.0.1}.{1}", "Intel Mic Array", "Webex", 4242, t0.AddSeconds(2)));

        // After cooldown, a new alert is raised.
        Assert.NotNull(detector.EvaluateMicAccessStart("{0.0.1}.{1}", "Intel Mic Array", "Webex", 4242, t0.AddSeconds(6)));
    }

    [Fact]
    public void HasMinimizedArg_matches_case_insensitively()
    {
        Assert.True(BackgroundPreferences.HasMinimizedArg(["--MINIMIZED"]));
        Assert.False(BackgroundPreferences.HasMinimizedArg(["--theme=dark"]));
    }
}
