using System.Reflection;
using System.Runtime.InteropServices;
using AudioDeviceDebugger.Models;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Pure-DSP + optional Windows SAPI signal generator for output and per-channel testing:
/// 1 kHz reference sine, 20 Hz–20 kHz log sweep, pink noise, stereo polarity/phase test, and spoken channel labels.
/// </summary>
public static class TestSignalGenerator
{
    public static readonly TimeSpan SineDuration = TimeSpan.FromSeconds(3.0);
    public static readonly TimeSpan SweepDuration = TimeSpan.FromSeconds(5.0);
    public static readonly TimeSpan PinkNoiseDuration = TimeSpan.FromSeconds(4.0);
    public static readonly TimeSpan PolarityPhaseDuration = TimeSpan.FromSeconds(2.0);
    public static readonly TimeSpan PolarityGapDuration = TimeSpan.FromSeconds(0.4);

    /// <summary>Creates an <see cref="ISampleProvider"/> matching <paramref name="mixFormat"/> for the requested signal.</summary>
    public static (ISampleProvider Provider, TimeSpan Duration) CreateOutputProvider(
        OutputTestSignal signal,
        WaveFormat mixFormat,
        IReadOnlyList<SpeakerChannel>? layout = null,
        bool trySapi = true)
    {
        int sr = mixFormat.SampleRate;
        int ch = Math.Max(1, mixFormat.Channels);
        var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(sr, ch);

        switch (signal)
        {
            case OutputTestSignal.Music:
                return (TestMusic.Create(mixFormat), TestMusic.Duration);

            case OutputTestSignal.Sine1kHz:
            {
                float[] mono = GenerateSineMono(sr, 1000.0, SineDuration);
                return (FromInterleaved(BroadcastMono(mono, ch), floatFormat), SineDuration);
            }

            case OutputTestSignal.FrequencySweep:
            {
                float[] mono = GenerateLogSweepMono(sr, 20.0, 20_000.0, SweepDuration);
                return (FromInterleaved(BroadcastMono(mono, ch), floatFormat), SweepDuration);
            }

            case OutputTestSignal.PinkNoise:
            {
                float[] mono = GeneratePinkNoiseMono(sr, PinkNoiseDuration);
                return (FromInterleaved(BroadcastMono(mono, ch), floatFormat), PinkNoiseDuration);
            }

            case OutputTestSignal.StereoPolarity:
            {
                var (left, right) = GeneratePolarityStereo(sr, PolarityPhaseDuration, PolarityGapDuration);
                float[] interleaved = new float[left.Length * ch];
                for (int i = 0; i < left.Length; i++)
                {
                    int o = i * ch;
                    if (ch == 1)
                    {
                        interleaved[o] = left[i];
                    }
                    else
                    {
                        interleaved[o] = left[i];
                        interleaved[o + 1] = right[i];
                    }
                }
                var duration = TimeSpan.FromSeconds((double)left.Length / sr);
                return (FromInterleaved(interleaved, floatFormat), duration);
            }

            case OutputTestSignal.SpokenChannelLabels:
            {
                var channels = layout ?? ChannelLayout.Describe(mixFormat, isOutput: true);
                int gapFrames = (int)(0.3 * sr);
                var segments = new List<ChannelSegmentsSampleProvider.Segment>(ch);
                for (int i = 0; i < ch; i++)
                {
                    string spoken = SpokenNameForChannel(channels, i, ch);
                    float[] mono = GenerateSpokenChannelMono(spoken, sr, channelIndex: i, trySapi: trySapi);
                    segments.Add(new ChannelSegmentsSampleProvider.Segment(i, mono, gapFrames));
                }
                var provider = new ChannelSegmentsSampleProvider(segments, sr, ch, routeToAllChannels: false);
                var duration = TimeSpan.FromSeconds((double)provider.TotalFrames / sr);
                return (provider, duration);
            }

            default:
                return (TestMusic.Create(mixFormat), TestMusic.Duration);
        }
    }

