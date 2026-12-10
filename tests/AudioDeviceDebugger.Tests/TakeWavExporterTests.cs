using System.IO;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using AudioDeviceDebugger.ViewModels;
using NAudio.Wave;

namespace AudioDeviceDebugger.Tests;

public sealed class TakeWavExporterTests
{
    [Fact]
    public void WriteWav_writes_valid_16bit_pcm_wav_readable_by_naudio()
    {
        // 48 kHz stereo, 480 frames (10 ms), including out-of-range sample to verify clipping clamp.
        int sr = 48000, ch = 2, frames = 480;
        var samples = new float[frames * ch];
        for (int f = 0; f < frames; f++)
        {
            float v = (float)Math.Sin(2 * Math.PI * 1000 * f / sr) * 0.5f;
            samples[f * 2] = v;
            samples[f * 2 + 1] = -v;
        }
        samples[0] = 1.5f;  // should clamp to +1.0
        samples[1] = -1.5f; // should clamp to -1.0

        var take = new RecordedTake(samples, ch, sr, CaptureMode.Raw);
        using var ms = new MemoryStream();
        TakeWavExporter.WriteWav(take, ms);

        ms.Position = 0;
        using var reader = new WaveFileReader(ms);
        Assert.Equal(sr, reader.WaveFormat.SampleRate);
        Assert.Equal(ch, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal(frames, reader.SampleCount);

        float[] frame0 = reader.ReadNextSampleFrame();
        Assert.InRange(frame0[0], 0.99f, 1.0f);
        Assert.InRange(frame0[1], -1.0f, -0.99f);
    }

    [Fact]
    public void SuggestedFileName_sanitizes_device_name_and_includes_mode_and_timestamp()
    {
        string name = TakeWavExporter.SuggestedFileName("Microphone (Jabra Link 390 / USB:1)", CaptureMode.Communications,
            new DateTime(2026, 12, 9, 14, 5, 6));
        Assert.Equal("Microphone-Jabra-Link-390-USB-1-Call-20261209-140506.wav", name);
    }

    [Fact]
    public void RecordingDurationLabel_formats_seconds_and_manual_stop()
    {
        Assert.Equal("3 s", MainViewModel.FormatRecordingDuration(3));
        Assert.Equal("5 s", MainViewModel.FormatRecordingDuration(5));
        Assert.Equal("10 s", MainViewModel.FormatRecordingDuration(10));
        Assert.Equal("Manual stop", MainViewModel.FormatRecordingDuration(0));
    }

    [Fact]
    public void Loopback_mode_formats_label_filename_and_take_row()
    {
        Assert.Equal("Loopback", CaptureModeText.Name(CaptureMode.Loopback));
        Assert.Contains("loopback", CaptureModeText.Description(CaptureMode.Loopback), StringComparison.OrdinalIgnoreCase);

        string name = TakeWavExporter.SuggestedFileName("Speakers (Realtek)", CaptureMode.Loopback,
            new DateTime(2026, 12, 10, 15, 0, 0));
        Assert.Equal("Speakers-Realtek-Loopback-20261210-150000.wav", name);

        var row = new TakeRowViewModel(CaptureMode.Loopback);
        var take = new RecordedTake(new float[960], 2, 48000, CaptureMode.Loopback);
        row.Update(take, null, false, false, true, "Play");
        Assert.Equal("WASAPI loopback", row.EffectsText);
        Assert.NotNull(row.Waveform);
    }

    [Fact]
    public void AppLoopback_mode_formats_label_filename_and_take_row()
    {
        Assert.Equal("App capture", CaptureModeText.Name(CaptureMode.AppLoopback));
        Assert.Contains("process loopback", CaptureModeText.Description(CaptureMode.AppLoopback), StringComparison.OrdinalIgnoreCase);

        string name = TakeWavExporter.SuggestedFileName("Speakers (Realtek)", CaptureMode.AppLoopback,
            new DateTime(2026, 12, 10, 15, 5, 0));
        Assert.Equal("Speakers-Realtek-App-capture-20261210-150500.wav", name);

        var row = new TakeRowViewModel(CaptureMode.AppLoopback);
        var take = new RecordedTake(new float[960], 2, 48000, CaptureMode.AppLoopback);
        row.Update(take, null, false, false, true, "Play");
        Assert.Equal("Process loopback", row.EffectsText);
        Assert.NotNull(row.Waveform);
    }
}
