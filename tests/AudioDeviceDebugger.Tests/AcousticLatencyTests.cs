using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class AcousticLatencyTests
{
    [Theory]
    [InlineData(48000, 12.5)]
    [InlineData(48000, 42.0)]
    [InlineData(48000, 185.0)]
    [InlineData(16000, 65.0)]
    public void FindChirpDelay_recovers_exact_delay_in_noisy_recording(int sampleRate, double trueDelayMs)
    {
        float[] chirp = AcousticChirpMatcher.GenerateChirp(sampleRate);
        int baselineFrames = sampleRate / 5; // 200 ms baseline
        int delayFrames = (int)Math.Round(sampleRate * (trueDelayMs / 1000.0));
        int totalFrames = baselineFrames + delayFrames + chirp.Length + sampleRate / 5;

        var rng = new Random(123);
        var recorded = new float[totalFrames];
        for (int i = 0; i < totalFrames; i++)
        {
            recorded[i] = (float)((rng.NextDouble() * 2.0 - 1.0) * 0.005); // room noise
        }
        // Inject attenuated acoustic echo at exact delay.
        for (int i = 0; i < chirp.Length; i++)
        {
            recorded[baselineFrames + delayFrames + i] += chirp[i] * 0.25f;
        }

        var match = AcousticChirpMatcher.FindChirpDelay(recorded, chirp, sampleRate, baselineFrames, (int)(sampleRate * 0.5));

        Assert.True(match.Detected);
        Assert.InRange(match.DelayMs, trueDelayMs - 1.5, trueDelayMs + 1.5);
        Assert.True(match.CorrelationPeak > 0.7);
    }

    [Fact]
    public void FindChirpDelay_returns_not_detected_for_noise_without_chirp()
    {
        int sr = 48000;
        float[] chirp = AcousticChirpMatcher.GenerateChirp(sr);
        var rng = new Random(99);
        var noise = new float[sr];
        for (int i = 0; i < noise.Length; i++) noise[i] = (float)((rng.NextDouble() * 2.0 - 1.0) * 0.02);

        var match = AcousticChirpMatcher.FindChirpDelay(noise, chirp, sr, sr / 5, sr / 2);

        Assert.False(match.Detected);
    }

    [Theory]
    [InlineData(6.0, "Under 10 ms")]
    [InlineData(25.0, "20–35 ms")]
    [InlineData(60.0, "ITU-R BT.1359")]
    [InlineData(450.0, "ITU-T G.114")]
    public void ExplainLatency_gives_appropriate_threshold_guidance(double ms, string expectedSubstring) =>
        Assert.Contains(expectedSubstring, AcousticChirpMatcher.ExplainLatency(ms));
}