    /// <summary>Generates a mono buffer for a single speaker channel test (used by per-channel play and Cycle all).</summary>
    public static float[] GenerateChannelMono(
        OutputTestSignal signal,
        int sampleRate,
        TimeSpan duration,
        SpeakerChannel channel,
        int channelCount = 2,
        bool trySapi = true)
    {
        return signal switch
        {
            OutputTestSignal.Sine1kHz => GenerateSineMono(sampleRate, channel.IsLfe ? 80.0 : 1000.0, duration),
            OutputTestSignal.FrequencySweep => GenerateLogSweepMono(sampleRate, 20.0, channel.IsLfe ? 160.0 : 20_000.0, duration),
            OutputTestSignal.PinkNoise => channel.IsLfe
                ? ApplyLfeLowPass(GeneratePinkNoiseMono(sampleRate, duration), sampleRate)
                : GeneratePinkNoiseMono(sampleRate, duration),
            OutputTestSignal.StereoPolarity => GeneratePolarityMono(sampleRate, duration, invert: channel.Index % 2 == 1),
            OutputTestSignal.SpokenChannelLabels => GenerateSpokenChannelMono(
                SpokenNameForSingle(channel, channelCount), sampleRate, channel.Index, trySapi),
            _ => GenerateSineMono(sampleRate, 1000.0, duration),
        };
    }

    private static float[] ApplyLfeLowPass(float[] signal, int sampleRate)
    {
        if (signal.Length == 0 || sampleRate <= 240) return signal;
        var stage1 = NAudio.Dsp.BiQuadFilter.LowPassFilter(sampleRate, 120f, 0.707f);
        var stage2 = NAudio.Dsp.BiQuadFilter.LowPassFilter(sampleRate, 120f, 0.707f);
        float peak = 1e-6f;
        for (int i = 0; i < signal.Length; i++)
        {
            signal[i] = stage2.Transform(stage1.Transform(signal[i]));
            peak = Math.Max(peak, Math.Abs(signal[i]));
        }
        float gain = Math.Min(1f, 0.35f / peak);
        for (int i = 0; i < signal.Length; i++) signal[i] *= gain;
        ApplyCosineFades(signal, sampleRate);
        return signal;
    }

