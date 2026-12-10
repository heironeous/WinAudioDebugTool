using System.IO;
using System.Text;
using AudioDeviceDebugger.Models;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

/// <summary>Exports recorded mic takes (<see cref="RecordedTake"/>) to standard 16-bit PCM WAV files for sharing
/// in IT or vendor bug reports.</summary>
public static class TakeWavExporter
{
    /// <summary>Writes <paramref name="take"/> as a standard 16-bit PCM WAV file at <paramref name="path"/>.</summary>
    public static void WriteWav(RecordedTake take, string path)
    {
        ArgumentNullException.ThrowIfNull(take);
        var format = new WaveFormat(take.SampleRate, 16, take.Channels);
        using var writer = new WaveFileWriter(path, format);
        WriteSamples(take, writer);
    }

    /// <summary>Writes <paramref name="take"/> as 16-bit PCM WAV bytes into <paramref name="destination"/> (leaves stream open).</summary>
    public static void WriteWav(RecordedTake take, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(take);
        var format = new WaveFormat(take.SampleRate, 16, take.Channels);
        using var writer = new WaveFileWriter(new KeepOpenStream(destination), format);
        WriteSamples(take, writer);
    }

    private static void WriteSamples(RecordedTake take, WaveFileWriter writer)
    {
        // Write in chunks to avoid allocating a giant temporary buffer for long takes.
        const int chunkSamples = 16384;
        float[] samples = take.Interleaved;
        byte[] pcm = new byte[chunkSamples * 2];
        int offset = 0;
        while (offset < samples.Length)
        {
            int count = Math.Min(chunkSamples, samples.Length - offset);
            for (int i = 0; i < count; i++)
            {
                float clamped = Math.Clamp(samples[offset + i], -1f, 1f);
                short s16 = (short)Math.Round(clamped * short.MaxValue);
                pcm[i * 2] = (byte)(s16 & 0xFF);
                pcm[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
            }
            writer.Write(pcm, 0, count * 2);
            offset += count;
        }
        writer.Flush();
    }

    /// <summary>Builds a clean, filesystem-safe default filename such as <c>Jabra-Link-390-Raw-20261209-143000.wav</c>.</summary>
    public static string SuggestedFileName(string deviceName, CaptureMode mode, DateTime recordedAt)
    {
        string safeDevice = Sanitize(deviceName);
        string modeName = Sanitize(CaptureModeText.Name(mode));
        return $"{safeDevice}-{modeName}-{recordedAt:yyyyMMdd-HHmmss}.wav";
    }

    private static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "mic";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        bool lastDash = false;
        foreach (char c in name.Trim())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0 && (char.IsWhiteSpace(c) || c == '-' || c == '_' || invalid.Contains(c) || !char.IsLetterOrDigit(c)))
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        string result = sb.ToString().Trim('-');
        if (result.Length > 48) result = result[..48].TrimEnd('-');
        return string.IsNullOrEmpty(result) ? "mic" : result;
    }

    private sealed class KeepOpenStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
