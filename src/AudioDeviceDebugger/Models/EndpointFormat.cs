using System.Buffers.Binary;

namespace AudioDeviceDebugger.Models;

/// <summary>
/// An endpoint's shared-mode format — what the Windows Sound control panel's Advanced tab calls "Default Format": the
/// sample rate and bit depth the audio engine runs the device at. Read from and written as WAVEFORMATEXTENSIBLE bytes
/// (see <c>PolicyConfigClient.GetDeviceFormat</c> / <c>SetDeviceFormat</c>).
/// </summary>
public sealed record EndpointFormat(int SampleRate, int ContainerBits, int ValidBits, int Channels, uint ChannelMask, bool IsFloat)
{
    private const ushort WaveFormatPcm = 1, WaveFormatIeeeFloat = 3, WaveFormatExtensible = 0xFFFE;
    private const int ExtensibleSize = 40; // WAVEFORMATEX (18 bytes) + 22 extension bytes

    // KSDATAFORMAT_SUBTYPE_PCM / _IEEE_FLOAT.
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>The sample rates offered in the format list (each is checked against the device first).</summary>
    public static IReadOnlyList<int> CandidateRates { get; } =
        [8000, 11025, 16000, 22050, 32000, 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];

    /// <summary>The integer bit depths offered: (container, valid bits); "24 bit" may come packed or in 32 bits.</summary>
    public static IReadOnlyList<(int Container, int Valid)> CandidateDepths { get; } = [(16, 16), (24, 24), (32, 24), (32, 32)];

    /// <summary>"24 bit, 48000 Hz", as Windows writes it.</summary>
    public string Label => $"{ValidBits} bit{(IsFloat ? " float" : "")}, {SampleRate} Hz";

    /// <summary>The same entry of the format list: rate, depth and sample type (the container may differ).</summary>
    public bool SameChoiceAs(EndpointFormat? other) =>
        other is not null && other.SampleRate == SampleRate && other.ValidBits == ValidBits && other.IsFloat == IsFloat;

    /// <summary>This format at another rate and integer bit depth, same channels.</summary>
    public EndpointFormat With(int sampleRate, int containerBits, int validBits) =>
        this with { SampleRate = sampleRate, ContainerBits = containerBits, ValidBits = validBits, IsFloat = false };

    /// <summary>The audio engine's mix format for this device format: 32-bit float at the same rate and channels.</summary>
    public EndpointFormat ToMixFormat() => this with { ContainerBits = 32, ValidBits = 32, IsFloat = true };

    /// <summary>Parses WAVEFORMATEX / WAVEFORMATEXTENSIBLE bytes; null for anything that isn't PCM or float.</summary>
    public static EndpointFormat? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16) return null;
        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
        if (channels == 0 || rate <= 0 || bits == 0) return null;

        switch (tag)
        {
            case WaveFormatPcm:
                return new EndpointFormat(rate, bits, bits, channels, 0, false);
            case WaveFormatIeeeFloat:
                return new EndpointFormat(rate, bits, bits, channels, 0, true);
            case WaveFormatExtensible when bytes.Length >= ExtensibleSize:
                int valid = BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]);
                uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]);
                var subtype = new Guid(bytes.Slice(24, 16));
                if (subtype != SubtypePcm && subtype != SubtypeFloat) return null;
                return new EndpointFormat(rate, bits, valid == 0 ? bits : valid, channels, mask, subtype == SubtypeFloat);
            default:
                return null;
        }
    }

    /// <summary>WAVEFORMATEXTENSIBLE bytes for this format.</summary>
    public byte[] ToBytes()
    {
        var bytes = new byte[ExtensibleSize];
        var span = bytes.AsSpan();
        int blockAlign = Channels * ContainerBits / 8;
        BinaryPrimitives.WriteUInt16LittleEndian(span, WaveFormatExtensible);
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], (ushort)Channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], SampleRate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..], (ushort)ContainerBits);
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], ExtensibleSize - 18);
        BinaryPrimitives.WriteUInt16LittleEndian(span[18..], (ushort)ValidBits);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], ChannelMask);
        (IsFloat ? SubtypeFloat : SubtypePcm).TryWriteBytes(span[24..]);
        return bytes;
    }

    /// <summary>The list entries for the formats a device accepted: one per rate and depth, sorted by depth then rate
    /// (like the Advanced tab). Where both 24-in-24 and 24-in-32 work, the one matching <paramref name="current"/> is
    /// kept, else the first.</summary>
    public static IReadOnlyList<EndpointFormat> Distinct(IEnumerable<EndpointFormat> supported, EndpointFormat? current) =>
        supported
            .GroupBy(f => (f.ValidBits, f.IsFloat, f.SampleRate))
            .Select(g => g.FirstOrDefault(f => f.ContainerBits == current?.ContainerBits) ?? g.First())
            .OrderBy(f => f.IsFloat).ThenBy(f => f.ValidBits).ThenBy(f => f.SampleRate)
            .ToList();
}
