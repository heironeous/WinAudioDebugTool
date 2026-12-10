using System.Runtime.InteropServices;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using AudioDeviceDebugger.Services;
using Xunit;
using Xunit.Abstractions;

namespace AudioDeviceDebugger.Tests;

public class PreCallCheckTests(ITestOutputHelper output)
{
    private static DeviceInfo MakeDevice(string name, AudioDirection dir, DeviceConnectionState state = DeviceConnectionState.Active) =>
        new() { Id = "{0.0.0.00000000}.{1}", FriendlyName = name, Direction = dir, State = state };

    [Theory]
    [InlineData(AppCapabilityAccessStatus.Allowed, true, PreCallSeverity.Pass)]
    [InlineData(AppCapabilityAccessStatus.DeniedBySystem, false, PreCallSeverity.Fail)]
    [InlineData(AppCapabilityAccessStatus.DeniedByUser, false, PreCallSeverity.Fail)]
    [InlineData(AppCapabilityAccessStatus.UserPromptRequired, false, PreCallSeverity.Warn)]
    public void MicrophonePrivacy_evaluates_AppCapability_status(
        AppCapabilityAccessStatus capabilityStatus, bool expectedAllowed, PreCallSeverity expectedSeverity)
    {
        var status = MicrophonePrivacyService.EvaluateCapability(capabilityStatus);
        Assert.Equal(expectedAllowed, status.IsAllowedForDesktopApps);
        var item = PreCallEvaluator.EvaluatePrivacy(status);
        Assert.Equal(expectedSeverity, item.Severity);
    }

    [Theory]
    [InlineData("Allow", "Allow", null, true)]
    [InlineData(null, null, null, true)]
    [InlineData("Deny", "Allow", null, true)]
    [InlineData("Deny", null, null, false)]
    [InlineData("Allow", "Deny", null, false)]
    [InlineData("Deny", "Deny", null, false)]
    [InlineData("Allow", "Allow", 2, false)]
    [InlineData("Deny", "Deny", 1, true)]
    public void MicrophonePrivacy_evaluates_registry_fallback_values(
        string? master, string? nonPackaged, int? policy, bool expectedAllowed)
    {
        var status = MicrophonePrivacyService.Evaluate(master, nonPackaged, policy);
        Assert.Equal(expectedAllowed, status.IsAllowedForDesktopApps);
        var item = PreCallEvaluator.EvaluatePrivacy(status);
        Assert.Equal(expectedAllowed ? PreCallSeverity.Pass : PreCallSeverity.Fail, item.Severity);
    }

    [Fact]
    public async Task AppCapabilityAccess_queries_Windows_from_background_thread()
    {
        var status = await Task.Run(() => AppCapabilityAccess.TryCheckAccess("microphone"));
        Assert.NotNull(status);
        Assert.True(Enum.IsDefined(status.Value));

        var privacy = await Task.Run(MicrophonePrivacyService.Read);
        output.WriteLine($"AppCapability={status}, Allowed={privacy.IsAllowedForDesktopApps}, Summary={privacy.Summary}");
        if (status.Value != AppCapabilityAccessStatus.NotDeclaredByApp)
        {
            Assert.Equal(MicrophonePrivacyService.EvaluateCapability(status.Value), privacy);
        }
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
