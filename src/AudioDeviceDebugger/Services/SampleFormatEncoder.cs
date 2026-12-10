using System.Buffers.Binary;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Encodes normalized float samples (-1..+1) into the exact wire sample layout of an <see cref="EndpointFormat"/>
/// (16-bit PCM, 24-bit packed PCM, 24-in-32 PCM, 32-bit PCM, or 32-bit IEEE float) for direct WASAPI
/// <c>IAudioRenderClient</c> rendering (exclusive-mode and raw playback).
/// </summary>
public static class SampleFormatEncoder
{
    public static int BytesPerSample(EndpointFormat format) => format.ContainerBits / 8;

    public static int FrameSizeBytes(EndpointFormat format) => format.Channels * BytesPerSample(format);

    /// <summary>
    /// Computes the exact 100-ns aligned buffer period required by WASAPI exclusive-mode retry when
    /// <c>IAudioClient::Initialize</c> returns <c>AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED</c>.
    /// </summary>
    public static long AlignedPeriod100Ns(uint bufferFrames, int sampleRate)
    {
        if (bufferFrames == 0) throw new ArgumentOutOfRangeException(nameof(bufferFrames));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        return (long)((10_000_000.0 * bufferFrames / sampleRate) + 0.5);
    }

    /// <summary>Encodes interleaved float samples into <paramref name="destination"/>, returning bytes written.</summary>
    public static int Encode(ReadOnlySpan<float> samples, EndpointFormat format, Span<byte> destination)
    {
        int bps = BytesPerSample(format);
        int needed = samples.Length * bps;
        if (destination.Length < needed)
            throw new ArgumentException($"Destination buffer too small: need {needed} bytes, got {destination.Length}.", nameof(destination));

        if (format.IsFloat && format.ContainerBits == 32)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(i * 4, 4), Math.Clamp(samples[i], -1f, 1f));
            }
            return needed;
        }

        if (!format.IsFloat && format.ContainerBits == 16)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                float clamped = Math.Clamp(samples[i], -1f, 1f);
                short val = (short)Math.Clamp((int)Math.Round(clamped * 32767f), short.MinValue, short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), val);
            }
            return needed;
        }

        if (!format.IsFloat && format.ContainerBits == 24)
        {
            const int max24 = 8_388_607;
            const int min24 = -8_388_608;
            for (int i = 0; i < samples.Length; i++)
            {
                float clamped = Math.Clamp(samples[i], -1f, 1f);
                int val = Math.Clamp((int)Math.Round(clamped * max24), min24, max24);
                int off = i * 3;
                destination[off] = (byte)(val & 0xFF);
                destination[off + 1] = (byte)((val >> 8) & 0xFF);
                destination[off + 2] = (byte)((val >> 16) & 0xFF);
            }
            return needed;
        }

        if (!format.IsFloat && format.ContainerBits == 32)
        {
            if (format.ValidBits == 24)
            {
                // 24-bit valid samples left-aligned inside a 32-bit container (MSB aligned, low 8 bits zero).
                const int max24 = 8_388_607;
                const int min24 = -8_388_608;
                for (int i = 0; i < samples.Length; i++)
                {
                    float clamped = Math.Clamp(samples[i], -1f, 1f);
                    int val24 = Math.Clamp((int)Math.Round(clamped * max24), min24, max24);
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), val24 << 8);
                }
            }
            else
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    float clamped = Math.Clamp(samples[i], -1f, 1f);
                    double scaled = clamped * 2_147_483_647.0;
                    int val32 = scaled >= int.MaxValue ? int.MaxValue
                        : scaled <= int.MinValue ? int.MinValue
                        : (int)Math.Round(scaled);
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), val32);
                }
            }
            return needed;
        }

        throw new NotSupportedException($"Unsupported sample format: {format.Label} (container {format.ContainerBits}-bit).");
    }
}
