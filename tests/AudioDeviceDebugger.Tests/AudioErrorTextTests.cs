using System.Runtime.InteropServices;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class AudioErrorTextTests
{
    [Fact]
    public void A_disconnected_device_is_named_in_plain_words() =>
        Assert.Equal("the device was disconnected or removed (AUDCLNT_E_DEVICE_INVALIDATED)",
            AudioErrorText.Describe(new COMException("Exception from HRESULT: 0x88890004", unchecked((int)0x88890004))));

    [Fact]
    public void Unknown_errors_keep_their_own_message() =>
        Assert.Equal("boom", AudioErrorText.Describe(new InvalidOperationException("boom")));

    [Fact]
    public void A_failed_output_says_how_long_it_played_and_why() =>
        Assert.Equal("playback on \"Headphones\" stopped after 1.2 s: the device was disconnected or removed (AUDCLNT_E_DEVICE_INVALIDATED)",
            new PlaybackFailedException("Headphones", TimeSpan.FromSeconds(1.23),
                new COMException("x", unchecked((int)0x88890004))).Message);

    [Fact]
    public void A_stuck_output_says_it_stopped_responding() =>
        Assert.Equal("playback on \"Headphones\" stopped responding after 8.0 s",
            new PlaybackFailedException("Headphones", TimeSpan.FromSeconds(8), null).Message);
}
