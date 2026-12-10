using AudioDeviceDebugger.Services;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Tests;

public class PrivacyAccessHistoryTests
{
    [Fact]
    public void DecodeNonPackagedPath_replaces_hashes_with_backslashes()
    {
        string decoded = PrivacyAccessHistoryService.DecodeNonPackagedPath(
            @"C:#Program Files#Google#Chrome#Application#chrome.exe");

        Assert.Equal(@"C:\Program Files\Google\Chrome\Application\chrome.exe", decoded);
    }

    [Fact]
    public void FriendlyNameFromPackagedKey_strips_publisher_and_microsoft_prefix()
    {
        Assert.Equal("WindowsCamera", PrivacyAccessHistoryService.FriendlyNameFromPackagedKey("Microsoft.WindowsCamera_8wekyb3d8bbwe"));
        Assert.Equal("MSTeams", PrivacyAccessHistoryService.FriendlyNameFromPackagedKey("MSTeams_8wekyb3d8bbwe"));
        Assert.Equal("VoiceRecorder", PrivacyAccessHistoryService.FriendlyNameFromPackagedKey("Windows.VoiceRecorder_12345"));
    }

    [Fact]
    public void ParseEntry_marks_zero_stop_time_as_currently_active()
    {
        var start = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
        var entry = PrivacyAccessHistoryService.ParseEntry(
            PrivacyResource.Microphone,
            @"C:#Apps#webex.exe",
            isPackaged: false,
            startFileTime: start.ToFileTime(),
            stopFileTime: 0,
            fileDescriptionResolver: _ => "Cisco Webex");

        Assert.NotNull(entry);
        Assert.True(entry!.IsCurrentlyActive);
        Assert.Null(entry.LastUsedStop);
        Assert.Null(entry.Duration);
        Assert.Equal("Cisco Webex", entry.AppName);
        Assert.Equal("Active now", entry.StatusText);
        Assert.Equal(@"C:\Apps\webex.exe", entry.ExecutablePath);
    }

    [Fact]
    public void ParseEntry_computes_duration_for_completed_access_and_skips_unused()
    {
        var start = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
        var stop = start.AddMinutes(12).AddSeconds(30);

        var completed = PrivacyAccessHistoryService.ParseEntry(
            PrivacyResource.Camera,
            "Microsoft.WindowsCamera_8wekyb3d8bbwe",
            isPackaged: true,
            startFileTime: start.ToFileTime(),
            stopFileTime: stop.ToFileTime());

        Assert.NotNull(completed);
        Assert.False(completed!.IsCurrentlyActive);
        Assert.Equal(TimeSpan.FromMinutes(12.5), completed.Duration);
        Assert.Equal("12 m 30 s", completed.StatusText);
        Assert.Equal("Store app", completed.AppTypeText);

        // Never-used entry (start == 0) is skipped.
        Assert.Null(PrivacyAccessHistoryService.ParseEntry(
            PrivacyResource.Microphone, "UnusedApp_abc", true, 0, 0));
    }

    [Fact]
    public void ParseEntry_treats_stop_before_start_as_currently_active()
    {
        var start = new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
        var earlierStop = start.AddMinutes(-5);

        var entry = PrivacyAccessHistoryService.ParseEntry(
            PrivacyResource.Microphone,
            @"C:#Apps#zoom.exe",
            isPackaged: false,
            startFileTime: start.ToFileTime(),
            stopFileTime: earlierStop.ToFileTime(),
            fileDescriptionResolver: _ => null);

        Assert.NotNull(entry);
        Assert.True(entry!.IsCurrentlyActive);
        Assert.Equal("zoom", entry.AppName);
    }

    [Fact]
    public void SortTimeline_orders_active_first_then_newest_first()
    {
        var t1 = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddHours(2);
        var t3 = t1.AddHours(1);

        var olderActive = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Microphone, "A_1", true, t1.ToFileTime(), 0)!;
        var newestDone = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Camera, "B_1", true, t2.ToFileTime(), t2.AddMinutes(1).ToFileTime())!;
        var midDone = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Microphone, "C_1", true, t3.ToFileTime(), t3.AddMinutes(5).ToFileTime())!;

        var sorted = PrivacyAccessHistoryService.SortTimeline([midDone, newestDone, olderActive]);

        Assert.Equal(["A", "B", "C"], sorted.Select(e => e.AppName).ToArray());
    }

    [Fact]
    public void Filter_filters_by_resource_active_only_and_search_text()
    {
        var t = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var micActive = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Microphone, @"C:#Apps#teams.exe", false, t.ToFileTime(), 0, _ => "Microsoft Teams")!;
        var micPast = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Microphone, @"C:#Apps#audacity.exe", false, t.AddHours(-1).ToFileTime(), t.AddMinutes(-50).ToFileTime(), _ => "Audacity")!;
        var camPast = PrivacyAccessHistoryService.ParseEntry(PrivacyResource.Camera, "Microsoft.WindowsCamera_8wekyb3d8bbwe", true, t.AddMinutes(-30).ToFileTime(), t.AddMinutes(-25).ToFileTime())!;

        var all = new[] { micActive, micPast, camPast };

        Assert.Single(PrivacyAccessHistoryService.Filter(all, showMicrophone: false, showCamera: true, activeOnly: false, searchText: ""));
        Assert.Single(PrivacyAccessHistoryService.Filter(all, showMicrophone: true, showCamera: true, activeOnly: true, searchText: ""));
        Assert.Single(PrivacyAccessHistoryService.Filter(all, showMicrophone: true, showCamera: true, activeOnly: false, searchText: "audacity"));
        Assert.Equal(2, PrivacyAccessHistoryService.Filter(all, showMicrophone: true, showCamera: false, activeOnly: false, searchText: "").Count);
    }

    [Fact]
    public void ReadAll_reads_packaged_and_non_packaged_keys_from_test_registry()
    {
        string basePath = $@"Software\AudioDeviceDebugger.Tests\Privacy_{Guid.NewGuid():N}";
        string micPath = basePath + @"\microphone";
        string camPath = basePath + @"\webcam";
        var now = new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero);

        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(micPath + @"\NonPackaged\C:#Tools#voice.exe"))
            {
                k.SetValue("LastUsedTimeStart", now.ToFileTime(), RegistryValueKind.QWord);
                k.SetValue("LastUsedTimeStop", 0L, RegistryValueKind.QWord);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(camPath + @"\Microsoft.WindowsCamera_8wekyb3d8bbwe"))
            {
                k.SetValue("LastUsedTimeStart", now.AddMinutes(-10).ToFileTime(), RegistryValueKind.QWord);
                k.SetValue("LastUsedTimeStop", now.AddMinutes(-8).ToFileTime(), RegistryValueKind.QWord);
            }

            var entries = PrivacyAccessHistoryService.ReadAll(Registry.CurrentUser, micPath, camPath, _ => null);

            Assert.Equal(2, entries.Count);
            Assert.Equal(PrivacyResource.Microphone, entries[0].Resource);
            Assert.Equal("voice", entries[0].AppName);
            Assert.True(entries[0].IsCurrentlyActive);
            Assert.Equal(PrivacyResource.Camera, entries[1].Resource);
            Assert.Equal("WindowsCamera", entries[1].AppName);
            Assert.Equal("2 m", entries[1].StatusText);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(basePath, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void CameraPrivacy_shortcut_builds_ms_settings_webcam_spec()
    {
        var spec = WindowsSettingsLauncher.BuildSpec(WindowsSettingTarget.CameraPrivacy);
        Assert.NotNull(spec);
        Assert.Equal("ms-settings:privacy-webcam", spec!.FileName);
    }
}