    /// <summary>Generates a pure sine wave with smooth cosine fade-in/out.</summary>
    public static float[] GenerateSineMono(int sampleRate, double frequencyHz, TimeSpan duration, float amplitude = 0.25f)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        int frames = Math.Max(1, (int)Math.Round(duration.TotalSeconds * sampleRate));
        double clampedFreq = Math.Clamp(frequencyHz, 1.0, Math.Max(1.0, sampleRate * 0.45));
        var samples = new float[frames];
        double step = 2.0 * Math.PI * clampedFreq / sampleRate;
        for (int i = 0; i < frames; i++)
        {
            samples[i] = (float)(amplitude * Math.Sin(step * i));
        }
        ApplyCosineFades(samples, sampleRate);
        return samples;
    }

    /// <summary>Generates a phase-continuous logarithmic frequency sweep from <paramref name="startHz"/> to <paramref name="endHz"/>.</summary>
    public static float[] GenerateLogSweepMono(int sampleRate, double startHz, double endHz, TimeSpan duration, float amplitude = 0.25f)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        int frames = Math.Max(1, (int)Math.Round(duration.TotalSeconds * sampleRate));
        double maxLow = Math.Max(10.0, sampleRate * 0.4);
        double f0 = Math.Clamp(startHz, 10.0, maxLow);
        double maxHigh = Math.Max(f0 + 1.0, sampleRate * 0.45);
        double f1 = Math.Clamp(endHz, f0 + 1.0, maxHigh);
        double totalSeconds = (double)frames / sampleRate;
        double ratio = f1 / f0;
        double lnRatio = Math.Log(ratio);

        var samples = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double phase = 2.0 * Math.PI * f0 * totalSeconds / lnRatio * (Math.Pow(ratio, t / totalSeconds) - 1.0);
            samples[i] = (float)(amplitude * Math.Sin(phase));
        }
        ApplyCosineFades(samples, sampleRate);
        return samples;
    }

    /// <summary>Generates Paul Kellet's −3 dB/octave pink noise, DC-removed and RMS-normalized.</summary>
    public static float[] GeneratePinkNoiseMono(int sampleRate, TimeSpan duration, float targetRms = 0.16f, int seed = 20261210)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        int frames = Math.Max(1, (int)Math.Round(duration.TotalSeconds * sampleRate));
        var rng = new Random(seed);
        var samples = new float[frames];

        double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
        double sum = 0;
        for (int i = 0; i < frames; i++)
        {
            double white = rng.NextDouble() * 2.0 - 1.0;
            b0 = 0.99886 * b0 + white * 0.0555179;
            b1 = 0.99332 * b1 + white * 0.0750759;
            b2 = 0.96900 * b2 + white * 0.1538520;
            b3 = 0.86650 * b3 + white * 0.3104856;
            b4 = 0.55000 * b4 + white * 0.5329522;
            b5 = -0.7616 * b5 - white * 0.0168980;
            double pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + white * 0.5362;
            b6 = white * 0.115926;
            samples[i] = (float)pink;
            sum += pink;
        }

        double mean = sum / frames;
        double sumSq = 0;
        for (int i = 0; i < frames; i++)
        {
            double centered = samples[i] - mean;
            samples[i] = (float)centered;
            sumSq += centered * centered;
        }

        double rms = Math.Sqrt(sumSq / frames);
        if (rms > 1e-9)
        {
            float gain = (float)(targetRms / rms);
            for (int i = 0; i < frames; i++)
            {
                samples[i] = Math.Clamp(samples[i] * gain, -0.92f, 0.92f);
            }
        }

        ApplyCosineFades(samples, sampleRate);
        return samples;
    }

    /// <summary>
    /// Generates a stereo polarity / phase test: first <paramref name="phaseDuration"/> is in-phase (L = +R, focused center),
    /// followed by a short silence gap, then <paramref name="phaseDuration"/> out-of-phase (L = −R, wide/hollow cancellation).
    /// </summary>
    public static (float[] Left, float[] Right) GeneratePolarityStereo(
        int sampleRate,
        TimeSpan phaseDuration,
        TimeSpan gapDuration,
        float amplitude = 0.25f)
    {
        float[] segment = GeneratePolarityMono(sampleRate, phaseDuration, invert: false, amplitude);
        int gapFrames = Math.Max(0, (int)Math.Round(gapDuration.TotalSeconds * sampleRate));
        int total = segment.Length * 2 + gapFrames;

        var left = new float[total];
        var right = new float[total];

        // First half: in-phase (L == +R).
        Array.Copy(segment, 0, left, 0, segment.Length);
        Array.Copy(segment, 0, right, 0, segment.Length);

        // Second half: inverted polarity on Right (L == -R).
        int secondStart = segment.Length + gapFrames;
        for (int i = 0; i < segment.Length; i++)
        {
            left[secondStart + i] = segment[i];
            right[secondStart + i] = -segment[i];
        }

        return (left, right);
    }

    private static float[] GeneratePolarityMono(int sampleRate, TimeSpan duration, bool invert, float amplitude = 0.25f)
    {
        int frames = Math.Max(1, (int)Math.Round(duration.TotalSeconds * sampleRate));
        var samples = new float[frames];
        float sign = invert ? -1f : 1f;
        // Pulsed warm harmonic tone (220 Hz + 440 Hz + 660 Hz): phase cancellation is unmistakable on speakers & headphones.
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double env = 0.65 + 0.35 * Math.Sin(2.0 * Math.PI * 2.5 * t);
            double wave = 0.60 * Math.Sin(2.0 * Math.PI * 220.0 * t)
                        + 0.28 * Math.Sin(2.0 * Math.PI * 440.0 * t)
                        + 0.12 * Math.Sin(2.0 * Math.PI * 660.0 * t);
            samples[i] = (float)(sign * amplitude * env * wave);
        }
        ApplyCosineFades(samples, sampleRate);
        return samples;
    }

    /// <summary>
    /// Generates a spoken channel label ("Left", "Right", "Center", …) via built-in Windows SAPI when available,
    /// falling back to a distinct pitched two-syllable vocal-formant cue if no SAPI voice is present.
    /// </summary>
    public static float[] GenerateSpokenChannelMono(string label, int sampleRate, int channelIndex = 0, bool trySapi = true)
    {
        if (trySapi && TrySynthesizeWithSapi(label, sampleRate, out float[]? spoken) && spoken is { Length: > 0 })
        {
            ApplyCosineFades(spoken, sampleRate, fadeMs: 8);
            return spoken;
        }

        return GenerateFallbackChannelCue(sampleRate, channelIndex);
    }

    private static string SpokenNameForChannel(IReadOnlyList<SpeakerChannel> layout, int index, int totalChannels)
    {
        if (totalChannels == 2)
            return index == 0 ? "Left" : "Right";
        if (index < layout.Count && !string.IsNullOrWhiteSpace(layout[index].LongName))
            return layout[index].LongName;
        return $"Channel {index + 1}";
    }

    private static string SpokenNameForSingle(SpeakerChannel channel, int totalChannels)
    {
        if (totalChannels == 2 && channel.Index is 0 or 1)
            return channel.Index == 0 ? "Left" : "Right";
        return string.IsNullOrWhiteSpace(channel.LongName) ? $"Channel {channel.Index + 1}" : channel.LongName;
    }

    private static bool TrySynthesizeWithSapi(string text, int targetSampleRate, out float[]? samples)
    {
        samples = null;
        object? voice = null;
        object? memStream = null;
        object? audioFormat = null;
        try
        {
            var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            var streamType = Type.GetTypeFromProgID("SAPI.SpMemoryStream");
            if (voiceType is null || streamType is null) return false;

            voice = Activator.CreateInstance(voiceType);
            memStream = Activator.CreateInstance(streamType);
            if (voice is null || memStream is null) return false;

            // Default SpMemoryStream format is 22050 Hz, 16-bit mono PCM (SAFT22kHz16BitMono = 22).
            const int SapiSampleRate = 22050;
            audioFormat = streamType.InvokeMember("Format", BindingFlags.GetProperty, null, memStream, null);
            if (audioFormat is not null)
            {
                audioFormat.GetType().InvokeMember("Type", BindingFlags.SetProperty, null, audioFormat, [22]);
            }

            voiceType.InvokeMember("AudioOutputStream", BindingFlags.SetProperty, null, voice, [memStream]);
            voiceType.InvokeMember("Rate", BindingFlags.SetProperty, null, voice, [0]);
            voiceType.InvokeMember("Volume", BindingFlags.SetProperty, null, voice, [95]);
            voiceType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, [text, 0]);

            object? dataObj = streamType.InvokeMember("GetData", BindingFlags.InvokeMethod, null, memStream, null);
            if (dataObj is not byte[] pcmBytes || pcmBytes.Length < 4) return false;

            int srcSamples = pcmBytes.Length / 2;
            var mono22k = new float[srcSamples];
            for (int i = 0; i < srcSamples; i++)
            {
                short s = (short)(pcmBytes[i * 2] | (pcmBytes[i * 2 + 1] << 8));
                mono22k[i] = s / 32768f * 0.75f;
            }

            samples = ResampleLinear(mono22k, SapiSampleRate, targetSampleRate);
            return samples.Length > 0;
        }
        catch
        {
            samples = null;
            return false;
        }
        finally
        {
            if (audioFormat is not null && Marshal.IsComObject(audioFormat)) Marshal.ReleaseComObject(audioFormat);
            if (voice is not null && Marshal.IsComObject(voice)) Marshal.ReleaseComObject(voice);
            if (memStream is not null && Marshal.IsComObject(memStream)) Marshal.ReleaseComObject(memStream);
        }
    }

    /// <summary>Distinctive pitched formant cue used when SAPI voices are unavailable or disabled.</summary>
    internal static float[] GenerateFallbackChannelCue(int sampleRate, int channelIndex)
    {
        int frames = Math.Max(1, (int)(0.75 * sampleRate));
        var samples = new float[frames];
        // Distinct base pitch per channel (Left ~330 Hz, Right ~440 Hz, Center ~523 Hz, etc.) with double-chime envelope.
        double[] pitches = [329.63, 440.0, 523.25, 110.0, 587.33, 659.25, 698.46, 783.99];
        double f0 = pitches[Math.Abs(channelIndex) % pitches.Length];

        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double env = Math.Exp(-t * 4.2) * (1.0 - Math.Exp(-t * 60.0));
            double wave = 0.65 * Math.Sin(2.0 * Math.PI * f0 * t)
                        + 0.25 * Math.Sin(2.0 * Math.PI * f0 * 2.0 * t)
                        + 0.10 * Math.Sin(2.0 * Math.PI * f0 * 3.0 * t);
            samples[i] = (float)(0.28 * env * wave);
        }
        ApplyCosineFades(samples, sampleRate);
        return samples;
    }

    internal static float[] ResampleLinear(float[] source, int sourceRate, int targetRate)
    {
        if (source.Length == 0 || sourceRate <= 0 || targetRate <= 0) return Array.Empty<float>();
        if (sourceRate == targetRate) return source;

        int targetLength = Math.Max(1, (int)Math.Round((double)source.Length * targetRate / sourceRate));
        var output = new float[targetLength];
        double ratio = (double)sourceRate / targetRate;
        for (int i = 0; i < targetLength; i++)
        {
            double srcPos = i * ratio;
            int idx = (int)srcPos;
            double frac = srcPos - idx;
            float a = source[Math.Min(idx, source.Length - 1)];
            float b = source[Math.Min(idx + 1, source.Length - 1)];
            output[i] = (float)(a + (b - a) * frac);
        }
        return output;
    }

    private static float[] BroadcastMono(float[] mono, int channels)
    {
        if (channels == 1) return mono;
        var interleaved = new float[mono.Length * channels];
        for (int i = 0; i < mono.Length; i++)
        {
            float v = mono[i];
            int o = i * channels;
            for (int c = 0; c < channels; c++) interleaved[o + c] = v;
        }
        return interleaved;
    }

    private static void ApplyCosineFades(float[] samples, int sampleRate, double fadeMs = 15.0)
    {
        int fade = Math.Min(samples.Length / 4, Math.Max(1, (int)(sampleRate * fadeMs / 1000.0)));
        for (int i = 0; i < fade; i++)
        {
            float w = (float)(0.5 * (1.0 - Math.Cos(Math.PI * i / fade)));
            samples[i] *= w;
            samples[samples.Length - 1 - i] *= w;
        }
    }

    private static ISampleProvider FromInterleaved(float[] samples, WaveFormat format) =>
        new BufferSampleProvider(samples, format);

    private sealed class BufferSampleProvider(float[] samples, WaveFormat format) : ISampleProvider
    {
        private int _position;
        public WaveFormat WaveFormat { get; } = format;

        public int Read(float[] buffer, int offset, int count)
        {
            int available = Math.Min(count, samples.Length - _position);
            if (available <= 0) return 0;
            Array.Copy(samples, _position, buffer, offset, available);
            _position += available;
            return available;
        }
    }
}
