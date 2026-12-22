using System.IO;
using System.Text;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioDeviceDebugger.Services;

public enum PreCallSeverity
{
    Pass,
    Warn,
    Fail,
}

public sealed record PreCallCheckItem(
    string Title,
    PreCallSeverity Severity,
    string Detail,
    string? ActionHint = null);

public sealed record PreCallCheckReport(
    PreCallSeverity Overall,
    string Headline,
    string SpeakerName,
    string MicName,
    IReadOnlyList<PreCallCheckItem> Items,
    BandwidthResult? Bandwidth,
    AcousticLatencyResult? Acoustic)
{
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Pre-call check — {Headline}");
        sb.AppendLine($"Comms output: {SpeakerName}");
        sb.AppendLine($"Comms mic:    {MicName}");
        sb.AppendLine();
        foreach (var item in Items)
        {
            string tag = item.Severity switch
            {
                PreCallSeverity.Pass => "[OK]  ",
                PreCallSeverity.Warn => "[WARN]",
                _ => "[FAIL]",
            };
            sb.AppendLine($"{tag} {item.Title}: {item.Detail}");
            if (!string.IsNullOrWhiteSpace(item.ActionHint))
                sb.AppendLine($"       -> {item.ActionHint}");
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>Pure, unit-testable checklist evaluation logic for the Pre-call meeting readiness check.</summary>
public static class PreCallEvaluator
{
    public static PreCallSeverity ComputeOverall(IEnumerable<PreCallCheckItem> items)
    {
        var worst = PreCallSeverity.Pass;
        foreach (var item in items)
        {
            if (item.Severity == PreCallSeverity.Fail) return PreCallSeverity.Fail;
            if (item.Severity == PreCallSeverity.Warn) worst = PreCallSeverity.Warn;
        }
        return worst;
    }

    public static string HeadlineFor(PreCallSeverity overall) => overall switch
    {
        PreCallSeverity.Pass => "Ready for your meeting — audio looks good.",
        PreCallSeverity.Warn => "Mostly ready — review the warnings below before joining.",
        _ => "Action needed — fix the red items below before your meeting.",
    };

    public static PreCallCheckItem EvaluateSpeaker(DeviceInfo? speaker, EndpointVolumeState? vol, bool? hardwareMuted)
    {
        if (speaker is null || speaker.State != DeviceConnectionState.Active)
        {
            return new PreCallCheckItem("Communications speaker", PreCallSeverity.Fail,
                "No active default communications output device was found.",
                "Connect headphones or speakers and click Set Comms (or Set Both).");
        }
        if (vol?.Muted == true || hardwareMuted == true)
        {
            string where = hardwareMuted == true && vol?.Muted != true ? "hardware mute node" : "Windows volume";
            return new PreCallCheckItem("Communications speaker", PreCallSeverity.Fail,
                $"\"{speaker.FriendlyName}\" is muted ({where}).",
                "Unmute the speaker in the device list or Device Settings.");
        }
        int pct = vol is not null ? (int)Math.Round(vol.Value.Volume * 100f) : 100;
        if (pct < 10)
        {
            return new PreCallCheckItem("Communications speaker", PreCallSeverity.Warn,
                $"\"{speaker.FriendlyName}\" volume is very low ({pct}%).",
                "Raise speaker volume so you can hear the other participants.");
        }
        return new PreCallCheckItem("Communications speaker", PreCallSeverity.Pass,
            $"\"{speaker.FriendlyName}\" is active, unmuted, at {pct}%.");
    }

    public static PreCallCheckItem EvaluateMic(DeviceInfo? mic, EndpointVolumeState? vol, bool? hardwareMuted)
    {
        if (mic is null || mic.State != DeviceConnectionState.Active)
        {
            return new PreCallCheckItem("Communications microphone", PreCallSeverity.Fail,
                "No active default communications microphone was found.",
                "Connect or enable a microphone and click Set Comms (or Set Both).");
        }
        if (vol?.Muted == true || hardwareMuted == true)
        {
            string where = hardwareMuted == true && vol?.Muted != true ? "hardware mute node" : "Windows volume";
            return new PreCallCheckItem("Communications microphone", PreCallSeverity.Fail,
                $"\"{mic.FriendlyName}\" is muted ({where}).",
                "Unmute the microphone in the device list or Device Settings.");
        }
        int pct = vol is not null ? (int)Math.Round(vol.Value.Volume * 100f) : 100;
        if (pct < 25)
        {
            return new PreCallCheckItem("Communications microphone", PreCallSeverity.Warn,
                $"\"{mic.FriendlyName}\" input level is low ({pct}%).",
                "Raise the microphone level in the device list so your voice isn't quiet.");
        }
        return new PreCallCheckItem("Communications microphone", PreCallSeverity.Pass,
            $"\"{mic.FriendlyName}\" is active, unmuted, at {pct}%.");
    }

    public static PreCallCheckItem EvaluatePrivacy(MicPrivacyStatus privacy)
    {
        if (privacy.IsAllowedForDesktopApps)
        {
            return new PreCallCheckItem("Windows microphone privacy", PreCallSeverity.Pass, privacy.Summary);
        }
        if (privacy.RequiresPrompt)
        {
            return new PreCallCheckItem("Windows microphone privacy", PreCallSeverity.Warn, privacy.Summary,
                "Allow microphone access when Windows prompts, or enable it in Windows → Microphone privacy settings.");
        }
        return new PreCallCheckItem("Windows microphone privacy", PreCallSeverity.Fail, privacy.Summary,
            "Open Windows → Microphone privacy settings and enable microphone access for desktop apps.");
    }

    public static PreCallCheckItem EvaluateMicSignal(BandwidthResult? bw, Exception? captureError)
    {
        if (captureError is not null)
        {
            bool exclusiveLock = captureError.HResult == AudioErrorText.DeviceInUse;
            bool accessDenied = captureError.HResult == AudioErrorText.AccessDenied;
            string hint = exclusiveLock
                ? "Close the app holding an exclusive lock on the mic, or turn off Exclusive mode in Device Settings."
                : accessDenied
                    ? "Check Windows Microphone privacy settings."
                    : "Verify the microphone is connected and enabled.";
            return new PreCallCheckItem("Microphone signal & exclusive lock", PreCallSeverity.Fail,
                $"Could not open the microphone: {AudioErrorText.Describe(captureError)}.", hint);
        }

        if (bw is null)
        {
            return new PreCallCheckItem("Microphone signal & bandwidth", PreCallSeverity.Warn,
                "Microphone capture was skipped.");
        }

        if (bw.Quality.IsDeadMic)
        {
            return new PreCallCheckItem("Dead-mic / hardware mute check", PreCallSeverity.Fail,
                "All-zero digital audio received — the mic is silent at the hardware level (boom-up mute, inline mute switch, or privacy block).",
                "Lower your headset boom, check inline mute switches, and confirm microphone privacy is enabled.");
        }

        if (bw.Classification == BandwidthClass.InsufficientSignal)
        {
            return new PreCallCheckItem("Level & bandwidth", PreCallSeverity.Warn,
                $"Room noise detected ({bw.Quality.ShortSummary}), but speech was too quiet or short to measure bandwidth.",
                "Speak at normal volume while running Pre-call check to verify speech level and bandwidth.");
        }

        if (bw.Classification == BandwidthClass.Narrowband)
        {
            return new PreCallCheckItem("Level & bandwidth", PreCallSeverity.Warn,
                $"{bw.SummaryText} ({bw.Quality.ShortSummary})",
                "Narrowband (~4 kHz) sounds muffled; check Bluetooth HFP codec or switch to a wired/USB mic.");
        }

        if (bw.Quality.ClippedSamples > 25)
        {
            return new PreCallCheckItem("Level & bandwidth", PreCallSeverity.Warn,
                $"{bw.BadgeText} — audio is clipping ({bw.Quality.ClippedSamples} samples, {bw.Quality.ShortSummary}).",
                "Lower mic gain or Boost slightly in Device Settings to prevent distortion.");
        }

        return new PreCallCheckItem("Level & bandwidth", PreCallSeverity.Pass,
            $"{bw.SummaryText} ({bw.Quality.ShortSummary})");
    }

    public static PreCallCheckItem EvaluateAcousticEchoAndLatency(AcousticLatencyResult? acoustic, Exception? acousticError)
    {
        if (acousticError is not null)
        {
            return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Warn,
                $"Acoustic check could not run: {AudioErrorText.Describe(acousticError)}.");
        }
        if (acoustic is null)
        {
            return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Warn,
                "Acoustic echo & latency test skipped.");
        }
        if (!acoustic.Detected)
        {
            return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Pass,
                "No acoustic echo detected between speaker and microphone (good isolation — e.g. headphones).");
        }

        if (acoustic.RoundTripMs >= 400.0)
        {
            return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Fail,
                $"Acoustic coupling detected ({acoustic.AcousticCouplingDb:0.0} dB) with very high round-trip delay ({acoustic.RoundTripMs:0.0} ms). {acoustic.Explanation}",
                "Switch to headphones or a lower-latency connection before your call.");
        }

        if (acoustic.AcousticCouplingDb > -25.0 || acoustic.RoundTripMs >= 150.0)
        {
            return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Warn,
                $"Speaker audio reached the mic ({acoustic.AcousticCouplingDb:0.0} dB) at {acoustic.RoundTripMs:0.0} ms round-trip. {acoustic.Explanation}",
                "Headphones prevent echo; if using speakers, make sure your call app's echo cancellation is on.");
        }

        return new PreCallCheckItem("Echo path & round-trip latency", PreCallSeverity.Pass,
            $"Round-trip latency {acoustic.RoundTripMs:0.0} ms (mild coupling {acoustic.AcousticCouplingDb:0.0} dB). {acoustic.Explanation}");
    }

    public static PreCallCheckItem EvaluateCallModeAndPeriods(
        IReadOnlyList<string> activeMicApps,
        WasapiLatencyMetrics? speakerLatency,
        WasapiLatencyMetrics? micLatency)
    {
        var periodParts = new List<string>();
        if (speakerLatency is not null) periodParts.Add($"speaker period {speakerLatency.DefaultPeriodMs:0.#} ms");
        if (micLatency is not null) periodParts.Add($"mic period {micLatency.DefaultPeriodMs:0.#} ms");
        string periodNote = periodParts.Count > 0 ? $" ({string.Join(", ", periodParts)})" : "";

        if (activeMicApps.Count > 0)
        {
            return new PreCallCheckItem("Call mode & active mic apps", PreCallSeverity.Warn,
                $"Another app already has this microphone open ({string.Join(", ", activeMicApps)}){periodNote} — Bluetooth headsets stay in low-quality call mode while a mic stream is open.",
                "Close unused apps holding the mic if playback sounds degraded.");
        }

        return new PreCallCheckItem("Call mode & engine periods", PreCallSeverity.Pass,
            $"No other apps are holding the microphone open{periodNote}.");
    }
}

