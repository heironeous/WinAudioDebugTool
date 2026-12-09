using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public class DeviceTopologyTests
{
    private static readonly Guid Speaker = new("dff21ce1-f70f-11d0-b917-00a0c9223196"); // KSNODETYPE_SPEAKER
    private static readonly Guid VolumeNode = new("3a5acc00-c557-11d0-8a2b-00a0c9255ac1");
    private static readonly Guid MuteNode = new("02b223c0-c557-11d0-8a2b-00a0c9255ac1");
    private static readonly Guid AgcNode = new("e88c9ba0-c557-11d0-8a2b-00a0c9255ac1"); // KSNODETYPE_AGC
    private static readonly Guid AudioCategory = new("6994ad04-93ef-11d0-a3cc-00a0c9223196");
    private static readonly Guid IidVolume = new("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC");
    private static readonly Guid IidMute = new("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E");
    private static readonly Guid IidAgc = new("85401FD4-6DE4-4B9D-9869-2D6753A82F3C");
    private static readonly Guid IidJack = new("4509F757-2D46-4637-8E62-CE7DB944F57B");

    private const string TopoFilter = @"{2}.\\?\intelaudio#func_01&ven_10ec#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\rearlineouttoposst_a2d1";
    private const string WaveFilter = @"{2}.\\?\intelaudio#func_01&ven_10ec#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\rearlineoutwavesst_a2d1";

    // The laptop's Realtek speakers, shortened (2026-11-30): jack, mute, volume, then the wave filter's unnamed volume.
    private static readonly IReadOnlyList<TopologyPart> Speakers =
    [
        new("t/1", 65537, true, "Realtek HD Audio output", Speaker, 2, TopoFilter, [new(TopologyControlKind.Other, "", IidJack)]),
        new("t/2", 131073, false, "Master Mute", MuteNode, -1, TopoFilter, [new(TopologyControlKind.Mute, "", IidMute) { Enabled = true }]),
        new("t/3", 131072, false, "Speakers", VolumeNode, -1, TopoFilter,
            [new(TopologyControlKind.Volume, "", IidVolume) { Levels = [-65.25f, -65.25f], Range = (-65.25f, 0f, 0.03125f) }]),
        new("w/1", 65537, true, "", AudioCategory, 4, WaveFilter, []),
        new("w/2", 131073, false, "", VolumeNode, -1, WaveFilter,
            [new(TopologyControlKind.Volume, "", IidVolume) { Levels = [-10f, -12.5f], Range = (-65.25f, 0f, 0.03125f) }]),
        new("w/3", 131074, false, "Mic AGC", AgcNode, -1, WaveFilter, [new(TopologyControlKind.AutoGainControl, "", IidAgc) { Enabled = false }]),
    ];

    [Fact]
    public void Rows_name_each_part_and_mark_where_a_filter_starts()
    {
        var rows = TopologyFormat.Rows(Speakers);

        Assert.Equal(["Filter", "Jack", "Mute", "Volume", "Filter", "Filter link", "Volume", "AGC"], rows.Select(r => r.Label));
        Assert.Equal("rearlineouttoposst_a2d1", rows[0].Value);
        Assert.True(rows[0].IsMuted);
        Assert.Equal("Realtek HD Audio output (speaker, external)", rows[1].Value);
        Assert.Equal("Master Mute: muted", rows[2].Value);
        Assert.Equal("Speakers: −65.25 dB (range −65.25 dB to 0.0 dB)", rows[3].Value);
        Assert.Equal("unnamed", rows[5].Value);
        Assert.Equal("−10.0 dB / −12.5 dB (range −65.25 dB to 0.0 dB)", rows[6].Value);
        Assert.Equal("Mic AGC: AGC off", rows[7].Value);
        Assert.Contains("KSNODETYPE_SPEAKER", rows[1].ToolTip);
        Assert.Contains("IKsJackDescription", rows[1].ToolTip);
        Assert.Contains(TopoFilter, rows[1].ToolTip);
    }

    [Fact]
    public void Controls_are_the_volume_mute_and_agc_nodes()
    {
        var controls = TopologyFormat.Controls(Speakers);

        Assert.Equal(["Master Mute", "Speakers", "Volume (rearlineoutwavesst_a2d1)", "Mic AGC"], controls.Select(c => c.Name));
        Assert.True(controls[0].Enabled);
        Assert.Equal((-65.25f, -65.25f, 0f, 0.03125f), (controls[1].LevelDb, controls[1].MinDb, controls[1].MaxDb, controls[1].StepDb));
        Assert.Equal(-10f, controls[2].LevelDb); // the loudest channel
        Assert.Equal(TopologyControlKind.AutoGainControl, controls[3].Kind);
    }

    [Theory]
    [InlineData(1, "Jack")]
    [InlineData(2, "Jack")]
    [InlineData(3, "Stream pin")]
    [InlineData(4, "Filter link")]
    [InlineData(0, "Connector")]
    public void Connector_types(int type, string label) => Assert.Equal(label, TopologyFormat.ConnectorLabel(type));

    [Theory]
    [InlineData(10f, "+10.0 dB")]
    [InlineData(0f, "0.0 dB")]
    [InlineData(-65.25f, "−65.25 dB")]
    [InlineData(-0.03125f, "−0.03 dB")]
    public void Decibels(float value, string text) => Assert.Equal(text, TopologyFormat.Db(value));

    [Fact]
    public void Level_is_snapped_to_the_drivers_step_and_range()
    {
        var edits = 0;
        var row = new HardwareControlViewModel(new HardwareControl("v", TopologyControlKind.Volume, "Mic Boost", 0, 0, 30, 10, false));
        row.EditedByUser += (_, _) => edits++;

        row.LevelDb = 14;
        Assert.Equal(10, row.LevelDb);
        row.LevelDb = 12; // still 10 after snapping: no change, no edit
        row.LevelDb = 99;
        Assert.Equal(30, row.LevelDb);
        Assert.Equal(2, edits);
        Assert.Equal("+30.0 dB", row.LevelText);
        Assert.True(row.HasCoarseStep);
        Assert.Equal(10, row.LargeStepDb);

        var fine = new HardwareControlViewModel(new HardwareControl("v2", TopologyControlKind.Volume, "Speakers", -10, -65.25f, 0, 0.03125f, false));
        Assert.False(fine.HasCoarseStep);
        Assert.Equal(3, fine.LargeStepDb);
    }

    [Fact]
    public void Loudness_and_agc_switch_labels_and_toggles()
    {
        var loudness = new HardwareControlViewModel(new HardwareControl("l", TopologyControlKind.Loudness, "Headphones", 0, 0, 0, 0, false));
        Assert.Equal("Headphones: loudness", loudness.SwitchLabel);
        Assert.True(loudness.IsSwitch);
        Assert.False(loudness.IsLevel);
        loudness.IsOn = true;
        Assert.True(loudness.Current.Enabled);
    }

    [Fact]
    public void A_read_right_after_a_user_change_does_not_snap_the_control_back()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var control = new HardwareControl("a", TopologyControlKind.AutoGainControl, "Mic", 0, 0, 0, 0, false);
        var row = new HardwareControlViewModel(control, () => now);

        row.IsOn = true;
        row.Update(control); // read taken before the change reached the driver
        Assert.True(row.IsOn);

        now += HardwareControlViewModel.UserEditHold + TimeSpan.FromMilliseconds(1);
        row.Update(control);
        Assert.False(row.IsOn);
        Assert.Equal("Mic: automatic gain control (AGC)", row.SwitchLabel);
    }

    [Fact]
    public void Settings_tab_updates_the_same_controls_in_place()
    {
        var settings = new EndpointSettings("{0.0.1.00000000}.{guid}", null, null, [], true, true, true, false);
        var vm = new EndpointSettingsViewModel(settings, isOutput: false);
        var controls = TopologyFormat.Controls(Speakers);

        vm.SetHardwareControls(controls);
        var first = vm.HardwareControls[1];
        vm.SetHardwareControls([.. controls.Select((c, i) => i == 1 ? c with { LevelDb = -30 } : c)]);

        Assert.Same(first, vm.HardwareControls[1]);
        Assert.Equal(-30, vm.HardwareControls[1].LevelDb);
        Assert.Contains("Boost and AGC", vm.HardwareNote);

        HardwareControlViewModel? edited = null;
        vm.HardwareControlEdited += (_, c) => edited = c;
        vm.HardwareControls[3].IsOn = true;
        Assert.Same(vm.HardwareControls[3], edited);

        vm.SetHardwareControls(null, "E_NOTFOUND");
        Assert.Empty(vm.HardwareControls);
        Assert.Equal("Couldn't read the device topology: E_NOTFOUND", vm.HardwareNote);
    }
}
