using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public sealed class GlitchMonitorTests
{
    [Theory]
    [InlineData((ushort)45, null, null, true)]
    [InlineData((ushort)46, null, null, true)]
    [InlineData((ushort)65, null, null, true)]
    [InlineData((ushort)100, null, null, true)]
    [InlineData((ushort)200, "AE_Glitch", null, true)]
    [InlineData((ushort)201, null, "CP Server Output Endpoint - Read Pointer Overwrite", true)]
    [InlineData((ushort)202, null, "Capture buffer underrun detected", true)]
    [InlineData((ushort)10, "SessionCreated", "Normal audio session startup", false)]
    public void IsGlitchEvent_classifies_known_ids_and_keywords(ushort id, string? task, string? msg, bool expected)
    {
        Assert.Equal(expected, AudioGlitchClassifier.IsGlitchEvent(id, task, msg));
    }

    [Fact]
    public void ExtractEndpointId_finds_mmdevice_id_in_message()
    {
        string id = "{0.0.0.00000000}.{b135b97a-68ae-4c64-bde0-ca69ed6205f8}";
        Assert.Equal(id, AudioGlitchClassifier.ExtractEndpointId($"Endpoint {id} suffered glitch"));
        Assert.Null(AudioGlitchClassifier.ExtractEndpointId("No endpoint here"));
    }

    [Fact]
    public void FormatDescription_includes_label_process_and_event_id()
    {
        string text = AudioGlitchClassifier.FormatDescription(45, null, null, 1234, "audiodg");
        Assert.Contains("Audio engine glitch", text);
        Assert.Contains("audiodg (PID 1234)", text);
        Assert.Contains("[ETW #45]", text);
    }

    [Fact]
    public void AudioEvent_glitch_kind_has_display_name_and_always_shown_category()
    {
        var e = new AudioEvent
        {
            Timestamp = DateTimeOffset.UtcNow,
            Kind = AudioEventKind.Glitch,
            Source = AudioEventSource.Windows,
            Detail = "Audio engine glitch",
        };
        Assert.Equal("Glitch", e.KindText);
        Assert.Equal(AudioEventCategory.Other, e.Category);
    }
}
