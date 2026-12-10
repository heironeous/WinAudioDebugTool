using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class AudioSnapshotTests
{
    private static AudioSetupSnapshot MakeSnapshot(
        string defOutId = "out1",
        string defOutName = "Speakers",
        float vol = 0.7f,
        bool muted = false,
        int rate = 48000,
        bool enhancements = true,
        DuckingPreference ducking = DuckingPreference.ReduceBy80,
        string? spotifyRoute = null) =>
        new(
            CapturedAt: new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(1)),
            MachineName: "TEST-PC",
            Defaults: new SnapshotDefaults(defOutId, defOutName, defOutId, defOutName, "in1", "Mic", "in1", "Mic"),
            Ducking: ducking,
            Devices:
            [
                new SnapshotDeviceState("out1", "Speakers", AudioDirection.Output, DeviceConnectionState.Active,
                    vol, muted, new EndpointFormat(rate, 24, 24, 2, 3, false), true, true, enhancements),
                new SnapshotDeviceState("in1", "Mic", AudioDirection.Input, DeviceConnectionState.Active,
                    0.85f, false, new EndpointFormat(48000, 16, 16, 1, 0, false), true, true, true),
            ],
            AppRoutes:
            [
                new SnapshotAppRoute(@"C:\Apps\Spotify.exe", "Spotify", AudioDirection.Output, spotifyRoute, spotifyRoute is null ? null : "Headphones"),
            ]);

    [Fact]
    public void Snapshot_roundtrips_json_cleanly()
    {
        var snap = MakeSnapshot(spotifyRoute: "out2");
        string json = AudioSnapshotService.ToJson(snap);
        var loaded = AudioSnapshotService.FromJson(json);

        Assert.NotNull(loaded);
        Assert.Equal(snap.Defaults.DefaultOutputId, loaded!.Defaults.DefaultOutputId);
        Assert.Equal(snap.Ducking, loaded.Ducking);
        Assert.Equal(2, loaded.Devices.Count);
        Assert.Single(loaded.AppRoutes);
        Assert.Equal("out2", loaded.AppRoutes[0].RoutedEndpointId);
    }

    [Fact]
    public void Diff_reports_identical_snapshots_as_empty()
    {
        var a = MakeSnapshot();
        var b = MakeSnapshot();
        Assert.Empty(AudioSnapshotService.Diff(a, b));
        Assert.Contains("No differences", AudioSnapshotService.FormatDiff("A", a, "B", b));
    }

    [Fact]
    public void Diff_detects_defaults_volume_mute_format_enhancements_ducking_and_routes()
    {
        var working = MakeSnapshot(defOutId: "out1", defOutName: "Speakers", vol: 0.7f, muted: false, rate: 48000, enhancements: true, ducking: DuckingPreference.DoNothing, spotifyRoute: null);
        var broken = MakeSnapshot(defOutId: "out2", defOutName: "Monitor HDMI", vol: 0.25f, muted: true, rate: 44100, enhancements: false, ducking: DuckingPreference.ReduceBy80, spotifyRoute: "out2");

        var diffs = AudioSnapshotService.Diff(working, broken);

        Assert.Contains(diffs, d => d.Category == "Defaults" && d.Subject == "Default output");
        Assert.Contains(diffs, d => d.Category == "System" && d.Subject == "Communications ducking");
        Assert.Contains(diffs, d => d.Category == "Volume" && d.Subject == "Speakers");
        Assert.Contains(diffs, d => d.Category == "Mute" && d.Subject == "Speakers");
        Assert.Contains(diffs, d => d.Category == "Format" && d.Subject == "Speakers");
        Assert.Contains(diffs, d => d.Category == "Enhancements" && d.Subject == "Speakers");
        Assert.Contains(diffs, d => d.Category == "App routing" && d.Subject.Contains("Spotify"));

        string text = AudioSnapshotService.FormatDiff("Working", working, "Broken", broken);
        Assert.Contains("Monitor HDMI", text);
        Assert.Contains("44100 Hz", text);
    }
}
