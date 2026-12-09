using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;

namespace AudioDeviceDebugger.Tests;

public sealed class SpatialAudioTests
{
    [Theory]
    [InlineData(null, "Off")]
    [InlineData("", "Off")]
    [InlineData("{00000000-0000-0000-0000-000000000000}", "Off")]
    [InlineData("00000000-0000-0000-0000-000000000000", "Off")]
    [InlineData("{b53d940c-b846-4831-9f76-d102b9b725a0}", "Windows Sonic for Headphones")]
    [InlineData("B53D940C-B846-4831-9F76-D102B9B725A0", "Windows Sonic for Headphones")]
    [InlineData("{1459AC38-3875-49BF-BB59-0FE80F4D395D}", "Dolby Atmos for Headphones")]
    [InlineData("{A289735D-FA3E-4E35-9D7D-B6F896ACB2E7}", "Dolby Atmos for Home Theater")]
    [InlineData("{4C81E564-C8EF-4AD9-9F2C-9EF995533790}", "Dolby Atmos for Speakers")]
    [InlineData("{4444ACB0-8DC0-4C2C-A0D8-2C76DB470F86}", "DTS Headphone:X")]
    [InlineData("{ADAFD3C6-AC4C-404A-836A-9615E9060564}", "DTS:X Ultra")]
    [InlineData("{10201B4A-3322-4967-BF40-2CAA9BAFCA44}", "DTS:X for Home Theater")]
    public void FormatName_maps_known_subtypes(string? guid, string expected)
    {
        Assert.Equal(expected, SpatialAudioConfig.FormatName(guid));
    }

    [Fact]
    public void FormatName_unknown_guid_shows_custom_braced_uppercase()
    {
        string result = SpatialAudioConfig.FormatName("11111111-2222-3333-4444-555555555555");
        Assert.Equal("Custom ({11111111-2222-3333-4444-555555555555})", result);
    }

    [Fact]
    public void ViewModel_shows_spatial_audio_status_for_outputs_only()
    {
        var spatial = new SpatialAudioState(
            IsSupported: true,
            ActiveFormatGuid: "{B53D940C-B846-4831-9F76-D102B9B725A0}",
            ActiveFormatName: "Windows Sonic for Headphones",
            DefaultFormatGuid: "{B53D940C-B846-4831-9F76-D102B9B725A0}",
            DefaultFormatName: "Windows Sonic for Headphones",
            SupportedFormats: ["Windows Sonic for Headphones", "Dolby Atmos for Headphones"]);

        var outputSettings = new EndpointSettings("{0.0.0.00000000}.{1}", null, null, [], true, true, true, false, spatial);
        var outputVm = new EndpointSettingsViewModel(outputSettings, isOutput: true);

        Assert.True(outputVm.HasSpatialAudioSection);
        Assert.True(outputVm.IsSpatialAudioActive);
        Assert.Equal("Windows Sonic for Headphones", outputVm.SpatialAudioStatusText);
        Assert.Contains("Windows Sonic for Headphones", outputVm.SpatialAudioNote);
        Assert.Contains("Dolby Atmos for Headphones", outputVm.SpatialAudioNote);

        var inputSettings = new EndpointSettings("{0.0.1.00000000}.{2}", null, null, [], true, true, true, false, null);
        var inputVm = new EndpointSettingsViewModel(inputSettings, isOutput: false);
        Assert.False(inputVm.HasSpatialAudioSection);
    }

    [Fact]
    public void ViewModel_notes_when_active_differs_from_default()
    {
        var spatial = new SpatialAudioState(
            IsSupported: true,
            ActiveFormatGuid: SpatialAudioConfig.OffGuid,
            ActiveFormatName: "Off",
            DefaultFormatGuid: "{B53D940C-B846-4831-9F76-D102B9B725A0}",
            DefaultFormatName: "Windows Sonic for Headphones",
            SupportedFormats: ["Windows Sonic for Headphones"]);

        var vm = new EndpointSettingsViewModel(
            new EndpointSettings("{0.0.0.00000000}.{1}", null, null, [], true, true, true, false, spatial),
            isOutput: true);

        Assert.False(vm.IsSpatialAudioActive);
        Assert.Equal("Off (default: Windows Sonic for Headphones)", vm.SpatialAudioStatusText);
    }

    [Fact]
    public void ViewModel_reports_not_supported_cleanly()
    {
        var spatial = new SpatialAudioState(
            IsSupported: false,
            ActiveFormatGuid: SpatialAudioConfig.OffGuid,
            ActiveFormatName: "Off",
            DefaultFormatGuid: SpatialAudioConfig.OffGuid,
            DefaultFormatName: "Off",
            SupportedFormats: []);

        var vm = new EndpointSettingsViewModel(
            new EndpointSettings("{0.0.0.00000000}.{1}", null, null, [], true, true, true, false, spatial),
            isOutput: true);

        Assert.False(vm.IsSpatialAudioActive);
        Assert.Equal("Not supported", vm.SpatialAudioStatusText);
    }
}