/// <summary>Runs the complete meeting readiness Pre-call check on background worker threads.</summary>
public static class PreCallCheckService
{
    public static Task<PreCallCheckReport> RunAsync(
        DeviceInfo? commsSpeaker,
        EndpointVolumeState? speakerVol,
        DeviceInfo? commsMic,
        EndpointVolumeState? micVol,
        IReadOnlyList<string> activeMicApps,
        IProgress<string>? progress = null,
        CancellationToken ct = default) =>
        Task.Run(() => Run(commsSpeaker, speakerVol, commsMic, micVol, activeMicApps, progress, ct), ct);

    private static PreCallCheckReport Run(
        DeviceInfo? commsSpeaker,
        EndpointVolumeState? speakerVol,
        DeviceInfo? commsMic,
        EndpointVolumeState? micVol,
        IReadOnlyList<string> activeMicApps,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var items = new List<PreCallCheckItem>();

        progress?.Report("Checking default communications devices, mute nodes, and privacy…");
        bool? spkHwMuted = commsSpeaker?.State == DeviceConnectionState.Active ? TryReadHardwareMute(commsSpeaker.Id, isOutput: true) : null;
        bool? micHwMuted = commsMic?.State == DeviceConnectionState.Active ? TryReadHardwareMute(commsMic.Id, isOutput: false) : null;

        items.Add(PreCallEvaluator.EvaluateSpeaker(commsSpeaker, speakerVol, spkHwMuted));
        items.Add(PreCallEvaluator.EvaluateMic(commsMic, micVol, micHwMuted));
        items.Add(PreCallEvaluator.EvaluatePrivacy(MicrophonePrivacyService.Read()));

        WasapiLatencyMetrics? spkLat = null;
        WasapiLatencyMetrics? micLat = null;
        if (commsSpeaker?.State == DeviceConnectionState.Active)
        {
            try { spkLat = AudioLatencyService.Query(commsSpeaker.Id, isOutput: true); } catch { }
        }
        if (commsMic?.State == DeviceConnectionState.Active)
        {
            try { micLat = AudioLatencyService.Query(commsMic.Id, isOutput: false); } catch { }
        }
        items.Add(PreCallEvaluator.EvaluateCallModeAndPeriods(activeMicApps, spkLat, micLat));

        BandwidthResult? bw = null;
        Exception? captureError = null;
        if (commsMic?.State == DeviceConnectionState.Active)
        {
            progress?.Report("Listening to your microphone for 2.5 s — please speak a short sentence…");
            try
            {
                var take = CaptureSample(commsMic.Id, TimeSpan.FromMilliseconds(2500), ct);
                if (take is not null)
                {
                    bw = BandwidthAnalyzer.Analyze(take);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                captureError = ex;
            }
            items.Add(PreCallEvaluator.EvaluateMicSignal(bw, captureError));
        }

        AcousticLatencyResult? acoustic = null;
        Exception? acousticErr = null;
        if (commsSpeaker?.State == DeviceConnectionState.Active && commsMic?.State == DeviceConnectionState.Active && captureError is null)
        {
            progress?.Report("Playing a brief chirp to test acoustic echo path and round-trip latency…");
            try
            {
                acoustic = AcousticLatencyService.MeasureAsync(commsSpeaker.Id, commsMic.Id, ct).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                acousticErr = ex;
            }
            items.Add(PreCallEvaluator.EvaluateAcousticEchoAndLatency(acoustic, acousticErr));
        }

        var overall = PreCallEvaluator.ComputeOverall(items);
        return new PreCallCheckReport(
            Overall: overall,
            Headline: PreCallEvaluator.HeadlineFor(overall),
            SpeakerName: commsSpeaker?.FriendlyName ?? "(none)",
            MicName: commsMic?.FriendlyName ?? "(none)",
            Items: items,
            Bandwidth: bw,
            Acoustic: acoustic);
    }

    private static bool? TryReadHardwareMute(string endpointId, bool isOutput)
    {
        try
        {
            var topo = DeviceTopologyReader.Read(endpointId, isOutput);
            var mutes = topo.SelectMany(p => p.Controls).Where(c => c.Kind == TopologyControlKind.Mute).ToList();
            return mutes.Count > 0 ? mutes.Any(m => m.Enabled == true) : null;
        }
        catch
        {
            return null;
        }
    }

    private static RecordedTake? CaptureSample(string inputId, TimeSpan duration, CancellationToken ct)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(inputId);
        using var ms = new MemoryStream();
        using var stopped = new ManualResetEventSlim(false);
        Exception? err = null;
        WaveFormat fmt;

        using (var capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 40))
        {
            fmt = MicMonitorHelpers.ToSampleWaveFormat(capture.WaveFormat);
            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                lock (ms) ms.Write(e.Buffer, 0, e.BytesRecorded);
            };
            capture.RecordingStopped += (_, e) =>
            {
                err = e.Exception;
                stopped.Set();
            };

            capture.StartRecording();
            try
            {
                var handles = new WaitHandle[] { stopped.WaitHandle, ct.WaitHandle };
                WaitHandle.WaitAny(handles, duration);
            }
            finally
            {
                try { capture.StopRecording(); } catch { }
                stopped.Wait(TimeSpan.FromSeconds(2));
            }
        }
        ct.ThrowIfCancellationRequested();

        if (err is not null) throw err;
        byte[] bytes;
        lock (ms) bytes = ms.ToArray();
        if (bytes.Length == 0) return null;

        using var rawMs = new MemoryStream(bytes, writable: false);
        using var rawStream = new RawSourceWaveStream(rawMs, fmt);
        var provider = rawStream.ToSampleProvider();
        var samples = new List<float>(bytes.Length / Math.Max(1, fmt.BitsPerSample / 8));
        var buf = new float[fmt.Channels * 4096];
        int read;
        while ((read = provider.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < read; i++) samples.Add(buf[i]);
        }
        return new RecordedTake(samples.ToArray(), fmt.Channels, fmt.SampleRate, CaptureMode.Standard);
    }
}
