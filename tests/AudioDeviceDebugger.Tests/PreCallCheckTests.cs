using System.Runtime.InteropServices;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Xunit;

namespace AudioDeviceDebugger.Tests;

public class PreCallCheckTests
{
    private static DeviceInfo MakeDevice(string name, AudioDirection dir, DeviceConnectionState state = DeviceConnectionState.Active) =>
        new() { Id = "{0.0.0.00000000}.{1}", FriendlyName = name, Direction = dir, State = state };

    [Theory]
    [InlineData("Allow", "Allow", true)]
    [InlineData(null, null, true)]
    [InlineData("Deny", "Allow", false)]
    [InlineData("Allow", "Deny", false)]
    [InlineData("Deny", "Deny", false)]
    public void MicrophonePrivacy_evaluates_registry_values(string? master, string? nonPackaged, bool expectedAllowed)
    {
        var status = MicrophonePrivacyService.Evaluate(master, nonPackaged);
        Assert.Equal(expectedAllowed, status.IsAllowedForDesktopApps);
        var item = PreCallEvaluator.EvaluatePrivacy(status);
        Assert.Equal(expectedAllowed ? PreCallSeverity.Pass : PreCallSeverity.Fail, item.Severity);
    }

    [Fact]
    public void EvaluateSpeaker_and_EvaluateMic_flag_missing_muted_and_low_volume()
    {
        var spk = MakeDevice("Headset", AudioDirection.Output);
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateSpeaker(null, null, null).Severity);
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateSpeaker(spk, new EndpointVolumeState(0.5f, true), false).Severity);
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateSpeaker(spk, new EndpointVolumeState(0.5f, false), hardwareMuted: true).Severity);
        Assert.Equal(PreCallSeverity.Warn, PreCallEvaluator.EvaluateSpeaker(spk, new EndpointVolumeState(0.05f, false), false).Severity);
        Assert.Equal(PreCallSeverity.Pass, PreCallEvaluator.EvaluateSpeaker(spk, new EndpointVolumeState(0.7f, false), false).Severity);

        var mic = MakeDevice("Headset Mic", AudioDirection.Input);
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateMic(mic, new EndpointVolumeState(0.8f, true), false).Severity);
        Assert.Equal(PreCallSeverity.Warn, PreCallEvaluator.EvaluateMic(mic, new EndpointVolumeState(0.15f, false), false).Severity);
        Assert.Equal(PreCallSeverity.Pass, PreCallEvaluator.EvaluateMic(mic, new EndpointVolumeState(0.85f, false), false).Severity);
    }

    [Fact]
    public void EvaluateMicSignal_detects_exclusive_lock_dead_mic_narrowband_and_healthy_wideband()
    {
        var lockEx = new COMException("in use", AudioErrorText.DeviceInUse);
        var lockItem = PreCallEvaluator.EvaluateMicSignal(null, lockEx);
        Assert.Equal(PreCallSeverity.Fail, lockItem.Severity);
        Assert.Contains("exclusive", lockItem.Detail, StringComparison.OrdinalIgnoreCase);

        var deadQuality = new MicQualityMetrics(double.NegativeInfinity, double.NegativeInfinity, 0, 0, 0, IsDeadMic: true);
        var deadBw = new BandwidthResult(BandwidthClass.InsufficientSignal, 0, 24000, 48000, false, false, double.NegativeInfinity, 0, [], deadQuality, "dead", "No signal");
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateMicSignal(deadBw, null).Severity);

        var okQuality = new MicQualityMetrics(-55, -22, 33, 0, 0, IsDeadMic: false);
        var narrow = new BandwidthResult(BandwidthClass.Narrowband, 3800, 24000, 48000, true, false, -22, 2.0, [], okQuality, "narrow", "Narrowband");
        Assert.Equal(PreCallSeverity.Warn, PreCallEvaluator.EvaluateMicSignal(narrow, null).Severity);

        var wide = new BandwidthResult(BandwidthClass.Wideband, 7600, 8000, 16000, true, true, -20, 2.0, [], okQuality, "wide", "Wideband");
        Assert.Equal(PreCallSeverity.Pass, PreCallEvaluator.EvaluateMicSignal(wide, null).Severity);
    }

    [Fact]
    public void EvaluateAcousticEchoAndLatency_flags_coupling_and_high_latency()
    {
        var isolated = new AcousticLatencyResult(false, 0, double.NegativeInfinity, 0.1, "HP", "Mic", "isolated", "ok");
        Assert.Equal(PreCallSeverity.Pass, PreCallEvaluator.EvaluateAcousticEchoAndLatency(isolated, null).Severity);

        var coupled = new AcousticLatencyResult(true, 45.0, -15.0, 0.85, "Spk", "Mic", "delay", "sum");
        Assert.Equal(PreCallSeverity.Warn, PreCallEvaluator.EvaluateAcousticEchoAndLatency(coupled, null).Severity);

        var hugeDelay = new AcousticLatencyResult(true, 450.0, -30.0, 0.7, "BT", "Mic", "bad", "sum");
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.EvaluateAcousticEchoAndLatency(hugeDelay, null).Severity);
    }

    [Fact]
    public void ComputeOverall_picks_worst_severity()
    {
        var items = new[]
        {
            new PreCallCheckItem("A", PreCallSeverity.Pass, "ok"),
            new PreCallCheckItem("B", PreCallSeverity.Warn, "warn"),
        };
        Assert.Equal(PreCallSeverity.Warn, PreCallEvaluator.ComputeOverall(items));
        Assert.Equal(PreCallSeverity.Fail, PreCallEvaluator.ComputeOverall(items.Append(new PreCallCheckItem("C", PreCallSeverity.Fail, "fail"))));
    }
}
