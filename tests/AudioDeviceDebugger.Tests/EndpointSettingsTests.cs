using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public class EndpointSettingsTests
{
    private static readonly EndpointFormat Stereo16At48 = new(48000, 16, 16, 2, 0x3, false);

    // What Windows returned for the laptop's Realtek speakers (GetDeviceFormat), 2026-11-30.
    private static readonly byte[] RealtekFormat =
    [
        0xFE, 0xFF, 0x02, 0x00, 0x80, 0xBB, 0x00, 0x00, 0x00, 0xEE, 0x02, 0x00, 0x04, 0x00, 0x10, 0x00,
        0x16, 0x00, 0x10, 0x00, 0x03, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    [Fact]
    public void Parses_a_wave_format_extensible()
    {
        Assert.Equal(Stereo16At48, EndpointFormat.Parse(RealtekFormat));
        Assert.Equal("16 bit, 48000 Hz", Stereo16At48.Label);
    }

    [Fact]
    public void Writes_the_same_bytes_it_parses() =>
        Assert.Equal(RealtekFormat, Stereo16At48.ToBytes());

    [Fact]
    public void Round_trips_24_bit_in_32_and_a_mic_array_without_channel_mask()
    {
        var packed = new EndpointFormat(96000, 32, 24, 4, 0, false);
        var parsed = EndpointFormat.Parse(packed.ToBytes());
        Assert.Equal(packed, parsed);
        Assert.Equal("24 bit, 96000 Hz", parsed!.Label);
        Assert.Equal(96000 * 4 * 4, BitConverter.ToInt32(packed.ToBytes(), 8)); // nAvgBytesPerSec
        Assert.Equal(16, BitConverter.ToUInt16(packed.ToBytes(), 12)); // nBlockAlign
    }

    [Fact]
    public void Plain_pcm_and_float_formats_parse_too()
    {
        byte[] pcm = [1, 0, 1, 0, 0x80, 0x3E, 0, 0, 0, 0x7D, 0, 0, 2, 0, 16, 0];
        Assert.Equal(new EndpointFormat(16000, 16, 16, 1, 0, false), EndpointFormat.Parse(pcm));
        byte[] ieee = [3, 0, 2, 0, 0x80, 0xBB, 0, 0, 0, 0xDC, 5, 0, 8, 0, 32, 0, 0, 0];
        Assert.Equal("32 bit float, 48000 Hz", EndpointFormat.Parse(ieee)!.Label);
    }

    [Fact]
    public void Rejects_what_is_not_pcm_or_float()
    {
        Assert.Null(EndpointFormat.Parse([]));
        byte[] aac = [0xFF, 0x00, 2, 0, 0x80, 0xBB, 0, 0, 0, 0, 0, 0, 1, 0, 16, 0];
        Assert.Null(EndpointFormat.Parse(aac));
        var bytes = Stereo16At48.ToBytes();
        bytes[24] = 0x92; // KSDATAFORMAT_SUBTYPE_IEC61937_DOLBY_DIGITAL-like subtype
        Assert.Null(EndpointFormat.Parse(bytes));
    }

    [Fact]
    public void Mix_format_is_float_at_the_same_rate_and_channels() =>
        Assert.Equal(new EndpointFormat(44100, 32, 32, 2, 0x3, true), Stereo16At48.With(44100, 24, 24).ToMixFormat());

    [Fact]
    public void Format_list_has_one_entry_per_depth_and_rate_preferring_the_current_container()
    {
        var current = Stereo16At48.With(48000, 32, 24);
        var supported = new[]
        {
            Stereo16At48.With(48000, 24, 24), Stereo16At48.With(48000, 32, 24),
            Stereo16At48.With(96000, 24, 24), Stereo16At48.With(44100, 16, 16), Stereo16At48,
        };

        var list = EndpointFormat.Distinct(supported, current);

        Assert.Equal(["16 bit, 44100 Hz", "16 bit, 48000 Hz", "24 bit, 48000 Hz", "24 bit, 96000 Hz"], list.Select(f => f.Label));
        Assert.Equal(32, list[2].ContainerBits);
        Assert.Equal(24, list[3].ContainerBits);
        Assert.True(list[2].SameChoiceAs(current));
        Assert.False(list[1].SameChoiceAs(current));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(true, true)]
    [InlineData(0u, false)]
    [InlineData(1u, true)]
    [InlineData("1", null)]
    public void Stored_flags_are_ui4_or_bool(object? value, bool? expected) =>
        Assert.Equal(expected, EndpointSettingsService.AsFlag(value));

    [Theory]
    [InlineData(true, "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5", "{d3993a3f-99c2-4402-b5ec-a92a0367664b},5")]
    [InlineData(true, "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},0", "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7")]
    [InlineData(true, "{9e6136e0-0000-0000-0000-000000000000},100")]
    [InlineData(false, "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},0", "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},3")]
    [InlineData(false, "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5", "not a key")]
    [InlineData(false)]
    public void Effects_are_registered_apos_not_just_an_fx_key(bool expected, params string[] valueNames) =>
        Assert.Equal(expected, InventoryFormat.HasEffects(valueNames));

    private static EndpointSettings Settings(EndpointFormat? format = null, EndpointFormat? driverDefault = null,
        bool exclusive = true, bool hasEffects = true) =>
        new("{0.0.0.00000000}.{guid}", format ?? Stereo16At48, driverDefault ?? Stereo16At48,
            [Stereo16At48, Stereo16At48.With(48000, 24, 24)], exclusive, true, true, hasEffects);

    [Fact]
    public void Changes_from_the_ui_are_reported_but_refreshes_are_not()
    {
        var vm = new EndpointSettingsViewModel(Settings(), isOutput: true);
        var edits = new List<EndpointSetting>();
        vm.EditedByUser += (_, setting) => edits.Add(setting);

        vm.Update(Settings(format: Stereo16At48.With(48000, 24, 24), exclusive: false));
        Assert.Empty(edits);
        Assert.Equal("24 bit, 48000 Hz", vm.SelectedFormat!.Label);
        Assert.False(vm.ExclusiveAllowed);
        Assert.False(vm.CanChangeExclusivePriority);

        vm.SelectedFormat = vm.Formats[0];
        vm.ExclusiveAllowed = true;
        vm.EnhancementsEnabled = false;
        vm.SelectedFormat = null; // the list being replaced: not a choice
        Assert.Equal([EndpointSetting.Format, EndpointSetting.ExclusiveAllowed, EndpointSetting.Enhancements], edits);
    }

    [Fact]
    public void Restore_default_only_when_the_default_differs_and_nothing_is_being_applied()
    {
        var vm = new EndpointSettingsViewModel(Settings(), isOutput: true);
        Assert.False(vm.CanRestoreDefault);

        vm.Update(Settings(format: Stereo16At48.With(48000, 24, 24)));
        Assert.True(vm.CanRestoreDefault);
        Assert.Equal("Driver default: 16 bit, 48000 Hz", vm.DriverDefaultText);

        vm.IsBusy = true;
        Assert.False(vm.CanRestoreDefault);
        Assert.False(vm.CanChangeFormat);
    }

    [Fact]
    public void Enhancements_need_registered_effects()
    {
        var vm = new EndpointSettingsViewModel(Settings(hasEffects: false), isOutput: false);
        Assert.False(vm.CanChangeEnhancements);
        Assert.Contains("nothing to switch off", vm.EnhancementsNote);
    }
}
