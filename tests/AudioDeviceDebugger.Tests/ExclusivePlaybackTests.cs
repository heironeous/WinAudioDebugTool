using System.Buffers.Binary;
using System.Runtime.InteropServices;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class ExclusivePlaybackTests
{
    [Fact]
    public void Encode_16bit_pcm_writes_clamped_little_endian_shorts()
    {
        var fmt = new EndpointFormat(48000, 16, 16, 2, 3, IsFloat: false);
        var dst = new byte[8];
        int written = SampleFormatEncoder.Encode([0f, 1f, -1f, 1.5f], fmt, dst);

        Assert.Equal(8, written);
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(dst.AsSpan(0, 2)));
        Assert.Equal(32767, BinaryPrimitives.ReadInt16LittleEndian(dst.AsSpan(2, 2)));
        Assert.Equal(-32767, BinaryPrimitives.ReadInt16LittleEndian(dst.AsSpan(4, 2)));
        Assert.Equal(32767, BinaryPrimitives.ReadInt16LittleEndian(dst.AsSpan(6, 2)));
    }

    [Fact]
    public void Encode_24bit_packed_pcm_writes_three_bytes_per_sample()
    {
        var fmt = new EndpointFormat(48000, 24, 24, 1, 0, IsFloat: false);
        var dst = new byte[9];
        int written = SampleFormatEncoder.Encode([0f, 1f, -1f], fmt, dst);

        Assert.Equal(9, written);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00 }, dst[0..3]);
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0x7F }, dst[3..6]); // +8388607
        Assert.Equal(new byte[] { 0x01, 0x00, 0x80 }, dst[6..9]); // -8388607
    }

    [Fact]
    public void Encode_24_in_32_pcm_left_aligns_valid_bits_with_zero_low_byte()
    {
        var fmt = new EndpointFormat(96000, 32, 24, 1, 0, IsFloat: false);
        var dst = new byte[8];
        int written = SampleFormatEncoder.Encode([1f, -1f], fmt, dst);

        Assert.Equal(8, written);
        Assert.Equal(0, dst[0]);
        Assert.Equal(8_388_607 << 8, BinaryPrimitives.ReadInt32LittleEndian(dst.AsSpan(0, 4)));
        Assert.Equal(0, dst[4]);
        Assert.Equal((-8_388_607) << 8, BinaryPrimitives.ReadInt32LittleEndian(dst.AsSpan(4, 4)));
    }

    [Fact]
    public void Encode_32bit_int_and_32bit_float_roundtrip()
    {
        var fmtInt = new EndpointFormat(48000, 32, 32, 1, 0, IsFloat: false);
        var dstInt = new byte[8];
        SampleFormatEncoder.Encode([1f, 0f], fmtInt, dstInt);
        Assert.Equal(int.MaxValue, BinaryPrimitives.ReadInt32LittleEndian(dstInt.AsSpan(0, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(dstInt.AsSpan(4, 4)));

        var fmtFloat = new EndpointFormat(48000, 32, 32, 1, 0, IsFloat: true);
        var dstFloat = new byte[8];
        SampleFormatEncoder.Encode([0.25f, -2.0f], fmtFloat, dstFloat);
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(dstFloat.AsSpan(0, 4)), precision: 5);
        Assert.Equal(-1.0f, BinaryPrimitives.ReadSingleLittleEndian(dstFloat.AsSpan(4, 4)), precision: 5);
    }

    [Theory]
    [InlineData(480u, 48000, 100_000L)]
    [InlineData(448u, 44100, 101_587L)]
    [InlineData(1024u, 96000, 106_667L)]
    public void AlignedPeriod100Ns_computes_exact_wasapi_period(uint frames, int rate, long expected) =>
        Assert.Equal(expected, SampleFormatEncoder.AlignedPeriod100Ns(frames, rate));

    [Fact]
    public void AudioErrorText_describes_exclusive_mode_hresults()
    {
        var unsupported = new COMException("fmt", AudioErrorText.UnsupportedFormat);
        var notAligned = new COMException("align", AudioErrorText.BufferSizeNotAligned);
        var rawUnsupported = new COMException("raw", AudioErrorText.RawModeUnsupported);
        Assert.Contains("AUDCLNT_E_UNSUPPORTED_FORMAT", AudioErrorText.Describe(unsupported));
        Assert.Contains("AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED", AudioErrorText.Describe(notAligned));
        Assert.Contains("AUDCLNT_E_RAW_MODE_UNSUPPORTED", AudioErrorText.Describe(rawUnsupported));
    }
}
